using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BusyGarden.Wpf;
using BusySunflower;
using DiskSpaceMonitor;

/// <summary>The words and the windows, with made-up disks and outside the screen. Nothing of the user is touched.</summary>
internal static class AppTests
{
    private static Action<bool, string> Check = null!;

    public static void Run(Action<bool, string> check)
    {
        Check = check;
        Words();
        Files();
        Runs();
        Exception? problem = null;
        var folder = Path.Combine(Path.GetTempPath(), "busy-sunflower-tests-" + Guid.NewGuid().ToString("N"));
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                if (Pictures.Make(folder, Windows, all: false) != 0) problem = Pictures.Problem;
            }
            catch (Exception error) { problem = error; }
        });
        thread.IsBackground = true; // A window that hangs must not hold the whole check.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(2))) throw new TimeoutException("the windows do not end");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        if (problem != null) ExceptionDispatchInfo.Throw(problem);
    }

    private static Dictionary<string, string> Texts(string language)
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream($"texts/{language}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static void Words()
    {
        var (russian, english) = (Texts("ru"), Texts("en"));
        Check(russian.Keys.Order().SequenceEqual(english.Keys.Order()) && russian.Concat(english).All(one => one.Value.Trim() != ""), "both languages have every text");
        static string Places(string text) => string.Join(' ', Regex.Matches(text, @"\{\d\}").Select(one => one.Value).Distinct().Order());
        Check(russian.All(one => Places(one.Value) == Places(english[one.Key])), "both languages have the same places for values");
        Check(!english.Values.Any(text => text.Any(letter => letter is >= 'Ѐ' and <= 'ӿ')), "no Russian in the English texts");
    }

    private static void Runs()
    {
        var was = (AppFolder.Path, AppFolder.Usual);
        var root = Path.Combine(Path.GetTempPath(), "busy-sunflower-runs-" + Guid.NewGuid().ToString("N"));
        (AppFolder.Path, AppFolder.Usual) = (Path.Combine(root, "demo"), root);
        try
        {
            using (var usual = new Services(demo: false))
            {
                var run = usual.Run;
                run.Start("usual", "windows");
                run.State(("theme", "Dark"), ("disks", 3));
                run.State(("theme", "Dark"), ("disks", 3));
                run.State(("theme", "Light"), ("disks", 3));
                foreach (var ms in new[] { 40, 60, 900, 2500, 2600 }) run.Work("wsl_running", "none", TimeSpan.FromMilliseconds(ms));
                run.Work("wsl_running", "TimeoutException", TimeSpan.FromSeconds(20), failed: true);
                run.Exit("windows");
                run.Exit("person");
            }
            using var demo = new Services(demo: true);
            demo.Run.Start("demo", "person");
            var report = BusyGarden.Support.Feedback.Describe(demo.Feedback.Build(true, "", null));
            var lines = demo.Journal.Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement).ToArray();
            string[] Of(string operation, string field) => [.. lines.Where(line => line.GetProperty("operation").GetString() == operation).Select(line => line.GetProperty("attributes").GetProperty(field).ToString())];
            Check(Of("state", "theme").SequenceEqual(["Dark", "Light"]), "the same choices are written once");
            Check(Of("wsl_running", "ms").SequenceEqual(["40", "2500", "20000"]), "a repeated call is written when it is much slower or ends in another way");
            Check(Of("exit", "why").SequenceEqual(["windows"]), "one reason of the end");
            Check(lines.Take(lines.Length - 1).Select(line => line.GetProperty("attributes").GetProperty("run").GetString()).Distinct().Count() == 1, "all lines of one run have its number");
            Check(report.Contains("\"by\":\"windows\"") && report.Contains("\"demo\":true") && !File.Exists(AppFolder.Of("events.jsonl")), "a report from the made-up disks has the journal of the usual start, its own lines are marked");
            Check(Place.LookAsync(true, demo: true).Result is { Length: < 18 } place && Regex.IsMatch((string)place.First(one => one.Item1 == "screens").Item2, @"^(\d+x\d+@\d+ ?)*$"), "the place is told");
            Check(AppFolder.Mark.Length == 17, "a trial with its own data works beside the installed program");
        }
        finally
        {
            (AppFolder.Path, AppFolder.Usual) = was;
            Directory.Delete(root, true);
        }
    }

    private static void Files()
    {
        var was = AppFolder.Path;
        AppFolder.Path = Path.Combine(Path.GetTempPath(), "busy-sunflower-files-" + Guid.NewGuid().ToString("N"));
        try
        {
            Check(!AppSettings.Exist && AppSettings.Load().Animation, "first start: usual settings");
            new AppSettings { Animation = false, Hints = false, Disk = "D:", MapPlace = [1, 2, 3, 4] }.Save();
            Check(AppSettings.Load() is { Animation: false, Hints: false, Disk: "D:", MapPlace: [1, 2, 3, 4] }, "settings are kept");
            File.WriteAllText(AppFolder.Of("settings.json"), "{ broken");
            Check(AppSettings.Load().Animation && File.Exists(AppFolder.Of("settings.broken.json")), "a broken file of settings is put aside");
        }
        finally
        {
            Directory.Delete(AppFolder.Path, true);
            AppFolder.Path = was;
        }
        var name = @"Local\BusySunflower.Tests." + Guid.NewGuid().ToString("N");
        using var held = new Mutex(true, name);
        var runs = false;
        var other = new Thread(() => { using var copy = new OldCopy(name); runs = copy.Runs; });
        other.Start();
        other.Join();
        Check(runs, "the earlier program near the clock is seen");
        held.ReleaseMutex();
        using var alone = new OldCopy(name);
        Check(!alone.Runs, "it has gone");
    }

    private static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var one = VisualTreeHelper.GetChild(root, i);
            if (one is T found) yield return found;
            foreach (var deeper in Inside<T>(one)) yield return deeper;
        }
    }

    /// <summary>A disk for which Windows first asks for the rights: other events are answered meanwhile.</summary>
    private sealed class Asked : MapSource
    {
        private DateTime until;
        public override string ShortName => "Q:";
        public override string CachePath => "";
        public override bool Running => DateTime.Now < until;
        protected override (long Files, long Bytes, long Used) Counters => default;

        public override void StartScan(bool tryAdmin)
        {
            var question = new System.Windows.Threading.DispatcherFrame();
            _ = Task.Delay(1300).ContinueWith(_ => question.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(question);
            until = DateTime.Now.AddSeconds(.8);
        }
    }

    /// <summary>The last seconds of the reading, looked at all the time: a real map takes a while to open, and a message may come with it.</summary>
    private static async Task End(App app, MapWindow map, DemoDisk disk)
    {
        Animations.User = true;
        map.Choose(disk);
        await Pictures.Settle();
        (disk.Slow, disk.Partly) = (700, true);
        app.Check(disk);
        map.UpdateLayout(); // The message comes now, at the beginning. A slow computer would be measured before it has its place.
        var (clock, end, closing, words) = (System.Diagnostics.Stopwatch.StartNew(), 0d, 0d, false);
        var heights = new HashSet<double>();
        while (clock.Elapsed.TotalSeconds < 30 && !(end > 0 && map.Node != null && !map.View.Closing))
        {
            await Task.Delay(15);
            if (end == 0 && !disk.Running && map.View.Reading) end = clock.Elapsed.TotalSeconds;
            words |= map.Empty;
            heights.Add(map.View.ActualHeight);
            if (map.View.Closing && closing == 0) closing = clock.Elapsed.TotalSeconds;
        }
        var whole = clock.Elapsed.TotalSeconds - closing;
        await Pictures.Settle();
        heights.Add(map.View.ActualHeight);
        Check(end > 0 && map.Node != null && !words, "a disk that has been read is never called unread");
        Check(heights.Count == 1 && Says(map, "закрыта для обычного"), $"the message does not move the map: {string.Join(' ', heights)}");
        Check(!Animations.Allowed || closing > 0 && whole > 3.5, $"the flowers turn into the map to the end: {whole:0.0} s");
        (disk.Slow, disk.Partly) = (0, false);
        Animations.User = false;
    }

    /// <summary>Ten disks: those without place go under «More», the open one is seen, and there is where to drag the window.</summary>
    private static async Task Many(App app, MapWindow map, DemoDisk[] usual)
    {
        app.Disks = DemoDisk.Many();
        map.ShowDisks();
        foreach (var (width, open) in new[] { (720d, 0), (720, 9), (900, 5), (1180, 9), (1500, 0) })
        {
            map.Width = width;
            map.Choose(app.Disks[open]);
            await Pictures.Settle();
            var seen = Inside<RadioButton>(map.Disks).Count(one => one.IsVisible);
            Check(map.Free >= 44 && seen + map.Disks.Hidden.Count == 10 && !map.Disks.Hidden.Contains(app.Disks[open]) && (map.Disks.Hidden.Count == 0 || Says(map.Disks, $"Ещё {map.Disks.Hidden.Count}")), $"ten disks at {width}: seen {seen}, free {map.Free:0}");
        }
        map.Width = 720;
        await Pictures.Settle();
        var hidden = (DemoDisk)map.Disks.Hidden[^1];
        hidden.Held = .4;
        map.Progress();
        var menu = map.Disks.Unfold();
        Check(Says(map.Disks, "читаю 1") && menu.Items.Count == map.Disks.Hidden.Count, "a hidden disk that is being read is told about");
        ((MenuItem)menu.Items[^1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        hidden.Held = null;
        Check(map.Disk == hidden && !map.Disks.Hidden.Contains(hidden), "a disk of the list opens and gets its place");
        var checks = map.Unfold();
        Check(checks.Items.Count == (map.Disk!.CanElevate ? 2 : 1), "the rights are offered only where they are missing");
        checks.IsOpen = false;
        app.Disks = usual;
        map.ShowDisks();
        map.Choose(usual[0]);
        await Pictures.Settle();
    }

    /// <summary>A real folder in place of a disk: the open map follows what happens in it, and the eyes lose nothing.</summary>
    private static async Task Follows(App app, MapWindow map, DemoDisk[] usual)
    {
        var folder = Directory.CreateTempSubdirectory("busy-sunflower-follow-").FullName;
        var disk = Directory.CreateDirectory(Path.Combine(folder, "disk")).FullName;
        foreach (var (name, size) in new[] { ("one", 900_000), ("two", 600_000) })
        {
            Directory.CreateDirectory(Path.Combine(disk, name, "inside"));
            File.WriteAllBytes(Path.Combine(disk, name, "inside", "film.mp4"), new byte[size]);
            File.WriteAllBytes(Path.Combine(disk, name, "data.bin"), new byte[size / 2]);
        }
        var source = new WindowsMapSource(disk, folder, new AppLogger(Path.Combine(folder, "log")));
        try
        {
            source.StartScan(false);
            while (source.Running) await Task.Delay(20);
            app.Disks = [source];
            map.ShowDisks();
            await map.Ready;
            await Pictures.Settle();
            async Task<bool> Until(Func<bool> done)
            {
                for (var i = 0; i < 100 && !done(); i++) { await Task.Delay(50); await map.Follow(); }
                return done();
            }
            Check(Says(map, "дальше обновляется сам"), "it is said that the map follows the disk");
            var one = map.Node!.Children.First(inside => inside.Name == "one");
            map.Open(one);
            var chosen = one.Children.First(inside => inside.Name == "data.bin");
            map.Pick(chosen);
            File.WriteAllBytes(Path.Combine(disk, "one", "new.bin"), new byte[2_000_000]);
            Check(await Until(() => Says(map, "new.bin")) && map.Node == one && one.Children.Contains(chosen), "a new file comes by itself, the open folder stays");
            Check(Says(map, "data.bin") && Says(map, chosen.FullPath), "and so does the chosen file");
            File.WriteAllBytes(Path.Combine(disk, "one", "film.mkv"), new byte[30_000_000]);
            Check(await Until(() => source.History.Runs().Any(run => run.Path.EndsWith("one") && run.Bytes >= 30_000_000)), "it is remembered which folder has grown");
            map.Open(one.Children.First(inside => inside.Name == "inside"));
            Directory.Delete(Path.Combine(disk, "one"), true);
            Check(await Until(() => map.Node!.Parent == null) && !Says(map, "new.bin"), "the open folder is deleted: the nearest one above it opens");
            map.ByTypes(true);
            File.WriteAllBytes(Path.Combine(disk, "two", "picture.png"), new byte[700_000]);
            Check(await Until(() => map.Node!.Children.Any(kind => kind.Group == FileKind.Picture)), "the map by types follows too");
            map.ByTypes(false);
        }
        finally
        {
            app.Disks = usual;
            map.ShowDisks();
            map.Choose(usual[0]);
            await Pictures.Settle();
            source.Changes.Dispose();
            await Task.Delay(300);
            Directory.Delete(folder, true);
        }
    }

    /// <summary>The tab of the changes: the numbers, the folders, the marks, and the sunflower that moves only when there is a reason.</summary>
    private static async Task Lives(MapWindow map)
    {
        map.Beats = false; // The made-up disk lives: on a slow computer it would change between two lines of the test.
        map.Latest();
        await Pictures.Settle();
        var (pane, past) = (map.Changes, map.Disk!.History.Past(30));
        Check(Says(map, "+" + Units.Bytes(past.Grown)) && Says(map, "−" + Units.Bytes(past.Fallen)) && Says(map, ChangesPane.Signed(past.Sum)) && Says(map, "за 30 мин"), "the three numbers and the time they are for");
        Check(pane.Folders.Count(one => one != "") == past.Folders.Count && past.Folders.Count > 1 && map.View.Marked > 0 && Says(map, "Загрузки"), "the folders are in the list and on the map");
        Check(!pane.Flower.IsVisible && !pane.Flower.Runs && !pane.Bottles.Runs && !map.Little.Runs, "without animation nothing runs");
        var windows = BusyGarden.Motion.RayMotion.Current.System;
        BusyGarden.Motion.RayMotion.Current.System = true; // On the servers of GitHub Windows itself has no animation.
        Animations.User = true;
        map.Pulse();
        past = map.Disk!.History.Past(30);
        await Pictures.Settle();
        Check(pane.Flower.IsVisible && Enumerable.Range(0, past.Down.Length - 1).All(i => past.Down[i] > 0 == pane.Bottles.Bottles(i) > 0) && past.Down.Any(one => one > 0), "what has been deleted is oil under its own minute");
        Check(new long[] { 0, 30, 31, 300, 1400, 1501, 3072, 200_000 }.Select(size => Oil.Fit(size << 20) >> 20).SequenceEqual([10, 30, 50, 300, 2048, 2048, 3072, 200 * 1024]), "a bottle is a round measure");
        Check(Oil.Shape(1 << 19) == 0 && Oil.Shape(5 << 20) == 1 && Oil.Shape(10 << 20) == 2 && Oil.Fit(10L << 20) < Oil.Fit(900L << 30), "a little is a drop, a bottle stays a bottle whatever the measure is");
        // Now the test tells the flower what goes on.
        pane.Flower.Tell(0, .7);
        for (var i = 0; i < 120 && pane.Flower.Runs; i++) await Task.Delay(100);
        Check(!pane.Flower.Runs, "the flower comes to rest when the window is not in use");
        pane.Flower.Blow(40);
        await Task.Delay(300);
        Check(pane.Flower.Runs && Math.Abs(pane.Flower.Angle) > .01, "the mouse is a wind for it");
        pane.Flower.Tell(60 << 20, .7);
        await Task.Delay(1500);
        Check(pane.Flower.Growing > 1 && pane.Flower.Falling == 0, "seeds come up while something is written");
        pane.Flower.Tell(-(60 << 20), .7);
        await Task.Delay(1500);
        Check(pane.Flower.Falling > 1, "and fall out when something is deleted");
        var above = new Window { WindowStartupLocation = WindowStartupLocation.Manual, Left = map.Left - 20, Top = map.Top - 20, Width = map.ActualWidth / 2 + 20, Height = map.ActualHeight + 40, ShowActivated = false, ShowInTaskbar = false, Topmost = true };
        above.Show();
        await Task.Delay(1500);
        Check(pane.Flower.Runs, "half of the window is covered: the flower goes on");
        above.Width = map.ActualWidth + 40;
        await Task.Delay(1500);
        pane.Flower.Tell(-(60 << 20), .7);
        Check(!pane.Flower.Runs, "nobody can see the window: the flower stands");
        above.Close();
        await Task.Delay(300);
        pane.Flower.Tell(-(60 << 20), .7);
        Check(pane.Flower.Runs, "it can be seen again, and the flower goes on");
        await Cost(map);
        map.Beats = true;
        map.ByTypes(false);
        await Pictures.Settle();
        Check(!pane.Flower.Runs && map.View.Marked == 0, "on another tab the big flower stands, and the map has no marks");
        Animations.User = false;
        BusyGarden.Motion.RayMotion.Current.System = windows;
        map.Pulse();
    }

    /// <summary>A motion that costs too much, as when WPF makes its device anew for every picture.</summary>
    private static async Task Cost(MapWindow map)
    {
        // By the numbers alone: a look every second, so many seconds, such a share of a core.
        static Saving After(CostJudge judge, ref double now, ref double spent, int seconds, double share)
        {
            for (var i = 0; i < seconds; i++) { judge.Look(now += 1, spent += share); }
            return judge.Saving;
        }
        var (judge, now, spent) = (new CostJudge(), 100d, 0d);
        Check(After(judge, ref now, ref spent, 600, .12) == Saving.None && After(judge, ref now, ref spent, 22, .9) == Saving.None && After(judge, ref now, ref spent, 60, .05) == Saving.None, "a usual price and a short dear time change nothing");
        now += 60; spent += 50;
        Check(After(judge, ref now, ref spent, 60, .05) == Saving.None, "what was spent while nothing moved does not count");
        Check(After(judge, ref now, ref spent, 41, .3) == Saving.NoCard && After(judge, ref now, ref spent, 300, .02) == Saving.NoCard, "a dear motion goes on without the video card");
        Check(After(judge, ref now, ref spent, 41, .3) == Saving.Still, "and if that does not help, it stops");

        var (lines, turns) = (new List<string>(), new List<string>());
        var log = new DrawingLog(lines.Add, more => turns.Add(string.Join(' ', more.Select(one => $"{one.Name}={one.Value}"))));
        (now, spent) = (0, 0);
        void Goes(int seconds, double share, string window, string scene) { for (var i = 0; i < seconds; i += 5) log.Look(now += 5, spent += 5 * share, window, scene); }
        Goes(600, 0, DrawingLog.Hidden, "none");
        Check(lines.Count == 0, "a hidden window writes nothing every minute");
        Goes(40, .9, DrawingLog.Seen, "reading");
        Goes(185, .1, DrawingLog.Seen, "changes");
        Check(turns.Count == 0 && lines.Count(one => one.Contains("seen, changes, 60 s, 10.0 %")) == 3, "a line a minute, and a reading is not a fault: " + string.Join(" | ", lines));
        Goes(180, .6, DrawingLog.Covered, "changes");
        Goes(180, .05, DrawingLog.Seen, "changes");
        Check(turns.Count == 2 && turns[0].StartsWith("dear=True core_percent=60 window=covered scene=changes") && turns[1].StartsWith("dear=False core_percent=5 window=seen"), "the turns are told once: " + string.Join(" | ", turns));

        var (first, pane, target) = (DrawingCost.Spent(), map.Changes, ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(map)).CompositionTarget);
        Check(first > 0, "the thread that draws is found");
        var (time, cost, saved) = (Animations.Now, 0d, new List<Saving>());
        void Note(Saving saving, double share) => saved.Add(saving);
        DrawingCost.Forget();
        DrawingCost.Pretended = () => cost;
        DrawingCost.Saved += Note;
        for (var i = 0; i < 32; i++) { cost += .5; DrawingCost.Look(map, time += 1); }
        Check(target.RenderMode == System.Windows.Interop.RenderMode.SoftwareOnly && saved is [Saving.NoCard], "the window is drawn without the video card");
        for (var i = 0; i < 32; i++) { cost += .5; DrawingCost.Look(map, time += 1); }
        pane.Flower.Tell(-(60 << 20), .7);
        await Task.Delay(200);
        pane.Flower.Tell(-(60 << 20), .7);
        map.Pulse();
        Check(saved is [_, Saving.Still] && !pane.Flower.Runs && pane.Flower is { Angle: 0, Falling: 0, Growing: 0 } && !pane.Bottles.Runs && pane.Flower.IsVisible, "the flower stands whole, and the numbers go on");
        DrawingCost.Saved -= Note;
        DrawingCost.Forget();
        target.RenderMode = System.Windows.Interop.RenderMode.Default;
    }

    private static async Task Rights(App app)
    {
        var (disk, began, ended) = (new Asked(), DateTime.Now, new List<double>());
        void End(MapSource one) { if (one == disk) ended.Add((DateTime.Now - began).TotalSeconds); }
        app.Ended += End;
        app.Check(app.Disks[2]); // While another disk is being read the program looks at all of them.
        app.Check(disk, withRights: true);
        for (var i = 0; i < 30 && ended.Count == 0; i++) await Task.Delay(100);
        app.Ended -= End;
        Check(ended.Count == 1 && ended[0] > 2, $"the reading has not ended while Windows asks for the rights: {string.Join(' ', ended.Select(one => one.ToString("0.0")))}");
        for (var i = 0; i < 80 && app.Disks[2].Running; i++) await Task.Delay(100);
        await Task.Delay(600);
    }

    /// <summary>The movie of an installation: it only grows, and the round begins and ends where it has stopped.</summary>
    private static void Installs()
    {
        byte[] Dots(Action<DrawingContext> draw)
        {
            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen()) draw(canvas);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(144, 144, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var dots = new byte[144 * 144 * 4];
            bitmap.CopyPixels(dots, 144 * 4, 0);
            return dots;
        }
        var (movie, box) = (Planting.Movie, new Rect(0, 0, 144, 144));
        var steps = Enumerable.Range(0, 21).Select(i => Dots(canvas => movie.Draw(canvas, box, i / 20d)).Where((_, at) => at % 4 == 3).ToArray()).ToArray();
        Check(steps.Zip(steps.Skip(1)).All(pair => pair.Second.Sum(dot => dot) > pair.First.Sum(dot => dot)), "every step of an installation is seen");
        Check(steps.Zip(steps.Skip(1)).All(pair => pair.First.Zip(pair.Second).Count(dot => dot.First - dot.Second > 60) == 0), "what has grown stays in its place");
        var (end, begin, back) = (Dots(canvas => movie.Draw(canvas, box, 1)), Dots(canvas => movie.Ready!(canvas, box, 0)), Dots(canvas => movie.Ready!(canvas, box, 1)));
        Check(end.SequenceEqual(begin) && end.Zip(back).All(dot => Math.Abs(dot.First - dot.Second) < 3), "the round begins and ends at rest");
    }

    private static bool Says(DependencyObject root, string words) => Inside<TextBlock>(root).Any(block => block.IsVisible && block.Text.Contains(words));

    private static async Task Windows(App app, MapWindow map, SettingsWindow settings)
    {
        Speech.Choose(LanguageChoice.Russian);
        var disks = app.Disks.Cast<DemoDisk>().ToArray();
        map.Choose(disks[0]);
        await Pictures.Settle();
        Check(map.Node?.Parent == null && map.Node!.Children.Count > 3 && Says(map, "Пользователи"), "the map of a disk is shown");
        map.Open(map.Node.Children[0]);
        await Pictures.Settle();
        Check(map.Node.Parent != null && Says(map, "Видео"), "a folder opens");
        var way = Inside<Button>(map).Where(one => one.IsVisible && one.Content is "← Назад" or TextBlock { Text: "C:" }).ToArray();
        Check(way.Length == 2, "inside a folder there is a way back");
        way[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Pictures.Settle();
        Check(map.Node!.Parent == null && !Says(map, "Назад") && !Inside<Button>(map).Any(one => one.Content is "← Назад"), "every part of the way is pressed, the whole disk has none");
        map.Open(map.Node.Children[0]);
        map.Whole(disks[0]);
        await Pictures.Settle();
        Check(map.Node!.Parent == null, "the button of the disk leads back to the whole disk");
        await Copies(app, map);
        await Follows(app, map, disks);
        await Lives(map);
        map.ByTypes(true);
        await Pictures.Settle();
        Check(map.Node!.Children[0].Group != null && map.Node.Children.All(one => one.Kind == "u" || one.IsDirectory) && Says(map, "Видео и звук"), "the map by types");
        map.Open(map.Node.Children.First(one => one.Group == FileKind.Video));
        await Pictures.Settle();
        Check(map.Node.Group == FileKind.Video && map.Node.Children.SelectMany(type => type.Children).All(file => file.Group == FileKind.Video), "only the films");
        map.Whole(disks[0]);
        map.ByTypes(false);
        await Pictures.Settle();
        Check(map.Node!.Group == null && map.Node.Parent == null && map.Node.Children[0].Group == null, "and back by folders");

        // The requirement: how far every disk has got is seen for all of them, without animation and with it.
        (disks[0].Held, disks[1].Held, disks[2].Held) = (.5, .25, .125);
        foreach (var motion in new[] { false, true })
        {
            Animations.User = motion;
            map.Choose(disks[0]);
            await Pictures.Settle();
            Check(Says(map, "50 %") && Says(map, "тыс. файлов") && new[] { "50 %", "25 %", "12 %" }.All(part => Inside<RadioButton>(map.Disks).Any(one => System.Windows.Automation.AutomationProperties.GetName(one).Contains(part))), $"the stage of every disk is seen, animation: {motion}");
            Check(Inside<Marks>(map.Disks).Where(marks => marks.IsVisible).Select(marks => marks.Share).SequenceEqual([.5, .25, .125], new Close()), $"and by the marks, animation: {motion}");
            var before = map.View.Frames;
            await Task.Delay(700);
            // The build server has the animation of Windows turned off, and that is obeyed too.
            Check(Animations.Allowed ? map.View.Frames > before + 5 : map.View.Frames == before, $"frames only with animation: {motion}");
        }
        // Flowers do not wait for a whole folder: on a real disk nearly all may lie in one, and WSL does not tell its folders at all.
        foreach (var (disk, share) in new[] { (disks[0], .5), (disks[2], .125) })
        {
            map.Choose(disk);
            var whole = 0;
            for (var i = 0; i < 60 && whole < 40; i++) { await Task.Delay(100); whole = map.View.Flowers; }
            Check(!Animations.Allowed || whole >= 40, $"flowers come up behind the sun: {disk.ShortName} at {share}");
        }
        map.Choose(disks[0]);
        await Task.Delay(300);
        foreach (var disk in disks) disk.Held = null;
        map.View.Finish(disks[0].Load().Tree!, disks[0].Load().ReadOrder);
        for (var i = 0; i < 100 && map.View.Moving(Animations.Now); i++) await Task.Delay(100);
        await Pictures.Settle(); // The last frame may still be on its way.
        var rest = map.View.Frames;
        await Task.Delay(400);
        Check(map.View.Frames == rest, "after the end nothing is drawn");
        Animations.User = false;
        Installs();
        await Rights(app);
        await End(app, map, disks[2]);

        (map.Width, map.Height) = (map.MinWidth, map.MinHeight);
        await Pictures.Settle();
        Check(map.View.ActualHeight > 110, "the map has its place in the smallest window");

        await Many(app, map, disks);

        foreach (var free in new[] { 120d, 20, 12, 6 })
        {
            app.Pretend(free);
            Check(app.State.Level == Metrics.Level(free, app.Config) && Phrases.State(app.State, app.Config).Contains(free.ToString()), $"words about {free} GB");
        }
        Check(Mood.Of(120, app.Config) == 0 && Mood.Of(5, app.Config) == 1 && Mood.Of(20, app.Config) is > 0 and < 1, "the less is free, the lower the head");

        settings.Section = 1;
        await Pictures.Settle();
        var boxes = Inside<TextBox>(settings).Where(box => box.IsVisible).ToArray();
        Check(boxes.Select(box => box.Text).SequenceEqual(["30", "15", "8"]), "limits are shown");
        void Leave(TextBox box) => box.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, box, boxes[0]) { RoutedEvent = UIElement.LostKeyboardFocusEvent });
        boxes[1].Text = "40";
        Leave(boxes[1]);
        Check(app.Config.CriticalFreeGiB == 15 && Says(settings, "меньше предыдущего"), "wrong limits are not taken");
        boxes[1].Text = "12,5";
        Leave(boxes[1]);
        Check(app.Config.CriticalFreeGiB == 12.5 && !Says(settings, "меньше предыдущего"), "a limit is changed");
        app.Settings.Hints = false;
        app.Reset();
        Check(app.Config.CriticalFreeGiB == 15 && app.Settings.Hints, "everything comes back");

        // No key of a dictionary instead of words.
        foreach (var language in new[] { LanguageChoice.Russian, LanguageChoice.English })
        {
            Speech.Choose(language);
            var keys = Texts("ru").Keys.Where(key => key.Contains('.')).ToHashSet();
            for (settings.Section = 0; ; settings.Section++)
            {
                await Pictures.Settle();
                Check(!Inside<TextBlock>(settings).Concat(Inside<TextBlock>(map)).Any(block => keys.Any(key => block.Text.Contains(key))), $"words, not keys, section {settings.Section}, {language}");
                if (settings.Section == settings.Count - 1) break;
            }
        }
        app.End();
    }

    /// <summary>The path of the chosen file is copied, whatever the mouse passes on its way to the button. The mouse itself: tests/copy_path.ps1.</summary>
    private static async Task Copies(App app, MapWindow map)
    {
        var taken = new List<string>();
        var put = map.Put;
        map.Put = taken.Add;
        var button = Inside<Button>(map).Single(one => Sign.GetIcon(one) == "copy");
        void Press(Button one) => one.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void Over(Button row, bool on) => row.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = on ? UIElement.MouseEnterEvent : UIElement.MouseLeaveEvent });
        var file = map.Node!.Children[0];
        while (file.Children.Count > 0) file = file.Children[0];
        var row = Inside<Button>(map).First(one => System.Windows.Automation.AutomationProperties.GetName(one).StartsWith(map.Node.Children[1].DisplayName));

        var menu = map.Offer(file, map.View);
        await Pictures.Settle();
        var items = menu.Items.Cast<MenuItem>().ToArray();
        Check(items.Length == 2 && items[0] is { IsEnabled: false, Header: TextBlock { Text: var title } } && title == file.DisplayName, "the menu of a block names it, the whole disk has no way back");
        menu.IsOpen = false;
        Over(row, true);
        Check(Says(map, map.Node.Children[1].FullPath) && !Says(map, file.FullPath), "the mouse passes over another folder");
        Over(row, false);
        Check(Says(map, file.FullPath), "it has left: the chosen file is back");
        Press(button);
        Check(taken.SequenceEqual([file.FullPath]) && Says(map, "Путь скопирован") && Says(map, file.FullPath), "the button copies the chosen file and says so");
        Over(row, true);
        Check(Says(map, "Путь скопирован"), "the words are not wiped by the next block");
        for (var i = 0; i < 50 && Says(map, "Путь скопирован"); i++) await Task.Delay(100);
        Check(!Says(map, "Путь скопирован") && Says(map, map.Node.Children[1].FullPath), "then the words go away");
        map.Copy(map.Node.Children[1]);
        Over(row, false);
        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(taken.SequenceEqual([file.FullPath, map.Node.Children[1].FullPath, file.FullPath]), "the menu copies its own block");
        map.Put = _ => throw new System.Runtime.InteropServices.ExternalException();
        Press(button);
        Check(Says(map, "Не скопировано"), "a busy clipboard is told about");
        map.Put = taken.Add;

        map.Open(map.Node.Children[0]);
        await Pictures.Settle();
        Press(button);
        Check(taken[^1] == map.Node.FullPath, "in another folder nothing is chosen: the folder itself is copied");
        menu = map.Offer(file, map.View);
        await Pictures.Settle();
        Check(menu.Items.Count == 3, "in a folder the menu leads back too");
        ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        await Pictures.Settle();
        Check(map.Node.Parent == null, "and it does");
        map.Put = put;
    }

    private sealed class Close : IEqualityComparer<double?>
    {
        public bool Equals(double? a, double? b) => Math.Abs((a ?? -1) - (b ?? -1)) < .02;
        public int GetHashCode(double? one) => 0;
    }
}
