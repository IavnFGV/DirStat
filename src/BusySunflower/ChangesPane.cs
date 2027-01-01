using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>What has changed on the disk: the sunflower, its seeds and oil or the plain chart, three numbers and the folders. Nothing is read from the disk for it.</summary>
internal sealed class ChangesPane : Grid
{
    /// <summary>Less than this in a minute is the usual life of Windows, not news.</summary>
    internal const double Quiet = 5 << 20;

    private readonly LiveFlower flower = new();
    private readonly Oil oil = new();
    private readonly ChangeChart chart = new();
    private readonly TextBlock speed = Words("NoteText"), came = Words("BodyText"), sum = Words("BodyText"), went = Words("BodyText"), none = Words("NoteText");
    private readonly Canvas sums = new() { Margin = new Thickness(10, 0, 0, 0) };
    private readonly StackPanel rows = new();
    private readonly List<FolderRow> lines = [];
    private readonly Grid left;
    private ChangePast? past;

    internal ChangesPane()
    {
        Margin = new Thickness(12, 0, 4, 4);
        foreach (var width in new[] { new GridLength(160), new GridLength(4, GridUnitType.Star), new GridLength(104), new GridLength(4, GridUnitType.Star) }) ColumnDefinitions.Add(new() { Width = width });
        DockPanel.SetDock(speed, Dock.Bottom);
        speed.HorizontalAlignment = HorizontalAlignment.Center;
        left = new Grid { Children = { new DockPanel { Children = { speed, flower } } } };
        var middle = new Grid { Children = { oil, chart } };
        sum.FontWeight = FontWeights.SemiBold;
        foreach (var one in new[] { came, sum, went }) sums.Children.Add(one);
        Canvas.SetTop(came, 0);
        Canvas.SetBottom(went, 0);
        none.TextWrapping = TextWrapping.Wrap;
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { none, rows } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        foreach (var (part, column) in new (UIElement, int)[] { (left, 0), (middle, 1), (sums, 2), (scroll, 3) })
        {
            SetColumn(part, column);
            Children.Add(part);
        }
        SizeChanged += (_, _) => Put();
        Paint();
    }

    /// <summary>A folder of the list: the user wants to open it, or only looks at it (null: no more).</summary>
    internal event Action<string>? Asked;
    internal event Action<string?>? Pointed;

    internal LiveFlower Flower => flower;
    internal Oil Bottles => oil;
    internal IReadOnlyList<string> Folders => [.. lines.Where(line => line.Visibility == Visibility.Visible).Select(line => line.Path ?? "")];

    internal void Paint()
    {
        var colours = new MapColors(Theme.Current?.Dark == true);
        came.Foreground = colours.Brush(colours.Came);
        went.Foreground = colours.Brush(colours.GoneInk);
        flower.Redraw();
        oil.Redraw();
        chart.Paint(colours);
        foreach (var line in lines) line.Paint(colours);
    }

    internal void Reword()
    {
        AutomationProperties.SetName(rows, Speech.Text("changes.list"));
        if (past != null) Say(past);
    }

    internal static string Signed(double bytes) => (bytes < 0 ? "−" : "+") + Units.Bytes(Math.Abs(bytes));

    /// <param name="seen">The disk tells which folders change.</param>
    internal void Tell(ChangePast past, double rate, double full, bool seen)
    {
        this.past = past;
        var moves = Animations.Allowed;
        if (Math.Abs(rate) < Quiet) rate = 0;
        (left.Visibility, oil.Visibility, chart.Visibility) = moves ? (Visibility.Visible, Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible);
        ColumnDefinitions[0].Width = new(moves ? 160 : 0);
        speed.Text = rate == 0 ? Speech.Text("changes.quiet") : Speech.Text("changes.rate", Signed(rate));
        if (moves)
        {
            flower.Tell(rate, full);
            oil.Tell(past, rate < 0);
            oil.ToolTip = Speech.Text("changes.bottle", Units.Bytes(oil.Bottle));
        }
        else chart.Show(past);
        none.Text = Speech.Text(seen ? "changes.none" : "changes.no-folders");
        Say(past);
        Put();
        List(past);
    }

    private void Say(ChangePast past)
    {
        (came.Text, sum.Text, went.Text) = ("+" + Units.Bytes(past.Grown), Signed(past.Sum), "−" + Units.Bytes(past.Fallen));
        var all = Speech.Text("changes.sum", Units.Bytes(past.Grown), Units.Bytes(past.Fallen), Signed(past.Sum));
        foreach (var picture in new FrameworkElement[] { oil, chart }) AutomationProperties.SetName(picture, all);
    }

    // The sum stands at the ground of the chart, between what is above it and what is below.
    private void Put()
    {
        var high = sums.ActualHeight;
        if (high < 1) return;
        var line = came.ActualHeight > 0 ? came.ActualHeight : 20;
        Canvas.SetTop(sum, Math.Clamp((chart.IsVisible ? chart.Zero : oil.Zero) - line / 2, line, Math.Max(line, high - 2 * line)));
    }

    private void List(ChangePast past)
    {
        var all = past.Folders.Select(one => (Path: (string?)one.Path, one.Bytes)).ToList();
        if (Math.Abs(past.Rest) >= 1 << 20) all.Add((null, past.Rest));
        none.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Under the mouse the lines stay where they are, only their numbers change.
        if (rows.IsMouseOver || rows.IsKeyboardFocusWithin)
        {
            var now = all.ToDictionary(one => one.Path ?? "", one => one.Bytes, StringComparer.OrdinalIgnoreCase);
            var held = lines.Where(line => line.Visibility == Visibility.Visible).ToList();
            if (held.Count > 0) all = [.. held.Select(line => (line.Path, now.GetValueOrDefault(line.Path ?? "", line.Bytes)))];
        }
        var most = all.Count == 0 ? 1 : all.Max(one => Math.Abs(one.Bytes));
        while (lines.Count < all.Count)
        {
            var line = new FolderRow(new(Theme.Current?.Dark == true));
            line.Click += (_, _) => { if (line.Path is { } path) Asked?.Invoke(path); };
            line.MouseEnter += (_, _) => Pointed?.Invoke(line.Path);
            line.MouseLeave += (_, _) => Pointed?.Invoke(null);
            line.GotKeyboardFocus += (_, _) => Pointed?.Invoke(line.Path);
            line.LostKeyboardFocus += (_, _) => Pointed?.Invoke(null);
            lines.Add(line);
            rows.Children.Add(line);
        }
        for (var i = 0; i < lines.Count; i++)
        {
            lines[i].Visibility = i < all.Count ? Visibility.Visible : Visibility.Collapsed;
            if (i < all.Count) lines[i].Show(all[i].Path, all[i].Bytes, (double)Math.Abs(all[i].Bytes) / Math.Max(1, most));
        }
    }

    internal static TextBlock Words(string style)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.NoWrap };
        block.SetResourceReference(StyleProperty, style);
        block.TextWrapping = TextWrapping.NoWrap;
        return block;
    }

    /// <summary>A folder, how much it has changed by, and a line as long as that.</summary>
    private sealed class FolderRow : Button
    {
        private readonly TextBlock title = Words("BodyText"), much = Words("NoteText");
        private readonly Share line = new();

        internal FolderRow(MapColors colours)
        {
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            (much.Margin, much.VerticalAlignment) = (new Thickness(8, 0, 0, 0), VerticalAlignment.Center);
            DockPanel.SetDock(much, Dock.Right);
            DockPanel.SetDock(line, Dock.Bottom);
            Content = new DockPanel { Children = { line, much, title } };
            SetResourceReference(StyleProperty, "MapRow");
            MinHeight = 34;
            Paint(colours);
        }

        internal string? Path { get; private set; }
        internal long Bytes { get; private set; }

        internal void Paint(MapColors colours) { line.Colours = colours; line.InvalidateVisual(); }

        internal void Show(string? path, long bytes, double share)
        {
            (Path, Bytes, Focusable) = (path, bytes, path != null);
            title.Text = path == null ? Speech.Text("changes.rest") : System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path;
            much.Text = Signed(bytes);
            ToolTip = path;
            AutomationProperties.SetName(this, $"{title.Text}, {much.Text}");
            if (line.Part == share && line.Came == bytes > 0) return;
            (line.Part, line.Came) = (share, bytes > 0);
            line.InvalidateVisual();
        }
    }

    private sealed class Share : FrameworkElement
    {
        internal Share() => (Height, Margin) = (5, new Thickness(0, 3, 0, 0));
        internal double Part;
        internal bool Came;
        internal MapColors? Colours;
        protected override void OnRender(DrawingContext canvas)
        {
            if (Colours is { } colours) canvas.DrawRoundedRectangle(colours.Brush(Came ? colours.Came : colours.Gone), null, new(0, 0, Math.Max(3, ActualWidth * Part), ActualHeight), 2, 2);
        }
    }
}

/// <summary>The same without motion: every column is a minute or a few, above the ground what came and below it what went.</summary>
internal sealed class ChangeChart : FrameworkElement
{
    private ChangePast? past;
    private MapColors? colours;

    /// <summary>Where its ground is.</summary>
    internal double Zero { get; private set; }

    internal void Paint(MapColors colours) { this.colours = colours; InvalidateVisual(); }

    internal void Show(ChangePast past)
    {
        this.past = past;
        Zero = Ground(past, ActualHeight).Zero;
        InvalidateVisual();
    }

    private static (double Zero, double Scale) Ground(ChangePast past, double high)
    {
        const double least = 20 << 20;
        var (top, low) = (Math.Max(least, past.Up.Max()), Math.Max(least, past.Down.Max()));
        var (room, share) = (Math.Max(1, high - 8), Math.Clamp(top / (top + low), .3, .7));
        return (2 + room * share, Math.Min(room * share / top, room * (1 - share) / low));
    }

    protected override void OnRender(DrawingContext canvas)
    {
        if (past == null || colours == null || ActualWidth < 10 || ActualHeight < 10) return;
        var (zero, scale) = Ground(past, ActualHeight);
        Zero = zero;
        var step = ActualWidth / past.Up.Length;
        canvas.DrawRectangle(colours.Brush(colours.Muted), null, new(past.Known * step, zero, Math.Max(0, ActualWidth - past.Known * step), 1));
        var wide = Math.Min(16, step * .56);
        for (var i = 0; i < past.Up.Length; i++)
        {
            var x = (i + .5) * step - wide / 2;
            if (past.Up[i] > 1 << 20) Bar(colours.Came, past.Up[i], high => zero - 1 - high);
            if (past.Down[i] > 1 << 20) Bar(colours.Gone, past.Down[i], _ => zero + 2);

            void Bar(Color colour, long bytes, Func<double, double> top)
            {
                var high = Math.Max(1.5, bytes * scale);
                canvas.DrawRoundedRectangle(colours!.Brush(colour), null, new(x, top(high), wide, high), 2, 2);
            }
        }
    }
}
