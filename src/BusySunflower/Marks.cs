using System.Windows;
using System.Windows.Media;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>How far a disk has been read, on its button: as many marks are coloured. It is the same with animation and without it.</summary>
internal sealed class Marks : FrameworkElement
{
    private readonly int count;
    private double? share;

    internal Marks(int count)
    {
        this.count = count;
        (Height, Margin, Visibility) = (7, new Thickness(0, 2, 0, 0), Visibility.Collapsed);
        BusyGarden.Wpf.Theme.Current!.Changed += InvalidateVisual; // The buttons live as long as the program.
    }

    /// <summary>Null when the disk is not being read: there are no marks then.</summary>
    internal double? Share
    {
        get => share;
        set
        {
            if (Lit(share) == Lit(value)) { share = value; return; }
            share = value;
            Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            InvalidateVisual();
        }
    }

    private int Lit(double? share) => share is { } at ? (int)(at * count) : -1;

    protected override void OnRender(DrawingContext canvas)
    {
        if (share == null) return;
        var (rest, on) = (Pen("Line"), Pen("Accent"));
        for (var i = 0; i < count; i++)
        {
            var x = 1.5 + i * (ActualWidth - 3) / (count - 1);
            canvas.DrawLine(i < Lit(share) ? on : rest, new(x, 1.5), new(x, ActualHeight - 1.5));
        }
    }

    private static Pen Pen(string colour) => new(SceneLayer.BrushFor(colour), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
}

/// <summary>What is inside a folder, by kinds: a thin line, its length is the weight.</summary>
internal sealed class KindLine : FrameworkElement
{
    private long[] sums = [];
    private long most;
    private MapColors? colours;

    internal KindLine() => Height = 5;

    internal void Show(long[] sums, long most, MapColors colours)
    {
        (this.sums, this.most, this.colours) = (sums, most, colours);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext canvas)
    {
        if (most <= 0 || colours == null) return;
        double x = 0;
        foreach (var (size, kind) in sums.Select((size, i) => (size, (FileKind)i)).Where(one => one.size > 0).OrderByDescending(one => one.size))
        {
            var width = ActualWidth * size / most;
            if (width > .5) canvas.DrawRoundedRectangle(colours.Brush(colours.Of(kind)), null, new(x, 0, Math.Max(.5, width - 1), ActualHeight), 1, 1);
            x += width;
        }
    }
}
