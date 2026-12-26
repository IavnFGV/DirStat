using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Motion.Data;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>
/// The disk while it is being read, as a field. Seeds lie in even rows: nothing is known yet. The width of the map is the taken space, so the
/// place of the sun is the share that has been read. Behind it flowers come up at once, in the colours of the files just read; when a whole
/// folder is known, its flowers take the colours of its blocks. At the end the petals grow and uncover the map. Nothing changes its place.
/// </summary>
internal sealed class Field
{
    private const int Most = 900;
    private const double Tile = 680, SunTop = 22;

    private readonly DrawingVisual waiting = new(), read = new(), sun = new();
    private readonly Flower[] flowers;
    private readonly Meadow meadow;
    private readonly MapColors colours;
    private readonly Box bounds;
    private readonly int columns, rows;
    private readonly double[] whole; // When the last flower of a column comes up.
    private readonly double[] sum = new double[FileKinds.Count], recent = new double[FileKinds.Count];
    private int columnsRead = -1, columnsDone = -1, planted;
    private double last = double.NegativeInfinity;

    internal ContainerVisual Whole { get; } = new();

    /// <summary>The area of one flower.</summary>
    internal double Least { get; }

    /// <summary>How many flowers have come up.</summary>
    internal int Up => planted * rows;

    internal Field(Box bounds, MapColors colours, double pixels)
    {
        (this.bounds, this.colours) = (bounds, colours);
        Least = Math.Max(Tile, bounds.Area / Most);
        var step = Math.Sqrt(Least);
        (columns, rows) = (Math.Max(1, (int)Math.Round(bounds.W / step)), Math.Max(1, (int)Math.Round(bounds.H / step)));
        whole = new double[columns];
        var (w, h) = (bounds.W / columns / 2, bounds.H / rows / 2);
        flowers = [.. Enumerable.Range(0, columns * rows).Select(i => new Flower(Column(i / rows), bounds.Y + (i % rows * 2 + 1) * h, w, h))];
        waiting.Opacity = .3;
        meadow = new(new(bounds.Right, bounds.Bottom), pixels, colours.Seed, colours.Sun);
        foreach (var part in new Visual[] { waiting, read, meadow.Whole, sun }) Whole.Children.Add(part);
    }

    internal static double Grow => Timings.Get("hover").Seconds;
    /// <summary>How long the flowers come up from one edge of the map to the other when all is known at once.</summary>
    private static double Wave => Timings.Get("morph").Seconds;
    internal static double Close => Timings.Get("bud-open").Seconds;

    private double Column(int i) => bounds.X + (i + .5) * bounds.W / columns;

    /// <summary>Bytes of every kind read so far. The next flowers have the colours of what has come since the last time.</summary>
    internal void Tell(IReadOnlyList<long> kinds)
    {
        if (kinds.Count != sum.Length) return;
        var fresh = kinds.Select((bytes, i) => Math.Max(0, bytes - sum[i])).ToArray();
        if (fresh.Sum() <= 0) return;
        for (var i = 0; i < sum.Length; i++) (sum[i], recent[i]) = (kinds[i], fresh[i]);
    }

    // The same place has the same luck every time: a field that is drawn anew does not flicker.
    private static double Luck(int i, int salt)
    {
        var x = (uint)(i * 73856093 ^ salt * 19349663);
        x = (x ^ x >> 13) * 1274126177;
        return (x ^ x >> 16) / (double)uint.MaxValue;
    }

    private Color Guess(int i)
    {
        var at = Luck(i, 1) * recent.Sum();
        var kind = FileKind.Other;
        for (var k = 0; k < recent.Length; k++)
        {
            if (recent[k] <= 0) continue;
            kind = (FileKind)k;
            if ((at -= recent[k]) <= 0) break;
        }
        return colours.Of(kind, (int)(Luck(i, 2) * 3));
    }

    private void Plant(double front, double now, double wave)
    {
        var from = planted;
        while (planted < columns && Column(planted) <= front)
        {
            // Not all of a column at once, or the field would grow by strips.
            var late = wave * (planted - from) / columns;
            for (var i = planted * rows; i < (planted + 1) * rows; i++)
            {
                flowers[i].Come(Guess(i), now + late + Luck(i, 3) * Grow * .6);
                whole[planted] = Math.Max(whole[planted], flowers[i].Born);
            }
            last = Math.Max(last, whole[planted]);
            planted++;
        }
    }

    /// <summary>The blocks of the ready folders are known: the flowers over them take their colours.</summary>
    internal void Know(MapLayout ready, double now)
    {
        foreach (var leaf in ready.Leaves)
        {
            var box = leaf.Full;
            var colour = colours.Of(leaf);
            var (left, right) = (Cell(box.X - bounds.X, bounds.W, columns), Cell(box.Right - bounds.X, bounds.W, columns));
            var (top, bottom) = (Cell(box.Y - bounds.Y, bounds.H, rows), Cell(box.Bottom - bounds.Y, bounds.H, rows));
            for (var x = left; x < Math.Min(right, planted); x++)
                for (var y = top; y < bottom; y++) flowers[x * rows + y].Turn(colour, now);
        }
    }

    // The first one whose middle is not before this place.
    private static int Cell(double at, double whole, int count) => Math.Clamp((int)Math.Ceiling(at / whole * count - .5), 0, count);

    /// <summary>The disk has been read: the rest of the flowers come up, and the map to uncover is painted under them.</summary>
    internal void Finish(MapLayout flowerSized, MapLayout map, double now)
    {
        Plant(bounds.Right, now, Wave);
        Know(flowerSized, now);
        meadow.Under(map, colours);
    }

    /// <summary>After the petals: the blocks draw together under the names of their folders.</summary>
    internal void Gather(double gathered) => meadow.Gather(gathered);

    /// <summary>When the last flower is as big as it gets.</summary>
    internal double Ready => planted == 0 ? 0 : last + Grow;

    /// <param name="share">How much of the disk has been read, from 0 to 1.</param>
    /// <param name="closed">0 is a flower, at 1 the petals have uncovered the map.</param>
    /// <param name="light">How well the sun is seen.</param>
    internal void Draw(double share, double closed, double light, double now)
    {
        var front = bounds.X + bounds.W * share;
        Plant(front, now, 0);
        var done = 0; // A seed goes when a flower has come up in its place.
        while (done < planted && whole[done] + Grow * .55 <= now) done++;
        DrawSeeds(front, done);
        var sunny = new Point(Math.Clamp(front, 26, bounds.Right - 20), SunTop);
        var changed = new List<Flower>();
        for (var i = 0; i < planted * rows; i++)
        {
            var one = flowers[i];
            if (one.Born > now) continue;
            // The heads follow the sun. It goes slowly, so a flower is painted anew only when it has really turned.
            var turn = Math.Atan2(sunny.X - one.X, one.Y - sunny.Y);
            if (one.Grown && closed <= 0 && Math.Abs(turn - one.Way) < .08) continue;
            (one.Way, one.Grown) = (turn, now > Math.Max(one.Born, one.Turned) + Grow * 1.6);
            changed.Add(one);
        }
        meadow.Paint(changed, sunny, closed, Grow, now);
        using (var canvas = sun.RenderOpen()) if (light > 0)
        {
            canvas.PushOpacity(light * .9);
            canvas.DrawEllipse(colours.Brush(colours.Surface), null, sunny, 23, 23);
            canvas.Pop();
            Plants.Sun(canvas, sunny, 11, colours.Sun, now * .6, light);
        }
    }

    /// <summary>Without animation: only the seeds, a ready folder stands as blocks at once.</summary>
    internal void DrawStill(double share, double end)
    {
        var done = 0;
        while (done < columns && Column(done) <= end) done++;
        DrawSeeds(bounds.X + bounds.W * share, done);
    }

    private void DrawSeeds(double front, int done)
    {
        var passed = 0;
        while (passed < columns && Column(passed) <= front) passed++;
        passed = Math.Max(done, passed);
        if ((done, passed) == (columnsDone, columnsRead)) return;
        (columnsDone, columnsRead) = (done, passed);
        var step = Math.Sqrt(Least);
        Rows(waiting, passed, columns, colours.Pen(colours.Seed, Math.Max(1.5, step * .13)));
        Rows(read, done, passed, colours.Pen(colours.First, Math.Max(2, step * .16)));

        void Rows(DrawingVisual at, int from, int to, Pen pen)
        {
            using var canvas = at.RenderOpen();
            if (from >= to) return;
            var lines = new StreamGeometry();
            using (var path = lines.Open())
                for (var i = from; i < to; i++)
                    for (var row = 0; row < rows; row++)
                    {
                        var (x, y) = (Column(i), bounds.Y + (row + .5) * bounds.H / rows);
                        path.BeginFigure(new(x, y - step * .17), false, false);
                        path.LineTo(new(x, y + step * .17), true, false);
                    }
            lines.Freeze();
            canvas.DrawGeometry(null, pen, lines);
        }
    }
}
