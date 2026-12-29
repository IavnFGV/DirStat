using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DiskSpaceMonitor;

public enum AgentState
{
    Starting,
    Running,
    /// <summary>Another agent holds the lock and writes the same metrics.</summary>
    HeldByOther,
    /// <summary>The distribution is not running, and the app does not wake it.</summary>
    Sleeping,
    /// <summary>The agent left because nobody else was using WSL.</summary>
    Left,
    Unavailable
}

/// <summary>
/// Runs wsl/agent.py inside WSL and reads its metrics. On its own it starts the agent only
/// when the distribution is already running; waking WSL takes a button (Restart or Wake).
/// </summary>
public sealed class WslAgentManager : IDisposable
{
    private static readonly TimeSpan ResolveInterval = TimeSpan.FromMinutes(10);
    // On a busy computer wsl.exe may think for longer than it is waited for. Once is nothing, three times in a row is a trouble to tell about.
    private const int MostUnanswered = 3;
    private readonly string configuredDistribution, script, output, request, treeRequest;
    private readonly AppLogger logger;
    private readonly IWslCommands wsl;
    private readonly Func<TimeSpan> clock;
    private readonly AgentLaunchPolicy policy = new();
    private readonly int interval;
    private int unanswered;
    private string doing = "list";
    private Process? process;
    private Task? startTask;
    private TimeSpan? resolvedAt, requestedAt;
    private Phrase status = new("wsl.starting");
    private string? lastReadError;
    private DateTime lastMetricsWrite;
    private long lastMetricsLength;
    private WslSnapshot? cachedSnapshot;
    private bool disposed;

    public AgentState State { get; private set; } = AgentState.Starting;
    public Phrase Status => lastReadError is null ? status : new("wsl.bad-answer");
    /// <summary>Where the state has come from, for the journal: "list", "running", "path", "start" or "work".</summary>
    public string Step { get; private set; } = "list";
    /// <summary>How the last agent ended, or null when it has not: it works or could not be started.</summary>
    public int? LastExit { get; private set; }
    public string? Distribution { get; private set; }
    public string TreePath { get; }

    /// <summary>An agent (ours or another one) is there to answer requests.</summary>
    public bool IsActive => State == AgentState.HeldByOther || process is { HasExited: false };

    public WslAgentManager(string distribution, string script, string dataDirectory, int interval, AppLogger logger,
        IWslCommands? wsl = null, Func<TimeSpan>? clock = null)
    {
        configuredDistribution = distribution;
        this.logger = logger;
        this.script = script;
        this.interval = interval;
        this.wsl = wsl ?? new WslCommands();
        this.clock = clock ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));
        output = Path.Combine(dataDirectory, "wsl-metrics.json");
        request = Path.Combine(dataDirectory, "wsl-analysis-request.json");
        // The agent derives the tree files from --request/--output: same directory, fixed names.
        treeRequest = Path.Combine(dataDirectory, "wsl-tree-request.json");
        TreePath = Path.Combine(dataDirectory, "wsl-tree.json");
    }

    /// <summary>
    /// Called on every refresh; never wakes WSL. Single-flight: callers share one attempt. The refresh
    /// loop does not await this, so a slow or hung WSL never delays Windows drive monitoring.
    /// </summary>
    public Task KeepRunningAsync() => startTask is { IsCompleted: false } ? startTask : startTask = EnsureAsync(false);

    /// <summary>The user asked for the agent: starts or restarts it, waking WSL if needed.</summary>
    public Task RestartAsync()
    {
        logger.Info("Manual WSL agent restart");
        return startTask = AfterAsync(startTask, restart: true);
    }

    /// <summary>The user asked for something only the agent can do: starts it unless it is running already.</summary>
    public Task WakeAsync() => IsActive ? Task.CompletedTask : startTask = AfterAsync(startTask, restart: false);

    // A background check may be under way; the button must not get lost behind it.
    private async Task AfterAsync(Task? previous, bool restart)
    {
        Set(AgentState.Starting, new("wsl.starting"));
        if (previous is { IsCompleted: false }) try { await previous; } catch { /* reported by its own caller */ }
        if (restart || !IsActive) await EnsureAsync(true);
    }

    private async Task EnsureAsync(bool wake)
    {
        if (disposed) return;
        if (!wake && process is { HasExited: false }) return;
        if (process is { HasExited: true } finished)
        {
            var code = finished.ExitCode;
            Step = "work";
            LastExit = code;
            finished.Dispose();
            process = null;
            // The agent may have decided to leave just before it could see a fresh request.
            if (code == AgentLaunchPolicy.IdleExitCode && clock() - requestedAt < TimeSpan.FromMinutes(1)) wake = true;
            ReportExit(code, policy.Exited(clock(), code));
        }
        if (!wake && !policy.ShouldCheck(clock())) return;
        try
        {
            if (wake) policy.Reset();
            doing = "list";
            if (Distribution is null || wake || clock() - resolvedAt >= ResolveInterval)
            {
                Distribution = await wsl.ResolveAsync(configuredDistribution);
                resolvedAt = clock();
            }
            if (!wake)
            {
                doing = "running";
                var running = (await wsl.RunningAsync()).Contains(Distribution, StringComparer.OrdinalIgnoreCase);
                unanswered = 0;
                var decision = policy.Decide(clock(), running);
                if (decision == LaunchDecision.Sleeping)
                {
                    if (State != AgentState.Sleeping) logger.Info($"WSL distribution {Distribution} is not running; not waking it");
                    Set(AgentState.Sleeping, new("wsl.sleeps"));
                }
                if (decision != LaunchDecision.Start) return;
            }
            if (disposed) return;
            Stop();
            Set(AgentState.Starting, new("wsl.starting"));
            doing = "path";
            var paths = await Task.WhenAll(new[] { script, output, request }.Select(path => wsl.ToLinuxPathAsync(Distribution, path)));
            if (disposed) return;
            // stdin stays open for the agent's lifetime; when wsl.exe dies the pipe closes
            // and --exit-on-stdin-eof makes the Linux process exit instead of lingering.
            doing = "start";
            process = wsl.Start(Distribution, new[]
            {
                "python3", "-u", paths[0], "--output", paths[1], "--request", paths[2],
                "--interval", interval.ToString(CultureInfo.InvariantCulture), "--exit-on-stdin-eof", "--exit-when-idle"
            });
            policy.Started(clock());
            (Step, LastExit, unanswered) = ("work", null, 0);
            Set(AgentState.Running, new("wsl.works"));
            logger.Info($"WSL agent started; distribution={Distribution}; pid={process.Id}; interval={interval}s");
        }
        catch (TimeoutException) when (!wake && doing is "list" or "running" && ++unanswered < MostUnanswered)
        {
            policy.Unanswered(clock());
            logger.Info($"wsl.exe did not answer in time ({doing}), {unanswered} in a row; asking again in {AgentLaunchPolicy.CheckInterval.TotalSeconds:F0}s");
        }
        catch (Exception ex)
        {
            Stop();
            (Step, LastExit) = (doing, null);
            var pause = policy.StartFailed(clock());
            Set(AgentState.Unavailable, WslTrouble.Of(ex));
            logger.Error($"WSL agent start failed at {doing}; retry in {pause.TotalSeconds:F0}s", ex);
        }
    }

    private void ReportExit(int code, TimeSpan pause)
    {
        switch (code)
        {
            case AgentLaunchPolicy.IdleExitCode:
                Set(AgentState.Left, new("wsl.left"));
                logger.Info($"WSL agent left because nobody else uses WSL; next start in {pause.TotalMinutes:F0} min or after WSL has slept");
                break;
            case AgentLaunchPolicy.AlreadyRunningExitCode:
                // A manual run, or an agent left after the app crashed, keeps writing metrics: use its data.
                Set(AgentState.HeldByOther, new("wsl.other"));
                logger.Info($"WSL agent lock is held by another instance; using its metrics, recheck in {pause.TotalSeconds:F0}s");
                break;
            default:
                Set(AgentState.Unavailable, new("wsl.ended"));
                logger.Error($"WSL agent exited with code {code}; retry in {pause.TotalSeconds:F0}s");
                break;
        }
    }

    private void Set(AgentState state, Phrase text) { State = state; status = text; }

    public WslSnapshot? Read()
    {
        try
        {
            var file = new FileInfo(output);
            if (!file.Exists) return null;
            if (cachedSnapshot is not null && file.LastWriteTimeUtc == lastMetricsWrite && file.Length == lastMetricsLength)
                return cachedSnapshot;
            var snapshot = WslSnapshot.Parse(ReadShared(output));
            lastMetricsWrite = file.LastWriteTimeUtc;
            lastMetricsLength = file.Length;
            cachedSnapshot = snapshot;
            if (lastReadError is not null) { logger.Info("WSL metrics JSON readable again"); lastReadError = null; }
            return snapshot;
        }
        catch (Exception ex)
        {
            if (lastReadError != ex.Message) { logger.Error("WSL metrics JSON read failed", ex); lastReadError = ex.Message; }
            return null;
        }
    }

    /// <summary>
    /// The agent replaces this file every few seconds through drvfs. Opening it with
    /// FileShare.Delete lets that rename succeed while we are reading.
    /// </summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static string ReadShared(string path)
    {
        using var reader = new StreamReader(OpenShared(path), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Leaves a request for the agent. It is answered when an agent runs: call WakeAsync to make sure.</summary>
    public void RequestAnalysis() => WriteRequest(request);

    /// <summary>Asks the agent for a full filesystem tree for the disk map; returns the request id.</summary>
    public string RequestTreeScan() => WriteRequest(treeRequest);

    private string WriteRequest(string path)
    {
        var id = Guid.NewGuid().ToString("N");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new { requestId = id, timestamp = DateTimeOffset.UtcNow }));
        File.Move(temp, path, true);
        requestedAt = clock();
        return id;
    }

    private void Stop()
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                // Graceful first: closing stdin makes the agent exit and release its lock.
                try { process.StandardInput.Close(); } catch { }
                if (!process.WaitForExit(3000)) process.Kill(true);
            }
        }
        catch { }
        process.Dispose();
        process = null;
    }

    public void Dispose() { disposed = true; logger.Info("Stopping WSL agent"); Stop(); }
}
