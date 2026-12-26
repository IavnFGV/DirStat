using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;

namespace BusySunflower;

/// <summary>Colours of a sunflower that is drawn by the program itself.</summary>
/// <param name="Around">What is behind it: the dot of an alarm has a rim of this colour.</param>
internal sealed record PlantColors(Color First, Color Second, Color Seed, Color Sun, Color Muted, Color? Around = null);

/// <summary>How a sunflower stands. Fill is the share of its seeds, Mood 0 is fine and 1 is as low as it gets, Gray 1 has no colour.</summary>
internal readonly record struct PlantPose(double Fill = 1, double Mood = 0, double Yaw = 0, double Pitch = 0, double Gray = 0, bool Seeds = true, Func<double, double>? Wind = null);

/// <summary>
/// The whole plant with its stem, which the flower of the garden does not have: the fuller the disk, the lower the head. As everything
/// in the family it is made of lines. The same drawing as in docs/mockup.
/// </summary>
internal static class Plants
{
    private const double Golden = 2.399963229728653;

    private static double Mix(double a, double b, double p) => a + (b - a) * p;

    /// <summary>The place of a seed in units of the flower; the seeds are a little dome.</summary>
    internal static (double X, double Y, double Z) Seed(int k, int count)
    {
        var (r, a) = (.5 * Math.Sqrt((k + .5) / count), k * Golden);
        return (Math.Sin(a) * r, -Math.Cos(a) * r, .2 * (1 - 4 * r * r));
    }

    internal static double SeedTurn(int k) => k * Golden - Math.PI / 2;

    private static Point Turned((double X, double Y, double Z) p, PlantPose pose)
    {
        var pitch = pose.Pitch - .75 * pose.Mood;
        var (x, z) = (p.X * Math.Cos(pose.Yaw) + p.Z * Math.Sin(pose.Yaw), p.Z * Math.Cos(pose.Yaw) - p.X * Math.Sin(pose.Yaw));
        return new(x, p.Y * Math.Cos(pitch) - z * Math.Sin(pitch));
    }

    private static Color Petal(double angle, PlantColors colours, double gray) =>
        MapColors.Mix(MapColors.Mix(colours.First, colours.Second, .5 + .5 * Math.Sin(angle - .7)), colours.Muted, gray);

    private static Pen Pen(Color colour, double width)
    {
        var pen = new Pen(new SolidColorBrush(colour), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private static void Line(DrawingContext canvas, Pen pen, Point a, Point b, Point c)
    {
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(a, false, false);
            path.QuadraticBezierTo(b, c, true, false);
        }
        line.Freeze();
        canvas.DrawGeometry(null, pen, line);
    }

    /// <summary>A short line around a point.</summary>
    internal static void Dash(DrawingContext canvas, Pen pen, Point at, double angle, double half)
    {
        var along = new Vector(Math.Cos(angle), Math.Sin(angle)) * half;
        canvas.DrawLine(pen, at - along, at + along);
    }

    internal static void Head(DrawingContext canvas, Point middle, double radius, PlantPose pose, PlantColors colours)
    {
        var veins = radius < 34 ? 3 : radius < 90 ? 5 : 7;
        var width = Math.Max(.55, Math.Clamp((radius < 34 ? .16 : .125) / veins, radius < 34 ? .034 : .012, .07) * radius);
        Point Put(Point p) => new(middle.X + p.X * radius, middle.Y + p.Y * radius);
        Point Spot(double a, double r)
        {
            a = Math.IEEERemainder(a, Math.Tau);
            if (pose.Wind is { } wind) a += wind(a) * r;
            var q = r * (1 - .16 * pose.Mood * r);
            return Put(Turned((Math.Sin(a) * q, -Math.Cos(a) * q + pose.Mood * .96 * (r - .5) * (r - .5), -.12 * (r - .5)), pose));
        }
        void One(double a, double from, double to, double wide, int count)
        {
            var pen = Pen(Petal(a, colours, pose.Gray), width);
            for (var i = 0; i < count; i++)
            {
                var u = count > 1 ? 2d * i / (count - 1) - 1 : 0;
                var far = Math.Pow(Math.Abs(u), 1.5);
                Line(canvas, pen, Spot(a + u * wide * .66, from + .04 * far), Spot(a + u * wide * 1.25, Mix(from, to, .5)), Spot(a + u * wide * .62, to - .2 * far));
            }
        }
        var petals = radius < 34 ? 12 : 14;
        if (radius >= 34) for (var i = 0; i < petals; i++) One((i + .5) * Math.Tau / petals, .74, .92, 0, 1); // A ray of the petal behind.
        for (var i = 0; i < petals; i++) One(i * Math.Tau / petals, .59, 1, .78 * Math.PI / petals, veins);
        if (!pose.Seeds) return;

        var seeds = radius > 85 ? 89 : radius > 40 ? 55 : 34;
        var (on, step) = (pose.Fill * seeds, .5 / Math.Sqrt(seeds) * radius);
        var (pale, full) = (Pen(MapColors.Mix(colours.Around ?? System.Windows.Media.Colors.Transparent, colours.Seed, .2), step * .43), Pen(MapColors.Mix(colours.Seed, colours.Muted, pose.Gray), step * .62));
        for (var k = 0; k < seeds; k++) Dash(canvas, k < on ? full : pale, Put(Turned(Seed(k, seeds), pose)), SeedTurn(k), step * (k < on ? .6 : .48));
    }

    /// <summary>The flower with its stem and leaves.</summary>
    /// <param name="stem">Its length in radii of the flower.</param>
    /// <param name="sag">How far the head goes to the side when it hangs.</param>
    internal static void Plant(DrawingContext canvas, Point middle, double radius, PlantPose pose, PlantColors colours, double stem = 2, double sag = 1)
    {
        var mood = pose.Mood;
        var head = new Point(middle.X + mood * .55 * sag * radius, middle.Y + mood * .5 * sag * radius);
        var foot = new Point(middle.X, middle.Y + stem * radius);
        var top = new Point(head.X, head.Y + (.98 - .25 * mood) * radius);
        var bend = new Point(middle.X - mood * .5 * radius, Mix(foot.Y, top.Y, Mix(.5, 1.1, mood)));
        var green = MapColors.Mix(colours.Second, colours.Muted, pose.Gray);
        var pen = Pen(green, Math.Max(.55, radius * .02));
        var lines = radius < 30 ? 2 : 4;
        for (var i = 0; i < lines; i++)
        {
            var u = (2d * i / (lines - 1) - 1) * radius * .035;
            Line(canvas, pen, new(foot.X + u * 1.5, foot.Y), new(bend.X + u, bend.Y), new(top.X + u * .7, top.Y));
        }
        if (stem > 1.6)
            foreach (var side in new[] { -1, 1 })
            {
                var t = side < 0 ? .25 : .42;
                var from = new Point((1 - t) * (1 - t) * foot.X + 2 * t * (1 - t) * bend.X + t * t * top.X, (1 - t) * (1 - t) * foot.Y + 2 * t * (1 - t) * bend.Y + t * t * top.Y);
                Leaf(canvas, from, new(from.X + side * Math.Min(.62, (stem - 1.1) * .8) * radius, from.Y - (.24 - mood * .3) * radius), Pen(green, Math.Max(.55, radius * .024)), radius < 40 ? 3 : 5);
            }
        Head(canvas, head, radius, pose, colours);
    }

    private static void Leaf(DrawingContext canvas, Point from, Point to, Pen pen, int lines)
    {
        var along = to - from;
        Point At(double t, double u) => new(from.X + along.X * t - along.Y * u, from.Y + along.Y * t + along.X * u);
        for (var i = 0; i < lines; i++)
        {
            var u = 2d * i / (lines - 1) - 1;
            var far = Math.Pow(Math.Abs(u), 1.5);
            Line(canvas, pen, At(.1 + .1 * far, u * .1), At(.5, u * .42), At(1 - .24 * far, u * .12));
        }
    }

    internal static void Sun(DrawingContext canvas, Point middle, double radius, Color colour, double seconds, double opacity = 1)
    {
        if (opacity <= 0) return;
        canvas.PushOpacity(opacity);
        var light = new RadialGradientBrush(Color.FromArgb(0x55, colour.R, colour.G, colour.B), Color.FromArgb(0, colour.R, colour.G, colour.B));
        canvas.DrawEllipse(light, null, middle, radius * 3.2, radius * 3.2);
        var (inner, outer) = (Pen(colour, radius * .075), Pen(colour, radius * .085));
        var rays = radius > 14 ? 40 : 28;
        for (var i = 0; i < rays; i++)
        {
            var a = i * Math.Tau / rays + seconds * .15;
            var far = i % 2 == 1;
            var way = new Vector(Math.Sin(a), -Math.Cos(a)) * radius;
            canvas.DrawLine(far ? outer : inner, middle + way * (far ? 1.16 : .26 + .07 * (i % 4)), middle + way * (far ? 1.7 + .22 * Math.Sin(seconds * 2.2 + i * 1.7) : .98));
        }
        canvas.Pop();
    }

    /// <summary>A picture of a given size, from the icon near the clock to a sign: small ones have fewer and thicker lines.</summary>
    internal static void Sign(DrawingContext canvas, double size, PlantPose pose, PlantColors colours, Color? alarm = null)
    {
        var mood = pose.Mood;
        if (size > 30) Plant(canvas, new(size * (.5 - .1 * mood), size * .42), size * .4, pose, colours, 1.42, .45);
        else
        {
            var (radius, x, y) = (size * .43, size * .5, size * (.46 + .1 * mood));
            var petals = size < 20 ? 8 : 12;
            Line(canvas, Pen(colours.Second, size * .075), new(x - mood * size * .3, size * .97), new(x - mood * size * .34, size * (.9 - .5 * mood)), new(x, y + (mood > 0 ? -.1 : .5) * radius));
            for (var i = 0; i < petals; i++)
            {
                var a = (i + .5) * Math.Tau / petals;
                Point At(double r) => new(x + Math.Sin(a) * r * radius * (1 - .12 * mood), y - Math.Cos(a) * r * radius * (1 - .3 * mood) + mood * r * r * radius * .28);
                Line(canvas, Pen(Petal(a, colours, pose.Gray), size * (size < 20 ? .13 : .085)), At(.66), At(.8), At(.98));
            }
            canvas.DrawEllipse(new SolidColorBrush(colours.Seed), null, new(x, y + mood * radius * .12), radius * Mix(.24, .5, pose.Fill), radius * Mix(.24, .5, pose.Fill));
        }
        if (alarm is not { } red) return;
        var spot = new Point(size * .83, size * .2);
        if (colours.Around is { } around) canvas.DrawEllipse(new SolidColorBrush(around), null, spot, size * .2, size * .2);
        canvas.DrawEllipse(new SolidColorBrush(red), null, spot, size * .15, size * .15);
    }
}
