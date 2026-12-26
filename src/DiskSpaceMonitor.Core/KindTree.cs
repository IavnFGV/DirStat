namespace DiskSpaceMonitor;

/// <summary>
/// The same disk by what its files are and not by where they lie: a kind, its types, the files of the whole disk from big to small.
/// A scan keeps only the big files by name, so what is left of every type stands as one block.
/// </summary>
public static class KindTree
{
    /// <param name="kind">The words for a kind.</param>
    /// <param name="type">The words for a type, such as ".mp4".</param>
    public static DiskTreeNode Of(DiskTreeSnapshot shot, Func<FileKind, string> kind, Func<string, string> type)
    {
        var groups = new Dictionary<(FileKind Kind, string Type), DiskTreeNode>();
        var listed = new Dictionary<string, (long Size, long Count)>(StringComparer.Ordinal);
        DiskTreeNode Group(FileKind of, string name)
        {
            if (!groups.TryGetValue((of, name), out var group)) groups[(of, name)] = group = new() { Name = type(name), Group = of };
            return group;
        }

        long unseen = 0;
        var stack = new Stack<(DiskTreeNode Node, bool Game)>();
        stack.Push((shot.Tree!, false));
        while (stack.TryPop(out var next))
        {
            var (one, game) = next;
            game |= FileKinds.IsGames(one);
            foreach (var inside in one.Children) stack.Push((inside, game));
            if (one.Kind == "u") unseen += one.Size;
            if (one.Kind != "f") continue;
            var name = one.Extension ?? FileTypes.NoExtension;
            var of = game ? FileKind.Game : FileKinds.OfType(name);
            Group(of, name).Children.Add(new() { Name = one.Name, Size = one.Size, Kind = "f", Extension = one.Extension, Group = of, Real = one });
            var (size, count) = listed.GetValueOrDefault(name);
            listed[name] = (size + one.Size, count + 1);
        }
        foreach (var known in shot.Extensions)
        {
            var (size, count) = listed.GetValueOrDefault(known.Ext);
            if (known.Size <= size) continue;
            var of = FileKinds.OfType(known.Ext);
            Group(of, known.Ext).Children.Add(new() { Kind = "o", Size = known.Size - size, FileCount = Math.Max(0, known.Count - count), Group = of });
        }

        var root = new DiskTreeNode { Name = shot.Tree!.Name };
        foreach (var same in groups.GroupBy(pair => pair.Key.Kind))
            root.Children.Add(Weigh(new() { Name = kind(same.Key), Group = same.Key, Children = [.. same.Select(pair => Weigh(pair.Value))] }));
        if (unseen > 0) root.Children.Add(new() { Kind = "u", Size = unseen, Group = FileKind.Unseen });
        Weigh(root);
        root.FileCount = shot.Tree.Files;
        root.LinkParents();
        return root;
    }

    private static DiskTreeNode Weigh(DiskTreeNode node)
    {
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        (node.Size, node.FileCount) = (node.Children.Sum(one => one.Size), node.Children.Sum(one => one.Files));
        return node;
    }
}
