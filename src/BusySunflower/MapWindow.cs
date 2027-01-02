using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>
/// The map of the disks. A large window for work: the disks and the checks stand in place of its title, the map has the rest. On the button of every disk it is seen how far its
/// reading has got, whichever disk is open, with animation and without it.
/// </summary>
internal sealed class MapWindow : Window
{
    private const int MostRows = 120;
    private const double HeaderHeight = 54, Narrow = 900;
    private readonly App app;
    private readonly FlowerSign sign;
    private readonly DiskRow disks;
    private readonly FrameButtons frame;
    private readonly StackPanel acts = new() { Orientation = Orientation.Horizontal }, path = new() { Orientation = Orientation.Horizontal };
    private readonly Button check = new(), other = new(), settings = new(), copy = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContextMenu checks = new() { Placement = PlacementMode.Bottom };
    private readonly MapView view = new();
    private readonly StackPanel empty;
    private readonly TextBlock emptyTitle = Block("PageText"), emptyMore = Block("BodyText");
    private readonly Border note = new() { Margin = new Thickness(12, 0, 12, 6), MinHeight = 42, Visibility = Visibility.Collapsed };
    private readonly TextBlock noteText = Block("BodyText");
    private readonly Button noteAct = new() { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly RadioButton folders = new() { GroupName = "Lists", MinWidth = 98, IsChecked = true }, types = new() { GroupName = "Lists", MinWidth = 98 }, latest = new() { GroupName = "Lists", MinWidth = 98 };
    private readonly Dictionary<int, RadioButton> spans = [];
    private readonly Border spanPlate;
    private readonly ChangesPane changes = new() { Visibility = Visibility.Collapsed };
    private readonly LiveFlower little = new() { Width = 62, Height = 48 };
    private readonly ChangeChart littleChart = new() { Width = 120, Height = 40, Visibility = Visibility.Collapsed };
    private readonly TextBlock lately = ChangesPane.Words("NoteText");
    private readonly Button strip = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer pulse = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private (MapSource, int, int, int)? told; // What the changes were told about last: the disk, its version, the minute and the span.
    private readonly WrapPanel key = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), ClipToBounds = true };
    private readonly UniformGrid list = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer scroll;
    private readonly DockPanel below;
    private readonly TextBlock name = Block("BodyText"), full = Block("NoteText"), size = Block("BodyText");
    private MapColors colours;
    private MapSource? disk;
    private DiskTreeSnapshot? shot;
    private readonly Border flash = new() { CornerRadius = new CornerRadius(7), Margin = new Thickness(-6, -2, 0, -2), Opacity = 0 }; // Behind the path that has just been copied.
    private readonly DispatcherTimer said = new() { Interval = TimeSpan.FromSeconds(Timings.Get("load-hold").Seconds) };
    private DiskTreeNode? node, pointed, chosen, kinds; // Chosen: by a click, it stays while the mouse goes elsewhere. Kinds: the open disk by types, made when it is asked for.
    private readonly DispatcherTimer follow = new(DispatcherPriority.Background) { Interval = Breath };
    private readonly List<(DiskTreeNode Node, Button Button, TextBlock Much, KindLine Line)> rows = [];
    private TreeUpdate? update; // Of the open map, made with the first change.
    private bool following, stale; // Following: the map is being read or written aside. Stale: a change has come that is not drawn yet.
    private long drift; // Bytes that came and went in the open folder since it was drawn.
    private int turn, listed = -1; // Turn: an answer that comes too late belongs to another disk.
    private bool ending, loading, slow, broken, plain, rights; // Plain: this reading goes without the rights of the administrator, rights: with them; that has been said.

    internal MapWindow(App app)
    {
        this.app = app;
        colours = new(app.Theme.Dark);
        (Width, Height, MinWidth, MinHeight) = (Math.Min(1180, SystemParameters.WorkArea.Width * .92), Math.Min(800, SystemParameters.WorkArea.Height * .92), 720, 520);
        (WindowStartupLocation, UseLayoutRounding) = (WindowStartupLocation.CenterScreen, true);
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(FontFamilyProperty, "TextFont");
        SetResourceReference(FontSizeProperty, "TextSize");
        WindowFrame.Follow(this);
        if (!app.Still) Place();

        sign = new FlowerSign { Width = 34, Height = 34, BloomOnHover = true, Margin = new Thickness(0, 0, 14, 0) };
        disks = new DiskRow(app.Free);
        disks.Pressed += one => { if (one == disk) Whole(one); else Choose(one); };
        var plate = new Border { Child = disks, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        plate.SetResourceReference(StyleProperty, "ChoicePlate");
        BusyGarden.Wpf.Sign.SetIcon(settings, "settings");
        settings.Click += (_, _) => app.ShowSettings(settings);
        settings.VerticalAlignment = VerticalAlignment.Center;
        settings.Margin = new Thickness(6, 0, 6, 0);
        check.SetResourceReference(StyleProperty, "SplitMain");
        check.Click += (_, _) => { if (disk != null) app.Check(disk); };
        var arrow = DiskRow.Arrow();
        arrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "OnAccent");
        other.Content = arrow;
        other.SetResourceReference(StyleProperty, "SplitMore");
        other.Click += (_, _) => Unfold();
        var split = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { check, new Border { Width = 1 }, other } };
        frame = new FrameButtons(this, HeaderHeight);
        foreach (var part in new UIElement[] { split, settings, frame }) acts.Children.Add(part);
        foreach (var part in new UIElement[] { sign, plate, split, settings, frame }) WindowChrome.SetIsHitTestVisibleInChrome(part, true);
        DockPanel.SetDock(sign, Dock.Left);
        DockPanel.SetDock(acts, Dock.Right);
        // What is left between the disks and the buttons is empty: the window is dragged by it.
        var header = new DockPanel { Height = HeaderHeight, Margin = new Thickness(14, 0, 0, 0), Children = { acts, sign, plate } };
        // By the keyboard from left to right, as they are seen.
        foreach (var (part, turn) in new (DependencyObject, int)[] { (plate, 1), (acts, 2) })
        {
            KeyboardNavigation.SetTabIndex(part, turn);
            KeyboardNavigation.SetTabNavigation(part, KeyboardNavigationMode.Local);
        }
        KeyboardNavigation.SetTabNavigation(header, KeyboardNavigationMode.Local);
        header.SizeChanged += (_, _) => Fit();
        acts.SizeChanged += (_, _) => Fit();
        SizeChanged += (_, _) => { below!.Height = ActualHeight < 680 ? 96 : 148; lately.Visibility = ActualWidth < Narrow ? Visibility.Collapsed : Visibility.Visible; Caption(); };

        noteAct.Click += (_, _) =>
        {
            if (disk == null) return;
            noteAct.IsEnabled = false; // Windows asks now, and a second click must not ask again.
            app.Check(disk, withRights: true);
            Progress();
        };
        noteText.VerticalAlignment = VerticalAlignment.Center;
        note.SetResourceReference(StyleProperty, "MessageBar");
        DockPanel.SetDock(noteAct, Dock.Right);
        note.Child = new DockPanel { Children = { noteAct, noteText } };

        emptyMore.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetLiveSetting(emptyTitle, AutomationLiveSetting.Polite);
        empty = new StackPanel { MaxWidth = 520, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { emptyTitle, emptyMore } };
        view.IsDisk = app.IsWsl;
        view.Hovered += Point;
        view.Asked += Open;
        view.Picked += Pick;
        view.Called += at => Offer(at, view);
        view.Left += Up;
        view.Settled += () => Foot();

        var tabs = new UniformGrid { Rows = 1, Children = { folders, types, latest } };
        foreach (var tab in new[] { folders, types, latest })
        {
            tab.SetResourceReference(StyleProperty, "Choice");
            tab.Checked += (_, _) => Regroup();
        }
        var tabPlate = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = tabs, VerticalAlignment = VerticalAlignment.Center };
        tabPlate.SetResourceReference(Border.BackgroundProperty, "Line");
        DockPanel.SetDock(tabPlate, Dock.Left);
        var choices = new UniformGrid { Rows = 1 };
        foreach (var minutes in AppSettings.Spans)
        {
            var one = spans[minutes] = new RadioButton { GroupName = "Spans", MinWidth = 66, IsChecked = app.Settings.Span == minutes };
            one.SetResourceReference(StyleProperty, "Choice");
            one.Checked += (_, _) => { app.Settings.ChangesMinutes = minutes; if (!app.Still) app.Settings.Save(); Pulse(); };
            choices.Children.Add(one);
        }
        spanPlate = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = choices, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        spanPlate.SetResourceReference(Border.BackgroundProperty, "Line");
        DockPanel.SetDock(spanPlate, Dock.Right);
        DockPanel.SetDock(path, Dock.Left);
        path.Margin = new Thickness(8, 0, 0, 0);
        // Its height never changes, or the map would jump when a folder opens.
        var above = new DockPanel { Height = 44, Margin = new Thickness(12, 6, 12, 2), Children = { tabPlate, spanPlate, path, key } };
        above.SizeChanged += (_, _) => Where();
        scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(8, 0, 4, 4) };
        scroll.SizeChanged += (_, _) => list.Columns = Math.Max(2, (int)(scroll.ActualWidth / 200));

        below = new DockPanel { Height = 148, Children = { new Grid { Children = { scroll, changes } } } };
        changes.Asked += at => { if (Find(at) is { } folder) { if (folder.Children.Count > 0) Open(folder); else Pick(folder); } };
        changes.Pointed += at => { var folder = at == null ? null : Find(at); view.Point(folder); Point(folder); };
        strip.SetResourceReference(StyleProperty, "MapRow");
        strip.Margin = new Thickness(12, -4, 0, -4);
        (lately.VerticalAlignment, lately.Margin, lately.MinWidth) = (VerticalAlignment.Center, new Thickness(8, 0, 0, 0), 74);
        strip.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { little, littleChart, lately } };
        strip.Click += (_, _) => latest.IsChecked = true;
        pulse.Tick += (_, _) => Pulse();

        BusyGarden.Wpf.Sign.SetIcon(copy, "copy");
        copy.Click += (_, _) => Copy();
        flash.SetResourceReference(Border.BackgroundProperty, "Tint");
        said.Tick += (_, _) => Quiet();
        AutomationProperties.SetLiveSetting(name, AutomationLiveSetting.Polite);
        name.FontWeight = FontWeights.SemiBold;
        full.SetResourceReference(FontFamilyProperty, "MonoFont");
        foreach (var line in new[] { name, full }) (line.TextWrapping, line.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        (size.VerticalAlignment, size.Margin) = (VerticalAlignment.Center, new Thickness(16, 0, 0, 0));
        DockPanel.SetDock(size, Dock.Right);
        DockPanel.SetDock(copy, Dock.Left);
        DockPanel.SetDock(strip, Dock.Right);
        copy.Margin = new Thickness(0, 0, 8, 0);
        var foot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 7, 16, 8), Child = new DockPanel { Children = { copy, size, strip, new Grid { MinHeight = 50, Children = { flash, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, full } } } } } } };
        foot.SetResourceReference(Border.BorderBrushProperty, "Line");

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        // The message comes at the beginning of a reading and stays: the map keeps its size, or its flowers would have to begin anew.
        DockPanel.SetDock(note, Dock.Top);
        body.Children.Add(note);
        foreach (var bottom in new UIElement[] { foot, below, above }) { DockPanel.SetDock(bottom, Dock.Bottom); body.Children.Add(bottom); }
        body.Children.Add(new Grid { Margin = new Thickness(6, 0, 6, 0), MinHeight = 120, Children = { view, empty } });
        Content = body;

        app.Theme.Changed += Repaint;
        Speech.Changed += Reword;
        app.Read += Progress;
        app.Ended += Done;
        app.Again += Restart;
        follow.Tick += (_, _) => _ = Follow();
        follow.Start();
        Closed += (_, _) =>
        {
            app.Theme.Changed -= Repaint;
            Speech.Changed -= Reword;
            app.Read -= Progress;
            app.Ended -= Done;
            app.Again -= Restart;
            follow.Stop();
            pulse.Stop();
            said.Stop();
        };
        IsVisibleChanged += (_, _) => { follow.IsEnabled = pulse.IsEnabled = IsVisible; if (IsVisible) { told = null; Progress(); Pulse(); } else { _ = Keep(); app.TidySoon(); } }; // The day may have changed: «today» is another word now.
        PreviewKeyDown += Keys;
        ShowDisks();
        Reword();
    }

    internal MapView View => view;
    /// <summary>The words over the map, when there is none.</summary>
    internal bool Empty => empty.IsVisible;
    internal MapSource? Disk => disk;
    internal DiskTreeNode? Node => node;

    // ---------------------------------------------------------------- the window
    private void Place()
    {
        if (app.Settings.MapPlace is [var left, var top, var width, var height] && Seen(new Rect(left, top, Math.Max(width, MinWidth), Math.Max(height, MinHeight))) is { } at)
            (WindowStartupLocation, Left, Top, Width, Height) = (WindowStartupLocation.Manual, at.Left, at.Top, at.Width, at.Height);
        // After the window has its place, or it would cover another screen.
        if (app.Settings.MapMaximized) SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
    }

    /// <summary>Null when the screen it was on is gone: the header has to be in reach.</summary>
    internal static Rect? Seen(Rect place)
    {
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var header = Rect.Intersect(screens, new Rect(place.X, place.Y, place.Width, 40));
        return !header.IsEmpty && header.Width >= 200 && header.Height >= 20 ? place : null;
    }

    private void Remember()
    {
        if (app.Still || away || !IsVisible || WindowState == WindowState.Minimized || RestoreBounds is not { IsEmpty: false } at) return;
        (app.Settings.MapMaximized, app.Settings.MapPlace, app.Settings.Disk) = (WindowState == WindowState.Maximized, [at.Left, at.Top, at.Width, at.Height], disk?.ShortName);
        app.Settings.Save();
    }

    /// <summary>Out of the icon near the clock.</summary>
    internal void Open()
    {
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var flies = Animations.Allowed && app.NearClock() is { } near && screens.Contains(near.TopLeft);
        _ = FrameFlight.Open(this, sign, app.NearClock, show: flies || IsVisible ? null : Appear);
    }

    private bool away; // Beyond the edge of the screens for a moment.

    private async void Appear()
    {
        away = true;
        try { await FirstFrame.Show(this, HeaderHeight); }
        finally { away = false; }
    }

    internal void CloseForGood()
    {
        ending = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        Remember();
        if (e.Cancel || ending) return;
        e.Cancel = true; // The cross only hides the window.
        Dispatcher.BeginInvoke(() => FrameFlight.Hide(this, sign, app.NearClock));
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back || e.Key == Key.System && e.SystemKey == Key.Left) Up();
        else if (e.Key == Key.F5 && disk != null) app.Check(disk);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) Copy();
        else if (e.Key == Key.Escape && chosen != null) Pick(null);
        else return;
        e.Handled = true;
    }

    private void Repaint()
    {
        colours = new(app.Theme.Dark);
        view.Paint();
        changes.Paint();
        little.Redraw();
        littleChart.Paint(colours);
        told = null;
        Pulse();
        Legend();
        List();
    }

    private void Reword()
    {
        Title = Phrases.Name;
        frame.Reword();
        (folders.Content, types.Content, latest.Content) = (Speech.Text("map.folders"), Speech.Text("map.types"), Speech.Text("changes.tab"));
        foreach (var (minutes, one) in spans) one.Content = Span(minutes);
        AutomationProperties.SetName(spanPlate, Speech.Text("changes.span"));
        strip.ToolTip = Speech.Text("changes.open");
        changes.Reword();
        told = null;
        settings.ToolTip = Speech.Text("menu.settings");
        copy.ToolTip = Speech.Text("map.copy-how");
        AutomationProperties.SetName(settings, Speech.Text("menu.settings"));
        other.ToolTip = Speech.Text("map.more-checks");
        AutomationProperties.SetName(other, Speech.Text("map.more-checks"));
        AutomationProperties.SetName(path, Speech.Text("map.path"));
        AutomationProperties.SetName(copy, Speech.Text("map.copy"));
        AutomationProperties.SetName(view, Speech.Text("map.name"));
        AutomationProperties.SetName(list, Speech.Text("map.list"));
        Where();
        if (disk is DemoDisk && shot != null) Choose(disk); // Its files have names in both languages.
        else if (kinds != null)
        {
            kinds = null;
            if (types.IsChecked == true) Regroup();
        }
        view.Again();
        listed = -1;
        Progress();
    }

    /// <summary>The kinds of the whole disk, or only those that are in the open folder: there the way stands beside them.</summary>
    private void Legend()
    {
        key.Children.Clear();
        if (latest.IsChecked == true) return; // The choice of time stands there.
        var sums = node?.Parent == null ? null : FileKinds.Sums(node);
        foreach (var kind in Enum.GetValues<FileKind>())
        {
            if (sums?[(int)kind] == 0) continue;
            var spot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = colours.Brush(colours.Of(kind)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var words = Block("NoteText");
            (words.Text, words.TextWrapping) = (Phrases.Kind(kind), TextWrapping.NoWrap);
            key.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 14, 1), Children = { spot, words } });
        }
    }

    /// <summary>The way from the disk to the open folder. Every part of it can be pressed.</summary>
    private void Where()
    {
        Legend();
        path.Children.Clear();
        if (node?.Parent == null || view.Reading) return;
        var back = new Button { Content = "← " + Speech.Text("map.back"), Padding = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        back.SetResourceReference(ForegroundProperty, "Accent");
        back.Click += (_, _) => Up();
        path.Children.Add(back);
        var way = node.PathFromRoot().ToList();
        var skipped = 0;
        var parts = new StackPanel { Orientation = Orientation.Horizontal };
        path.Children.Add(parts);
        var most = Math.Max(260, ((FrameworkElement)path.Parent).ActualWidth * (latest.IsChecked == true ? .35 : .6));
        for (; ; skipped++)
        {
            parts.Children.Clear();
            for (var i = 0; i < way.Count; i++)
            {
                if (i > 0 && i <= skipped) { if (i == 1) parts.Children.Add(Between("› …")); continue; }
                if (i > 0) parts.Children.Add(Between("›"));
                var one = way[i];
                var words = Block("BodyText");
                (words.Text, words.TextWrapping, words.TextTrimming, words.MaxWidth) = (i == 0 ? disk!.ShortName : one.DisplayName, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 220);
                if (one == node) { (words.FontWeight, words.VerticalAlignment, words.Margin) = (FontWeights.SemiBold, VerticalAlignment.Center, new Thickness(6, 0, 6, 0)); parts.Children.Add(words); continue; }
                var button = new Button { Content = words, Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                button.Click += (_, _) => Open(one);
                parts.Children.Add(button);
            }
            path.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (path.DesiredSize.Width <= most || skipped >= way.Count - 2) break;
        }

        static TextBlock Between(string text)
        {
            var block = Block("NoteText");
            (block.Text, block.TextWrapping, block.VerticalAlignment) = (text, TextWrapping.NoWrap, VerticalAlignment.Center);
            return block;
        }
    }

    // ---------------------------------------------------------------- the disks
    /// <summary>The list of the disks has changed: WSL is watched or is not any more.</summary>
    internal void ShowDisks()
    {
        disks.Fill(app.Disks);
        if (disk != null && app.Disks.Contains(disk)) return;
        var first = app.Disks.FirstOrDefault(one => one.ShortName == app.Settings.Disk) ?? app.Disks.FirstOrDefault();
        if (first != null) Choose(first);
    }

    internal DiskRow Disks => disks;
    /// <summary>The empty place of the header, by which the window is dragged.</summary>
    internal double Free => acts.TranslatePoint(new(), this).X - disks.TranslatePoint(new(disks.ActualWidth, 0), this).X;

    // The empty place by which the window is dragged is never less than this.
    private void Fit() => disks.Fit(Math.Max(0, ActualWidth - acts.ActualWidth - 14 - 34 - 14 - 6 - 56));

    /// <summary>The checks that are asked for not so often.</summary>
    internal ContextMenu Unfold()
    {
        checks.Items.Clear();
        var all = new MenuItem { Header = Speech.Text("map.check-all"), IsEnabled = app.Disks.Any(one => !one.Running) };
        all.Click += (_, _) => { foreach (var one in app.Disks) app.Check(one); };
        checks.Items.Add(all);
        if (disk is { CanElevate: true, ElevationRefused: false, WithRights: false } one)
        {
            var rights = new MenuItem { Header = Speech.Text("map.with-rights") };
            rights.Click += (_, _) => app.Check(one, withRights: true);
            checks.Items.Add(rights);
        }
        (checks.PlacementTarget, checks.IsOpen) = (check, true);
        return checks;
    }

    /// <summary>The disk is read anew from the beginning, with the rights now.</summary>
    private void Restart(MapSource one) { if (one == disk) Choose(one); else Progress(); }

    /// <summary>How long a map may be on its way before that is said: said at once, the words would only flash.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>The chosen disk is on the map, or there is nothing to wait for.</summary>
    internal Task Ready { get; private set; } = Task.CompletedTask;

    internal void Choose(MapSource next) => Ready = Take(next);

    private async void Wait(int mine)
    {
        await Task.Delay(Patience);
        if (mine != turn || !loading) return;
        slow = true;
        Progress();
    }

    private async Task Take(MapSource next)
    {
        _ = Keep();
        (update, stale, drift) = (null, false, 0);
        (disk, shot, node, kinds, broken, plain, rights) = (next, null, null, null, false, false, false);
        disks.Open(next);
        told = null;
        view.Tell([]);
        var mine = ++turn;
        Unpick();
        loading = false;
        Where();
        if (next.Running) { view.Watch(); listed = -1; Progress(); return; }
        if (next.ReadAt == null) { view.Clear(); Progress(); List(); return; }
        (loading, slow) = (true, false);
        Progress();
        Wait(mine);
        var tree = await Load(next);
        if (mine != turn) return;
        (loading, slow) = (false, false);
        if (tree == null) { broken = true; view.Clear(); }
        else
        {
            shot = tree;
            node = Root;
            view.Show(node!, Order(node!));
        }
        Where();
        Progress();
        List();
    }

    private async Task<DiskTreeSnapshot?> Load(MapSource from)
    {
        try { return from is DemoDisk demo ? await demo.Open() : await Task.Run(from.Load); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            app.Services.Log("map_open", error);
            return null;
        }
    }

    /// <summary>How far every disk has got. The same number goes to the button, to the words and to the map.</summary>
    internal void Progress()
    {
        disks.Tell();
        var now = disk?.Reading;
        var busy = now?.Stage == ScanStage.Reading;
        check.IsEnabled = disk != null && !busy;
        Caption();
        if (busy)
        {
            if (!view.Reading)
            {
                (shot, node, kinds, loading) = (null, null, null, false);
                Unpick();
                turn++;
                view.Watch();
                Where();
            }
            if (types.IsChecked == true) folders.IsChecked = true; // The field turns into the map of the folders.
            var finished = disk!.Finished;
            view.Tell(now!.Share ?? 0, now.UsedBytes, finished, disk.Kinds);
            if (listed != finished.Count + disk.Tops.Count * 1000) List();
        }
        else if (view.Reading) loading = true; // Read to the end, and the map is still to be opened.
        Tell(now);
        Foot();
    }

    // It keeps its width when the words change, or the disks would move.
    private void Caption() => (check.MinWidth, check.Content) = (ActualWidth < Narrow ? 118 : 152, Speech.Text(disk?.Reading.Stage == ScanStage.Reading ? "map.checking" : ActualWidth < Narrow ? "map.check-short" : "map.check"));

    private void Tell(ScanReading? now)
    {
        var (title, more) = now switch
        {
            null => (Speech.Text("map.no-disks"), Speech.Text("map.no-disks-more")),
            { Stage: ScanStage.Reading } => ("", ""),
            _ when loading => (slow ? Speech.Text("map.opening") : "", ""),
            { Stage: ScanStage.Failed } when shot == null => (Speech.Text("map.failed"), disk!.LastError?.ToString() ?? ""),
            _ when broken => (Speech.Text("map.broken"), Speech.Text("map.broken-more")),
            _ when shot != null => ("", ""),
            _ => (Speech.Text("map.empty"), disk!.EmptyHint?.ToString() ?? Speech.Text("map.empty-more")),
        };
        (emptyTitle.Text, emptyMore.Text) = (title, more);
        empty.Visibility = title == "" ? Visibility.Collapsed : Visibility.Visible;

        // Something was hidden from an ordinary user, or the last attempt has failed and the map is an old one.
        var hidden = shot is { Elevated: false } && (shot.ErrorCount > 0 || shot.UnaccountedBytes > 1L << 30) && disk!.CanElevate;
        var failed = now?.Stage == ScanStage.Failed && shot != null;
        var going = now?.Stage == ScanStage.Reading;
        if (going) (plain, rights) = (disk is { CanElevate: true, WithRights: false }, disk!.WithRights);
        // It stays from the beginning of a reading to the end, or the map would change its size.
        var words = going || loading ? rights ? Speech.Text("map.with") : plain ? Speech.Text("map.plain") : "" : failed ? Speech.Text("map.failed-old", disk!.LastError!.ToString())
            : hidden && disk!.ElevationRefused ? Speech.Text("map.refused", Units.Bytes(shot!.UnaccountedBytes))
            : hidden ? Speech.Text("map.hidden", Units.Bytes(shot!.UnaccountedBytes)) : rights ? Speech.Text("map.with-done") : plain ? Speech.Text("map.seen-all") : "";
        noteText.Text = words;
        noteAct.Content = Speech.Text("map.with-rights");
        noteAct.Visibility = (hidden || (plain || rights) && (loading || going)) && !disk!.ElevationRefused ? Visibility.Visible : Visibility.Collapsed;
        noteAct.IsEnabled = !(rights && (loading || going)); // Pressed, it stands where it was while its work goes on.
        note.Visibility = words == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Done(MapSource one)
    {
        if (one != disk) { Progress(); return; }
        if (one.LastError != null) { Choose(one); return; } // The old map comes back, with the reason above it.
        var mine = ++turn;
        var tree = await Load(one);
        if (mine != turn || one != disk) return;
        if (tree == null) { (broken, loading) = (true, false); view.Clear(); }
        else
        {
            (shot, node, kinds, broken, loading) = (tree, tree.Tree, null, false, false);
            (update, stale, drift) = (null, false, 0);
            view.Finish(node!, tree.ReadOrder);
        }
        Where();
        Progress();
        List();
    }

    // ---------------------------------------------------------------- what changes meanwhile
    private static readonly TimeSpan Breath = TimeSpan.FromSeconds(2), Rest = TimeSpan.FromSeconds(15);

    /// <summary>Brings the open map up to date, if something has changed on its disk. Only the changed folders are read, and not in the thread of the window.</summary>
    internal async Task Follow()
    {
        if (following || shot is not { } mine || disk is not { Changes: { } changes } from || from.Running || loading || WindowState == WindowState.Minimized || view.Moving(Animations.Now)) return;
        if (!changes.Any) { if (stale && !list.IsKeyboardFocusWithin && !list.IsMouseOver) Redraw(); return; }
        var work = update ??= new(mine);
        var news = changes.Take();
        var since = System.Diagnostics.Stopwatch.GetTimestamp();
        following = true;
        try
        {
            await Task.Run(() => work.Read(news));
            if (shot != mine || from.Running) { changes.Return(news); return; }
            Renew(work, changes.Complete);
        }
        catch (Exception error) { app.Services.Log("map_follow", error); } // The old map stays, and a scan makes it right.
        finally
        {
            following = false;
            // A disk with much going on is looked at less often: about a twentieth of one core goes there. Not for long, as a reading also takes long when the disk is busy.
            var spent = System.Diagnostics.Stopwatch.GetElapsedTime(since) * 20;
            follow.Interval = spent < Breath ? Breath : spent > Rest ? Rest : spent;
        }
    }

    private void Renew(TreeUpdate work, bool sure)
    {
        var moved = work.Apply();
        if (work.Used is { } used) disk!.History.Sample(used);
        foreach (var one in moved) if (one.From >= 0) disk!.History.Add(one.Folder.FullPath, one.From, one.To, one.Grown, sure);
        if (moved.Count == 0) return;
        var byTypes = kinds != null && types.IsChecked == true;
        if (kinds != null)
        {
            kinds = null; // Made anew out of the folders, so its blocks are other ones.
            if (byTypes) { node = Same(Root!, node!); chosen = null; view.Mark(null); pointed = null; }
        }
        else if (!work.On(node!))
        {
            // The open folder is gone: the nearest one above it that is still there.
            while (!work.On(node!)) node = node!.Parent!;
            drift = long.MaxValue;
        }
        if (chosen != null && !Here(chosen)) { chosen = null; view.Mark(null); }
        if (pointed != null && !Here(pointed)) pointed = null;
        if (drift < long.MaxValue) drift += moved.Where(one => byTypes || one.Folder.PathFromRoot().Contains(node!)).Sum(one => one.Moved);
        stale = true;
        // A log that grows by a few bytes moves nothing that can be seen.
        if (drift > node!.Size / 2000) Redraw();
        Progress();

        bool Here(DiskTreeNode one) => work.On(one.Kind == "o" ? one.Parent! : one);
    }

    private static DiskTreeNode Same(DiskTreeNode root, DiskTreeNode was)
    {
        foreach (var step in was.PathFromRoot().Skip(1))
        {
            if (root.Children.Find(one => one.Group == step.Group && one.Name == step.Name && one.IsDirectory) is not { } next) break;
            root = next;
        }
        return root;
    }

    private void Redraw()
    {
        (stale, drift) = (false, 0);
        view.Refresh(node!, Order(node!));
        Where();
        Relist();
    }

    /// <summary>What has changed is told again, if there is something new to tell. It costs next to nothing: all of it is in memory.</summary>
    internal void Pulse()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        var (ready, open) = (disk != null && shot != null && !view.Reading && !loading, latest.IsChecked == true);
        strip.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;
        if (!app.Still) (disk as DemoDisk)?.Live();
        var (history, span) = (disk!.History, app.Settings.Span);
        var (rate, full) = (history.Rate, app.Full(disk));
        var now = (disk, history.Version, ChangeHistory.Minute, open ? -span : span);
        if (told != now)
        {
            told = now;
            past = history.Past(span, folders: open);
            lately.Text = (Math.Abs(past.Sum) < ChangesPane.Quiet ? Speech.Text("changes.quiet") : ChangesPane.Signed(past.Sum)) + "\n" + Speech.Text("changes.over", Span(span));
            littleChart.Show(past);
        }
        (little.Visibility, littleChart.Visibility) = Animations.Allowed ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible);
        little.Aside = open;
        little.Tell(open || Math.Abs(rate) < ChangesPane.Quiet ? 0 : rate, full);
        if (!open) return;
        changes.Tell(past!, rate, full, disk is DemoDisk or { Changes.Works: true } && disk.ShortName != "WSL");
        view.Tell([.. history.Runs().Take(8).Select(run => (Run: run, Folder: Find(run.Path))).Where(one => one.Folder != null).Select(one => new ChangeMark(one.Folder!, one.Run.Bytes > 0,
            Speech.Text("changes.mark", ChangesPane.Signed(one.Run.Bytes), one.Run.Minutes), one.Run.Ago switch { 0 => Speech.Text("changes.now"), 1 => Speech.Text("changes.just"), var ago => Speech.Text("changes.ago", ago) }, Math.Round(one.Run.Fresh, 2)))]);
    }

    /// <summary>For the tests: the changes are told again every two seconds.</summary>
    internal bool Beats { set => pulse.IsEnabled = value; }

    private ChangePast? past;
    internal ChangesPane Changes => changes;
    internal LiveFlower Little => little;
    /// <summary>What is being drawn, for the journal.</summary>
    internal string Scene => view.Reading ? "reading" : view.Closing ? "closing" : latest.IsChecked == true ? "changes" : types.IsChecked == true ? "types" : "folders";

    private static string Span(int minutes) => Speech.Text("changes.span-" + minutes);

    /// <summary>A folder of the open disk, or the nearest one above it that is on the map.</summary>
    private DiskTreeNode? Find(string path)
    {
        if (shot?.Tree is not { } at) return null;
        var root = at.FullPath.TrimEnd('\\');
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var name in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (at.Children.Find(one => one.IsDirectory && one.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } next) break;
            at = next;
        }
        return at == shot.Tree ? null : at;
    }

    /// <summary>The map goes out of sight: what it has learnt is written to its file.</summary>
    private async Task Keep()
    {
        if (following || shot is not { } mine || disk is not { Changes.Unsaved: true } from) return;
        following = true;
        try { await Task.Run(() => from.Keep(mine)); }
        finally { following = false; }
    }

    // ---------------------------------------------------------------- the folders
    internal void Open(DiskTreeNode next)
    {
        if (app.IsWsl(next))
        {
            if (app.Disks.FirstOrDefault(one => one.ShortName == "WSL") is { } wsl) Choose(wsl);
            return;
        }
        if (next.Children.Count == 0) return;
        node = next;
        view.Show(next, Order(next));
        Unpick();
        Where();
        List();
    }

    /// <summary>The whole disk, by folders or by types.</summary>
    private DiskTreeNode? Root => shot == null ? null : types.IsChecked == true ? kinds ??= KindTree.Of(shot, Phrases.Kind, Phrases.Type) : shot.Tree;

    private IReadOnlyList<string>? Order(DiskTreeNode one) => one == shot?.Tree ? shot?.ReadOrder : null;

    /// <summary>For the tests, as a click on the tab.</summary>
    internal void ByTypes(bool on) => (on ? types : folders).IsChecked = true;

    /// <summary>For the tests, as a click on the tab.</summary>
    internal void Latest() => latest.IsChecked = true;

    private bool typed; // The map stands by types.

    private void Regroup()
    {
        var open = latest.IsChecked == true;
        (scroll.Visibility, changes.Visibility, spanPlate.Visibility) = open ? (Visibility.Collapsed, Visibility.Visible, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed, Visibility.Collapsed);
        if (!open) view.Tell([]);
        told = null;
        Pulse();
        var was = typed;
        typed = types.IsChecked == true;
        // The changes are shown on the same map of folders: the open one stays.
        if (!was && !typed) { Where(); return; }
        if (Root is { } root && disk?.Running != true)
        {
            node = root;
            view.Show(root, Order(root));
            Unpick();
            Where();
        }
        List();
    }

    /// <summary>The button of the open disk leads out of any folder back to the whole disk.</summary>
    internal void Whole(MapSource one)
    {
        if (one == disk && !view.Reading && node?.Parent != null && Root is { } root) Open(root);
    }

    private void Up() { if (node?.Parent is { } parent && !view.Reading) Open(parent); }

    private void Point(DiskTreeNode? at)
    {
        pointed = at;
        Foot();
    }

    /// <summary>What the words under the map tell about, and what is copied.</summary>
    private DiskTreeNode? Told => pointed ?? chosen ?? node;

    /// <summary>Chosen, it comes back under the map as soon as the mouse has left the blocks: on the way to the button it must not become another one.</summary>
    internal void Pick(DiskTreeNode? at)
    {
        chosen = at is { FullPath.Length: > 0 } ? at : null;
        view.Mark(chosen);
        Foot();
    }

    /// <summary>Another folder or disk is here: nothing is chosen in it yet.</summary>
    private void Unpick()
    {
        Quiet();
        pointed = null;
        Pick(null);
    }

    /// <summary>What can be done with a block or a line, right at the mouse.</summary>
    internal ContextMenu Offer(DiskTreeNode at, FrameworkElement from)
    {
        Pick(at);
        var menu = ContextMenus.Create(from);
        var title = Block("NoteText");
        (title.Text, title.TextWrapping, title.TextTrimming, title.MaxWidth) = (at.Parent == null ? disk!.ShortName : at.DisplayName, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 320);
        menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
        Add("map.copy", "copy", () => Copy(at));
        if (node?.Parent != null) Add("map.back", "back", Up);
        menu.IsOpen = true;
        return menu;

        void Add(string words, string icon, Action act)
        {
            var item = new MenuItem { Header = Speech.Text(words) };
            BusyGarden.Wpf.Sign.SetIcon(item, icon);
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
    }

    /// <summary>Tests leave the clipboard of the user alone.</summary>
    internal Action<string> Put { get; set; } = Clipboard.SetText;

    private void Copy() => Copy(Told);

    internal void Copy(DiskTreeNode? at)
    {
        if (at?.FullPath is not { Length: > 0 } text) return;
        var done = true;
        try { Put(text); }
        catch (ExternalException) { done = false; } // Another program holds the clipboard.
        // The words stand where the eyes are, over the very path that was taken, and the next block does not wipe them at once.
        (name.Text, full.Text) = (Speech.Text(done ? "map.copied" : "map.not-copied"), text);
        UIElementAutomationPeer.CreatePeerForElement(name)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        said.Stop();
        said.Start();
        if (done) Flash();
    }

    // Table CP in docs/motion.md.
    private void Flash()
    {
        flash.BeginAnimation(OpacityProperty, null);
        flash.Opacity = 1;
        if (!Animations.Allowed) return;
        flash.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Time("lap-fade")));
        var turn = new RotateTransform();
        (copy.RenderTransform, copy.RenderTransformOrigin) = (turn, new Point(.5, .5));
        var shake = new DoubleAnimationUsingKeyFrames { Duration = Time("shake"), FillBehavior = FillBehavior.Stop };
        foreach (var (angle, at) in new[] { (0d, 0d), (-14, .2), (11, .45), (-6, .7), (0, 1) }) shake.KeyFrames.Add(new LinearDoubleKeyFrame(angle, KeyTime.FromPercent(at)));
        turn.BeginAnimation(RotateTransform.AngleProperty, shake);
    }

    private static Duration Time(string name) => TimeSpan.FromSeconds(Timings.Get(name).Seconds);

    /// <summary>The words about the copy have been read: the path under the mouse is here again.</summary>
    private void Quiet()
    {
        if (!said.IsEnabled) return;
        said.Stop();
        flash.BeginAnimation(OpacityProperty, null);
        flash.Opacity = 0;
        if (Animations.Allowed) flash.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, Time("load-fade")) { FillBehavior = FillBehavior.Stop });
        Foot();
    }

    private void Foot()
    {
        copy.IsEnabled = Told?.FullPath is { Length: > 0 };
        if (said.IsEnabled) return;
        if (disk?.Reading is { Stage: ScanStage.Reading } now)
        {
            name.Text = now.Files == 0 ? Speech.Text("map.starting", Phrases.Letter(disk.ShortName)) : Speech.Text("map.reading", Phrases.Letter(disk.ShortName));
            full.Text = disk.CurrentPath ?? "";
            size.Text = now.UsedBytes > 0 ? Speech.Text("map.read-of", now.Text, Units.Bytes(now.Bytes), Units.Bytes(now.UsedBytes)) : now.Text;
            return;
        }
        if (node == null && loading) return;
        if (Told is not { } at) { (name.Text, full.Text, size.Text) = ("", "", ""); return; }
        name.Text = at.Parent == null ? disk!.ShortName : at.DisplayName;
        full.Text = at.FullPath;
        var files = at.IsDirectory || at.Kind == "o" ? Speech.Text("files", Phrase.Number(at.Files)) : "";
        size.Text = files == "" ? Units.Bytes(at.Size) : Speech.Text("map.size-files", Units.Bytes(at.Size), files);
        if (at.Parent == null && disk!.Reading is { Stage: ScanStage.Read } known) size.Text = Speech.Text("map.size-files", size.Text, disk.Changes?.Complete == true ? Speech.Text("map.follows", known.Text) : known.Text);
    }

    /// <summary>What is inside, by folders or by types. While a disk is being read, its folders get their weight one after another and stay in their places.</summary>
    private void List()
    {
        if (list == null || scroll == null) return;
        var reading = disk?.Running == true;
        types.IsEnabled = !reading;
        rows.Clear();
        list.Children.Clear();
        listed = -1;
        if (reading)
        {
            var finished = disk!.Finished.ToDictionary(one => one.Name, StringComparer.Ordinal);
            listed = finished.Count + disk.Tops.Count * 1000;
            var most = finished.Count == 0 ? 0 : finished.Values.Max(one => one.Size);
            foreach (var top in disk.Tops.Take(MostRows))
            {
                var known = finished.GetValueOrDefault(top);
                Row(top, known == null ? Speech.Text("map.waits") : Units.Bytes(known.Size), known == null ? null : FileKinds.Sums(known), most, null).Opacity = known == null ? .55 : 1;
            }
            return;
        }
        if (node == null) return;
        foreach (var one in node.Children.Take(MostRows)) Row(one.DisplayName, Units.Bytes(one.Size), FileKinds.Sums(one), node.Children[0].Size, one);
    }

    /// <summary>The same lines get other numbers where they are, and only another order brings new ones: not under the mouse or the keyboard.</summary>
    private void Relist()
    {
        if (node == null) return;
        if (rows.Count > 0 && rows.Select(row => row.Node).SequenceEqual(node.Children.Take(MostRows)))
            foreach (var (one, button, much, line) in rows)
            {
                much.Text = Units.Bytes(one.Size);
                AutomationProperties.SetName(button, $"{one.DisplayName}, {much.Text}");
                line.Show(FileKinds.Sums(one), node.Children[0].Size, colours);
            }
        else if (list.IsMouseOver || list.IsKeyboardFocusWithin) stale = true;
        else List();
    }

    private Button Row(string words, string weight, long[]? sums, long most, DiskTreeNode? at)
    {
        var (title, much, line) = (Block("BodyText"), Block("NoteText"), new KindLine { Margin = new Thickness(0, 3, 0, 0) });
        (title.Text, title.TextWrapping, title.TextTrimming) = (words, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        (much.Text, much.TextWrapping, much.Margin, much.VerticalAlignment) = (weight, TextWrapping.NoWrap, new Thickness(8, 0, 0, 0), VerticalAlignment.Center);
        DockPanel.SetDock(much, Dock.Right);
        DockPanel.SetDock(line, Dock.Bottom);
        var button = new Button { Content = new DockPanel { Children = { line, much, title } }, Focusable = at != null };
        button.SetResourceReference(StyleProperty, "MapRow");
        AutomationProperties.SetName(button, $"{words}, {weight}");
        if (sums != null) line.Show(sums, most, colours);
        if (at != null)
        {
            void On() { view.Point(at); Point(at); }
            void Off() { view.Point(null); Point(null); }
            button.Click += (_, _) => { if (at.Children.Count > 0 || app.IsWsl(at)) Open(at); else Pick(at); };
            button.MouseRightButtonUp += (_, e) => { if (at.FullPath != "") Offer(at, button); e.Handled = true; };
            button.PreviewMouseLeftButtonDown += (_, e) => e.Handled = e.ClickCount > 1; // After the first click another folder may lie here.
            button.MouseEnter += (_, _) => On();
            button.MouseLeave += (_, _) => Off();
            button.GotKeyboardFocus += (_, _) => On();
            button.LostKeyboardFocus += (_, _) => Off();
            if (at.Children.Count == 0 && !app.IsWsl(at)) button.Cursor = Cursors.Arrow;
        }
        else button.Cursor = Cursors.Arrow;
        if (at != null) rows.Add((at, button, much, line));
        list.Children.Add(button);
        return button;
    }

    private static TextBlock Block(string style)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }
}
