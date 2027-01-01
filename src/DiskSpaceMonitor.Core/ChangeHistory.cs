namespace DiskSpaceMonitor;

/// <summary>How much a folder has grown, or has become smaller.</summary>
public readonly record struct FolderChange(string Path, long Bytes);

/// <summary>A folder that has changed lately: how much, for how many minutes it went on, how many minutes ago it ended (0: it goes on), and how fresh that is, from 1 to 0.</summary>
public readonly record struct FolderRun(string Path, long Bytes, int Minutes, int Ago, double Fresh);

/// <param name="Known">The first column that is not empty only because nobody was watching yet.</param>
/// <param name="Rest">What is not in the folders, so that all of it adds up to the sum.</param>
public sealed record ChangePast(long[] Up, long[] Down, int Known, IReadOnlyList<FolderChange> Folders, long Rest)
{
    public long Grown { get; } = Up.Sum();
    public long Fallen { get; } = Down.Sum();
    public long Sum => Grown - Fallen;
}

/// <summary>
/// What has changed on a disk in the last three hours. It asks nothing of the disk: how much is taken comes from the program, which asks
/// Windows for that anyway, and the folders come from the map that follows the disk. It is never written anywhere, and its size has a limit.
/// </summary>
public sealed class ChangeHistory(string root, Func<double>? clock = null)
{
    /// <summary>Minutes that are remembered.</summary>
    public const int Kept = 180;
    public const int FadeMinutes = 10;
    /// <summary>More notes about folders are not kept, about 200 KB; the smallest ones go to the rest.</summary>
    internal const int Most = 4000;
    private const int Columns = 30;
    private const long Little = 1 << 20, Seen = 10 << 20;
    private const double Lately = .5;

    private record struct Note(string Path, int From, int To, long Bytes);

    private readonly object gate = new();
    private readonly string root = root.TrimEnd('\\');
    private readonly Func<double> clock = clock ?? (() => At(Environment.TickCount64));
    private readonly long[] up = new long[Kept], down = new long[Kept];
    private readonly Queue<(double At, long Used)> lately = new();
    private readonly List<Note> notes = [];
    private (double At, long Used)? last;
    private int began, newest;

    /// <summary>Minutes of the clock that never goes back.</summary>
    public static int Minute => (int)At(Environment.TickCount64);

    /// <summary>The computer may have been started just now: the minutes before it are numbers above zero too.</summary>
    internal static double At(long milliseconds) => milliseconds / 60_000d + 2 * Kept;

    /// <summary>Grows with every change.</summary>
    public int Version { get; private set; }
    public int Notes { get { lock (gate) return notes.Count; } }
    private int Now => (int)clock();

    /// <summary>So much is taken on the disk now.</summary>
    public void Sample(long used)
    {
        lock (gate)
        {
            var now = clock();
            Turn((int)now);
            if (last is { } was && was.Used != used)
            {
                (used > was.Used ? up : down)[(int)now % Kept] += Math.Abs(used - was.Used);
                Version++;
            }
            last = (now, used);
            lately.Enqueue((now, used));
            while (lately.Count > 2 && lately.ElementAt(1).At <= now - Lately) lately.Dequeue();
        }
    }

    /// <summary>Bytes a minute, in the last half a minute.</summary>
    public double Rate
    {
        get
        {
            lock (gate)
            {
                if (lately.Count < 2 || last is not { } end || clock() - end.At > Lately) return 0;
                var first = lately.Peek();
                return (end.Used - first.Used) / Math.Max(Lately, end.At - first.At);
            }
        }
    }

    // The minutes that have passed without a sample are empty.
    private void Turn(int now)
    {
        if (last == null) began = newest = now;
        for (var i = Math.Max(newest + 1, now - Kept + 1); i <= now; i++) up[i % Kept] = down[i % Kept] = 0;
        newest = Math.Max(newest, now);
    }

    /// <summary>A folder has changed by so many bytes at some time between these minutes.</summary>
    /// <param name="sure">False when something may have been missed: then the folder may have changed long ago, and it is believed only when the disk itself has moved as much.</param>
    public void Add(string path, int from, int to, long bytes, bool sure = true)
    {
        if (bytes == 0) return;
        lock (gate)
        {
            if (!sure && Math.Abs(bytes) > Moved(bytes > 0 ? up : down, from - 1, to + 1) * 5 / 4 + Little) return;
            Version++;
            for (var i = notes.Count - 1; i >= Math.Max(0, notes.Count - 200); i--)
                if (notes[i].To == to && notes[i].From == from && notes[i].Path == path) { notes[i] = notes[i] with { Bytes = notes[i].Bytes + bytes }; return; }
            notes.Add(new(path, from, to, bytes));
            if (notes.Count <= Most) return;
            notes.RemoveAll(one => one.To <= Now - Kept);
            if (notes.Count <= Most * 3 / 4) return;
            notes.Sort((a, b) => Math.Abs(b.Bytes).CompareTo(Math.Abs(a.Bytes)));
            notes.RemoveRange(Most / 2, notes.Count - Most / 2);
        }
    }

    private long Moved(long[] way, int from, int to)
    {
        long sum = 0;
        for (var i = Math.Max(from, newest - Kept + 1); i <= Math.Min(to, newest); i++) sum += way[i % Kept];
        return sum;
    }

    /// <summary>The last minutes, in no more than thirty columns.</summary>
    /// <param name="folders">They cost more, so they are counted only when somebody looks at them.</param>
    public ChangePast Past(int minutes, bool folders = true)
    {
        lock (gate)
        {
            var each = Math.Max(1, minutes / Columns);
            var count = minutes / each;
            var start = (Now / each - count + 1) * each; // The same minutes stay in one column as time goes.
            var (grown, fallen) = (new long[count], new long[count]);
            if (last != null)
                for (var i = Math.Max(Math.Max(start, 0), newest - Kept + 1); i <= newest; i++)
                {
                    grown[(i - start) / each] += up[i % Kept];
                    fallen[(i - start) / each] += down[i % Kept];
                }
            var sums = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (folders)
                foreach (var one in notes)
                    if (one.To >= start)
                        sums[one.Path] = sums.GetValueOrDefault(one.Path) + (one.From >= start ? one.Bytes : (long)((double)one.Bytes * (one.To - start + 1) / (one.To - one.From + 1)));
            var main = Main(sums, Little).OrderByDescending(one => Math.Abs(one.Bytes)).ToList();
            var past = new ChangePast(grown, fallen, last == null ? count : Math.Clamp((began - start) / each, 0, count), main, 0);
            return past with { Rest = past.Sum - main.Sum(one => one.Bytes) };
        }
    }

    /// <summary>What has changed in the last minutes, folder by folder, each since it began.</summary>
    public IReadOnlyList<FolderRun> Runs()
    {
        lock (gate)
        {
            var (time, now) = (clock(), Now);
            var sums = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var one in notes) if (one.To >= now - FadeMinutes) sums[one.Path] = sums.GetValueOrDefault(one.Path) + one.Bytes;
            if (sums.Count == 0) return [];
            var found = Main(sums, Seen);
            if (found.Count == 0) return [];
            var whose = found.ToDictionary(one => one.Path, _ => new List<Note>(), StringComparer.OrdinalIgnoreCase);
            foreach (var one in notes)
                for (var at = one.Path; at.Length > root.Length; at = at[..Math.Max(0, at.LastIndexOf('\\'))])
                    if (whose.TryGetValue(at, out var mine)) { mine.Add(one); break; }
            var runs = new List<FolderRun>();
            foreach (var (path, mine) in whose)
            {
                mine.Sort((a, b) => b.To.CompareTo(a.To));
                var (from, to, bytes) = (mine[0].From, mine[0].To, 0L);
                foreach (var one in mine)
                {
                    if (one.To < from - 2) break; // It was quiet before: that is another story.
                    (from, bytes) = (Math.Min(from, one.From), bytes + one.Bytes);
                }
                var fresh = 1 - Math.Clamp((time - to - 1) / FadeMinutes, 0, 1);
                if (Math.Abs(bytes) >= Seen && fresh > 0) runs.Add(new(path, bytes, to - from + 1, Math.Max(0, now - to), fresh));
            }
            return [.. runs.OrderByDescending(one => Math.Abs(one.Bytes))];
        }
    }

    // ---------------------------------------------------------------- the folders worth a word
    private sealed class Branch
    {
        internal readonly Dictionary<string, Branch> Inside = new(StringComparer.OrdinalIgnoreCase);
        internal long Own;
    }

    /// <summary>The deepest folders that explain a good part of it. What is too little by itself is added to the folder above.</summary>
    private List<FolderChange> Main(Dictionary<string, long> sums, long least)
    {
        var found = new List<FolderChange>();
        least = Math.Max(least, sums.Values.Sum(Math.Abs) / 20);
        var top = new Branch();
        foreach (var (path, bytes) in sums)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var at = top;
            foreach (var name in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!at.Inside.TryGetValue(name, out var next)) at.Inside[name] = next = new();
                at = next;
            }
            at.Own += bytes;
        }
        foreach (var (name, one) in top.Inside) Look(one, root + "\\" + name);
        return found;

        long Look(Branch one, string path)
        {
            var left = one.Own;
            foreach (var (name, inside) in one.Inside) left += Look(inside, path + "\\" + name);
            if (Math.Abs(left) < least) return left;
            found.Add(new(path, left));
            return 0;
        }
    }
}
