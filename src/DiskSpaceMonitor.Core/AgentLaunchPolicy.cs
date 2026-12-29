namespace DiskSpaceMonitor;

public enum LaunchDecision
{
    /// <summary>The distribution is running and nothing speaks against a start.</summary>
    Start,
    /// <summary>The distribution is not running: starting the agent would wake it.</summary>
    Sleeping,
    /// <summary>Running, but it is too early after the previous exit.</summary>
    Wait
}

/// <summary>
/// Decides when the WSL agent may be started without a request from the user.
/// Time is any monotonic clock, so moving the system clock does not matter.
/// </summary>
public sealed class AgentLaunchPolicy
{
    public const int AlreadyRunningExitCode = 2, IdleExitCode = 3;
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FirstIdlePause = TimeSpan.FromMinutes(2), LongestIdlePause = TimeSpan.FromMinutes(60);
    // The agent leaves after one idle minute. One that stayed much longer was of use, so that is not a repeated exit.
    private static readonly TimeSpan UsefulRun = TimeSpan.FromMinutes(5);
    private TimeSpan nextCheck, pauseUntil, startedAt;
    private int idleExits, failures;

    /// <summary>Whether it is time to ask Windows which distributions are running.</summary>
    public bool ShouldCheck(TimeSpan now) => now >= nextCheck;

    public LaunchDecision Decide(TimeSpan now, bool distributionRunning)
    {
        nextCheck = now + CheckInterval;
        if (!distributionRunning) { Reset(); return LaunchDecision.Sleeping; }
        return now < pauseUntil ? LaunchDecision.Wait : LaunchDecision.Start;
    }

    /// <summary>Forgets pauses and failures: the user pressed a button, or WSL went to sleep.</summary>
    public void Reset() { pauseUntil = TimeSpan.Zero; idleExits = 0; failures = 0; }

    public void Started(TimeSpan now) => startedAt = now;

    /// <summary>Returns the pause before the next start. The list of distributions is checked at once.</summary>
    public TimeSpan Exited(TimeSpan now, int exitCode)
    {
        var ran = now - startedAt;
        TimeSpan pause;
        if (exitCode == IdleExitCode)
        {
            if (ran >= UsefulRun) idleExits = 0;
            pause = FirstIdlePause * (1 << Math.Min(idleExits, 5));
            if (pause > LongestIdlePause) pause = LongestIdlePause;
            idleExits++;
            failures = 0;
        }
        else if (exitCode == AlreadyRunningExitCode) { pause = TimeSpan.FromMinutes(2); failures = 0; }
        else
        {
            if (ran >= TimeSpan.FromMinutes(1)) failures = 0;
            pause = NextFailurePause();
        }
        pauseUntil = now + pause;
        nextCheck = now;
        return pause;
    }

    /// <summary>Windows did not answer which distributions are running. That says nothing about the agent: ask again, without a longer pause.</summary>
    public void Unanswered(TimeSpan now) => nextCheck = now + CheckInterval;

    public TimeSpan StartFailed(TimeSpan now)
    {
        var pause = NextFailurePause();
        pauseUntil = nextCheck = now + pause;
        return pause;
    }

    private TimeSpan NextFailurePause() => TimeSpan.FromSeconds(Math.Min(300, 30 * (1 << Math.Min(4, failures++))));
}
