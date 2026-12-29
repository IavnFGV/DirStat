using System.Diagnostics;
using System.Text.Json;
using BusyGarden.Support;

namespace BusySunflower;

/// <summary>
/// What the journal tells about one start of the program, so that a failure on another computer can be repeated: the start, the choices,
/// the place, the calls to others and the end. Only numbers, choices and words of the program, never anything the user has typed or named.
/// </summary>
internal sealed class RunLog(Journal journal, bool demo)
{
    private const int MuchSlower = 3, Noticeable = 1000;
    private readonly string run = Guid.NewGuid().ToString("N")[..12];
    private readonly long began = Stopwatch.GetTimestamp();
    private readonly object gate = new();
    private readonly Dictionary<string, (string Outcome, long Ms)> told = [];
    private string? state;
    private bool ended;

    internal void Start(string mode, string by) => Add("start", null, ("mode", mode), ("by", by));

    /// <summary>A second start: the first copy has not answered.</summary>
    internal void Hung() => Add("ready", new EventError("NotResponding", null, null), ("ms", Ms(Stopwatch.GetElapsedTime(began))));

    internal void Ready() => Add("ready", null, ("ms", Ms(Stopwatch.GetElapsedTime(began))));

    /// <summary>Why the program ends. The first reason is the true one: the others follow from it. A run without this line was stopped, hung or cut off.</summary>
    internal void Exit(string why)
    {
        lock (gate)
        {
            if (ended) return;
            ended = true;
        }
        Add("exit", null, ("why", why), ("ms", Ms(Stopwatch.GetElapsedTime(began))));
    }

    /// <summary>What is chosen. The same choices are not written twice.</summary>
    internal void State(params (string Name, object Value)[] choices)
    {
        var now = string.Join('|', choices);
        lock (gate)
        {
            if (now == state) return;
            state = now;
        }
        Add("state", null, choices);
    }

    /// <summary>A call to another program or service. One that is made again and again is written when it ends in another way or takes much longer.</summary>
    internal void Work(string operation, string outcome, TimeSpan took, bool failed = false, bool always = false)
    {
        var ms = Ms(took);
        lock (gate)
        {
            if (!always && told.TryGetValue(operation, out var last) && last.Outcome == outcome && (ms < Noticeable || ms < last.Ms * MuchSlower)) return;
            told[operation] = (outcome, ms);
        }
        Add(operation, failed ? new EventError(outcome, null, null) : null, ("outcome", outcome), ("ms", ms));
    }

    internal void Add(string operation, EventError? error, params (string Name, object Value)[] more)
    {
        var fields = more.ToDictionary(one => one.Name, one => JsonSerializer.SerializeToElement(one.Value));
        fields["run"] = JsonSerializer.SerializeToElement(run);
        if (demo) fields["demo"] = JsonSerializer.SerializeToElement(true);
        journal.Add(new JournalEvent(Guid.NewGuid().ToString(), error == null ? "succeeded" : "failed", operation, error, Attributes: fields));
    }

    private static long Ms(TimeSpan time) => (long)time.TotalMilliseconds;
}
