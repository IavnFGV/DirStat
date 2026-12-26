using System.IO;
using System.Text.Json;
using DiskSpaceMonitor;

/// <summary>The kinds of files, the places of the blocks and the folders that come one after another.</summary>
internal static class MapTests
{
    public static void Run(Action<bool, string> check, string folder)
    {
        static DiskTreeNode File(string name, long size) => new() { Name = name, Kind = "f", Size = size, Extension = FileTypes.Extension(name) };
        static DiskTreeNode Dir(string name, params DiskTreeNode[] inside) => new() { Name = name, Kind = "d", Size = inside.Sum(one => one.Size), FileCount = inside.Sum(one => one.Files), Children = [.. inside.OrderByDescending(one => one.Size)] };

        check(FileKinds.OfType(".mkv") == FileKind.Video && FileKinds.OfType(".dll") == FileKind.Program && FileKinds.OfType(".cs") == FileKind.Text && FileKinds.OfType(".strange") == FileKind.Other, "kinds by the type of the file");
        var disk = Dir("C:\\", Dir("steamapps", File("world.dat", 600)), Dir("Videos", File("trip.mp4", 900), File("note.txt", 100)), Dir("small", File("a.bin", 50)), File("pagefile.sys", 300));
        disk.LinkParents();
        var games = disk.Children.Single(one => one.Name == "steamapps");
        check(FileKinds.Of(games.Children[0]) == FileKind.Game, "files of a games folder are games");
        var sums = FileKinds.Sums(disk);
        check(sums.Sum() == disk.Size && sums[(int)FileKind.Video] == 900 && sums[(int)FileKind.Game] == 600, "sums by kinds agree with the disk");

        var types = new[] { (".dat", 600L), (".mp4", 950L), (".txt", 100L), (".bin", 50L), (".sys", 300L) }.Select(one => new ExtensionStat { Ext = one.Item1, Size = one.Item2, Count = one.Item1 == ".mp4" ? 3 : 1 }).ToList();
        var kinds = KindTree.Of(new() { Tree = disk, Extensions = types }, kind => kind.ToString(), type => type);
        var films = kinds.Children.Single(one => one.Group == FileKind.Video).Children.Single();
        check(kinds.Size == types.Sum(one => one.Size) && kinds.Children.Any(one => one.Group == FileKind.Game && one.Size == 600), "by types the disk weighs the same");
        check(films.Name == ".mp4" && films.Children[0].FullPath == @"C:\Videos\trip.mp4" && films.Children[1] is { Kind: "o", Size: 50, FileCount: 2 }, "a file keeps its path, the small ones of a type are one block");

        var (bounds, order) = (new Box(0, 0, 1000, 500), new[] { "small", "steamapps", "Videos" });
        var whole = MapLayout.Of(disk, bounds, 1, order);
        check(whole.Leaves.All(leaf => leaf.Box.X >= 0 && leaf.Box.Y >= 0 && leaf.Box.Right <= 1000.01 && leaf.Box.Bottom <= 500.01), "blocks stay inside the map");
        var apart = true;
        foreach (var a in whole.Leaves)
            foreach (var b in whole.Leaves)
                if (a != b && Math.Min(a.Box.Right, b.Box.Right) - Math.Max(a.Box.X, b.Box.X) > .01 && Math.Min(a.Box.Bottom, b.Box.Bottom) - Math.Max(a.Box.Y, b.Box.Y) > .01) apart = false;
        check(apart, "blocks do not lie on one another");
        check(Math.Abs(whole.Leaves.Sum(leaf => leaf.Full.Area) - bounds.Area) < 1 && whole.Leaves.Sum(leaf => leaf.Box.Area) < bounds.Area - 1, "without the names the blocks fill the whole map");
        var sides = whole.Leaves.SelectMany(a => whole.Leaves.Where(b => a != b).Select(b => (a, b)));
        check(sides.All(pair => (pair.a.Box.Right > pair.b.Box.X + .01 || pair.a.Full.Right <= pair.b.Full.X + .01) && (pair.a.Box.Bottom > pair.b.Box.Y + .01 || pair.a.Full.Bottom <= pair.b.Full.Y + .01 || pair.a.Full.Right <= pair.b.Full.X + .01 || pair.b.Full.Right <= pair.a.Full.X + .01)), "and every block is beside the same neighbours");
        // The main promise of the map: what has grown stays where it is.
        for (var ready = 1; ready <= order.Length; ready++)
        {
            var part = MapLayout.OfReading([.. order.Take(ready).Select(name => disk.Children.Single(one => one.Name == name))], disk.Size, bounds, 1);
            check(part.Leaves.Count > 0 && part.Leaves.All(leaf => whole.Leaves.Any(same => same.Node == leaf.Node && Near(same.Box, leaf.Box))), $"blocks keep their places, folders ready: {ready}");
        }
        static bool Near(Box a, Box b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.W - b.W) + Math.Abs(a.H - b.H) < .01;
        check(MapLayout.OfReading([], disk.Size, bounds, 1).Leaves.Count == 0 && MapLayout.Of(Dir("empty"), bounds, 1).Leaves.Count <= 1, "nothing read and an empty folder");
        check(MapLayout.Of(disk, new Box(0, 0, 0, 0), 1, order) != null, "a map without place");

        // The folders of another process, line by line.
        var root = Path.Combine(folder, "root");
        foreach (var name in new[] { "one", "two", "three" })
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            System.IO.File.WriteAllBytes(Path.Combine(root, name, "file.bin"), new byte[70_000]);
        }
        var progress = new ScanProgress();
        var scan = WindowsTreeScanner.Scan(root, progress, CancellationToken.None);
        check(progress.Tops.Count == 3 && progress.Finished.Count == 3 && progress.Finished.Sum(one => one.Size) == scan.ScannedBytes, "every top folder is reported when it is read");
        check(progress.Kinds[(int)FileKind.Data] == scan.ScannedBytes && progress.Kinds.Sum() == scan.ScannedBytes, "the kinds of what is read are told on the way");
        WindowsTreeScanner.WriteProgress(Path.Combine(folder, "kinds"), progress);
        check(WindowsTreeScanner.ReadProgress(Path.Combine(folder, "kinds"))!.Kinds.SequenceEqual(progress.Kinds), "and by the helper too");
        check(scan.ReadOrder!.Order().SequenceEqual(new[] { "one", "three", "two" }), "the order of reading is kept");
        var output = Path.Combine(folder, "scan.json");
        var reader = new ScanParts.Reader(output);
        reader.Read();
        check(reader.Tops.Count == 0, "no file of parts yet");
        using (var writer = new ScanParts.Writer(output))
        {
            writer.Add(progress);
            reader.Read();
            writer.Add(progress);
        }
        reader.Read();
        check(reader.Tops.SequenceEqual(progress.Tops) && reader.Finished.Count == 3 && reader.Finished[0].Children[0].Parent == reader.Finished[0] && reader.Finished.Sum(one => one.Size) == scan.ScannedBytes, "parts come from the helper once each");
        System.IO.File.AppendAllText(ScanParts.PathOf(output), "{\"n\":\"half");
        reader.Read();
        check(reader.Finished.Count == 3, "a line that is not whole waits");
        check(JsonSerializer.Serialize(scan).Length > 0, "the map can be written");
    }
}
