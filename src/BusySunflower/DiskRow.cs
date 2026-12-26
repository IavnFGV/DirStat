using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>
/// The disks as small buttons: a name, and marks while the disk is being read. Those that have no place go under «More»; the open disk
/// is always seen.
/// </summary>
internal sealed class DiskRow : StackPanel
{
    private sealed record Spot(MapSource Disk, RadioButton Button, Marks Marks);

    private readonly Func<MapSource, string?> free;
    private readonly List<Spot> spots = [];
    private readonly List<(MapSource Disk, TextBlock Words, Marks Marks)> lines = [];
    private readonly Button more = new();
    private readonly TextBlock words = Block("BodyText"), busy = Block("NoteText");
    private readonly ContextMenu menu = new() { Placement = PlacementMode.Bottom };
    private MapSource? open;
    private double room = double.PositiveInfinity;

    /// <summary>The user has pressed a disk; it may be the open one.</summary>
    internal event Action<MapSource>? Pressed;

    /// <param name="free">How much is free on a disk, in words.</param>
    internal DiskRow(Func<MapSource, string?> free)
    {
        this.free = free;
        Orientation = Orientation.Horizontal;
        busy.Margin = new(8, 1, 0, 0);
        words.VerticalAlignment = busy.VerticalAlignment = VerticalAlignment.Center;
        var arrow = Arrow();
        arrow.Margin = new(9, 2, 0, 0);
        more.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { words, busy, arrow } };
        more.SetResourceReference(StyleProperty, "DiskMore");
        more.Click += (_, _) => Unfold();
        menu.Closed += (_, _) => lines.Clear();
    }

    /// <summary>The disks under «More» now.</summary>
    internal IReadOnlyList<MapSource> Hidden => [.. spots.Where(one => one.Button.Visibility != Visibility.Visible).Select(one => one.Disk)];

    internal static System.Windows.Shapes.Path Arrow()
    {
        var path = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse("M0,0 L4,4 8,0"), VerticalAlignment = VerticalAlignment.Center };
        path.SetResourceReference(StyleProperty, "Icon");
        return path;
    }

    internal void Fill(IReadOnlyList<MapSource> disks)
    {
        Children.Clear();
        spots.Clear();
        foreach (var one in disks)
        {
            var (title, marks) = (Block("BodyText"), new Marks(8));
            (title.Text, title.FontWeight, title.HorizontalAlignment) = (one.ShortName, FontWeights.SemiBold, HorizontalAlignment.Center);
            var button = new RadioButton { GroupName = "Disks", Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, marks } }, IsChecked = one == open };
            button.SetResourceReference(StyleProperty, "DiskChoice");
            button.Click += (_, _) => Pressed?.Invoke(one);
            button.Checked += (_, _) => { if (one != open) Pressed?.Invoke(one); }; // The arrows of the keyboard.
            spots.Add(new(one, button, marks));
            Children.Add(button);
        }
        Children.Add(more);
        Fit();
    }

    /// <summary>Which disk is open.</summary>
    internal void Open(MapSource disk)
    {
        open = disk;
        foreach (var one in spots) if (one.Disk == disk) one.Button.IsChecked = true;
        Fit();
    }

    /// <summary>How much place there is.</summary>
    internal void Fit(double width)
    {
        if (Math.Abs(width - room) < .5) return;
        room = width;
        Fit();
    }

    private void Fit()
    {
        var sizes = spots.Select(one =>
        {
            one.Button.Visibility = Visibility.Visible;
            one.Button.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            return one.Button.DesiredSize.Width;
        }).ToArray();
        var all = sizes.Sum() <= room;
        more.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
        if (!all)
        {
            var left = room - more.MinWidth - spots.Select((one, i) => one.Disk == open ? sizes[i] : 0).Sum();
            var full = false;
            for (var i = 0; i < spots.Count; i++)
            {
                if (spots[i].Disk == open) continue;
                full |= (left -= sizes[i]) < 0; // Those after the first without place go too: the order stays.
                if (full) spots[i].Button.Visibility = Visibility.Collapsed;
            }
        }
        Tell();
    }

    /// <summary>How far every disk has got.</summary>
    internal void Tell()
    {
        var (hidden, reading) = (0, 0);
        foreach (var one in spots)
        {
            var now = one.Disk.Reading;
            one.Marks.Share = now.Stage == ScanStage.Reading ? now.Share ?? 0 : null;
            var tip = string.Join(", ", new[] { now.Text, free(one.Disk) }.OfType<string>());
            if (!Equals(one.Button.ToolTip, tip)) one.Button.ToolTip = tip;
            AutomationProperties.SetName(one.Button, $"{one.Disk.ShortName}, {now.Text}");
            if (one.Button.Visibility == Visibility.Visible) continue;
            hidden++;
            if (now.Stage == ScanStage.Reading) reading++;
        }
        words.Text = Speech.Text("map.more", hidden);
        busy.Text = reading == 0 ? "" : Speech.Text("map.more-reading", reading);
        busy.Visibility = reading == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(more, reading == 0 ? words.Text : $"{words.Text}, {busy.Text}");
        foreach (var (disk, text, marks) in lines) Line(disk, text, marks);
    }

    private static void Line(MapSource disk, TextBlock text, Marks marks)
    {
        var now = disk.Reading;
        marks.Share = now.Stage == ScanStage.Reading ? now.Share ?? 0 : null;
        text.Text = now.Stage == ScanStage.Reading && now.Share is { } share ? Speech.Text("map.percent", Math.Floor(share * 100)) : now.Text;
    }

    /// <summary>The disks that have no place, with what is known about them.</summary>
    internal ContextMenu Unfold()
    {
        menu.Items.Clear();
        lines.Clear();
        foreach (var one in Hidden)
        {
            var (title, text, marks, left) = (Block("BodyText"), Block("NoteText"), new Marks(12) { Width = 62, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }, Block("NoteText"));
            (title.Text, title.FontWeight, title.MinWidth, left.Text, left.Margin) = (one.ShortName, FontWeights.SemiBold, 46, free(one) ?? "", new(24, 0, 0, 0));
            foreach (var block in new[] { title, text, left }) block.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(left, Dock.Right);
            var item = new MenuItem { Header = new DockPanel { MinWidth = 320, Children = { left, title, marks, text } } };
            Line(one, text, marks);
            AutomationProperties.SetName(item, string.Join(", ", new[] { one.ShortName, text.Text, left.Text }.Where(part => part != "")));
            item.Click += (_, _) => Pressed?.Invoke(one);
            lines.Add((one, text, marks));
            menu.Items.Add(item);
        }
        (menu.PlacementTarget, menu.IsOpen) = (more, true);
        return menu;
    }

    private static TextBlock Block(string style)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.NoWrap };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }
}
