using System.ComponentModel;
using System.Diagnostics;

namespace DiskSpaceMonitor;

public enum ScanStage { NotRead, Reading, Read, Failed }

/// <summary>How far the scan of one disk has got. Shown for every disk, whichever map is open.</summary>
public sealed record ScanReading(ScanStage Stage, long Files = 0, long Bytes = 0, long UsedBytes = 0, DateTime? ReadAt = null)
{
    /// <summary>
    /// Read share of the used space, or null when it is unknown. Never 1 while reading: hard links and
    /// skipped folders make the sum differ from the used space, and only the end of the scan is the end.
    /// </summary>
    public double? Share => Stage == ScanStage.Reading && UsedBytes > 0 ? Math.Clamp((double)Bytes / UsedBytes, 0, 0.99) : null;

    public string Text => Stage switch
    {
        ScanStage.Reading when Files == 0 => Phrase.Of("stage.starting"),
        // Thousands of tiny files hardly move the share, so the file count shows that work goes on.
        ScanStage.Reading => Share is { } share ? Phrase.Of("stage.reading", Math.Floor(share * 100), Count) : Phrase.Of("stage.reading-files", Count),
        ScanStage.Read => ReadAt is { } at ? Phrase.Of("stage.read", When(at)) : Phrase.Of("stage.read-now"),
        ScanStage.Failed => Phrase.Of("stage.failed"),
        _ => Phrase.Of("stage.not-read")
    };

    /// <summary>Short: it stands on the button of a disk, and that must not change its width.</summary>
    private string Count => Files < 10_000 ? Phrase.Of("files", Phrase.Number(Files)) : Phrase.Of("files.thousands", Phrase.Number(Files / 1000));

    private static string When(DateTime at)
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        return (DateTime.Today - at.Date).Days switch
        {
            <= 0 => Phrase.Of("when.today", at.ToString("t", culture)),
            1 => Phrase.Of("when.yesterday"),
            _ => at.ToString(at.Year == DateTime.Today.Year ? "d MMMM" : "d MMM yyyy", culture),
        };
    }
}

/// <summary>Where a disk map comes from and how it is (re)scanned.</summary>
public abstract class MapSource
{
    /// <summary>Name of the disk in the list of stages.</summary>
    public abstract string ShortName { get; }
    /// <summary>File holding the last finished scan.</summary>
    public abstract string CachePath { get; }
    public abstract bool Running { get; }
    /// <summary>What is being read just now, or null.</summary>
    public virtual string? CurrentPath => null;
    /// <summary>Folders at the top of the disk that is being read, in the order of reading; empty when that is not known.</summary>
    public virtual IReadOnlyList<string> Tops => [];
    /// <summary>Those of them that have been read to the end, in that order.</summary>
    public virtual IReadOnlyList<DiskTreeNode> Finished => [];
    /// <summary>Bytes of every kind of files read so far, by the number of the kind; empty when that is not known.</summary>
    public virtual IReadOnlyList<long> Kinds => [];
    /// <summary>Error of the last scan attempt, cleared when a new one starts.</summary>
    public Phrase? LastError { get; protected set; }
    /// <summary>Shown on the empty map instead of the usual hint, or null.</summary>
    public virtual Phrase? EmptyHint => null;
    /// <summary>The scan would see more with the rights of the administrator.</summary>
    public virtual bool CanElevate => false;
    /// <summary>The user has refused them, so they are not asked for again until the program starts anew.</summary>
    public virtual bool ElevationRefused => false;
    /// <summary>It is being read just now with the rights of the administrator.</summary>
    public virtual bool WithRights => false;
    public abstract void StartScan(bool tryAdmin);
    /// <summary>What changes on the disk after it has been read, or null when nobody tells about it.</summary>
    public virtual DiskFollower? Changes => null;
    private ChangeHistory? history;
    /// <summary>What has changed in the last hours, for as long as the program runs.</summary>
    public virtual ChangeHistory History => history ??= new(Root);
    protected virtual string Root => "/";
    /// <summary>Writes the map with the changes it already shows. Nobody may touch it meanwhile.</summary>
    public virtual void Keep(DiskTreeSnapshot shot) { }
    /// <summary>The disk has been read and is on the map: its parts are not needed any more.</summary>
    public virtual void Forget() { }
    /// <summary>Counters of the running scan, asked only while it runs.</summary>
    protected abstract (long Files, long Bytes, long Used) Counters { get; }

    public ScanReading Reading
    {
        get
        {
            if (Running)
            {
                var (files, bytes, used) = Counters;
                return new(ScanStage.Reading, files, bytes, used);
            }
            if (LastError is not null) return new(ScanStage.Failed);
            return ReadAt is { } at ? new(ScanStage.Read, ReadAt: at) : new(ScanStage.NotRead);
        }
    }

    /// <summary>When the last finished scan was written, or null without one.</summary>
    public virtual DateTime? ReadAt => File.Exists(CachePath) ? File.GetLastWriteTime(CachePath) : null;

    /// <summary>The last finished scan. Takes a while: not for the thread of the windows.</summary>
    public virtual DiskTreeSnapshot Load() => DiskTreeSnapshot.Parse(WslAgentManager.ReadShared(CachePath));
}

public sealed class WslMapSource : MapSource
{
    private readonly WslAgentManager agent;
    private readonly AppLogger logger;
    private TreeScanStatus? status;
    private long usedBytes;
    private string? pendingRequest;
    private DateTimeOffset pendingSince;

    public WslMapSource(WslAgentManager agent, AppLogger logger) { this.agent = agent; this.logger = logger; }

    public override string ShortName => "WSL";
    public override string CachePath => agent.TreePath;
    /// <summary>Only a click may wake WSL.</summary>
    public override Phrase? EmptyHint => agent.State is AgentState.Sleeping or AgentState.Left ? new("map.wsl-sleeps") : null;

    /// <summary>Until the agent reports our request, its status still describes the previous scan.</summary>
    private bool Pending => pendingRequest is not null && status?.RequestId != pendingRequest && DateTimeOffset.UtcNow - pendingSince < TimeSpan.FromMinutes(2);

    public override bool Running => Pending || status?.State == "running";

    protected override (long Files, long Bytes, long Used) Counters => Pending || status is null ? default : (status.Files, status.Bytes, usedBytes);

    public override IReadOnlyList<long> Kinds
    {
        get
        {
            if (Pending || status?.Types is not { } types) return [];
            var sums = new long[FileKinds.Count];
            foreach (var (type, bytes) in types) sums[(int)FileKinds.OfType(type)] += bytes;
            return sums;
        }
    }

    public void Update(TreeScanStatus? next, double usedGiB = 0)
    {
        status = next;
        usedBytes = (long)(usedGiB * (1L << 30));
        if (Pending && agent.State == AgentState.Unavailable)
        {
            pendingRequest = null;
            LastError = agent.Status;
            return;
        }
        if (pendingRequest is not null && !Pending) pendingRequest = null;
        if (agent.State == AgentState.Unavailable) return; // keep the reason on screen
        LastError = status?.State == "error" && !Pending ? new("scan.failed-wsl") : null; // The reason is in the log of the helper.
    }

    public override void StartScan(bool tryAdmin)
    {
        pendingRequest = agent.RequestTreeScan();
        pendingSince = DateTimeOffset.UtcNow;
        LastError = null;
        logger.Info("WSL tree scan requested");
        _ = agent.WakeAsync(); // does not throw: failures become the agent's state
    }
}

public sealed class WindowsMapSource : MapSource
{
    private readonly string root;
    private readonly AppLogger logger;
    private ScanProgress? localProgress;
    private Task? localScan;
    private Process? helper;
    private bool helperFailedReported;
    private long usedBytes;
    private ScanParts.Reader? parts;
    private static bool adminDeclined;

    public WindowsMapSource(string root, string dataDirectory, AppLogger logger)
    {
        this.root = root;
        this.logger = logger;
        CachePath = Path.Combine(dataDirectory, $"windows-tree-{char.ToUpperInvariant(root[0])}.json");
        Changes = new(root, CachePath, logger);
    }

    public override DiskFollower Changes { get; }
    protected override string Root => root;

    public override DiskTreeSnapshot Load()
    {
        Changes.Opened(ReadAt); // Before the file is opened: what is told twice does no harm.
        return base.Load();
    }

    public override void Keep(DiskTreeSnapshot shot)
    {
        if (Running || !Changes.Unsaved || ReadAt is not { } read) return;
        try
        {
            shot.Save(CachePath, CachePath + ".kept", read);
            Changes.Saved();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.Error($"The map of {root} could not be kept", ex); }
    }

    /// <summary>Asks Windows how much is taken. No file is read.</summary>
    public void Measure() { if (WindowsTreeScanner.Used(root) is { } used) History.Sample(used); }

    public override string ShortName => root.TrimEnd('\\');
    public override string CachePath { get; }
    public override bool CanElevate => !WindowsTreeScanner.IsElevated();
    public override bool ElevationRefused => adminDeclined;
    public override bool WithRights => Running && helper is not null;
    public override string? CurrentPath => Progress?.CurrentPath;
    public override IReadOnlyList<string> Tops => parts?.Tops ?? localProgress?.Tops ?? [];
    public override IReadOnlyList<DiskTreeNode> Finished
    {
        get
        {
            if (parts == null) return localProgress?.Finished ?? [];
            parts.Read();
            return parts.Finished;
        }
    }
    public override IReadOnlyList<long> Kinds => Progress is { } progress ? [.. progress.Kinds] : [];
    private CancellationTokenSource? localStop;
    private string ProgressPath => CachePath + ".progress";
    private string ErrorPath => CachePath + ".error";

    public override bool Running
    {
        get
        {
            if (localScan is { IsCompleted: false }) return true;
            if (helper is null) return false;
            bool exited;
            try { exited = helper.HasExited; } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { exited = true; }
            if (!exited) return true;
            if (!helperFailedReported)
            {
                helperFailedReported = true;
                int? code = null;
                try { code = helper.ExitCode; } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                if (code is not 0)
                {
                    var detail = File.Exists(ErrorPath) ? File.ReadAllText(ErrorPath) : $"code {code?.ToString() ?? "?"}";
                    LastError = new("scan.failed"); // The reason is for the log: the words of Windows help nobody.
                    logger.Error($"Elevated tree scan of {root} failed: {detail}");
                }
                else logger.Info($"Elevated tree scan of {root} finished");
            }
            return false;
        }
    }

    // The file is sometimes being replaced just now: the last news stand then, and nothing falls back to the beginning.
    private ScanProgress? Progress => helper is null ? localProgress : helperProgress = WindowsTreeScanner.ReadProgress(ProgressPath) ?? helperProgress;
    private ScanProgress? helperProgress;

    protected override (long Files, long Bytes, long Used) Counters =>
        Progress is { } progress ? (Interlocked.Read(ref progress.Files), Interlocked.Read(ref progress.Bytes), usedBytes) : default;

    /// <summary>
    /// Elevated already: scan here. With tryAdmin ask UAC for a helper process; if the user
    /// declines (or it fails), scan without admin rights.
    /// </summary>
    /// <remarks>A scan without the rights goes on until the user has agreed, and only then gives way to the one with them.</remarks>
    public override void StartScan(bool tryAdmin)
    {
        if (Running)
        {
            if (!tryAdmin || adminDeclined || helper is not null || WindowsTreeScanner.IsElevated()) return;
            var stop = localStop;
            if (!TryStartHelper()) return;
            Changes.Begin(); // The helper has only been started, it reads nothing yet.
            stop?.Cancel();
            LastError = null;
            return;
        }
        LastError = null;
        Changes.Start();
        Changes.Begin();
        usedBytes = WindowsTreeScanner.Used(root) ?? 0;
        if (WindowsTreeScanner.IsElevated()) { StartLocal(elevated: true); return; }
        if (tryAdmin && !adminDeclined && TryStartHelper()) return;
        StartLocal(elevated: false);
    }

    public override void Forget()
    {
        if (Running) return;
        localProgress?.Forget();
        parts = null;
    }

    private bool TryStartHelper()
    {
        try
        {
            try { File.Delete(ErrorPath); File.Delete(ProgressPath); File.Delete(ScanParts.PathOf(CachePath)); } catch (IOException) { }
            var info = new ProcessStartInfo(Environment.ProcessPath!)
            {
                // A trial run may go the same way without the question of Windows.
                UseShellExecute = true, Verb = Environment.GetEnvironmentVariable("BUSY_SUNFLOWER_PLAIN_HELPER") == "1" ? "" : "runas", WindowStyle = ProcessWindowStyle.Hidden,
                // "C:" not "C:\": a trailing backslash before a quote would escape it.
                Arguments = $"{WindowsTreeScanner.ScanArgument} {root.TrimEnd('\\')} --output \"{CachePath}\""
            };
            helper?.Dispose();
            helperProgress = null;
            helper = Process.Start(info);
            helperFailedReported = false;
            parts = new(CachePath);
            logger.Info($"Elevated tree scan of {root} started");
            return helper is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            adminDeclined = true; // ERROR_CANCELLED: don't ask again this session
            logger.Info("UAC prompt declined; scanning without admin rights");
            return false;
        }
        catch (Exception ex)
        {
            logger.Error("Could not start elevated tree scan", ex);
            return false;
        }
    }

    private void StartLocal(bool elevated)
    {
        helper = null;
        parts = null;
        var progress = localProgress = new ScanProgress();
        var stop = (localStop = new CancellationTokenSource()).Token;
        logger.Info($"Tree scan of {root} started in-process; elevated={elevated}");
        localScan = Task.Run(() =>
        {
            try
            {
                var backup = elevated && WindowsTreeScanner.EnableBackupPrivilege();
                var snapshot = WindowsTreeScanner.Scan(root, progress, stop);
                stop.ThrowIfCancellationRequested();
                snapshot.BackupPrivilege = backup;
                snapshot.Save(CachePath);
                logger.Info($"Tree scan of {root} finished; files={snapshot.ScannedFiles}; seconds={snapshot.DurationSeconds}; errors={snapshot.ErrorCount}");
            }
            catch (OperationCanceledException) { logger.Info($"Tree scan of {root} gave way to one with admin rights"); }
            catch (Exception ex)
            {
                LastError = new("scan.failed");
                logger.Error($"Tree scan of {root} failed", ex);
            }
        });
    }
}
