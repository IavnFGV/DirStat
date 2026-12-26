using System.Windows;
using System.Windows.Controls;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>How the disks are: the flower of the worst one, a line for each, and what is known about WSL.</summary>
internal sealed class DisksPage : StackPanel
{
    private readonly App app;
    private readonly MoodView flower = new();
    private readonly TextBlock title = Block("PageText"), more = Block("BodyText");
    private readonly StackPanel lines = new(), wsl = new() { Margin = new Thickness(0, 20, 0, 0) };
    private readonly TextBlock wslTitle = Block("SectionText"), wslState = Block("BodyText"), wslMore = Block("NoteText");
    private readonly TextBlock writersTitle = Block("SectionText"), writers = Block("BodyText"), foldersTitle = Block("SectionText"), folders = Block("BodyText");
    private readonly Button restart = new() { Margin = new Thickness(0, 0, 6, 0) }, analyze = new();

    internal DisksPage(App app)
    {
        this.app = app;
        Margin = new Thickness(10, 0, 8, 0);
        more.Margin = new Thickness(0, 4, 0, 14);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Children = { title, more, lines } };
        DockPanel.SetDock(flower, Dock.Left);
        Children.Add(new DockPanel { Children = { flower, words } });

        wslState.Margin = wslMore.Margin = new Thickness(0, 4, 0, 0);
        writersTitle.Margin = foldersTitle.Margin = new Thickness(0, 16, 0, 2);
        restart.Click += async (_, _) =>
        {
            restart.IsEnabled = false; // It stands where it is until its work is done.
            try { await app.RestartAgent(); }
            finally { restart.IsEnabled = true; }
        };
        analyze.Click += (_, _) => app.Analyze();
        foreach (var part in new UIElement[] { wslTitle, wslState, wslMore, new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { restart, analyze } }, writersTitle, writers, foldersTitle, folders }) wsl.Children.Add(part);
        Children.Add(wsl);
        app.Polled += Look;
        IsVisibleChanged += (_, _) => Look();
    }

    internal void Reword()
    {
        (wslTitle.Text, writersTitle.Text) = (Speech.Text("wsl.title"), Speech.Text("wsl.writers"));
        (restart.Content, analyze.Content) = (Speech.Text("wsl.restart"), Speech.Text("wsl.analyze"));
        Show();
    }

    private void Look() { if (IsVisible) Show(); }

    private void Show()
    {
        var (state, config) = (app.State, app.Config);
        flower.Pose = Mood.Pose(state, config);
        title.Text = Phrases.State(state, config);
        more.Text = state.Error != null || state.MinFreeGiB == null ? Speech.Text("state.unknown-more") : Phrases.Level(state.Level);

        lines.Children.Clear();
        foreach (var disk in state.Drives)
        {
            var (name, words) = (Block("BodyText"), Block("NoteText"));
            (name.Text, name.FontWeight) = (Phrases.Disk(disk.Name), FontWeights.SemiBold);
            words.Text = disk.Error != null ? Speech.Text("disks.silent")
                : string.Join(". ", new[] { Speech.Text("disks.free-of", Units.GiB(disk.FreeGiB), Units.GiB(disk.TotalGiB)), Phrases.Trend(disk.Trend) }.OfType<string>());
            if (disk.Level >= DangerLevel.Critical) words.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
            lines.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { name, words } });
        }

        wsl.Visibility = app.HasWsl ? Visibility.Visible : Visibility.Collapsed;
        wslState.Text = state.WslStatus.ToString();
        analyze.IsEnabled = app.CanAnalyze;
        var known = state.Wsl;
        var details = new List<string>();
        if (known != null)
        {
            details.Add(Speech.Text("wsl.space", Units.GiB(known.UsedGiB), Units.GiB(Metrics.EffectiveWslFree(known.AvailableGiB, state.Vhdx?.HostFreeGiB))));
            details.Add(Speech.Text("wsl.inside", Units.GiB(known.AvailableGiB), Units.GiB(known.TotalGiB), Units.GiB(known.ReservedGiB)));
            if (Phrases.Trend(state.WslTrend) is { } trend) details.Add(trend);
        }
        if (state.Vhdx is { } file) details.Add(Speech.Text("wsl.file", Units.GiB(file.OnDiskGiB ?? file.SizeGiB), Units.GiB(file.HostFreeGiB ?? 0), file.Path));
        if (known != null) details.Add(Speech.Text("wsl.when", known.Timestamp.LocalDateTime.ToString("t", System.Globalization.CultureInfo.CurrentUICulture)));
        wslMore.Text = string.Join("\n", details);

        var busy = known?.Processes.Where(one => one.WriteBytesPerSecond > 0).Take(8).ToList() ?? [];
        writers.Text = busy.Count == 0 ? Speech.Text("wsl.nobody") : string.Join("\n", busy.Select(one => Speech.Text("wsl.writer", one.Command, one.Pid, Phrases.Speed(one.WriteBytesPerSecond))));
        writersTitle.Visibility = writers.Visibility = known == null ? Visibility.Collapsed : Visibility.Visible;
        var measured = known?.Directories ?? [];
        foldersTitle.Text = known?.DirectoryAnalysisTimestamp is { } at ? Speech.Text("wsl.folders-at", at.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentUICulture)) : Speech.Text("wsl.folders");
        folders.Text = string.Join("\n", measured.Select(one => one.Error == null ? Speech.Text("wsl.folder", one.Path, Units.GiB(one.SizeGiB)) : Speech.Text("wsl.folder-part", one.Path, Units.GiB(one.SizeGiB))));
        foldersTitle.Visibility = folders.Visibility = measured.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Block(string style)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }
}
