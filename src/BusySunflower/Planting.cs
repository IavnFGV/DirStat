using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Wpf;

namespace BusySunflower;

/// <summary>
/// An update is being installed: a sunflower grows out of a seed in the ground. Everything grows in its own place and stays there: the stem, the leaves,
/// the seeds from the rim to the middle, the petals one after another. Table IN in docs/motion.md, the same drawing as in docs/mockup/install.html.
/// </summary>
internal static class Planting
{
    private const double Side = 144, X = 72, Ground = 132, Radius = 41, Top = 45;
    private const int Petals = 14, Veins = 5, Seeds = 55, Soil = 17, Planted = 8;

    internal static InstallMovie Movie => new((canvas, box, share) => Draw(canvas, box, share, null)) { Ready = (canvas, box, moment) => Draw(canvas, box, 1, moment) };

    private static double Mix(double a, double b, double p) => a + (b - a) * p;
    private static double Grown(double share, double from, double time) => RaySignShape.Smooth(Math.Clamp((share - from) / time, 0, 1));

    /// <param name="share">How much is installed, from 0 to 1.</param>
    /// <param name="moment">All is installed and the program is opening: a round from 0 to 1, it begins and ends at rest.</param>
    internal static void Draw(DrawingContext canvas, Rect box, double share, double? moment)
    {
        var (first, second, seed, muted) = (SceneLayer.ColorFor("SignFirst"), SceneLayer.ColorFor("SignSecond"), SceneLayer.ColorFor("Hero"), SceneLayer.ColorFor("Muted"));
        var sun = MapColors.Named(Theme.Current!.Dark ? "Dark.Sun" : "Light.Sun");
        canvas.PushTransform(new TranslateTransform(box.X, box.Y));
        canvas.PushTransform(new ScaleTransform(box.Width / Side, box.Height / Side));

        // The row of seeds in the ground; the planted one is bright until it has become a flower.
        for (var i = 0; i < Soil; i++)
            Plants.Dash(canvas, Pen(i == Planted ? MapColors.Mix(sun, seed, share) : MapColors.Mix(seed, muted, .45), 2.6), new(12 + i * 7.5, 134 + i % 2 * 3), i * 1.9, 1.7);

        var stem = Grown(share, 0, .28);
        if (stem > 0)
            foreach (var u in new[] { -1, -1 / 3d, 1 / 3d, 1 })
                Curve(canvas, Pen(second, .9), new(X + u * Radius * .0525, Ground), new(X + u * Radius * .035, (Ground + Top) / 2), new(X + u * Radius * .0245, Top + Radius * .5), stem);
        foreach (var side in new[] { -1, 1 })
        {
            var grown = Grown(share, side < 0 ? .14 : .2, .16);
            if (grown <= 0) continue;
            var (y, along) = (Mix(Ground, Top + Radius, side < 0 ? .3 : .52), new Vector(side * Radius * .72, -Radius * .26));
            Point At(double t, double u) => new(X + along.X * t - along.Y * u, y + along.Y * t + along.X * u);
            for (var i = 0; i < Veins; i++)
            {
                var (u, far) = Vein(i);
                Curve(canvas, Pen(second, Radius * .026), At(.1 + .1 * far, u * .1), At(.5, u * .42), At(1 - .24 * far, u * .12), grown);
            }
        }

        // The wind: nothing at the beginning and at the end of a round.
        var wave = moment is { } now ? Math.Sin(Math.Tau * now) : 0;
        Point Spot(double a, double r)
        {
            a += .05 * wave * r * (1 + Math.Sin(a * 2));
            return new(X + Math.Sin(a) * r * Radius, Top - Math.Cos(a) * r * Radius);
        }
        const double wide = .78 * Math.PI / Petals;
        for (var i = 0; i < Petals; i++)
        {
            var (a, grown) = (i * Math.Tau / Petals, Grown(share, .3 + .6 * i / Petals, .1));
            if (grown <= 0) continue;
            var pen = Pen(MapColors.Mix(first, second, .5 + .5 * Math.Sin(a - .7)), Radius * .025);
            for (var j = 0; j < Veins; j++)
            {
                var (u, far) = Vein(j);
                Curve(canvas, pen, Spot(a + u * wide * .66, .59 + .04 * far), Spot(a + u * wide * 1.25, .8), Spot(a + u * wide * .62, 1 - .2 * far), grown);
            }
            var behind = a + Math.PI / Petals; // A ray of the petal behind.
            Curve(canvas, pen, Spot(behind, .74), Spot(behind, .83), Spot(behind, .92), grown);
        }
        var step = .5 / Math.Sqrt(Seeds) * Radius;
        for (var i = 0; i < Seeds; i++)
        {
            var rim = 1 - Math.Sqrt((i + .5) / Seeds); // 0 at the rim.
            var grown = Grown(share, .26 + .3 * rim, .12);
            if (grown <= 0) continue;
            // Light goes over the seeds from the rim to the middle.
            var light = moment is { } at ? Math.Exp(-Math.Pow((at * 1.6 - .3 - rim) / .16, 2)) * Math.Sin(Math.PI * at) : 0;
            var (x, y, _) = Plants.Seed(i, Seeds);
            Plants.Dash(canvas, Pen(MapColors.Mix(seed, sun, light), step * .62 * grown), new(X + x * Radius, Top + y * Radius), Plants.SeedTurn(i), step * .6 * grown);
        }
        canvas.Pop();
        canvas.Pop();
    }

    private static (double U, double Far) Vein(int i)
    {
        var u = 2d * i / (Veins - 1) - 1;
        return (u, Math.Pow(Math.Abs(u), 1.5));
    }

    /// <summary>The first part of a curve: what has grown of it stays where it is.</summary>
    private static void Curve(DrawingContext canvas, Pen pen, Point a, Point b, Point c, double part = 1)
    {
        Point Between(Point p, Point q) => p + (q - p) * part;
        var (ab, bc) = (Between(a, b), Between(b, c));
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(a, false, false);
            path.QuadraticBezierTo(ab, Between(ab, bc), true, false);
        }
        line.Freeze();
        canvas.DrawGeometry(null, pen, line);
    }

    private static Pen Pen(Color colour, double width)
    {
        var pen = new Pen(new SolidColorBrush(colour), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }
}
