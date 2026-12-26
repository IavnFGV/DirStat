using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>
/// The map of the disks. A large window for work with the ordinary frame of Windows. On the button of every disk it is seen how far its
/// reading has got, whichever disk is open, with animation and without it.
/// </summary>
internal sealed class MapWindow : Window
{
    private const int MostRows = 120;
    private readonly App app;
    private readonly FlowerSign sign;
    private readonly WrapPanel disks = new();
    private readonly Dictionary<MapSource, (RadioButton Button, TextBlock Name, TextBlock Stage, Marks Marks)> buttons = [];
    private readonly Button up = new(), all = new(), check = new(), settings = new(), copy = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly MapView view = new();
    private readonly StackPanel empty;
    private readonly TextBlock emptyTitle = Block("PageText"), emptyMore = Block("BodyText");
    private readonly Border note = new() { Margin = new Thickness(12, 0, 12, 8), Visibility = Visibility.Collapsed };
    private readonly TextBlock noteText = Block("BodyText");
    private readonly Button noteAct = new() { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly RadioButton folders = new() { GroupName = "Lists", MinWidth = 98, IsChecked = true }, types = new() { GroupName = "Lists", MinWidth = 98 };
    private readonly WrapPanel key = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly UniformGrid list = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer scroll;
    private readonly DockPanel below;
    private readonly TextBlock name = Block("BodyText"), path = Block("NoteText"), size = Block("BodyText");
    private MapColors colours;
    private MapSource? disk;
    private DiskTreeSnapshot? shot;
    private DiskTreeNode? node, pointed, kinds; // Kinds: the open disk by types, made when it is asked for.
    private int turn, listed = -1; // Turn: an answer that comes too late belongs to another disk.
    private bool ending, loading, broken;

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
        var plate = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = disks, HorizontalAlignment = HorizontalAlignment.Left };
        plate.SetResourceReference(Border.BackgroundProperty, "Line");
        BusyGarden.Wpf.Sign.SetIcon(settings, "settings");
        settings.Click += (_, _) => app.ShowSettings(settings);
        check.SetResourceReference(StyleProperty, "Primary");
        check.Padding = new Thickness(18, 0, 18, 0);
        up.Click += (_, _) => Up();
        all.Click += (_, _) => { foreach (var one in app.Disks) app.Check(one); };
        check.Click += (_, _) => { if (disk != null) app.Check(disk); };
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in new[] { up, all, check, settings })
        {
            button.Margin = new Thickness(4, 0, 0, 0);
            acts.Children.Add(button);
        }
        DockPanel.SetDock(sign, Dock.Left);
        DockPanel.SetDock(acts, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(16, 8, 12, 8), Children = { acts, sign, plate } };
        // A narrow window has the buttons in a line of their own, and a low one has a shorter list: the map needs the place more.
        SizeChanged += (_, _) =>
        {
            disks.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            acts.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var fits = disks.DesiredSize.Width + acts.DesiredSize.Width + 110 < ActualWidth;
            DockPanel.SetDock(acts, fits ? Dock.Right : Dock.Bottom);
            acts.HorizontalAlignment = fits ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            acts.Margin = new Thickness(0, fits ? 0 : 6, 0, 0);
            below!.Height = ActualHeight < 680 ? 96 : 148;
        };

        noteAct.Click += (_, _) => { if (disk != null) app.Check(disk, withRights: true); };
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
        view.Left += Up;
        view.Settled += () => Foot();

        var tabs = new UniformGrid { Rows = 1, Children = { folders, types } };
        foreach (var tab in new[] { folders, types })
        {
            tab.SetResourceReference(StyleProperty, "Choice");
            tab.Checked += (_, _) => Regroup();
        }
        var tabPlate = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = tabs, VerticalAlignment = VerticalAlignment.Top };
        tabPlate.SetResourceReference(Border.BackgroundProperty, "Line");
        DockPanel.SetDock(tabPlate, Dock.Left);
        var above = new DockPanel { Margin = new Thickness(12, 8, 12, 4), Children = { tabPlate, key } };
        scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(8, 0, 4, 4) };
        scroll.SizeChanged += (_, _) => list.Columns = Math.Max(2, (int)(scroll.ActualWidth / 200));

        // The message takes its place from the list: the map keeps its size, or its flowers would have to begin anew.
        DockPanel.SetDock(note, Dock.Top);
        below = new DockPanel { Height = 148, Children = { note, scroll } };

        BusyGarden.Wpf.Sign.SetIcon(copy, "copy");
        copy.Click += (_, _) => Copy();
        name.FontWeight = FontWeights.SemiBold;
        path.SetResourceReference(FontFamilyProperty, "MonoFont");
        foreach (var line in new[] { name, path }) (line.TextWrapping, line.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        (size.VerticalAlignment, size.Margin) = (VerticalAlignment.Center, new Thickness(16, 0, 0, 0));
        DockPanel.SetDock(size, Dock.Right);
        DockPanel.SetDock(copy, Dock.Left);
        copy.Margin = new Thickness(0, 0, 8, 0);
        var foot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 7, 16, 8), Child = new DockPanel { Children = { copy, size, new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinHeight = 40, Children = { name, path } } } } };
        foot.SetResourceReference(Border.BorderBrushProperty, "Line");

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        foreach (var bottom in new UIElement[] { foot, below, above }) { DockPanel.SetDock(bottom, Dock.Bottom); body.Children.Add(bottom); }
        body.Children.Add(new Grid { Margin = new Thickness(6, 0, 6, 0), MinHeight = 120, Children = { view, empty } });
        Content = body;

        app.Theme.Changed += Repaint;
        Speech.Changed += Reword;
        app.Read += Progress;
        app.Ended += Done;
        Closed += (_, _) =>
        {
            app.Theme.Changed -= Repaint;
            Speech.Changed -= Reword;
            app.Read -= Progress;
            app.Ended -= Done;
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) Progress(); }; // The day may have changed: «today» is another word now.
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
        if (app.Still || !IsVisible || WindowState == WindowState.Minimized || RestoreBounds is not { IsEmpty: false } at) return;
        (app.Settings.MapMaximized, app.Settings.MapPlace, app.Settings.Disk) = (WindowState == WindowState.Maximized, [at.Left, at.Top, at.Width, at.Height], disk?.ShortName);
        app.Settings.Save();
    }

    /// <summary>Out of the icon near the clock.</summary>
    internal void Open() => FrameFlight.Open(this, sign, app.NearClock);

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
        else return;
        e.Handled = true;
    }

    private void Repaint()
    {
        colours = new(app.Theme.Dark);
        view.Paint();
        Legend();
        List();
    }

    private void Reword()
    {
        Title = Phrases.Name;
        (up.Content, all.Content) = (Speech.Text("map.back"), Speech.Text("map.check-all"));
        (folders.Content, types.Content) = (Speech.Text("map.folders"), Speech.Text("map.types"));
        settings.ToolTip = Speech.Text("menu.settings");
        copy.ToolTip = Speech.Text("map.copy");
        AutomationProperties.SetName(settings, Speech.Text("menu.settings"));
        AutomationProperties.SetName(copy, Speech.Text("map.copy"));
        AutomationProperties.SetName(view, Speech.Text("map.name"));
        AutomationProperties.SetName(list, Speech.Text("map.list"));
        Legend();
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

    private void Legend()
    {
        key.Children.Clear();
        foreach (var kind in Enum.GetValues<FileKind>())
        {
            var spot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = colours.Brush(colours.Of(kind)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var words = Block("NoteText");
            (words.Text, words.TextWrapping) = (Phrases.Kind(kind), TextWrapping.NoWrap);
            key.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 14, 2), Children = { spot, words } });
        }
    }

    // ---------------------------------------------------------------- the disks
    /// <summary>The list of the disks has changed: WSL is watched or is not any more.</summary>
    internal void ShowDisks()
    {
        disks.Children.Clear();
        buttons.Clear();
        foreach (var one in app.Disks)
        {
            var (title, stage, marks) = (Block("BodyText"), Block("NoteText"), new Marks());
            (title.Text, title.FontWeight, stage.TextWrapping) = (one.ShortName, FontWeights.SemiBold, TextWrapping.NoWrap);
            var button = new RadioButton { GroupName = "Disks", Content = new StackPanel { Children = { title, stage, marks } }, IsChecked = one == disk };
            button.SetResourceReference(StyleProperty, "DiskChoice");
            button.Checked += (_, _) => Choose(one);
            button.Click += (_, _) => Whole(one);
            buttons[one] = (button, title, stage, marks);
            disks.Children.Add(button);
        }
        if (disk != null && buttons.ContainsKey(disk)) return;
        var first = app.Disks.FirstOrDefault(one => one.ShortName == app.Settings.Disk) ?? app.Disks.FirstOrDefault();
        if (first != null) buttons[first].Button.IsChecked = true;
    }

    internal async void Choose(MapSource next)
    {
        (disk, shot, node, kinds, broken) = (next, null, null, null, false);
        var mine = ++turn;
        Point(null);
        loading = false;
        if (next.Running) { view.Watch(); listed = -1; Progress(); return; }
        if (next.ReadAt == null) { view.Clear(); Progress(); List(); return; }
        loading = true;
        Progress();
        var tree = await Load(next);
        if (mine != turn) return;
        loading = false;
        if (tree == null) { broken = true; view.Clear(); }
        else
        {
            shot = tree;
            node = Root;
            view.Show(node!, Order(node!));
        }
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
        foreach (var (one, (button, title, stage, marks)) in buttons)
        {
            var reading = one.Reading;
            if (stage.Text != reading.Text) stage.Text = reading.Text;
            marks.Share = reading.Stage == ScanStage.Reading ? reading.Share ?? 0 : null;
            AutomationProperties.SetName(button, $"{one.ShortName}, {reading.Text}");
        }
        all.IsEnabled = app.Disks.Any(one => !one.Running);
        var now = disk?.Reading;
        var busy = now?.Stage == ScanStage.Reading;
        (check.IsEnabled, check.Content) = (disk != null && !busy, busy ? Speech.Text("map.checking") : Speech.Text("map.check"));
        up.IsEnabled = !busy && node?.Parent != null;
        if (busy)
        {
            if (!view.Reading)
            {
                (shot, node, kinds, loading) = (null, null, null, false);
                turn++;
                view.Watch();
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

    private void Tell(ScanReading? now)
    {
        var (title, more) = now switch
        {
            null => (Speech.Text("map.no-disks"), ""),
            { Stage: ScanStage.Reading } => ("", ""),
            _ when loading => ("", ""),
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
        var words = now?.Stage == ScanStage.Reading ? "" : failed ? Speech.Text("map.failed-old", disk!.LastError!.ToString())
            : hidden && disk!.ElevationRefused ? Speech.Text("map.refused", Units.Bytes(shot!.UnaccountedBytes))
            : hidden ? Speech.Text("map.hidden", Units.Bytes(shot!.UnaccountedBytes)) : "";
        noteText.Text = words;
        noteAct.Content = Speech.Text("map.with-rights");
        noteAct.Visibility = hidden && !disk!.ElevationRefused ? Visibility.Visible : Visibility.Collapsed;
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
            view.Finish(node!, tree.ReadOrder);
        }
        Progress();
        List();
    }

    // ---------------------------------------------------------------- the folders
    internal void Open(DiskTreeNode next)
    {
        if (app.IsWsl(next))
        {
            var wsl = buttons.FirstOrDefault(one => one.Key.ShortName == "WSL").Value.Button;
            if (wsl != null) wsl.IsChecked = true;
            return;
        }
        if (next.Children.Count == 0) return;
        node = next;
        view.Show(next, Order(next));
        Point(null);
        up.IsEnabled = next.Parent != null;
        List();
    }

    /// <summary>The whole disk, by folders or by types.</summary>
    private DiskTreeNode? Root => shot == null ? null : types.IsChecked == true ? kinds ??= KindTree.Of(shot, Phrases.Kind, Phrases.Type) : shot.Tree;

    private IReadOnlyList<string>? Order(DiskTreeNode one) => one == shot?.Tree ? shot?.ReadOrder : null;

    /// <summary>For the tests, as a click on the tab.</summary>
    internal void ByTypes(bool on) => (on ? types : folders).IsChecked = true;

    private void Regroup()
    {
        if (Root is { } root && disk?.Running != true)
        {
            node = root;
            view.Show(root, Order(root));
            Point(null);
            up.IsEnabled = false;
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

    private void Copy()
    {
        if ((pointed ?? node)?.FullPath is not { Length: > 0 } at) return;
        try { Clipboard.SetText(at); }
        catch (ExternalException) { return; } // Another program holds the clipboard.
        size.Text = Speech.Text("map.copied");
    }

    private void Foot()
    {
        copy.IsEnabled = (pointed ?? node)?.FullPath is { Length: > 0 };
        if (disk?.Reading is { Stage: ScanStage.Reading } now)
        {
            name.Text = now.Files == 0 ? Speech.Text("map.starting", Phrases.Letter(disk.ShortName)) : Speech.Text("map.reading", Phrases.Letter(disk.ShortName));
            path.Text = disk.CurrentPath ?? "";
            size.Text = now.UsedBytes > 0 ? Speech.Text("map.read-of", now.Text, Units.Bytes(now.Bytes), Units.Bytes(now.UsedBytes)) : now.Text;
            return;
        }
        if (node == null && loading) return;
        if ((pointed ?? node) is not { } at) { (name.Text, path.Text, size.Text) = ("", "", ""); return; }
        name.Text = at.Parent == null ? disk!.ShortName : at.DisplayName;
        path.Text = at.FullPath;
        var files = at.IsDirectory || at.Kind == "o" ? Speech.Text("files", Phrase.Number(at.Files)) : "";
        size.Text = files == "" ? Units.Bytes(at.Size) : Speech.Text("map.size-files", Units.Bytes(at.Size), files);
    }

    /// <summary>What is inside, by folders or by types. While a disk is being read, its folders get their weight one after another and stay in their places.</summary>
    private void List()
    {
        if (list == null || scroll == null) return;
        var reading = disk?.Running == true;
        types.IsEnabled = !reading;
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
            button.Click += (_, _) => Open(at);
            button.MouseEnter += (_, _) => On();
            button.MouseLeave += (_, _) => Off();
            button.GotKeyboardFocus += (_, _) => On();
            button.LostKeyboardFocus += (_, _) => Off();
            if (at.Children.Count == 0 && !app.IsWsl(at)) button.Cursor = Cursors.Arrow;
        }
        else button.Cursor = Cursors.Arrow;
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
