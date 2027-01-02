using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BusyGarden.Motion;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>A small picture that moves now and then. It has its own slow clock, and the clock stands whenever nothing moves or nobody can see it.</summary>
internal abstract class Lively : FrameworkElement
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(.045), Calm = TimeSpan.FromSeconds(.09);
    private readonly DispatcherTimer clock = new(DispatcherPriority.Background) { Interval = Quick };
    private readonly VisualCollection layers;
    private double last, looked;

    protected Lively(params DrawingVisual[] pictures)
    {
        layers = new(this);
        foreach (var one in pictures) layers.Add(one);
        Colours = new(Theme.Current?.Dark == true);
        clock.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => Wake();
        SizeChanged += (_, _) => Redraw();
        Unloaded += (_, _) => clock.Stop();
    }

    protected MapColors Colours { get; private set; }
    internal long Frames { get; private set; }
    internal bool Runs => clock.IsEnabled;
    /// <summary>The user wants motion, and it is not too dear here.</summary>
    protected static bool Allowed => Animations.Allowed && DrawingCost.Saving != Saving.Still;
    /// <summary>A slow motion needs fewer pictures.</summary>
    protected bool Slow { set { var next = value ? Calm : Quick; if (clock.Interval != next) clock.Interval = next; } }
    /// <summary>It is worth a small motion too: this is the window the user is in.</summary>
    protected bool Watched => Window.GetWindow(this)?.IsActive == true;

    protected override int VisualChildrenCount => layers.Count;
    protected override Visual GetVisualChild(int index) => layers[index];

    /// <returns>False when everything has come to rest.</returns>
    protected abstract bool Step(double now, double passed);
    protected abstract void Draw();

    /// <summary>Another theme or size: everything anew.</summary>
    internal void Redraw()
    {
        Colours = new(Theme.Current?.Dark == true);
        if (ActualWidth < 1 || ActualHeight < 1) return;
        Draw();
        Wake();
    }

    internal void Wake()
    {
        if (!IsVisible || !Allowed || ActualWidth < 1 || Window.GetWindow(this)?.WindowState == WindowState.Minimized) { clock.Stop(); return; }
        if (clock.IsEnabled || Covering.Hidden(this)) return; // What goes on is told every two seconds, so it is asked again soon.
        last = looked = Animations.Now;
        Slow = false;
        clock.Start();
    }

    private void Tick()
    {
        if (!Allowed || Window.GetWindow(this)?.WindowState == WindowState.Minimized) { clock.Stop(); return; }
        var now = Animations.Now;
        if (now - looked > 1)
        {
            looked = now;
            if (Covering.Hidden(this)) { clock.Stop(); return; }
            DrawingCost.Look(this, now);
        }
        var passed = Math.Min(.1, now - last);
        last = now;
        Frames++;
        if (!Step(now, passed)) clock.Stop();
    }

    protected static double Mix(double a, double b, double p) => a + (b - a) * p;
    protected static double Smooth(double p) => RaySignShape.Smooth(Math.Clamp(p, 0, 1));

    // In steps, so that there are few different pens.
    protected Pen Ink(Color colour, double width, double seen = 1) => Colours.Pen(Color.FromArgb((byte)(Math.Round(Math.Clamp(seen, 0, 1) * 16) / 16 * 255), colour.R, colour.G, colour.B), width);
}

/// <summary>
/// The sunflower that lives what happens on the disk. Its basket is the disk, its seeds are the taken space. While something is written, the
/// sun shines on it and seeds come up; what is deleted falls out. At rest it sways a little, and the mouse is a wind for it.
/// </summary>
internal sealed class LiveFlower : Lively
{
    private const double Grow = 1.3, Ripe = .8, Empty = 2.2, Fall = 1, Lie = 1.8;
    private readonly DrawingVisual ground, sky, plant, basket, falling;
    private readonly RotateTransform lean = new();
    private readonly Random random = new();
    private readonly List<(double Since, int Seed, double Aside, double Turn)> fallen = [];
    private (double Since, bool Up)[] seeds = [];
    private double power, sun, angle, speed, next, mouse = double.NaN, filled = .6, sunDrawn = -1;
    private bool up, basketDrawn;

    internal LiveFlower() : this(new(), new(), new(), new(), new()) { }

    private LiveFlower(DrawingVisual ground, DrawingVisual sky, DrawingVisual plant, DrawingVisual basket, DrawingVisual falling) : base(ground, sky, plant, basket, falling)
    {
        (this.ground, this.sky, this.plant, this.basket, this.falling) = (ground, sky, plant, basket, falling);
        plant.Transform = basket.Transform = lean;
    }

    /// <summary>A bigger one lives beside it: this one only answers the mouse.</summary>
    internal bool Aside { get; set; }

    /// <summary>For the tests.</summary>
    internal double Angle => angle;
    internal int Falling => fallen.Count;
    internal int Growing => seeds.Count(one => one is { Since: > 0, Up: true });

    private bool Small => ActualHeight < 80;
    private double Radius => Math.Min(36, ActualHeight * .28);
    private Point Head => new(ActualWidth / 2 + (Small ? 4 : 12), Radius * 1.35);
    private double Ground => ActualHeight - (Small ? 4 : 7);
    private int Seeds => Small ? 13 : 55;
    private double Unit => .5 / Math.Sqrt(Seeds) * Radius;

    /// <param name="rate">Bytes a minute, 0 when it is quiet.</param>
    /// <param name="full">The taken share of the disk.</param>
    internal void Tell(double rate, double full)
    {
        (up, power) = (rate > 0, rate == 0 ? 0 : Math.Clamp(Math.Log10(Math.Abs(rate) / (1 << 20) + 1) / 3.2, .2, 1));
        if (Math.Abs(filled - full) > .004) (filled, basketDrawn) = (full, false);
        if (!Allowed)
        {
            // It may have been stopped in the middle of a motion.
            if (sun > 0 || angle != 0 || fallen.Count > 0 || seeds.Any(one => one.Since > 0))
            {
                Array.Clear(seeds);
                fallen.Clear();
                lean.Angle = sun = angle = speed = 0;
                Redraw();
            }
            if (!basketDrawn) Basket(0);
            return;
        }
        Wake();
    }

    protected override void OnRender(DrawingContext canvas) => canvas.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // The wind is felt between the lines too.

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this).X;
        if (!double.IsNaN(mouse)) Blow(at - mouse);
        mouse = at;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        mouse = double.NaN;
    }

    /// <summary>The mouse has gone by so far: the flower bends after it and swings back.</summary>
    internal void Blow(double way)
    {
        if (!Allowed) return;
        Slow = false;
        speed = Math.Clamp(speed + way * (Small ? .05 : .025), -1.6, 1.6);
        Wake();
    }

    private (Point At, double Turn) Place(int seed)
    {
        var (x, y, _) = Plants.Seed(seed, Seeds);
        return (new(Head.X + x * Radius, Head.Y + y * Radius), Plants.SeedTurn(seed));
    }

    protected override void Draw()
    {
        (lean.CenterX, lean.CenterY) = (Head.X, Ground);
        if (seeds.Length != Seeds) { seeds = new (double, bool)[Seeds]; fallen.Clear(); }
        using (var canvas = ground.RenderOpen())
        {
            var (half, step) = Small ? (20, 5) : (58, 8);
            for (var (x, i) = (Head.X - half, 0); x <= Head.X + half; x += step, i++) Plants.Dash(canvas, Ink(Colours.Muted, 1.4), new(x, Ground + i % 2 * 2), i * 1.9, 1.1);
        }
        using (var canvas = plant.RenderOpen())
            Plants.Plant(canvas, Head, Radius, new(Seeds: false), Mood.Colours(), (Ground - Head.Y) / Radius);
        // It is drawn once, and then only turned.
        plant.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).PixelsPerDip * 1.5);
        (sunDrawn, basketDrawn) = (-1, false);
        Sun(Animations.Now);
        Basket(Animations.Now);
        using (falling.RenderOpen()) { }
    }

    protected override bool Step(double now, double passed)
    {
        if (power > 0 && now >= next) Seed(now);
        sun += ((up && power > 0 ? 1 : 0) - sun) * Math.Min(1, passed * 3);
        if (sun < .01) sun = 0;

        // A spring: a little wind of its own, leaves that shake while seeds fall, and what the mouse has blown.
        var calm = power > 0 || Watched && !Aside;
        var wind = (calm ? .022 * Math.Sin(now * 1.1) + .012 * Math.Sin(now * 1.9 + 1) : 0) - sun * .04 + (!up && power > 0 ? .02 * power * Math.Sin(now * 11) : 0);
        speed += (22 * (wind - angle) - 2.4 * speed) * passed;
        angle = Math.Clamp(angle + speed * passed, -.35, .35);
        lean.Angle = angle * 180 / Math.PI;

        Sun(now);
        var alive = false;
        for (var i = 0; i < seeds.Length; i++)
            if (seeds[i].Since > 0)
            {
                if (now - seeds[i].Since > (seeds[i].Up ? Grow + Ripe : Empty + 1)) seeds[i] = default;
                (alive, basketDrawn) = (true, false);
            }
        if (!basketDrawn) Basket(now);
        if (fallen.Count > 0) Fallen(now);
        Slow = power == 0 && !alive && fallen.Count == 0 && sun == 0 && Math.Abs(speed) < .06;
        if (power > 0 || calm || alive || fallen.Count > 0 || sun > 0 || Math.Abs(angle) > .002 || Math.Abs(speed) > .004) return true;
        lean.Angle = angle = speed = 0;
        return false;
    }

    private void Seed(double now)
    {
        next = now + 1 / (1.5 + power * 5);
        var free = Enumerable.Range(0, Held).Where(i => seeds[i].Since == 0).ToArray();
        if (free.Length == 0) return;
        var one = free[random.Next(free.Length)];
        seeds[one] = (now, up);
        if (!up) fallen.Add((now, one, random.NextDouble() * 2 - 1, random.NextDouble() * 4));
    }

    private int Held => Math.Min(seeds.Length, (int)Math.Round(seeds.Length * Math.Clamp(filled, .1, 1)));

    private void Basket(double now)
    {
        basketDrawn = true;
        if (ActualHeight < 1) return;
        using var canvas = basket.RenderOpen();
        for (var i = 0; i < Held; i++)
        {
            var (size, colour, age) = (1d, Colours.Seed, now - seeds[i].Since);
            if (seeds[i] is { Since: > 0, Up: true }) (size, colour) = (Smooth(age / Grow), MapColors.Mix(Colours.Sun, Colours.Seed, Math.Round(Math.Clamp((age - Grow) / Ripe, 0, 1) * 8) / 8));
            else if (seeds[i].Since > 0) size = Smooth(age - Empty); // Its place is empty for a while.
            if (size < .05) continue;
            var (at, turn) = Place(i);
            Plants.Dash(canvas, Ink(colour, Math.Max(.5, Unit * .62 * size)), at, turn, Unit * .6 * size);
        }
    }

    private void Fallen(double now)
    {
        fallen.RemoveAll(one => now - one.Since > Fall + Lie);
        using var canvas = falling.RenderOpen();
        foreach (var (since, seed, aside, turn) in fallen)
        {
            var p = (now - since) / Fall;
            var way = Math.Min(1, p);
            var (from, angle) = Place(seed);
            var at = new Point(from.X + aside * Radius * .45 * way, Mix(from.Y, Ground - 1, way * way));
            Plants.Dash(canvas, Ink(Colours.Seed, Math.Max(.75, Unit * .6), p < 1 ? 1 : 1 - (now - since - Fall) / Lie), at, angle + turn * way * .6, Unit * .55);
        }
    }

    private void Sun(double now)
    {
        if (sun == 0 && sunDrawn == 0) return; // It only shines: nothing to draw again.
        sunDrawn = sun;
        using var canvas = sky.RenderOpen();
        var (at, radius, thin) = (Small ? new Point(7, 7) : new Point(20, 17), Small ? 2.6 : 6, Small ? 1 : 1.5);
        canvas.DrawEllipse(Ink(Colours.Sun, 1, .6 + .4 * sun).Brush, null, at, radius, radius);
        for (var i = 0; i < 9; i++)
        {
            var a = i * Math.Tau / 9;
            Plants.Dash(canvas, Ink(Colours.Sun, thin, .6 + .4 * sun), at + new Vector(Math.Cos(a), Math.Sin(a)) * radius * (1.75 + .2 * sun), a, radius * (.2 + .14 * sun));
        }
        if (sun == 0) return;
        var way = Head - at;
        var (from, to) = (radius * 3, way.Length - Radius * 1.02);
        if (to <= from) return;
        way.Normalize();
        var (side, turn, rows) = (new Vector(-way.Y, way.X), Math.Atan2(way.Y, way.X), Small ? 1 : 3);
        for (var line = -1; line <= 1; line++)
            for (var k = 0; k < rows; k++)
            {
                var p = (now * .55 + (double)k / rows + line * .13 + 1) % 1;
                Plants.Dash(canvas, Ink(Colours.Sun, thin, sun * .6 * Math.Sin(Math.PI * p)), at + way * Mix(from, to, p) + side * line * Mix(radius * .8, Radius * .55, p), turn, Small ? 1.5 : 3.5);
            }
    }
}

/// <summary>
/// The chart that lives: every column is a minute or a few. Above the ground grow its seeds, what has been written; below it, under the same
/// minute, stands the oil of those that fell, what has been deleted. Both have one measure and go to the left together.
/// </summary>
internal sealed class Oil : Lively
{
    /// <summary>Less than this is a drop, more is a bottle. It does not depend on the measure: a bottle never becomes a drop again.</summary>
    private const double Little = 10 << 20;
    private const double Wide = 12, High = 36;
    private static readonly int[] Steps = [1, 2, 3, 5, 10, 20, 30, 50, 100, 200, 300, 500];
    private readonly DrawingVisual still, last;
    private ChangePast? past;
    private double poured;
    private bool pours;

    internal Oil() : this(new(), new()) { }
    private Oil(DrawingVisual still, DrawingVisual last) : base(still, last) => (this.still, this.last) = (still, last);

    /// <summary>Where the ground is.</summary>
    internal double Zero => Math.Round(ActualHeight * .52);

    /// <summary>Bytes in one bottle: a round number, so the picture changes its measure seldom.</summary>
    internal long Bottle { get; private set; }

    /// <summary>10, 20, 30, 50, 100, 200, 300 or 500 MB, then the same in gigabytes: the highest column takes no more than one of them.</summary>
    internal static long Fit(long most)
    {
        for (var unit = 10L << 20; ; unit = unit == 10L << 20 ? 1L << 30 : unit << 10)
            foreach (var step in Steps)
                if (unit * step >= most && unit * step < 1L << (unit == 10L << 20 ? 30 : 62)) return unit * step;
    }

    /// <summary>What stands under a column: nothing, a drop or a bottle. The measure may change, but a bottle stays one.</summary>
    internal static int Shape(double bytes) => bytes < 1 << 20 ? 0 : bytes < Little ? 1 : 2;

    /// <summary>How full the bottle under a column is.</summary>
    internal double Bottles(int column) => past == null ? 0 : (column == past.Down.Length - 1 ? poured : past.Down[column]) / Bottle;

    /// <param name="pours">Something is being deleted now.</param>
    internal void Tell(ChangePast past, bool pours)
    {
        var same = ReferenceEquals(this.past, past);
        if (this.past?.Down.Length != past.Down.Length || past.Down[^1] < poured || !Allowed) poured = past.Down[^1];
        (this.past, this.pours, Bottle) = (past, pours, Fit(Math.Max(past.Up.Max(), past.Down.Max())));
        if (!same) Draw();
        Wake();
    }

    protected override bool Step(double now, double passed)
    {
        if (past == null) return false;
        double goal = past.Down[^1];
        poured += (goal - poured) * Math.Min(1, passed * 4);
        var rest = Math.Abs(goal - poured) < Bottle / 500d;
        if (rest) poured = goal;
        Last(now);
        return !rest || pours;
    }

    private double Column => ActualWidth / past!.Up.Length;

    protected override void Draw()
    {
        if (ActualWidth < 1 || past == null) return;
        Last(Animations.Now);
        using var canvas = still.RenderOpen();
        canvas.DrawRectangle(Ink(Colours.Muted, 1, .5).Brush, null, new(past.Known * Column, Zero, Math.Max(0, ActualWidth - past.Known * Column), 1));
        var all = new StreamGeometry();
        using (var path = all.Open())
            for (var i = 0; i < past.Up.Length; i++)
            {
                if (past.Up[i] < 1 << 20) continue;
                var many = Math.Max(1, (int)Math.Round((double)past.Up[i] / Bottle * (Zero - 6) / 4 * 3));
                for (var k = 0; k < many; k++)
                {
                    var (row, turn) = (k / 3, 1.2 + k * .618 % 1 * .8);
                    var (at, along) = (new Point((i + .5) * Column + (k % 3 - 1) * 3.6 + (row % 2 == 0 ? -.8 : .8), Zero - 3.5 - row * 4), new Vector(Math.Cos(turn), Math.Sin(turn)) * .8);
                    path.BeginFigure(at - along, false, false);
                    path.LineTo(at + along, true, false);
                }
            }
        all.Freeze();
        canvas.DrawGeometry(null, Ink(Colours.Came, 2), all);
        for (var i = 0; i < past.Down.Length - 1; i++) Under(canvas, i, null);
    }

    private void Last(double now)
    {
        using var canvas = last.RenderOpen();
        if (past != null && ActualWidth >= 1) Under(canvas, past.Down.Length - 1, pours && Allowed ? now : null);
    }

    /// <param name="now">Oil drips into the bottle; null when it does not.</param>
    private void Under(DrawingContext canvas, int column, double? now)
    {
        var (x, full, ink) = ((column + .5) * Column, Bottles(column), Ink(Colours.Gone, 1).Brush);
        var bytes = full * Bottle;
        if (Shape(bytes) == 0) return;
        if (Shape(bytes) == 1)
        {
            var size = .5 + .5 * Math.Sqrt(bytes / Little);
            canvas.DrawEllipse(ink, null, new(x, Zero + 7), 2 * size, 3 * size);
            return;
        }
        // They are all of one size. Only in a window that has no place for them all of them are smaller.
        var fit = Math.Min(1, Math.Min(Column / (Wide + .5), (ActualHeight - Zero - 4) / High));
        var (wide, high, top) = (Wide * fit, High * fit, Zero + 3);
        var ground = top + high;
        var (glass, oil) = (Glass(x, wide, top, ground), ground - high * .86 * Math.Clamp(full, .12, 1));
        canvas.PushClip(glass);
        canvas.DrawRectangle(ink, null, new(x - wide, oil, 2 * wide, high));
        canvas.Pop();
        canvas.DrawGeometry(null, Ink(Colours.Muted, 1), glass);
        canvas.DrawRectangle(Ink(Colours.Muted, 1).Brush, null, new(x - wide * .23, top, wide * .46, high * .075));
        if (now is not { } time) return;
        var p = time * 1.5 % 1;
        canvas.DrawEllipse(ink, null, new(x, Mix(top + 4, oil, p * p)), 1.2, 2);
    }

    /// <summary>A litre of sunflower oil: a short neck under the cap, round shoulders, a waist for the hand. Three times as high as it is wide.</summary>
    private static StreamGeometry Glass(double x, double wide, double top, double ground)
    {
        var (high, neck, half, waist) = (ground - top, wide * .17, wide / 2, wide * .4);
        Point At(double side, double down) => new(x + side, top + high * down);
        var glass = new StreamGeometry();
        using (var path = glass.Open())
        {
            path.BeginFigure(At(-neck, .07), true, false);
            path.LineTo(At(-neck, .11), true, true);
            path.BezierTo(At(-neck, .18), At(-half, .19), At(-half, .3), true, true);
            path.LineTo(At(-half, .44), true, true);
            path.BezierTo(At(-half, .5), At(-waist, .49), At(-waist, .55), true, true);
            path.BezierTo(At(-waist, .61), At(-half, .6), At(-half, .66), true, true);
            path.LineTo(At(-half, .95), true, true);
            path.QuadraticBezierTo(At(-half, 1), new(x - half + 1.5, ground), true, true);
            path.LineTo(new(x + half - 1.5, ground), true, true);
            path.QuadraticBezierTo(At(half, 1), At(half, .95), true, true);
            path.LineTo(At(half, .66), true, true);
            path.BezierTo(At(half, .6), At(waist, .61), At(waist, .55), true, true);
            path.BezierTo(At(waist, .49), At(half, .5), At(half, .44), true, true);
            path.LineTo(At(half, .3), true, true);
            path.BezierTo(At(half, .19), At(neck, .18), At(neck, .11), true, true);
            path.LineTo(At(neck, .07), true, true);
        }
        glass.Freeze();
        return glass;
    }
}
