using System.ComponentModel;

namespace DiskSpaceMonitor;

/// <summary>What has changed in one folder: how many bytes came and went, by how many it has grown, and between which minutes. From is -1 when that is not known.</summary>
public readonly record struct FolderMove(DiskTreeNode Folder, long Moved, long Grown, int From, int To);

/// <summary>
/// Brings a finished map up to date by reading only the folders that have changed. The reading goes on any thread and leaves the map
/// alone, <see cref="Apply"/> is quick and belongs to the thread that shows it.
/// </summary>
/// <remarks>
/// The map keeps folders under the threshold only as a sum. So when a folder changes for the first time, its small folders are read once
/// and remembered; after that only the small one that has changed is read again.
/// </remarks>
public sealed class TreeUpdate
{
    private const int MostKnown = 2000;

    private sealed class Change(DiskTreeNode node)
    {
        internal readonly DiskTreeNode Node = node;
        internal readonly List<DiskTreeNode> Files = [], Added = [];
        internal readonly HashSet<DiskTreeNode> Stay = [];
        internal long Small, SmallCount, Own;
        internal (int From, int To) Time;
    }

    private readonly DiskTreeSnapshot shot;
    private readonly string root;
    private readonly long threshold;
    private readonly bool whole;
    private readonly Dictionary<DiskTreeNode, Dictionary<string, (long Size, long Count)>> small = [];
    private readonly string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private List<Change> changes = [];
    private long? used;

    /// <summary>How much was taken on the whole disk at the last reading.</summary>
    public long? Used => used;

    public TreeUpdate(DiskTreeSnapshot shot)
    {
        this.shot = shot;
        root = shot.Root;
        threshold = Math.Max(TreeAccumulator.MinThreshold, shot.ScannedBytes / TreeAccumulator.MaxNodesHint);
        whole = string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- reading
    /// <summary>Reads the changed folders. One call at a time, and Apply comes before the next one.</summary>
    public void Read(DiskChanges news)
    {
        if (small.Count > MostKnown) small.Clear();
        var replaced = new HashSet<string>(news.Replaced, StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<DiskTreeNode, (string Path, HashSet<string> Inside, int From, int To)>();
        foreach (var path in news.Dirty)
        {
            if (Find(path) is not { } found || Skipped(found.Path)) continue;
            if (!folders.TryGetValue(found.Node, out var folder)) folder = (found.Path, new(StringComparer.OrdinalIgnoreCase), int.MaxValue, 0);
            var (from, to) = news.Times.TryGetValue(path, out var time) ? time : (-1, 0);
            folders[found.Node] = (folder.Path, folder.Inside, Math.Min(folder.From, from), Math.Max(folder.To, to));
            if (found.Next != null) folder.Inside.Add(found.Next);
        }
        changes = [];
        using var reader = new DirectoryReader();
        foreach (var (node, (path, inside, from, to)) in folders)
            if (Look(reader, node, path, inside, replaced) is { } change) { change.Time = (from, to); changes.Add(change); }
        used = whole ? WindowsTreeScanner.Used(root) : null;
    }

    /// <summary>The deepest folder of the map on the way to this path, and the name of the next one on it, which is too small for the map.</summary>
    private (DiskTreeNode Node, string Path, string? Next)? Find(string path)
    {
        var top = root.TrimEnd('\\');
        if (!path.StartsWith(top, StringComparison.OrdinalIgnoreCase) || path.Length > top.Length && path[top.Length] != '\\') return null;
        var (node, at) = (shot.Tree!, root);
        foreach (var name in path[top.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Folder(node, name) is not { } next) return (node, at, name);
            (node, at) = (next, Path.Join(at, next.Name));
        }
        return (node, at, null);
    }

    private static DiskTreeNode? Folder(DiskTreeNode node, string name) => node.Children.Find(one => one.IsDirectory && one.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Files of Windows have several names, and only a scan of the whole disk can count them once. What changes there is in «unseen».</summary>
    private bool Skipped(string path)
    {
        if (!path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || path.Length > windows.Length && path[windows.Length] != '\\') return false;
        var part = path[windows.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return part?.ToLowerInvariant() is not ("softwaredistribution" or "temp" or "logs" or "installer"); // These have only their own.
    }

    private Change? Look(DirectoryReader reader, DiskTreeNode node, string path, HashSet<string> inside, HashSet<string> replaced)
    {
        var entries = new List<DirectoryReader.Entry>();
        try { reader.Read(path, entries); }
        catch (Win32Exception) { return null; } // Closed, or gone: then the folder above has changed too.
        var change = new Change(node);
        var own = new TreeAccumulator.Dir(node.Name);
        var tally = new TreeAccumulator.Tally();
        if (!small.TryGetValue(node, out var known)) small[node] = known = new(StringComparer.OrdinalIgnoreCase);
        var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!entry.IsDirectory)
            {
                if (WindowsTreeScanner.Weigh(entry) is { } file) TreeAccumulator.AddFile(tally, own, entry.Name, file.Size, file.Type);
                continue;
            }
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || !here.Add(entry.Name)) continue;
            var full = Path.Join(path, entry.Name);
            var anew = replaced.Contains(full);
            if (!anew && Folder(node, entry.Name) is { } stays) { change.Stay.Add(stays); known.Remove(entry.Name); continue; }
            if (anew || inside.Contains(entry.Name) || !known.TryGetValue(entry.Name, out var sum))
            {
                var part = TreeAccumulator.Part(All(reader, full, entry.Name), threshold);
                sum = (part.Size, part.FileCount);
                if (part.Size >= threshold) { change.Added.Add(part); change.Own += part.FileCount; known.Remove(entry.Name); continue; }
                known[entry.Name] = sum;
            }
            change.Small += sum.Size;
            change.SmallCount += sum.Count;
        }
        foreach (var gone in known.Keys.Where(name => !here.Contains(name)).ToArray()) known.Remove(gone);
        foreach (var (item, _) in own.Top.UnorderedItems)
        {
            if (item.Size >= threshold) { change.Files.Add(new() { Name = item.Name, Size = item.Size, Kind = "f", Extension = item.Ext }); change.Own++; }
            else { change.Small += item.Size; change.SmallCount++; }
        }
        change.Small += own.Small;
        change.SmallCount += own.SmallCount;
        change.Own += change.SmallCount;
        return change;
    }

    private static TreeAccumulator.Dir All(DirectoryReader reader, string path, string name)
    {
        var top = new TreeAccumulator.Dir(name);
        var tally = new TreeAccumulator.Tally();
        var entries = new List<DirectoryReader.Entry>();
        var stack = new Stack<(string Path, TreeAccumulator.Dir Dir)>();
        stack.Push((path, top));
        while (stack.TryPop(out var next))
        {
            try { reader.Read(next.Path, entries); }
            catch (Win32Exception) { } // What was read before the error counts, as in a scan.
            foreach (var entry in entries)
            {
                if (!entry.IsDirectory)
                {
                    if (WindowsTreeScanner.Weigh(entry) is { } file) TreeAccumulator.AddFile(tally, next.Dir, entry.Name, file.Size, file.Type);
                }
                else if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((Path.Join(next.Path, entry.Name), TreeAccumulator.AddDir(next.Dir, entry.Name)));
            }
        }
        return top;
    }

    // ---------------------------------------------------------------- the map
    /// <summary>Puts on the map what has been read. Folders and files that stay are the same objects as before.</summary>
    /// <returns>The folders that have changed.</returns>
    public IReadOnlyList<FolderMove> Apply()
    {
        var tree = shot.Tree!;
        var moved = new List<FolderMove>();
        var (listed, folded) = Types(tree);
        var unseen = tree.Children.Find(one => one.Kind == "u");
        if (unseen != null) { tree.Children.Remove(unseen); tree.Size -= unseen.Size; }
        foreach (var change in changes)
            if (On(change.Node))
            {
                var was = change.Node.Size;
                moved.Add(new(change.Node, Put(change), change.Node.Size - was, change.Time.From, change.Time.To));
            }
        changes = [];
        var (bytes, files) = (tree.Size, tree.FileCount);
        if (whole && used is { } taken)
        {
            var left = taken - bytes;
            shot.UnaccountedBytes = Math.Max(0, left);
            var (was, now) = (unseen?.Size ?? 0, left > threshold ? left : 0);
            if (now > 0)
            {
                unseen ??= new() { Kind = "u" };
                unseen.Size = now;
                tree.Insert(unseen);
                tree.Size += now;
            }
            if (was != now) moved.Add(new(tree, Math.Abs(now - was), 0, -1, 0)); // The disk itself, no folder.
        }
        else if (unseen != null) { tree.Insert(unseen); tree.Size += unseen.Size; }
        tree.KindSums = null;
        (shot.ScannedBytes, shot.ScannedFiles) = (bytes, files);
        Retype(listed, folded);
        return moved;
    }

    /// <summary>It is still a part of the map.</summary>
    public bool On(DiskTreeNode node)
    {
        for (; node.Parent is { } parent; node = parent) if (!parent.Children.Contains(node)) return false;
        return node == shot.Tree;
    }

    private static long Put(Change change)
    {
        var node = change.Node;
        var (size, count) = (node.Size, node.FileCount);
        var others = node.Children.Where(one => one.IsDirectory && change.Stay.Contains(one)).ToList();
        var lost = node.Children.Where(one => one.IsDirectory && !change.Stay.Contains(one)).ToList();
        long moved = lost.Sum(one => one.Size) + change.Added.Sum(one => one.Size);
        count -= node.Children.Where(one => one.IsDirectory).Sum(one => one.FileCount); // Its own files: folders under the threshold belong to them.
        var old = new Dictionary<string, DiskTreeNode>(StringComparer.Ordinal);
        foreach (var file in node.Children.Where(one => one.Kind == "f")) old.TryAdd(file.Name, file);
        var rest = node.Children.Find(one => one.Kind == "o");
        moved += Math.Abs(change.Small - (rest?.Size ?? 0));
        foreach (var file in change.Files)
        {
            if (!old.Remove(file.Name, out var same)) { others.Add(file); moved += file.Size; continue; }
            moved += Math.Abs(file.Size - same.Size);
            (same.Size, same.KindSums) = (file.Size, null);
            others.Add(same);
        }
        moved += old.Values.Sum(one => one.Size);
        others.AddRange(change.Added);
        if (change.Small > 0)
        {
            rest ??= new() { Kind = "o" };
            (rest.Size, rest.FileCount, rest.KindSums) = (change.Small, change.SmallCount, null);
            others.Add(rest);
        }
        node.Adopt(others);
        var (more, files) = (others.Sum(one => one.Size) - size, change.Own - count - lost.Sum(one => one.FileCount));
        for (var one = node; one != null; one = one.Parent)
        {
            one.Size += more;
            one.FileCount = Math.Max(0, one.FileCount + files);
            one.KindSums = null;
            one.Parent?.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        }
        return moved;
    }

    // ---------------------------------------------------------------- the types
    private static (Dictionary<string, (long Size, long Count)> Listed, long Folded) Types(DiskTreeNode tree)
    {
        var listed = new Dictionary<string, (long Size, long Count)>(StringComparer.Ordinal);
        long folded = 0;
        var stack = new Stack<DiskTreeNode>();
        stack.Push(tree);
        while (stack.TryPop(out var one))
        {
            foreach (var inside in one.Children) stack.Push(inside);
            if (one.Kind == "o") folded += one.Size;
            if (one.Kind != "f") continue;
            var (size, count) = listed.GetValueOrDefault(one.Extension ?? FileTypes.NoExtension);
            listed[one.Extension ?? FileTypes.NoExtension] = (size + one.Size, count + 1);
        }
        return (listed, folded);
    }

    /// <summary>The types of big files are exact. Of the small ones only the sum is known, so their types keep their shares in it.</summary>
    private void Retype(Dictionary<string, (long Size, long Count)> listed, long folded)
    {
        var (now, foldedNow) = Types(shot.Tree!);
        var grown = folded > 0 ? (double)foldedNow / folded : 1;
        foreach (var type in shot.Extensions)
        {
            var (was, wasCount) = listed.GetValueOrDefault(type.Ext);
            now.Remove(type.Ext, out var big);
            type.Size = big.Size + (long)(Math.Max(0, type.Size - was) * grown);
            type.Count = big.Count + (long)(Math.Max(0, type.Count - wasCount) * grown);
        }
        foreach (var (type, (size, count)) in now)
            if (!listed.ContainsKey(type)) shot.Extensions.Add(new() { Ext = type, Size = size, Count = count });
        shot.Extensions.RemoveAll(one => one.Size <= 0 && one.Count <= 0);
        shot.Extensions.Sort((a, b) => b.Size.CompareTo(a.Size));
    }
}
