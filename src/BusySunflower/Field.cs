using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Motion.Data;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>
/// The disk while it is being read, as a field. Seeds lie in even rows: nothing is known yet. The width of the map is the taken space,
/// so the place of the sun is the share that has been read, and the seeds behind it are yellow. When a folder has been read to the end,
/// flowers grow in it, each where its file will be. At the end the petals of one file close up into its block. Nothing changes its place.
/// </summary>
internal sealed class Field
{
    private const int Most = 1500;
    private const double Tile = 330, SunTop = 22;

    private readonly DrawingVisual waiting = new(), read = new(), sun = new();
    private readonly List<Flower> flowers = [];
    private readonly Meadow meadow;
    private readonly MapColors colours;
    private readonly Box bounds;
    private readonly (int Columns, int Rows) seeds;
    private int columnsRead = -1, columnsDone = -1;
    private int known;
    private double end, swept, since, last;

    internal ContainerVisual Whole { get; } = new();

    /// <summary>The least area of a block here: a block has at least one flower.</summary>
    internal double Least { get; }

    internal Field(Box bounds, MapColors colours, double pixels)
    {
        (this.bounds, this.colours, end, swept) = (bounds, colours, bounds.X, bounds.X);
        Least = Math.Max(Tile, bounds.Area / Most);
        var step = Math.Sqrt(Least);
        seeds = (Math.Max(1, (int)Math.Round(bounds.W / step)), Math.Max(1, (int)Math.Round(bounds.H / step)));
        waiting.Opacity = .3;
        meadow = new(new(bounds.Right, bounds.Bottom), pixels, colours.Seed, colours.Sun);
        foreach (var part in new Visual[] { waiting, read, meadow.Whole, sun }) Whole.Children.Add(part);
    }

    internal static double Grow => Timings.Get("hover").Seconds;
    /// <summary>How long the flowers come up from one edge of the map to the other.</summary>
    private static double Wave => Timings.Get("morph").Seconds;
    internal static double Close => Timings.Get("bud-open").Seconds;

    /// <summary>Only what is new is planted: the ready folders keep their places.</summary>
    internal void Plant(MapLayout ready, double now)
    {
        if (ready.End <= end && known == ready.Leaves.Count) return;
        var fresh = ready.Leaves.Where(leaf => leaf.Box.X >= end - .5).ToList();
        (swept, since) = (end, now);
        (end, known) = (Math.Max(end, ready.End), ready.Leaves.Count);
        Sow(fresh, now);
    }

    /// <summary>The disk has been read: the rest of it, and everything at once where the folders were not known on the way.</summary>
    internal void PlantAll(MapLayout whole, double now)
    {
        Sow([.. whole.Leaves.Where(leaf => leaf.Box.X >= end - .5)], now);
        (swept, since) = (end, now);
        end = bounds.Right;
    }

    private void Sow(List<MapLeaf> leaves, double now)
    {
        if (leaves.Count == 0) return;
        var left = leaves.Min(leaf => leaf.Box.X);
        foreach (var leaf in leaves)
        {
            var box = leaf.Box;
            var (x, y, w, h) = (box.X + 1, box.Y + 1, box.W - 2, box.H - 2);
            if (w <= 1 || h <= 1) continue;
            var count = Math.Max(1, (int)Math.Round(box.Area / Least));
            var rows = Math.Clamp((int)Math.Round(Math.Sqrt(count * h / w)), 1, count);
            var colour = colours.Of(leaf);
            for (int row = 0, from = 0; row < rows; row++)
            {
                var to = (int)Math.Ceiling((row + 1d) * count / rows);
                var (wide, high) = (w / (to - from), h / rows);
                for (var i = from; i < to; i++) 
                {
                    var middle = x + (i - from + .5) * wide;
                    flowers.Add(new(middle, y + (row + .5) * high, wide / 2, high / 2, colour, now + (middle - left) / bounds.W * Wave));
                    last = Math.Max(last, flowers[^1].Born);
                }
                from = to;
            }
        }
    }

    /// <summary>When the last flower is as big as it gets.</summary>
    internal double Ready => flowers.Count == 0 ? 0 : last + Grow;

    /// <param name="share">How much of the disk has been read, from 0 to 1.</param>
    /// <param name="closed">0 is a flower, at 1 the petals have closed up into the block.</param>
    /// <param name="light">How well the sun is seen.</param>
    internal void Draw(double share, double closed, double light, double now)
    {
        var front = bounds.X + bounds.W * share;
        DrawSeeds(front, Math.Min(end, swept + Math.Max(0, now - since - Grow * .55) / Wave * bounds.W)); // A seed goes when a flower comes up in its place.
        var sunny = new Point(Math.Clamp(front, 26, bounds.Right - 20), SunTop);
        var changed = new List<Flower>();
        foreach (var one in flowers)
        {
            if (one.Born > now) continue;
            // The heads follow the sun. It goes slowly, so a flower is painted anew only when it has really turned.
            var turn = Math.Atan2(sunny.X - one.X, one.Y - sunny.Y);
            if (one.Grown && closed <= 0 && Math.Abs(turn - one.Turn) < .08) continue;
            (one.Turn, one.Grown) = (turn, now > one.Born + Grow * 1.6);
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
    internal void DrawStill(double share, double done)
    {
        end = done;
        DrawSeeds(bounds.X + bounds.W * share, end);
    }

    private void DrawSeeds(double front, double end)
    {
        double Column(int i) => bounds.X + (i + .5) * bounds.W / seeds.Columns;
        var (done, passed) = (0, 0);
        for (var i = 0; i < seeds.Columns; i++)
        {
            if (Column(i) <= end) done++;
            if (Column(i) <= front) passed++;
        }
        passed = Math.Max(done, passed);
        if ((done, passed) == (columnsDone, columnsRead)) return;
        (columnsDone, columnsRead) = (done, passed);
        var step = Math.Sqrt(Least);
        Rows(waiting, passed, seeds.Columns, colours.Pen(colours.Seed, Math.Max(1.5, step * .13)));
        Rows(read, done, passed, colours.Pen(colours.First, Math.Max(2, step * .16)));

        void Rows(DrawingVisual at, int from, int to, Pen pen)
        {
            using var canvas = at.RenderOpen();
            if (from >= to) return;
            var lines = new StreamGeometry();
            using (var path = lines.Open())
                for (var i = from; i < to; i++)
                    for (var row = 0; row < seeds.Rows; row++)
                    {
                        var (x, y) = (Column(i), bounds.Y + (row + .5) * bounds.H / seeds.Rows);
                        path.BeginFigure(new(x, y - step * .17), false, false);
                        path.LineTo(new(x, y + step * .17), true, false);
                    }
            lines.Freeze();
            canvas.DrawGeometry(null, pen, lines);
        }
    }
}
