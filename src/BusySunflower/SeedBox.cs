using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;
using BusyGarden.Wpf.Pages;

namespace BusySunflower;

/// <summary>
/// A download: seeds grow along the spiral, as many as there is of the file. When it is all here, the flower is shaken, and the seeds fall
/// into the box and lie down in rows. Table UP in docs/motion.md.
/// </summary>
internal sealed class SeedBox : FrameworkElement
{
    private const int Count = 144, InRow = 24;
    private const double Radius = 92;
    private static readonly Point Middle = new(130, 100);
    private static readonly Rect Box = new(48, 250, 164, 46);
    private static readonly (double X, double Y, double Wait)[] Places = Lay();
    private double share, shown, gray, began, last;
    private DownloadState state = DownloadState.Running;
    private bool running;

    internal SeedBox()
    {
        (Width, Height) = (260, 306);
        IsVisibleChanged += (_, _) => Want();
        BusyGarden.Wpf.Theme.Current!.Changed += InvalidateVisual;
    }

    private static double Shake => Timings.Get("hero-run").Seconds;
    private static double Fall => Timings.Get("bud-open").Seconds;

    // The lower seeds fall first and take the lower rows. In a row they keep their order, so nobody crosses anybody.
    private static (double, double, double)[] Lay()
    {
        var places = new (double, double, double)[Count];
        var rows = Enumerable.Range(0, Count).OrderByDescending(k => Plants.Seed(k, Count).Y).Chunk(InRow).ToArray();
        for (var row = 0; row < rows.Length; row++)
        {
            var inOrder = rows[row].OrderBy(k => Plants.Seed(k, Count).X).ToArray();
            for (var i = 0; i < inOrder.Length; i++)
                places[inOrder[i]] = (Box.X + 9 + i * (Box.Width - 18) / (InRow - 1), Box.Bottom - 7 - row * 6, .3 + row * .12 + i * 7 % InRow / (double)InRow * .15);
        }
        return places;
    }

    internal void Tell(double? share, DownloadState state)
    {
        if (state == DownloadState.Done && this.state != DownloadState.Done) began = Animations.Now;
        (this.share, this.state) = (state == DownloadState.Done ? 1 : share ?? this.share, state);
        if (this.share < shown) shown = this.share; // Another download.
        InvalidateVisual();
        Want();
    }

    private bool Moving => IsVisible && Animations.Allowed && (Math.Abs(shown - share) > .001 || Math.Abs(gray - Pale) > .01 || state == DownloadState.Done && Animations.Now < began + Shake + Fall);
    private double Pale => state is DownloadState.Interrupted ? .8 : 0;

    private void Want()
    {
        if (Moving == running) return;
        running = !running;
        if (running) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, EventArgs e)
    {
        InvalidateVisual();
        Want();
    }

    /// <summary>For pictures: as it is when nothing is on the way, so many seconds after the end of the download.</summary>
    internal void Settle(double seconds) => (shown, gray, began, last) = (share, Pale, Animations.Now - seconds, Animations.Now);

    protected override void OnRender(DrawingContext canvas)
    {
        var now = Animations.Now;
        var soft = Animations.Allowed ? 1 - Math.Exp(-6 * Math.Clamp(now - last, 0, .1)) : 1;
        (shown, gray, last) = (RaySignShape.Mix(shown, share, soft), RaySignShape.Mix(gray, Pale, soft), now);
        if (!Animations.Allowed) shown = Math.Floor(share * 16) / 16;
        var done = state == DownloadState.Done;
        var t = !done ? 0 : Animations.Allowed ? now - began : double.MaxValue;
        var shake = done && t < Shake ? Math.Sin(t * 34) * Math.Sin(Math.PI * t / Shake) : 0;

        var colours = new PlantColors(SceneLayer.ColorFor("SignFirst"), SceneLayer.ColorFor("SignSecond"), SceneLayer.ColorFor("Hero"), MapColors.Named(BusyGarden.Wpf.Theme.Current!.Dark ? "Dark.Sun" : "Light.Sun"), SceneLayer.ColorFor("Muted"));
        canvas.PushClip(new RectangleGeometry(new(RenderSize)));
        Plants.Plant(canvas, new(Middle.X + shake * 2, Middle.Y), Radius, new(Seeds: false, Gray: gray, Wind: _ => shake * .05), colours, 1.6);
        canvas.DrawRectangle(SceneLayer.BrushFor("Surface"), null, Box); // The box stands before the stem.

        var (grown, step) = (shown * (Count + 5), .5 / Math.Sqrt(Count) * Radius);
        for (var k = 0; k < Count; k++)
        {
            var (x, y, _) = Plants.Seed(k, Count);
            var from = new Point(Middle.X + x * Radius + shake * 2, Middle.Y + y * Radius);
            var turn = Plants.SeedTurn(k);
            var size = RaySignShape.Smooth(Math.Clamp((grown - k) / 5, 0, 1));
            if (size < 1 || done) Plants.Dash(canvas, Pen(Color.FromArgb(0x47, colours.Seed.R, colours.Seed.G, colours.Seed.B), step * .22), from, turn, step * .12);
            if (size <= 0) continue;
            var place = Places[k];
            var fell = done ? Math.Clamp((t - place.Wait) / Math.Sqrt((place.Y - from.Y) / 420), 0, 1) : 0;
            var flat = turn - Math.Round(turn / Math.PI) * Math.PI;
            var colour = MapColors.Mix(MapColors.Mix(colours.Seed, colours.Sun, size < 1 ? 1 - size : 0), colours.Muted, gray);
            Plants.Dash(canvas, Pen(colour, RaySignShape.Mix(step * .66 * size, 2.7, fell)), new(RaySignShape.Mix(from.X, place.X, RaySignShape.Smooth(fell)), RaySignShape.Mix(from.Y, place.Y, fell * fell)),
                fell > 0 ? flat * (1 - fell) : turn, RaySignShape.Mix(step * .62 * size, 2, fell));
        }
        var wood = MapColors.Mix(colours.Second, colours.Muted, gray);
        foreach (var x in new[] { Box.X, Box.Right }) canvas.DrawLine(Pen(wood, 3.4), new(x, Box.Y - 2), new(x, Box.Bottom + 4));
        foreach (var down in new[] { 0, 4 }) canvas.DrawLine(Pen(wood, 1.8), new(Box.X + 7, Box.Bottom + down), new(Box.Right - 7, Box.Bottom + down));
        canvas.Pop();
    }

    private static Pen Pen(Color colour, double width) => new(new SolidColorBrush(colour), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
}
