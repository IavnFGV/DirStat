using System.Diagnostics;

namespace DiskSpaceMonitor;

public sealed record DiskReading(string Name, double TotalGiB, double UsedGiB, double FreeGiB, double UsedPercent, Trend Trend, DangerLevel Level, string? Error = null);

/// <summary>Everything the tray icon and the windows show after one poll.</summary>
public sealed record MonitorState
{
    public IReadOnlyList<DiskReading> Drives { get; init; } = Array.Empty<DiskReading>();
    public WslSnapshot? Wsl { get; init; }
    public Phrase WslStatus { get; init; } = new("wsl.starting");
    public Trend WslTrend { get; init; } = new(0, 0, null);
    public VhdxInfo? Vhdx { get; init; }
    /// <summary>The smallest free space of all disks, or null without data.</summary>
    public double? MinFreeGiB { get; init; }
    public DangerLevel Level { get; init; }
    /// <summary>Messages to show now; repeated ones are already held back.</summary>
    public IReadOnlyList<Phrase> Alerts { get; init; } = Array.Empty<Phrase>();
    /// <summary>The poll failed; the rest is from the last good one.</summary>
    public string? Error { get; init; }
}

/// <summary>Polls the disks and the WSL agent, keeps the history and decides what is worth an alert.</summary>
public sealed class SpaceMonitor
{
    public const string WslName = "WSL /";
    private static readonly TimeSpan AnalysisInterval = TimeSpan.FromMinutes(10);
    private readonly MonitorConfig config;
    private readonly HistoryStore history;
    private readonly WslAgentManager? agent;
    private readonly AppLogger logger;
    private readonly Dictionary<string, DateTimeOffset> alertTimes = new();
    private VhdxInfo? vhdx;
    private DateTimeOffset lastVhdxRead, lastAnalysisRequest;
    private DangerLevel previousWslLevel = DangerLevel.Normal;
    private string? lastPollError, lastHistoryError;
    private DateTimeOffset lastPerfLog = DateTimeOffset.UtcNow;
    private TimeSpan cpuAtLastPerfLog = Process.GetCurrentProcess().TotalProcessorTime;
    private int pollCount;
    private double pollTotalMs, pollMaxMs;

    public SpaceMonitor(MonitorConfig config, HistoryStore history, WslAgentManager? agent, AppLogger logger)
    {
        this.config = config; this.history = history; this.agent = agent; this.logger = logger;
    }

    public MonitorState State { get; private set; } = new();

    public bool CanAnalyze(DateTimeOffset now) => agent is not null && now - lastAnalysisRequest >= AnalysisInterval;

    public MonitorState Poll(DateTimeOffset now)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            State = Read(now);
            if (lastPollError is not null) { logger.Info("Refresh recovered after: " + lastPollError); lastPollError = null; }
        }
        catch (Exception ex)
        {
            State = State with { Error = ex.Message, Alerts = Array.Empty<Phrase>() };
            if (lastPollError != ex.Message) { logger.Error("Refresh failed", ex); lastPollError = ex.Message; }
        }
        LogPerformance(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return State;
    }

    /// <summary>The user asked for the directory analysis: wakes WSL if it sleeps.</summary>
    public void AnalyzeDirectories(DateTimeOffset now)
    {
        if (!CanAnalyze(now)) return;
        RequestAnalysis(now);
        InBackground(agent!.WakeAsync());
    }

    private void RequestAnalysis(DateTimeOffset now)
    {
        agent!.RequestAnalysis();
        lastAnalysisRequest = now;
        logger.Info("WSL directory analysis requested");
    }

    private MonitorState Read(DateTimeOffset now)
    {
        if (agent is not null) InBackground(agent.KeepRunningAsync());
        var alerts = new List<Phrase>();
        var used = new Dictionary<string, double>();
        var drives = config.Drives.Select(name => ReadDrive(name, now, used, alerts)).ToList();
        var wsl = agent?.Read();
        var fresh = wsl is not null && now - wsl.Timestamp <= TimeSpan.FromSeconds(Math.Max(30, config.WslAgentIntervalSeconds * 3));
        ReadVhdx(now, drives);
        var free = drives.Where(d => d.Error is null).Select(d => d.FreeGiB).ToList();
        var wslTrend = new Trend(0, 0, null);
        if (wsl is not null && fresh)
        {
            var effectiveFree = Metrics.EffectiveWslFree(wsl.AvailableGiB, vhdx?.HostFreeGiB);
            free.Add(effectiveFree);
            wslTrend = TrendOf(WslName, wsl.UsedGiB, effectiveFree, now);
            used[WslName] = wsl.UsedGiB;
            var level = Metrics.Level(effectiveFree, config);
            Alert(WslName, level, wslTrend, effectiveFree, now, alerts);
            // Fresh metrics mean the agent is running, so this request wakes nobody.
            if (level >= DangerLevel.Critical && previousWslLevel < DangerLevel.Critical && CanAnalyze(now)) RequestAnalysis(now);
            previousWslLevel = level;
        }
        Record(used, now);
        double? minFree = free.Count > 0 ? free.Min() : null;
        return new MonitorState
        {
            Drives = drives, Wsl = wsl, WslStatus = WslStatus(wsl, fresh), WslTrend = wslTrend, Vhdx = vhdx,
            MinFreeGiB = minFree, Level = minFree is { } value ? Metrics.Level(value, config) : DangerLevel.Normal, Alerts = alerts
        };
    }

    private DiskReading ReadDrive(string name, DateTimeOffset now, Dictionary<string, double> usedByName, List<Phrase> alerts)
    {
        try
        {
            var drive = new DriveInfo(name);
            var total = drive.TotalSize / 1073741824d;
            var free = drive.AvailableFreeSpace / 1073741824d;
            var used = total - free;
            var trend = TrendOf(name, used, free, now);
            var level = Metrics.Level(free, config);
            usedByName[name] = used;
            Alert(name, level, trend, free, now, alerts);
            return new DiskReading(name, total, used, free, total > 0 ? used / total * 100 : 0, trend, level);
        }
        catch (Exception ex) { return new DiskReading(name, 0, 0, 0, 0, new Trend(0, 0, null), DangerLevel.Normal, ex.Message); }
    }

    private Trend TrendOf(string name, double used, double free, DateTimeOffset now) =>
        Metrics.CalculateTrend(history.GetRecent(name, now).Append(new UsageSample(now, used)).ToList(), free, now);

    private void ReadVhdx(DateTimeOffset now, List<DiskReading> drives)
    {
        if (agent is null) return;
        // The distribution name is known shortly after the start; do not wait 30 seconds for it.
        if (now < lastVhdxRead || now - lastVhdxRead >= TimeSpan.FromSeconds(30) || vhdx is null && agent.Distribution is not null)
        {
            vhdx = VhdxLocator.Get(agent.Distribution ?? config.WslDistribution);
            lastVhdxRead = now;
        }
        if (vhdx is null) return;
        var host = drives.FirstOrDefault(d => d.Error is null && string.Equals(d.Name, Path.GetPathRoot(vhdx.Path), StringComparison.OrdinalIgnoreCase));
        if (host is not null) vhdx = vhdx with { HostFreeGiB = host.FreeGiB };
    }

    // A history file that cannot be written (open in Excel, disk full) must not hide the state of the disks.
    private void Record(Dictionary<string, double> used, DateTimeOffset now)
    {
        try { history.Record(used, now); lastHistoryError = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (lastHistoryError != ex.Message) { logger.Error("History was not written", ex); lastHistoryError = ex.Message; }
        }
    }

    private Phrase WslStatus(WslSnapshot? wsl, bool fresh) =>
        agent is null ? new("wsl.off") :
        agent.State is AgentState.Sleeping or AgentState.Left ? agent.Status :
        // Fresh metrics win over the launcher's last message: data is what matters.
        fresh ? new("wsl.works") :
        wsl is not null && agent.State == AgentState.Running ? new("wsl.stale") : agent.Status;

    private void Alert(string name, DangerLevel level, Trend trend, double free, DateTimeOffset now, List<Phrase> alerts)
    {
        if (level >= DangerLevel.Warning) Notify(name + level, new("alert.free", name.TrimEnd('\\', ':'), Units.GiB(free)), now, alerts);
        if (trend.GrowthGiBPerMinute >= config.RapidGrowthGiBPerMinute) Notify(name + "rapid", new("alert.fast", name.TrimEnd('\\', ':'), Units.GiB(trend.GrowthGiBPerMinute)), now, alerts);
    }

    private void Notify(string key, Phrase message, DateTimeOffset now, List<Phrase> alerts)
    {
        if (alertTimes.TryGetValue(key, out var last) && now >= last && now - last < TimeSpan.FromMinutes(config.AlertCooldownMinutes)) return;
        alertTimes[key] = now;
        alerts.Add(message);
        logger.Info("Alert: " + key);
    }

    // Not awaited: WSL start can take tens of seconds, and Windows drives must keep being monitored meanwhile.
    private async void InBackground(Task task)
    {
        try { await task; }
        catch (Exception ex) { logger.Error("WSL agent supervision failed", ex); }
    }

    private void LogPerformance(double durationMs)
    {
        pollCount++;
        pollTotalMs += durationMs;
        pollMaxMs = Math.Max(pollMaxMs, durationMs);
        var now = DateTimeOffset.UtcNow;
        if (now - lastPerfLog < TimeSpan.FromMinutes(10)) return;
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        logger.Info($"Performance 10min: refreshes={pollCount}, avgMs={pollTotalMs / pollCount:F1}, maxMs={pollMaxMs:F1}, appCpuMs={(cpu - cpuAtLastPerfLog).TotalMilliseconds:F0}, workingSetMiB={Environment.WorkingSet / 1048576d:F1}");
        lastPerfLog = now; cpuAtLastPerfLog = cpu;
        pollCount = 0; pollTotalMs = 0; pollMaxMs = 0;
    }
}
