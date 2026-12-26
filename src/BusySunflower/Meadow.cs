using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Motion;

namespace BusySunflower;

/// <summary>One flower: the middle and the halves of its tile, its colour and when it has come up.</summary>
internal sealed class Flower(double x, double y, double w, double h, Color colour, double born)
{
    internal readonly double X = x, Y = y, W = w, H = h, Born = born;
    internal readonly Color Colour = colour;
    internal bool Grown;
    internal double Turn = double.NaN;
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

    /// <param name="closed">0 is a flower. At 1 its petals have filled the whole tile.</param>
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
        var colour = MapColors.Mix(one.Colour, sun, light);

        double wayX = sunny.X - one.X, wayY = sunny.Y - one.Y, far = Math.Max(1, Math.Sqrt(wayX * wayX + wayY * wayY));
        var lean = .8 * Math.Min(1, far / 120) * (1 - closed);
        var radius = Math.Min(one.W, one.H) * .94 * scale;
        var (sx, sy) = ((float)(wayX / far), (float)(wayY / far));
        var back = (float)(1 / Math.Cos(lean) - 1);
        var off = (float)(Math.Sin(lean) * radius * .2 * size);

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
                dots[line + x] = (int)((petal + middle) * 255) << 24 | (int)(colour.R * petal + seed.R * middle) << 16 | (int)(colour.G * petal + seed.G * middle) << 8 | (int)(colour.B * petal + seed.B * middle);
            }
        }
    }
}
