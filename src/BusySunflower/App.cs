using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;
using DiskSpaceMonitor;
using Microsoft.Win32;

namespace BusySunflower;

/// <summary>The sunflower near the clock, its menu, the map and the settings, and what watches the disks for them.</summary>
internal sealed class App(Services services, bool demo, bool updated) : Application
{
    private static readonly TimeSpan PollTime = TimeSpan.FromSeconds(5), ReadingTime = TimeSpan.FromSeconds(.5);
    private readonly DispatcherTimer poll = new(DispatcherPriority.Background) { Interval = PollTime }, watch = new(DispatcherPriority.Background) { Interval = ReadingTime },
        tidy = new(DispatcherPriority.ContextIdle) { Interval = TimeSpan.FromSeconds(10) };
    private readonly Dictionary<MapSource, (long Since, bool Admin)> reading = [];
    private readonly HashSet<MapSource> admin = [];
    private AppLogger logger = null!;
    private DrawingLog? drawn;
    private SpaceMonitor? monitor;
    private WslAgentManager? agent;
    private WslMapSource? wslDisk;
    private OldCopy? old;
    private TrayIcon? tray;
    private TrayMenu? menu;
    private TrayHint? hint;
    private MapWindow? map;
    private SettingsWindow? settings;
    private AgentState? agentWas;
    private string? python;
    private (string, PlantPose, bool)? near;
    private string? found;
    private MapSource? asking;
    private bool closing, pretended, told, wanted;

    internal AppSettings Settings { get; private set; } = new();
    internal MonitorConfig Config { get; private set; } = new();
    internal Services Services => services;
    internal Theme Theme { get; private set; } = null!;
    internal bool Demo => demo;

    /// <summary>What is known about the disks now.</summary>
    internal MonitorState State { get; private set; } = new();

    /// <summary>Every disk that can be read, whichever one is open.</summary>
    internal IReadOnlyList<MapSource> Disks { get; set; } = [];

    /// <summary>Only pictures are needed: no icon near the clock and nothing is watched.</summary>
    internal bool Still { get; init; }

    /// <summary>The state of the disks has been asked again.</summary>
    internal event Action? Polled;
    /// <summary>A disk is being read, twice a second.</summary>
    internal event Action? Read;
    /// <summary>A disk has been read, or it could not be.</summary>
    internal event Action<MapSource>? Ended;
    /// <summary>A disk is being read from the beginning again, now with the rights.</summary>
    internal event Action<MapSource>? Again;

    private static string ConfigFile => AppFolder.Of("config.json");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (Still) return;
        var first = !AppSettings.Exist;
        DataLocation? location = null;
        if (!demo)
        {
            location = DataMigration.Run(AppFolder.Path, DataMigration.StartupDirectory()); // Beside the old program its data may lie.
            AppFolder.Path = location.Directory;
            if (File.Exists(Path.Combine(services.App.InstallRoot!, "unins000.exe"))) StartupRegistration.TakeOver(); // Only an installed one, not a trial from a folder.
        }
        Settings = AppSettings.Load();
        Settings.Saved = TellState;
        if (!AppSettings.Exist) Settings.Save(); // Also when a broken file was put aside.
        Prepare();
        Animations.User = Settings.Animation;
        DispatcherUnhandledException += (_, error) =>
        {
            services.Log(BusyGarden.Support.Crash.Operation, error.Exception);
            error.Handled = tray != null; // Once it lives near the clock, one failed action does not end it.
        };
        if (location?.Error is { } moving) logger.Error("Data migration failed", moving);

        tray = new TrayIcon(Mood.Clock(new(), false), Phrases.Name);
        tray.MenuAsked += () => { hint?.Leave(); menu!.Toggle(tray.Bounds()); };
        tray.OpenAsked += () => { menu!.Dismiss(); ShowMap(); };
        services.Checked += Fill;
        Tell();
        Speech.Changed += Tell;

        Phrase? problem = null;
        if (demo) Pretend();
        else
        {
            var kept = File.Exists(ConfigFile);
            Config = MonitorConfig.Load(ConfigFile, out problem);
            found = problem != null ? "broken" : kept ? "read" : "new";
            Watch();
            poll.Tick += (_, _) => Poll();
            poll.Start();
            Poll();
        }
        watch.Tick += (_, _) => Look();
        tidy.Tick += (_, _) => Tidy();

        old = demo || AppFolder.Mark != "" ? null : new OldCopy(); // A trial with its own data is not in the way of the earlier program.
        var result = services.Install.TakeResult(updated);
        if (result?.Error is { } failed)
        {
            ShowSettings(null, SettingsWindow.Update);
            settings!.Failed(failed);
        }
        else if (result?.Version is { } version) Say(Speech.Text("hint.updated"), Speech.Text("hint.updated-more", version.Product, version.Build));
        else if (old?.Runs == true) Say(Speech.Text("hint.old"), Speech.Text("hint.old-more"));
        else if (problem != null) Say(Speech.Text("hint.config"), problem.ToString());
        else if (first) Say(Speech.Text("hint.first"), Speech.Text("hint.first-more"));
        if (demo && result?.Error == null || wanted) ShowMap();
        services.Start();
        services.Run.Ready();
        found ??= "made up";
        told = true;
        TellState();
        TellPlace();
        DrawingCost.Saved += (saving, share) => services.Run.Add("drawing", null, ("saving", saving.ToString()), ("core_percent", Math.Round(share * 100)));
        SystemEvents.PowerModeChanged += Slept;
        SystemEvents.SessionSwitch += Locked;
        SystemEvents.DisplaySettingsChanged += Rearranged;
        SessionEnding += (_, _) => services.Run.Exit("windows");
    }

    // ---------------------------------------------------------------- the journal
    /// <summary>What is chosen, by name: the file of settings itself may hold paths. See "Повторить сбой по отчёту" in docs/how-it-works.md.</summary>
    private void TellState()
    {
        if (!told) return; // Not all is read yet.
        services.Run.State(("settings", Settings.Found), ("config", found!), ("theme", Settings.Theme), ("pair", Settings.Pair ?? "own"), ("language", Settings.Language), ("animation", Settings.Animation),
            ("check_updates", Settings.CheckUpdates), ("hints", Settings.Hints), ("map_maximized", Settings.MapMaximized), ("disk", Settings.Disk switch { null => "none", "WSL" => "wsl", _ => "windows" }),
            ("with_windows", WithWindows), ("wsl", Config.WslEnabled), ("wsl_system", Config.WslDistribution == "auto" ? "auto" : "own"), ("wsl_seconds", Config.WslAgentIntervalSeconds),
            ("watched_disks", Config.Drives.Count), ("disks", Disks.Count), ("limits", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Config.WarningFreeGiB}/{Config.CriticalFreeGiB}/{Config.EmergencyFreeGiB}")));
    }

    private async void TellPlace()
    {
        var dark = Theme.Dark;
        services.Run.Add("place", null, await Task.Run(() => Place.LookAsync(dark, demo)));
    }

    private void Slept(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) services.Run.Add("system", null, ("what", e.Mode == PowerModes.Suspend ? "sleeps" : "woke"));
    }

    private void Locked(object sender, SessionSwitchEventArgs e) => services.Run.Add("system", null, ("what", e.Reason.ToString()));
    private void Rearranged(object? sender, EventArgs e) => services.Run.Add("system", null, ("what", "screens"), ("screens", Place.Screens()));


    private void Prepare()
    {
        Speech.Load(typeof(App).Assembly);
        Phrase.Say = Speech.Text;
        Speech.Choose(AppSettings.Choice<LanguageChoice>(Settings.Language));
        using (var icons = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("icons.json")!)) Icons.Register(icons.ReadToEnd());
        var pair = Colors.Current.Pairs.Any(pair => pair.Id == Settings.Pair) ? Settings.Pair : null;
        Theme = Theme.Attach(this, "sunflower", pair, AppSettings.Choice<ThemeChoice>(Settings.Theme));
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/BusySunflower;component/Themes/Map.xaml") });
        services.Daily = () => Settings.CheckUpdates;
        logger = new AppLogger(AppFolder.Of("monitor.log"));
    }

    // ---------------------------------------------------------------- the disks
    private void Watch()
    {
        agent?.Dispose();
        agent = Config.WslEnabled ? new(Config.WslDistribution, Path.Combine(AppContext.BaseDirectory, "wsl", "agent.py"), AppFolder.Path, Config.WslAgentIntervalSeconds, logger, new TimedWsl(services.Run, new WslCommands())) : null;
        monitor = new(Config, new HistoryStore(AppFolder.Of("history.csv"), Config.HistoryRetentionDays, logger), agent, logger);
        wslDisk = agent == null ? null : new WslMapSource(agent, logger);
        var disks = Disks.OfType<WindowsMapSource>().Cast<MapSource>().ToList(); // One of them may be being read.
        if (disks.Count == 0)
            disks.AddRange(DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive => new WindowsMapSource(drive.Name, AppFolder.Path, logger)));
        if (wslDisk != null) disks.Add(wslDisk);
        foreach (var gone in reading.Keys.Except(disks).ToArray()) reading.Remove(gone);
        Disks = disks;
        // A map that is already there is kept fresh from the start; asking a disk that sleeps may take seconds.
        foreach (var disk in disks.Where(disk => disk is { ReadAt: not null, Changes: not null })) Task.Run(disk.Changes!.Start);
        map?.ShowDisks();
    }

    private void Poll()
    {
        if (closing || monitor == null) return;
        State = monitor.Poll(DateTimeOffset.UtcNow);
        wslDisk?.Update(State.Wsl?.TreeScan, State.Wsl?.UsedGiB ?? 0);
        foreach (var disk in Disks.OfType<WindowsMapSource>())
            if (State.Drives.Any(one => one.Error == null && one.Name.TrimEnd('\\') == disk.ShortName)) disk.Measure();
        if (State.Wsl is { } inside) wslDisk?.History.Sample((long)(inside.UsedGiB * (1L << 30)));
        if (agent != null && agent.State != agentWas && agent.State != AgentState.Starting)
        {
            agentWas = agent.State;
            var trouble = agent.State != AgentState.Unavailable ? null : agent.LastExit == null ? "AgentNotStarted" : "AgentEnded";
            services.Log("wsl_agent", trouble, ("state", agent.State.ToString()), ("step", trouble == null ? "none" : agent.Step), ("reason", agent.Status.Key), ("exit_code", agent.LastExit?.ToString() ?? "none"));
        }
        if (State.Wsl?.Python is { } found && found != python && Version.TryParse(found, out _)) services.Run.Add("place", null, ("python", python = found)); // WSL is not woken to ask.
        if (State.Alerts.Count > 0 && Settings.Hints) Say(State.Alerts[0].ToString(), string.Join("\n", State.Alerts.Skip(1).Select(alert => alert.ToString()).Append(Speech.Text("hint.look"))));
        Show();
        Polled?.Invoke();
        if (map == null) return;
        drawn ??= new(logger.Info, more => services.Run.Add("drawing_cost", null, more));
        drawn.Look(Animations.Now, DrawingCost.Spent(),
            !map.IsVisible ? DrawingLog.Hidden : map.WindowState == WindowState.Minimized ? DrawingLog.Minimized : Covering.Hidden(map) ? DrawingLog.Covered : DrawingLog.Seen, map.Scene);
    }

    /// <summary>Asks at once, by the menu.</summary>
    internal void PollNow()
    {
        Poll();
        Say(Phrases.State(State, Config), Mood.Worst(State) is { } disk ? Speech.Text("disks.free-of", Units.GiB(disk.FreeGiB), Units.GiB(disk.TotalGiB)) : Speech.Text("state.unknown-more"));
    }

    // The disks are asked every five seconds, but a picture is drawn only when it has become another one.
    private void Show()
    {
        var (tip, pose, alarm) = (Phrases.Tip(State, Config), Mood.Pose(State, Config), State.Level == DangerLevel.Emergency);
        pose = pose with { Fill = Math.Round(pose.Fill, 2), Mood = Math.Round(pose.Mood, 2) };
        if ((tip, pose, alarm) != near) tray?.Update(tip, Mood.Clock(pose, alarm));
        near = (tip, pose, alarm);
        menu?.SetState(Phrases.State(State, Config));
    }

    /// <summary>Reads a disk. The rights of the administrator are asked for only when the user has chosen them for this disk.</summary>
    internal void Check(MapSource disk, bool withRights = false)
    {
        if (withRights) admin.Add(disk);
        if (disk.Running || reading.ContainsKey(disk))
        {
            if (!withRights || !disk.CanElevate || disk.ElevationRefused || disk.WithRights || asking != null) return;
            // It is being read already, but without the rights: it begins anew with them, if Windows gets a yes.
            asking = disk;
            try { disk.StartScan(true); }
            finally { asking = null; }
            if (!disk.WithRights) return;
            reading[disk] = (Stopwatch.GetTimestamp(), true);
            services.Log("disk_read_start", null, ("admin", true), ("wsl", false));
            Again?.Invoke(disk);
            return;
        }
        reading[disk] = (Stopwatch.GetTimestamp(), admin.Contains(disk));
        services.Log("disk_read_start", null, ("admin", admin.Contains(disk)), ("wsl", disk is WslMapSource));
        try
        {
            // Windows asks for the rights here and answers other events meanwhile: until then the reading has not begun, so it has not ended either.
            asking = disk;
            disk.StartScan(admin.Contains(disk));
            reading[disk] = (Stopwatch.GetTimestamp(), admin.Contains(disk));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            reading.Remove(disk);
            services.Log("disk_read", error);
            Say(Speech.Text("map.failed"), Speech.Text("scan.failed"));
            return;
        }
        finally { asking = null; }
        watch.Start();
        Read?.Invoke();
    }

    private void Look()
    {
        if (closing) return;
        if (wslDisk != null && agent != null && reading.ContainsKey(wslDisk)) wslDisk.Update(agent.Read()?.TreeScan, State.Wsl?.UsedGiB ?? 0);
        foreach (var disk in reading.Keys.Where(disk => disk != asking && !disk.Running).ToArray())
        {
            var (since, rights) = reading[disk];
            reading.Remove(disk);
            services.Log("disk_read", disk.LastError == null ? null : "NotRead", ("ms", (long)Stopwatch.GetElapsedTime(since).TotalMilliseconds), ("admin", rights), ("wsl", disk is WslMapSource), ("reason", disk.LastError?.Key ?? "none"), ("refused", disk.ElevationRefused));
            Ended?.Invoke(disk);
        }
        if (reading.Count == 0)
        {
            watch.Stop();
            TidySoon();
        }
        Read?.Invoke();
    }

    /// <summary>A disk has been read or the map is hidden: soon nothing moves, and what was needed for that goes back to Windows.
    /// Otherwise the program would keep hundreds of megabytes near the clock all day.</summary>
    internal void TidySoon()
    {
        tidy.Stop();
        tidy.Start();
    }

    private void Tidy()
    {
        if (reading.Count > 0 || map?.View.Moving(Animations.Now) == true) return; // It asks again in a while.
        tidy.Stop();
        foreach (var disk in Disks) disk.Forget();
        Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true));
    }

    internal bool HasWsl => agent != null || demo || Still;
    internal bool CanAnalyze => monitor?.CanAnalyze(DateTimeOffset.UtcNow) == true;

    internal void Analyze()
    {
        monitor?.AnalyzeDirectories(DateTimeOffset.UtcNow);
        Poll();
    }

    internal async Task RestartAgent()
    {
        if (agent == null) return;
        await agent.RestartAsync();
        Poll();
    }

    /// <summary>The limits or WSL have been chosen anew.</summary>
    /// <returns>False when the disk did not take it.</returns>
    internal bool KeepConfig(bool wsl = false)
    {
        var saved = demo || Still || Config.Save(ConfigFile);
        if (wsl && !demo && !Still) Watch();
        TellState();
        if (demo || Still) Show();
        else Poll();
        return saved;
    }

    /// <summary>How much is free on a disk, in words, or null when it is not watched.</summary>
    internal string? Free(MapSource disk)
    {
        if (disk.ShortName == "WSL") return State.Wsl is { } wsl ? Speech.Text("disks.free-of", Units.GiB(Metrics.EffectiveWslFree(wsl.AvailableGiB, State.Vhdx?.HostFreeGiB)), Units.GiB(wsl.TotalGiB)) : null;
        return State.Drives.FirstOrDefault(one => one.Name.TrimEnd('\\') == disk.ShortName) is { } known ? Speech.Text("disks.free-of", Units.GiB(known.FreeGiB), Units.GiB(known.TotalGiB)) : null;
    }

    /// <summary>The taken share of a disk.</summary>
    internal double Full(MapSource disk) => (disk.ShortName == "WSL" ? State.Wsl?.UsedPercent : State.Drives.FirstOrDefault(one => one.Name.TrimEnd('\\') == disk.ShortName)?.UsedPercent) / 100 ?? .6;

    /// <summary>A file that is the disk of WSL.</summary>
    internal bool IsWsl(DiskTreeNode node) => node.Kind == "f" && node.Name.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase) && Disks.Any(disk => disk.ShortName == "WSL")
        && (demo || Still || string.Equals(node.FullPath, State.Vhdx?.Path, StringComparison.OrdinalIgnoreCase));

    /// <summary>For a look at the program and for pictures: made-up disks.</summary>
    internal void Pretend(double free = 120)
    {
        if (Theme == null)
        {
            Prepare();
            watch.Tick += (_, _) => Look();
            services.Checked += Fill;
            Tell();
            Speech.Changed += Tell;
        }
        if (Disks.Count == 0) Disks = DemoDisk.All();
        var now = DateTimeOffset.Now;
        DiskReading Made(string name, double total, double left, Trend trend) => new(name, total, total - left, left, (total - left) / total * 100, trend, Metrics.Level(left, Config));
        var c = Made("C:\\", 256, free, free < 30 ? new(.6, .12, TimeSpan.FromMinutes(free / .12)) : new(0, 0, null));
        State = new()
        {
            Drives = [c, Made("D:\\", 512, 171, new(0, 0, null))], MinFreeGiB = free, Level = c.Level, WslStatus = new("wsl.works"),
            Vhdx = new("D:\\wsl\\ext4.vhdx", 88.4, 75.6, 171), WslTrend = new(0, 0, null),
            Wsl = new()
            {
                SchemaVersion = 1, Timestamp = now, TotalGiB = 251, UsedGiB = 75.6, AvailableGiB = 162.6, FreeGiB = 175.4, ReservedGiB = 12.8, UsedPercent = 31.7, TotalWriteBytesPerSecond = 3_400_000,
                Processes = [new() { Pid = 1204, Command = "python3", WriteBytesPerSecond = 2_900_000 }, new() { Pid = 988, Command = "node", WriteBytesPerSecond = 500_000 }],
                Directories = [new() { Path = "/home", SizeGiB = 46.1 }, new() { Path = "/usr", SizeGiB = 8.3 }, new() { Path = "/var", SizeGiB = 4.1 }], DirectoryAnalysisTimestamp = now.AddMinutes(-12),
            },
        };
        Show();
        Polled?.Invoke();
    }

    // ---------------------------------------------------------------- choices
    /// <summary>The start together with Windows. A trial copy does not touch it.</summary>
    internal bool WithWindows
    {
        get => demo || Still ? pretended : StartupRegistration.IsEnabled();
        set
        {
            if (demo || Still) pretended = value;
            else StartupRegistration.SetEnabled(value);
            TellState();
        }
    }

    internal bool OldRuns => old?.Runs == true;

    /// <summary>All settings as at the first start. The history of the disks and the maps stay.</summary>
    /// <returns>False when the disk did not take them.</returns>
    internal bool Reset()
    {
        Settings = new() { Saved = TellState };
        var watched = Config.WslEnabled;
        Config.ResetChoices();
        var saved = Settings.Save() & KeepConfig(wsl: watched != Config.WslEnabled);
        if (WithWindows) WithWindows = false;
        Animations.User = Settings.Animation;
        Theme.Choose(ThemeChoice.System);
        Theme.ChoosePair(Theme.Flower.Pair ?? Theme.Flower.Id);
        Speech.Choose(LanguageChoice.System); // The last: the windows read everything again after it.
        return saved;
    }

    /// <summary>The cross only hides the windows, so here everything is closed for good.</summary>
    /// <param name="why">For the journal.</param>
    internal void End(string why = "person")
    {
        services.Run.Exit(why);
        closing = true;
        map?.CloseForGood();
        settings?.CloseForGood();
        menu?.CloseForGood();
        hint?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        closing = true;
        SystemEvents.PowerModeChanged -= Slept; // They are static and would keep the program.
        SystemEvents.SessionSwitch -= Locked;
        SystemEvents.DisplaySettingsChanged -= Rearranged;
        poll.Stop();
        watch.Stop();
        tidy.Stop();
        settings?.Stop();
        tray?.Dispose();
        agent?.Dispose();
        foreach (var disk in Disks) disk.Changes?.Dispose();
        old?.Dispose();
        base.OnExit(e);
    }

    // ---------------------------------------------------------------- near the clock
    private void Say(string words, string more) => hint!.Say(words, more, tray!.Bounds(), longer: true);

    /// <summary>The menu and the hint have their language from the beginning, so another one brings new ones.</summary>
    private void Tell()
    {
        if (closing) return;
        menu?.CloseForGood();
        hint?.Close();
        menu = new TrayMenu(Phrases.Name) { Unwatched = Still, Sign = new FlowerSign { Width = 30, Height = 30, BloomOnHover = true } };
        hint = new TrayHint(Phrases.Name) { Sign = new FlowerSign() };
        hint.Clicked += ShowMap;
        Show();
        Fill();
    }

    internal TrayMenu? Menu => menu;
    internal TrayHint? Hint => hint;

    private void Fill()
    {
        if (closing || menu == null) return;
        var fresh = services.HasUpdate ? Speech.Text("menu.new-version") : null;
        menu.Items =
        [
            new(Speech.Text("menu.map"), ShowMap) { Icon = "map" },
            new(Speech.Text("menu.check"), PollNow) { Icon = "look" },
            new(Speech.Text("menu.update"), () => ShowSettings(null, SettingsWindow.Update)) { Icon = "update", Dot = fresh },
            new(Speech.Text("menu.settings"), () => ShowSettings(null)) { Icon = "settings" },
            new(Speech.Text("menu.exit"), () => End()) { Icon = "power", Separated = true },
        ];
    }

    internal async void ShowMap()
    {
        if (closing) return;
        if (menu == null) { wanted = true; return; } // A second copy may ask before this one is ready.
        hint?.Leave();
        map ??= MakeMap();
        if (!map.IsVisible && !map.Ready.IsCompleted)
        {
            // The window comes with its map in it: a little later, but without an empty one first.
            await Task.WhenAny(map.Ready, Task.Delay(MapWindow.Patience));
            if (closing) return;
        }
        if (map.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(map); // Also over the whole screen, if it was.
        map.Open();
    }

    /// <param name="from">The button that asks; null is the menu near the clock.</param>
    internal void ShowSettings(FrameworkElement? from, int? section = null)
    {
        if (closing) return;
        hint?.Leave();
        settings ??= MakeSettings();
        if (section is { } chosen) settings.Section = chosen;
        if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
        if (settings.IsVisible)
        {
            settings.Activate();
            return;
        }
        if (from != null) settings.OpenFrom(from);
        else settings.OpenFrom(NearClock);
    }

    /// <summary>Where the windows fly from and back to.</summary>
    internal Rect? NearClock() => tray?.Bounds() is { } at ? new Rect(at.X, at.Y, at.Width, at.Height) : null;

    /// <summary>For pictures: outside the screen.</summary>
    internal (MapWindow Map, SettingsWindow Settings) Aside(int left)
    {
        (map, settings) = (MakeMap(), MakeSettings());
        settings.AppearOnShow = false;
        foreach (var each in new Window[] { map, settings })
        {
            (each.WindowStartupLocation, each.Left, each.Top) = (WindowStartupLocation.Manual, left, 0);
            (each.ShowActivated, each.ShowInTaskbar) = (false, false);
            each.Show();
        }
        return (map, settings);
    }

    private MapWindow MakeMap() => Dress(new MapWindow(this));
    private SettingsWindow MakeSettings() => Dress(new SettingsWindow(this));

    private T Dress<T>(T made) where T : Window
    {
        void Paint() => made.Icon = IconPicture.ForWindow(Mood.Clock(new(), false));
        Paint();
        Theme.IconChanged += Paint; // The windows live as long as the program.
        return made;
    }
}
