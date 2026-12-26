using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Motion;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>One flower: the middle and the halves of its tile, its colour and when it has come up.</summary>
internal sealed class Flower(double x, double y, double w, double h)
{
    internal readonly double X = x, Y = y, W = w, H = h;
    private Color was, colour;

    internal double Born { get; private set; } = double.PositiveInfinity;
    internal double Turned { get; private set; } = double.NegativeInfinity;
    internal bool Grown;
    internal double Way = double.NaN;

    internal void Come(Color first, double when) => (was, colour, Born) = (first, first, when);

    /// <summary>What its file is has become known.</summary>
    internal void Turn(Color known, double now)
    {
        if (known == colour) return;
        (was, colour, Turned, Grown) = (Colour(now, 1), known, now, false);
    }

    internal Color Colour(double now, double time) => MapColors.Mix(was, colour, RaySignShape.Smooth(Math.Clamp((now - Turned) / time, 0, 1)));
}

/// <summary>
/// All the flowers as one picture that is painted dot by dot. Thousands of petals change at once when they close up into the blocks: as
/// lines they would be cut into triangles anew for every frame, and the motion would stumble. Every tile has its own dots, so the
/// flowers are painted by all the processors together, and only those that have changed.
/// </summary>
internal sealed class Meadow
{
    private const int Petals = 11, Dots = 5, Most = 2_600_000;
    private const float Step = MathF.Tau / Petals, First = .2f;
    private static readonly (float X, float Y)[] Ways = [.. Enumerable.Range(0, Petals).Select(i => (MathF.Cos(i * Step + First), MathF.Sin(i * Step + First)))];
    private readonly WriteableBitmap picture;
    private readonly int[] dots;
    private int[]? under;
    private (Box Full, Box Box, Color Colour)[] squares = [];
    private readonly int width, height;
    private readonly double scale;
    private readonly Color seed, sun;

    internal DrawingVisual Whole { get; } = new();

    internal Meadow(Size size, double pixels, Color seed, Color sun)
    {
        (this.seed, this.sun) = (seed, sun);
        scale = Math.Min(pixels, Math.Sqrt(Most / Math.Max(1, size.Width * size.Height)));
        (width, height) = (Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale)));
        dots = new int[width * height];
        picture = new(width, height, 96, 96, PixelFormats.Pbgra32, null);
        using var canvas = Whole.RenderOpen();
        canvas.DrawImage(picture, new(0, 0, width / scale, height / scale));
    }

    /// <summary>The blocks that the petals will uncover: they fill the whole map, as the folders have no names yet.</summary>
    internal void Under(MapLayout map, MapColors colours)
    {
        squares = [.. map.Leaves.Select(leaf => (leaf.Full, leaf.Box, colours.Of(leaf)))];
        under = new int[width * height];
        Squares(under, 0);
    }

    /// <summary>The blocks draw together and leave the place for the names of the folders.</summary>
    /// <param name="gathered">0 is the whole map filled, at 1 every block is where it stays.</param>
    internal void Gather(double gathered)
    {
        Squares(dots, gathered);
        picture.WritePixels(new(0, 0, width, height), dots, width * 4, 0);
    }

    // By bands, so that no two processors paint one dot. The edges are soft, or the blocks would go by whole dots.
    private void Squares(int[] to, double gathered)
    {
        const int band = 32;
        var now = squares.Select(one =>
        {
            double Go(double a, double b) => RaySignShape.Mix(a, b, gathered);
            var box = new Box(Go(one.Full.X, one.Box.X), Go(one.Full.Y, one.Box.Y), Go(one.Full.W, one.Box.W), Go(one.Full.H, one.Box.H));
            var gap = Math.Min(1, Math.Min(box.W, box.H) * .12);
            return (Left: (float)((box.X + gap) * scale), Top: (float)((box.Y + gap) * scale), Right: (float)((box.Right - gap) * scale), Bottom: (float)((box.Bottom - gap) * scale), one.Colour);
        }).ToArray();
        Parallel.For(0, (height + band - 1) / band, part =>
        {
            var (first, end) = (part * band, Math.Min(height, (part + 1) * band));
            Array.Clear(to, first * width, (end - first) * width);
            foreach (var one in now)
            {
                if (one.Bottom <= first || one.Top >= end) continue;
                var (left, right) = (Math.Max(0, (int)one.Left), Math.Min(width, (int)MathF.Ceiling(one.Right)));
                for (var y = Math.Max(first, (int)one.Top); y < Math.Min(end, (int)MathF.Ceiling(one.Bottom)); y++)
                {
                    var tall = Math.Min(y + 1, one.Bottom) - Math.Max(y, one.Top);
                    for (var x = left; x < right; x++)
                    {
                        var all = tall * (Math.Min(x + 1, one.Right) - Math.Max(x, one.Left));
                        if (all <= 0) continue;
                        // Neighbours may share a dot: each has its own part of it, so the parts are added.
                        to[y * width + x] += (int)(255 * all) << 24 | (int)(one.Colour.R * all) << 16 | (int)(one.Colour.G * all) << 8 | (int)(one.Colour.B * all);
                    }
                }
            }
        });
    }

    /// <param name="closed">0 is a flower. At 1 its petals have filled the whole tile and show the map.</param>
    internal void Paint(IReadOnlyList<Flower> flowers, Point sunny, double closed, double grow, double now)
    {
        if (flowers.Count == 0) return;
        if (flowers.Count < 40) foreach (var one in flowers) Paint(one, sunny, closed, grow, now);
        else Parallel.For(0, flowers.Count, i => Paint(flowers[i], sunny, closed, grow, now));
        var (left, top) = (Dot(flowers.Min(one => one.X - one.W), width), Dot(flowers.Min(one => one.Y - one.H), height));
        var (right, bottom) = (Dot(flowers.Max(one => one.X + one.W), width), Dot(flowers.Max(one => one.Y + one.H), height));
        if (right > left && bottom > top) picture.WritePixels(new(left, top, right - left, bottom - top), dots, width * 4, left, top);
    }

    // A dot belongs to the tile where its middle lies.
    private int Dot(double at, int end) => Math.Clamp((int)Math.Ceiling(at * scale - .5), 0, end);

    private void Paint(Flower one, Point sunny, double closed, double grow, double now)
    {
        var age = (now - one.Born) / grow;
        var size = age <= 0 ? 0 : RaySignShape.Smooth(Math.Clamp(age, 0, 1));
        var light = RaySignShape.Smooth(Math.Clamp(1.6 - age, 0, 1)) * .7 * (1 - closed); // The light of the sun is still on it.
        var colour = MapColors.Mix(one.Colour(now, grow), sun, light);

        double wayX = sunny.X - one.X, wayY = sunny.Y - one.Y, far = Math.Max(1, Math.Sqrt(wayX * wayX + wayY * wayY));
        var lean = .8 * Math.Min(1, far / 120) * (1 - closed);
        var radius = Math.Min(one.W, one.H) * .94 * scale;
        var (sx, sy) = ((float)(wayX / far), (float)(wayY / far));
        var back = (float)(1 / Math.Cos(lean) - 1);
        var off = (float)(Math.Sin(lean) * radius * .2 * size);

        var known = under == null ? 0 : (float)RaySignShape.Smooth(Math.Clamp(closed * 1.5 - .3, 0, 1)); // The petals open first, then the map comes through them.
        var wide = Math.Pow(closed, 1.4); // The corners are the last to be filled, so without this the end would come too early.
        // A petal is a line with round ends: from, to and half of its thickness. They grow until nothing of the tile is left.
        var corner = Math.Sqrt(one.W * one.W + one.H * one.H) * scale;
        var from = (float)RaySignShape.Mix(radius * .56 * size, 0, wide);
        var to = (float)RaySignShape.Mix(radius * .92 * size, corner, wide);
        var half = (float)RaySignShape.Mix(Math.Max(.6 * scale, radius * .1) * size, corner * Math.Sin(Math.PI / Petals) + 1, wide);
        var dot = (float)(Math.Max(.6 * scale, radius * .095) * size * Math.Clamp(1 - closed * 2, 0, 1));
        var spread = (float)(.15 * radius * size);
        var (cx, cy) = ((float)(one.X * scale), (float)(one.Y * scale));

        var (left, right) = (Dot(one.X - one.W, width), Dot(one.X + one.W, width));
        var (top, bottom) = (Dot(one.Y - one.H, height), Dot(one.Y + one.H, height));
        float inner = Math.Max(0, from - half - 1), outer = to + half + 1;
        for (var y = top; y < bottom; y++)
        {
            var line = y * width;
            for (var x = left; x < right; x++)
            {
                var (px, py) = (x + .5f - cx - sx * off, y + .5f - cy - sy * off);
                var along = (px * sx + py * sy) * back; // The head is seen a little from the side.
                var (qx, qy) = (px + sx * along, py + sy * along);
                var length = MathF.Sqrt(qx * qx + qy * qy);
                float petal = 0, middle = 0;
                if (size > 0 && length <= outer && length >= inner)
                {
                    var i = (int)MathF.Round((MathF.Atan2(qy, qx) - First) / Step);
                    var (dx, dy) = Ways[(i + Petals) % Petals];
                    var (go, aside) = (qx * dx + qy * dy, qx * dy - qy * dx);
                    var past = MathF.Max(0, MathF.Max(from - go, go - to));
                    petal = Math.Clamp(half + .5f - MathF.Sqrt(past * past + aside * aside), 0, 1);
                }
                if (dot > .05f && length < spread * 2 + dot + 1)
                    for (var i = 0; i < Dots; i++)
                    {
                        var (sin, cos) = MathF.SinCos(i * 2.4f);
                        var (ax, ay) = (qx - cos * spread * MathF.Sqrt(i), qy - sin * spread * MathF.Sqrt(i));
                        middle = MathF.Max(middle, Math.Clamp(dot + .5f - MathF.Sqrt(ax * ax + ay * ay), 0, 1));
                    }
                petal *= 1 - middle;
                float all = petal + middle, r = colour.R * petal + seed.R * middle, g = colour.G * petal + seed.G * middle, b = colour.B * petal + seed.B * middle;
                all *= 255;
                if (known > 0)
                {
                    var map = under![line + x];
                    var part = known * (petal + middle);
                    (all, r) = (all * (1 - known) + (map >>> 24) * part, r * (1 - known) + (map >> 16 & 255) * part);
                    (g, b) = (g * (1 - known) + (map >> 8 & 255) * part, b * (1 - known) + (map & 255) * part);
                }
                dots[line + x] = (int)all << 24 | (int)r << 16 | (int)g << 8 | (int)b;
            }
        }
    }
}
