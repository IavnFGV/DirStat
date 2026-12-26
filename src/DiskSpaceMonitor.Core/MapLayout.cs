namespace DiskSpaceMonitor;

public readonly record struct Box(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
    public double Area => W * H;
    public bool Has(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>
/// A block of the map. Turn is its place among its neighbours: they differ in shade by it. Full is its box while the folders have no
/// names yet: the blocks then fill the whole map, each beside the same neighbours.
/// </summary>
public sealed record MapLeaf(DiskTreeNode Node, Box Box, int Turn, Box Full);

/// <summary>A folder with its blocks inside. Title is the height of the line with its name, 0 when there is no place for it.</summary>
public sealed record MapFolder(DiskTreeNode Node, Box Box, double Title, int Depth);

/// <summary>
/// Squarified treemap (Bruls, Huizing, van Wijk, 2000). The top of a disk is different: its folders stand side by side in the order
/// of reading, each over the whole height, so while the disk is being read the ready ones already stand where they will stay.
/// </summary>
public sealed class MapLayout
{
    public const double TitleHeight = 19;
    private const double Edge = 1.5, Narrow = 4;
    private readonly double least;

    public List<MapLeaf> Leaves { get; } = [];
    public List<MapFolder> Folders { get; } = [];

    /// <summary>Where the last finished folder of a disk ends; only for a disk that is being read.</summary>
    public double End { get; private set; }

    private MapLayout(double least) => this.least = least;

    /// <param name="least">Smaller blocks of one folder lie together as one, in the area of the map.</param>
    /// <param name="order">The order of the folders at the top of a disk; without it they go by size.</param>
    public static MapLayout Of(DiskTreeNode node, Box bounds, double least, IReadOnlyList<string>? order = null)
    {
        var map = new MapLayout(least);
        if (node.Children.Count == 0) map.Leaves.Add(new(node, bounds, 0, bounds));
        else if (node.Parent == null) map.Disk(node, node.Children, node.Size, bounds, order, true);
        else map.Fill(node, bounds, bounds, 0);
        return map;
    }

    /// <summary>A disk that is still being read: only the finished folders, in the places they will keep.</summary>
    public static MapLayout OfReading(IReadOnlyList<DiskTreeNode> finished, long used, Box bounds, double least)
    {
        var map = new MapLayout(least) { End = bounds.X };
        if (used > 0 && finished.Count > 0) map.Disk(finished[0], finished, used, bounds, null, false);
        return map;
    }

    private void Disk(DiskTreeNode root, IReadOnlyList<DiskTreeNode> all, long size, Box bounds, IReadOnlyList<string>? order, bool whole)
    {
        double total = Math.Max(size, all.Sum(one => one.Size)), x = bounds.X;
        if (total <= 0) return;
        var folders = all.Where(one => one.IsDirectory && one.Size > 0);
        if (order != null)
        {
            var places = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var name in order) places.TryAdd(name, places.Count);
            folders = folders.OrderBy(one => places.GetValueOrDefault(one.Name, int.MaxValue)); // Stable: those without a place keep the order by size.
        }
        var loose = all.Where(one => !one.IsDirectory && one.Size > 0).ToList();
        foreach (var folder in folders)
        {
            var width = bounds.W * folder.Size / total;
            if (width < Narrow) { loose.Add(folder); continue; }
            var box = new Box(x, bounds.Y, width, bounds.H);
            Put(folder, box, box, 1, 0);
            x += width;
        }
        End = x;
        var rest = new Box(x, bounds.Y, bounds.Right - x, bounds.H);
        if (whole && loose.Count > 0) Squares(root, loose, rest, rest, 0);
    }

    private void Fill(DiskTreeNode node, Box box, Box full, int depth) => Squares(node, node.Children, box, full, depth);

    private void Squares(DiskTreeNode parent, IEnumerable<DiskTreeNode> children, Box box, Box full, int depth)
    {
        var all = children.Where(one => one.Size > 0).OrderByDescending(one => one.Size).ToList();
        double sum = all.Sum(one => (double)one.Size);
        if (sum <= 0 || box.W <= 0 || box.H <= 0) return;
        // What is folded in the tree and what is too small for the eye lie together and last: the big ones do not depend on them.
        var small = all.Where(one => one.Kind == "o" || one.Size / sum * box.Area < least).ToList();
        if (small.Count > 0)
        {
            all = all.Except(small).ToList();
            all.Add(small.Count == 1 ? small[0] : DiskTreeNode.Rest(parent.IsDirectory ? parent : parent.Parent ?? parent, small));
        }
        var boxes = Squarify([.. all.Select(one => (double)one.Size)], box);
        for (var i = 0; i < all.Count; i++) if (boxes[i].Area > 0) Put(all[i], boxes[i], Stretch(boxes[i]), depth + 1, i);

        Box Stretch(Box one)
        {
            var (x, y) = (full.W / box.W, full.H / box.H);
            return new(full.X + (one.X - box.X) * x, full.Y + (one.Y - box.Y) * y, one.W * x, one.H * y);
        }
    }

    private void Put(DiskTreeNode node, Box box, Box full, int depth, int turn)
    {
        if (node.Children.Count == 0 || box.Area < least * 2 || box.W < 6 || box.H < 6 || depth > 200)
        {
            Leaves.Add(new(node, box, turn, full));
            return;
        }
        var title = box.W > 74 && box.H > 54 ? TitleHeight : 0;
        Folders.Add(new(node, box, title, depth));
        var top = title > 0 ? title : Edge;
        Fill(node, new(box.X + Edge, box.Y + top, box.W - 2 * Edge, box.H - top - Edge), full, depth);
    }

    /// <summary>One box for each size, in the order given; it should go from big to small, only the last may be any.</summary>
    public static Box[] Squarify(IReadOnlyList<double> sizes, Box bounds)
    {
        var result = new Box[sizes.Count];
        var order = Enumerable.Range(0, sizes.Count).Where(i => sizes[i] > 0).ToArray();
        var total = order.Sum(i => sizes[i]);
        if (order.Length == 0 || bounds.W <= 0 || bounds.H <= 0) return result;
        var scale = bounds.Area / total;
        var (x, y, w, h) = (bounds.X, bounds.Y, bounds.W, bounds.H);
        for (var start = 0; start < order.Length;)
        {
            var side = Math.Min(w, h);
            if (side <= 0) break;
            var end = start;
            double row = 0, best = double.PositiveInfinity, large = 0, little = double.PositiveInfinity;
            while (end < order.Length)
            {
                var area = sizes[order[end]] * scale;
                var sum = row + area;
                (large, little) = (Math.Max(large, area), Math.Min(little, area));
                var worst = Math.Max(side * side * large / (sum * sum), sum * sum / (side * side * little));
                if (end > start && worst > best) break;
                (best, row) = (worst, sum);
                end++;
            }
            var down = w >= h;
            var strip = end == order.Length ? (down ? w : h) : row / side;
            var at = down ? y : x;
            for (var i = start; i < end; i++)
            {
                var length = i == end - 1 ? (down ? y + h : x + w) - at : sizes[order[i]] * scale / strip;
                result[order[i]] = down ? new(x, at, strip, length) : new(at, y, length, strip);
                at += length;
            }
            if (down) { x += strip; w -= strip; }
            else { y += strip; h -= strip; }
            start = end;
        }
        return result;
    }

    public MapLeaf? LeafAt(double x, double y) => Leaves.FirstOrDefault(leaf => leaf.Box.Has(x, y));

    public Box? BoxOf(DiskTreeNode node) => Folders.FirstOrDefault(folder => folder.Node == node)?.Box ?? Leaves.FirstOrDefault(leaf => leaf.Node == node)?.Box;
}
