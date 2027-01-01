using System.IO;
using System.Text.Json;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>A made-up disk: for pictures and to look at the program without reading anything. Its files are in demo/ru.json and demo/en.json.</summary>
internal sealed class DemoDisk : MapSource
{
    private const double GiB = 1L << 30;
    private readonly int number;
    private readonly double seconds;
    private double? began;

    private DemoDisk(int number, string name, double seconds) => (this.number, ShortName, this.seconds, ReadAtNow) = (number % 3, name, seconds, DateTime.Today.AddDays(-number * number).AddHours(9));

    internal static IReadOnlyList<DemoDisk> All() => [new(0, "C:", 9), new(1, "D:", 7), new(2, "WSL", 5)];

    /// <summary>As many as some have.</summary>
    internal static IReadOnlyList<DemoDisk> Many() => [.. All(), .. "EFGHKMZ".Select((letter, i) => new DemoDisk(i + 3, letter + ":", 6))];

    internal long Files => ShortName switch { "C:" => 959_000, "D:" => 459_000, _ => 330_000 };
    private DateTime ReadAtNow { get; set; }
    public override string ShortName { get; }
    public override string CachePath => "";
    public override DateTime? ReadAt => ReadAtNow;

    /// <summary>For pictures: how far it has been read, whatever the time is.</summary>
    internal double? Held { get; set; }

    /// <summary>For tests: a real map is opened not at once, and an ordinary user does not see all of the disk.</summary>
    internal int Slow { get; set; }
    internal bool Partly { get; set; }
    public override bool CanElevate => Partly;

    internal async Task<DiskTreeSnapshot> Open()
    {
        if (Slow > 0) await Task.Delay(Slow);
        var disk = Load();
        (disk.Elevated, disk.ErrorCount) = (Partly ? false : null, Partly ? 1 : 0);
        return disk;
    }

    private double? At => Held ?? (began is { } from ? (Animations.Now - from) / seconds : null);

    public override bool Running
    {
        get
        {
            if (At is not { } at) return false;
            if (at < 1) return true;
            (began, ReadAtNow) = (null, DateTime.Now);
            return false;
        }
    }

    private long Used => Load().Tree!.Size;
    protected override (long Files, long Bytes, long Used) Counters => ((long)(Files * (At ?? 0)), (long)Math.Ceiling(Used * (At ?? 0)), Used);

    private IEnumerable<DiskTreeNode> Folders => ShortName == "WSL" ? [] : Load().Tree!.Children.Where(one => one.IsDirectory).OrderBy(one => one.Name, StringComparer.CurrentCulture);
    public override IReadOnlyList<string> Tops => [.. Folders.Select(one => one.Name)];

    public override IReadOnlyList<DiskTreeNode> Finished
    {
        get
        {
            var (ready, sum) = (new List<DiskTreeNode>(), 0d);
            foreach (var one in Folders)
            {
                sum += one.Size;
                if (sum > Used * (At ?? 0)) break;
                ready.Add(one);
            }
            return ready;
        }
    }

    public override IReadOnlyList<long> Kinds => [.. FileKinds.Sums(Load().Tree!).Select(bytes => (long)(bytes * Math.Clamp(At ?? 0, 0, 1)))];

    public override string? CurrentPath => ShortName == "WSL" ? "/home" : Folders.Skip(Finished.Count).FirstOrDefault() is { } next ? ShortName + "\\" + next.Name : null;

    public override void StartScan(bool tryAdmin) => began ??= Animations.Now;

    private (string Language, DiskTreeSnapshot Disk)? known;
    private double time = ChangeHistory.Minute + .9;
    private ChangeHistory? made;
    private string madeIn = "";
    private long taken;
    private DateTime lived = DateTime.Now;

    /// <summary>Three hours that have never been. The folders are taken by their place, so they are right in both languages.</summary>
    public override ChangeHistory History
    {
        get
        {
            if (made != null && madeIn == (Speech.Russian ? "ru" : "en")) return made;
            madeIn = (Speech.Russian ? "ru" : "en");
            var end = time;
            made = new(Load().Root, () => time);
            taken = Load().Tree!.Size;
            var folders = Load().Tree!.Children.Where(one => one.IsDirectory).SelectMany(one => one.Children.Where(inside => inside.IsDirectory)).Take(5).Select(one => one.FullPath).ToArray();
            (int Folder, int Ago, int Long, int MiB)[] plan = [(1, 170, 6, 900), (3, 141, 4, -1400), (2, 118, 9, 2300), (0, 95, 3, 640), (4, 80, 12, 1500), (2, 52, 3, -700), (3, 40, 5, 380), (2, 27, 4, 234), (4, 19, 3, 412), (1, 9, 2, -508), (2, 2, 3, 415)];
            for (var ago = ChangeHistory.Kept - 1; ago >= 0; ago--)
            {
                time = (int)end - ago + .2;
                made.Sample(taken);
                time += .6;
                foreach (var (folder, from, minutes, size) in plan)
                    if (from - ago is var step && step >= 0 && step < minutes && folder < folders.Length) Change(folders[folder], ((long)size << 20) / minutes);
                made.Sample(taken);
            }
            time = end;
            return made;
        }
    }

    private void Change(string folder, long bytes)
    {
        taken += bytes;
        made!.Sample(taken);
        if (ShortName != "WSL") made.Add(folder, (int)time, (int)time, bytes);
    }

    /// <summary>A look at the program: a minute is written, a minute is quiet, a minute is deleted, and again.</summary>
    internal void Live()
    {
        _ = History;
        var now = DateTime.Now;
        time += (now - lived).TotalMinutes;
        lived = now;
        var folders = Load().Tree!.Children.Where(one => one.IsDirectory).SelectMany(one => one.Children.Where(inside => inside.IsDirectory)).Select(one => one.FullPath).ToArray();
        if ((int)(time * 2) % 4 is var turn && turn % 2 == 0 && folders.Length > 2) Change(folders[turn == 0 ? 2 : 1], turn == 0 ? 9L << 20 : -(7L << 20));
        else made!.Sample(taken);
    }

    public override DiskTreeSnapshot Load()
    {
        var language = Speech.Russian ? "ru" : "en";
        if (known is { } same && same.Language == language) return same.Disk;
        using var file = new StreamReader(typeof(DemoDisk).Assembly.GetManifestResourceStream($"demo/{language}.json")!);
        var root = JsonDocument.Parse(file.ReadToEnd()).RootElement[number];
        var types = new Dictionary<string, ExtensionStat>();
        var tree = Make(root, types);
        Count(tree, (double)Files / tree.Size);
        // Through the text, as a real one: the folders learn their parents there.
        var disk = DiskTreeSnapshot.Parse(JsonSerializer.Serialize(new
        {
            schemaVersion = 1, root = tree.Name, tree, scannedBytes = tree.Size, scannedFiles = Files,
            readOrder = tree.Children.Where(one => one.IsDirectory && ShortName != "WSL").Select(one => one.Name).Order(StringComparer.CurrentCulture),
            extensions = types.Values.OrderByDescending(type => type.Size),
        }));
        known = (language, disk);
        return disk;
    }

    // As many files as a real disk has, not only the few that are drawn.
    private static void Count(DiskTreeNode node, double each)
    {
        if (!node.IsDirectory) return;
        node.FileCount = (long)(node.Size * each);
        foreach (var inside in node.Children) Count(inside, each);
    }

    /// <summary>["name", files…] is a folder; ["name", "type", GB] is a file; {"many": 6, …} are several alike, each smaller than the one before.</summary>
    private static DiskTreeNode Make(JsonElement item, Dictionary<string, ExtensionStat> types)
    {
        var name = item[0].GetString()!;
        if (item.GetArrayLength() == 3 && item[2].ValueKind == JsonValueKind.Number) return Leaf(name, item[1].GetString()!, item[2].GetDouble(), types);
        var folder = new DiskTreeNode { Name = name };
        foreach (var inside in item.EnumerateArray().Skip(1))
        {
            if (inside.ValueKind == JsonValueKind.Array) { folder.Children.Add(Make(inside, types)); continue; }
            var (size, less) = (inside.GetProperty("size").GetDouble(), inside.GetProperty("less").GetDouble());
            for (var i = 1; i <= inside.GetProperty("many").GetInt32(); i++, size *= less)
                folder.Children.Add(Leaf(inside.GetProperty("name").GetString() + i, inside.GetProperty("type").GetString()!, size, types));
        }
        folder.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        (folder.Size, folder.FileCount) = (folder.Children.Sum(one => one.Size), folder.Children.Sum(one => one.Files));
        return folder;
    }

    private static DiskTreeNode Leaf(string name, string type, double size, Dictionary<string, ExtensionStat> types)
    {
        var bytes = (long)(size * GiB);
        if (type == "?") return new() { Kind = "u", Size = bytes };
        if (!types.TryGetValue(type, out var known)) types[type] = known = new() { Ext = type };
        (known.Size, known.Count) = (known.Size + bytes, known.Count + 1);
        return new() { Name = name + type, Kind = "f", Extension = type, Size = bytes };
    }
}
