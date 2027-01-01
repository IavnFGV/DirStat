using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BusyGarden.Wpf;
using BusyGarden.Wpf.Pages;

namespace BusySunflower;

/// <summary>--shot: every window in both languages and themes, and app.ico of the program itself. The disks in them are made up.</summary>
internal static class Pictures
{
    private const int Outside = -20000;

    /// <summary>What went wrong, for the tests.</summary>
    internal static Exception? Problem { get; private set; }

    /// <param name="then">The tests go on with the same windows: a process can have only one Application.</param>
    internal static int Make(string folder, Func<App, MapWindow, SettingsWindow, Task>? then = null, bool all = true)
    {
        AppFolder.Path = AppFolder.Usual = Path.Combine(Path.GetTempPath(), "busy-sunflower-pictures");
        Directory.CreateDirectory(folder);
        using var services = new Services(demo: true);
        var app = new App(services, demo: true, updated: false) { Still = true };
        var code = 0;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                Animations.User = false;
                app.Pretend();
                WriteIcon(Path.Combine(folder, "app.ico"), app.Theme);
                File.WriteAllBytes(Path.Combine(folder, "flower.png"), Draw(app.Theme, 400));
                var (map, settings) = app.Aside(Outside); // One for all: another language and theme come into the open windows.
                if (Environment.GetCommandLineArgs().Contains("--film")) await All(app, folder, map, settings, film: true);
                else if (all) await All(app, folder, map, settings);
                if (then != null) await then(app, map, settings);
                else app.End();
            }
            catch (Exception error) { Console.Error.WriteLine(Problem = error); code = 1; }
            app.Dispatcher.InvokeShutdown();
        });
        Dispatcher.Run();
        return code;
    }

    private static async Task All(App app, string folder, MapWindow map, SettingsWindow settings, bool film = false)
    {
        var disks = app.Disks.Cast<DemoDisk>().ToArray();
        var (width, height) = (map.Width, map.Height);
        if (film) { await Film(); return; }
        await Everywhere(async () =>
        {
            app.Pretend();
            map.Choose(disks[0]);
            await Shoot(map, "map");
            map.Open(map.Node!.Children[0]);
            await Shoot(map, "map-folder");
            var film = map.Node!.Children[0];
            while (film.Children.Count > 0) film = film.Children[0];
            var menu = map.Offer(film, map.View);
            await Settle();
            Save((FrameworkElement)VisualTreeHelper.GetChild(menu, 0), menu.RenderSize, Path.Combine(folder, $"map-menu-{Name()}.png"));
            menu.IsOpen = false;
            (var put, map.Put) = (map.Put, _ => { });
            map.Copy(film);
            await Shoot(map, "map-copied");
            map.Put = put;
            map.Whole(disks[0]);
            map.ByTypes(true);
            await Shoot(map, "map-types");
            map.Latest();
            await Shoot(map, "changes-still");
            Animations.User = true;
            map.Pulse();
            await Task.Delay(1500);
            await Shoot(map, "changes");
            Animations.User = false;
            (map.Width, map.Height) = (map.MinWidth, map.MinHeight);
            await Shoot(map, "changes-narrow");
            (map.Width, map.Height) = (width, height);
            map.ByTypes(false);
            map.Choose(disks[0]);
            (map.Width, map.Height) = (map.MinWidth, map.MinHeight);
            await Shoot(map, "map-narrow");

            // More disks than there is place for.
            app.Disks = DemoDisk.Many();
            map.ShowDisks();
            map.Choose(app.Disks[7]);
            ((DemoDisk)app.Disks[1]).Held = ((DemoDisk)app.Disks[8]).Held = .4;
            map.Progress();
            await Shoot(map, "map-many");
            app.Disks = disks;
            map.ShowDisks();
            map.Choose(disks[0]);
            (map.Width, map.Height) = (width, height);

            // Being read: without animation, then the same moment with it.
            (disks[0].Held, disks[1].Held, disks[2].Held) = (.62, .35, .08);
            map.Progress();
            await Shoot(map, "reading-still");
            Animations.User = true;
            map.Choose(disks[0]);
            await Task.Delay(1500);
            await Shoot(map, "reading");
            Animations.User = false;
            foreach (var disk in disks) disk.Held = null;
            map.Choose(disks[0]);

            await Small("fine");
            app.Pretend(free: 6);
            await Small("low");
            settings.Section = 0;
            await Shoot(settings, "disks-low");
            app.Pretend();
            await Sections("section");
            settings.Section = 2;
            settings.AskReset(true);
            await Shoot(settings, "reset");
            settings.AskReset(false);
        });
        app.Services.Checker.UseDemoRelease();
        app.Services.Find();
        (settings.Width, settings.Height) = (settings.MinWidth, settings.MinHeight);
        await Everywhere(() => Sections("narrow")); // Also with a new version.
        await Loads();
        Installs();
        settings.Section = SettingsWindow.Update;
        await Everywhere(async () =>
        {
            var common = typeof(BusyGarden.Support.UpdateInstall).Assembly; // This phrase is not among those of the windows.
            using var texts = common.GetManifestResourceStream(common.GetManifestResourceNames().First(one => one.EndsWith(Speech.Russian ? "ru.json" : "en.json")))!;
            settings.Failed(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(texts)!["garden.install.not-finished"]);
            await Shoot(settings, "update-failed");
        });
        await Film();
        return;

        string Name() => (Speech.Russian ? "" : "english-") + (app.Theme.Dark ? "dark" : "light");

        async Task Everywhere(Func<Task> shoot)
        {
            foreach (var language in new[] { LanguageChoice.Russian, LanguageChoice.English })
                foreach (var choice in new[] { ThemeChoice.Light, ThemeChoice.Dark })
                {
                    app.Theme.Choose(choice);
                    Speech.Choose(language); // The last: the choices are drawn again after it.
                    await shoot();
                }
        }

        async Task Sections(string what)
        {
            foreach (var section in Enumerable.Range(0, settings.Count))
            {
                settings.Section = section;
                await Shoot(settings, $"{what}-{section}");
            }
        }

        async Task Small(string state)
        {
            var menu = app.Menu!;
            (menu.Left, menu.Top) = (Outside, 0);
            menu.Show();
            app.Hint!.Say(Phrases.State(app.State, app.Config), Speech.Text("hint.look"), new System.Drawing.Rectangle(Outside, 0, 24, 24));
            await Shoot(menu, $"menu-{state}");
            await Shoot(app.Hint, $"hint-{state}");
            menu.Hide();
            app.Hint.Leave();
        }

        // The box of seeds at every moment, side by side.
        async Task Loads()
        {
            var moments = new (double Share, DownloadState State, double After)[] { (.02, DownloadState.Running, 0), (.35, DownloadState.Running, 0), (.6, DownloadState.Interrupted, 0), (.9, DownloadState.Running, 0), (1, DownloadState.Done, .35), (1, DownloadState.Done, .7), (1, DownloadState.Done, 9) };
            var whole = new DrawingVisual();
            using (var canvas = whole.RenderOpen())
            {
                canvas.DrawRectangle(SceneLayer.BrushFor("Surface"), null, new(0, 0, 260 * moments.Length, 306));
                Animations.User = true;
                for (var i = 0; i < moments.Length; i++)
                {
                    var box = new SeedBox();
                    box.Tell(moments[i].Share, moments[i].State);
                    box.Settle(moments[i].After);
                    box.Measure(new(260, 306));
                    box.Arrange(new(0, 0, 260, 306));
                    box.UpdateLayout();
                    canvas.PushTransform(new TranslateTransform(260 * i, 0));
                    canvas.DrawDrawing(VisualTreeHelper.GetDrawing(box));
                    canvas.Pop();
                }
                Animations.User = false;
            }
            Save(whole, new(260 * moments.Length, 306), Path.Combine(folder, "loads.png"));
            await Settle();
        }

        // The installation, moment by moment: how it grows, then a round while the program opens.
        void Installs()
        {
            const int side = 144, frames = 9;
            foreach (var choice in new[] { ThemeChoice.Light, ThemeChoice.Dark })
            {
                app.Theme.Choose(choice);
                var whole = new DrawingVisual();
                using (var canvas = whole.RenderOpen())
                {
                    canvas.DrawRectangle(SceneLayer.BrushFor("Raised"), null, new(0, 0, side * frames, side * 2));
                    for (var i = 0; i < frames; i++)
                    {
                        Planting.Movie.Draw(canvas, new(side * i, 0, side, side), i / (frames - 1d));
                        Planting.Movie.Ready!(canvas, new(side * i, side, side, side), i / (frames - 1d));
                    }
                }
                Save(whole, new(side * frames, side * 2), Path.Combine(folder, $"installs-{Name()}.png"));
            }
        }

        // How the petals close up into the blocks, moment by moment.
        async Task Film()
        {
            app.Theme.Choose(ThemeChoice.Light);
            Speech.Choose(LanguageChoice.Russian);
            Animations.User = true;
            disks[0].Held = .62;
            map.Choose(disks[0]);
            await Task.Delay(1500);
            var size = map.View.RenderSize;
            var (film, watch) = (new List<BitmapSource>(), System.Diagnostics.Stopwatch.StartNew());
            var (last, frames, waits) = (0d, 0, new List<(double Long, double At)>());
            void Count(object? sender, EventArgs e)
            {
                waits.Add((watch.Elapsed.TotalMilliseconds - last, last));
                (last, frames) = (watch.Elapsed.TotalMilliseconds, frames + 1);
            }
            // Once to measure, once to look: a picture takes longer than a frame.
            foreach (var look in new[] { false, true })
            {
                map.View.Watch();
                map.Progress();
                await Task.Delay(1500);
                disks[0].Held = null;
                (last, frames) = (0, 0);
                waits.Clear();
                watch.Restart();
                if (!look) CompositionTarget.Rendering += Count;
                map.View.Finish(disks[0].Load().Tree!, disks[0].Load().ReadOrder);
                while (map.View.Moving(Animations.Now))
                {
                    if (look)
                    {
                        var moment = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                        moment.Render(map.View);
                        film.Add(moment);
                    }
                    await Task.Delay(look ? 60 : 5);
                }
                CompositionTarget.Rendering -= Count;
                for (var i = 0; i < film.Count; i++) File.WriteAllBytes(Path.Combine(folder, $"film-{i:00}.png"), Png(film[i]));
                if (!look) File.WriteAllText(Path.Combine(folder, "film.txt"), $"{frames} frames in {watch.ElapsedMilliseconds} ms, the longest: {string.Join(", ", waits.OrderByDescending(one => one.Long).Take(5).Select(one => $"{one.Long:0} ms at {one.At:0}"))}");
                disks[0].Held = .62;
            }
            disks[0].Held = null;
            Animations.User = false;
        }

        async Task Shoot(Window shown, string what)
        {
            await Settle();
            var inside = (FrameworkElement)VisualTreeHelper.GetChild(shown, 0); // Without the frame of Windows.
            Save(inside, inside.RenderSize, Path.Combine(folder, $"{what}-{Name()}.png"));
        }
    }

    internal static async Task Settle()
    {
        await Task.Delay(100);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Save(Visual visual, Size size, string file)
    {
        const int scale = 2;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        File.WriteAllBytes(file, Png(bitmap));
    }

    private static byte[] Png(BitmapSource bitmap)
    {
        using var memory = new MemoryStream();
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(memory);
        return memory.ToArray();
    }

    /// <summary>Bright colors: they are seen on a light and on a dark taskbar or page.</summary>
    private static byte[] Draw(Theme theme, int size)
    {
        var (first, second) = (Theme.Color(theme.Pair.Icon.First), Theme.Color(theme.Pair.Icon.Second));
        var visual = new DrawingVisual();
        using (var canvas = visual.RenderOpen()) Plants.Sign(canvas, size, new(), new(first, second, MapColors.Named("IconSeed"), first, second), null);
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return Png(bitmap);
    }

    private static void WriteIcon(string file, Theme theme)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
        var pictures = sizes.Select(size => Draw(theme, size)).ToArray();
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)sizes[i]); writer.Write((byte)sizes[i]); writer.Write((short)0); // 256 is written as 0.
            writer.Write((short)1); writer.Write((short)32); writer.Write(pictures[i].Length); writer.Write(offset);
            offset += pictures[i].Length;
        }
        foreach (var picture in pictures) writer.Write(picture);
    }
}
