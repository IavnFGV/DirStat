using System.Diagnostics;
using System.Globalization;
using System.IO;
using DiskSpaceMonitor;

/// <summary>Data directory, settings, history and the decision to start the WSL agent.</summary>
internal static class CoreTests
{
    private static Action<bool, string> Check = null!;

    public static async Task RunAsync(Action<bool, string> check)
    {
        Check = check;
        var root = Path.Combine(Path.GetTempPath(), "disk-space-monitor-core-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            Migration(Folder);
            Config(Folder("config"));
            History(Folder("history"));
            Policy();
            MapTests.Run(check, Folder("reading"));
            Stages(folder: Folder("stages"));
            Changes();
            Follow(Folder("follow"));
            await Manager(Folder("agent"));
            await Map(Folder("map"));
            Monitor(Folder("monitor"));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Stages(string folder)
    {
        const long gib = 1L << 30;
        var half = new ScanReading(ScanStage.Reading, 10, 5 * gib, 10 * gib);
        Check(half.Share == 0.5 && half.Text == "stage.reading 50, files 10", "scan stage shows the read share");
        Check(new ScanReading(ScanStage.Reading, 10, 12 * gib, 10 * gib).Text.StartsWith("stage.reading 99, "), "a running scan never says 100 %");
        Check(new ScanReading(ScanStage.Reading, 10, gib) is { Share: null } unknown && unknown.Text == "stage.reading-files files 10", "unknown used space shows the file count");
        Check(new ScanReading(ScanStage.Reading).Text == "stage.starting", "a scan without counters is starting");

        var data = Directory.CreateDirectory(Path.Combine(folder, "data")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(folder, "disk")).FullName;
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[5000]);
        var log = new AppLogger(Path.Combine(folder, "stage.log"));
        var source = new WindowsMapSource(target, data, log);
        Check(source.Reading.Stage == ScanStage.NotRead, "stage before the first scan");
        source.StartScan(tryAdmin: false);
        var seen = source.Reading.Stage;
        Check(seen is ScanStage.Reading or ScanStage.Read, "stage of a started scan");
        Check(SpinWait.SpinUntil(() => source.Reading.Stage == ScanStage.Read, 10_000) && source.Reading.ReadAt is not null, "stage after the scan");
        source.Changes.Dispose();
    }

    /// <summary>What has changed, minute by minute, with a clock of its own.</summary>
    private static void Changes()
    {
        const long MiB = 1 << 20;
        var (now, used) = (1000.5, 500_000 * MiB);
        var history = new ChangeHistory(@"C:\", () => now);
        void Go(long bytes, string? folder = null, double minutes = 1)
        {
            now += minutes;
            history.Sample(used += bytes);
            if (folder != null) history.Add(folder, (int)now, (int)now, bytes);
        }
        var start = ChangeHistory.At(0) - ChangeHistory.Kept; // The computer has been started just now, and the demo tells three hours before it.
        var young = new ChangeHistory(@"C:\", () => start);
        young.Sample(used);
        start += .5;
        young.Sample(used + 20 * MiB);
        young.Add(@"C:\new", (int)start, (int)start, 20 * MiB, sure: false);
        Check(start >= 0 && ChangeHistory.At(0) >= ChangeHistory.Kept && new[] { 10, 30, 60, 180 }.All(span => young.Past(span).Grown == 20 * MiB) && young.Runs().Count == 1, "a computer that has just been started");
        history.Sample(used);
        Check(history.Past(30) is { Grown: 0, Fallen: 0, Known: 29, Folders.Count: 0 } && history.Runs().Count == 0 && history.Rate == 0, "nothing has changed yet");
        Go(100 * MiB, @"C:\Users\me\Downloads");
        Go(134 * MiB, @"C:\Users\me\Downloads");
        Check(history.Runs() is [{ Path: @"C:\Users\me\Downloads", Bytes: 234 * MiB, Minutes: 2, Ago: 0, Fresh: 1 }], "a change tells for how long it has gone on");
        Go(-500 * MiB, @"C:\Backup");
        Go(7 * MiB);
        var past = history.Past(30);
        Check(past.Grown == 241 * MiB && past.Fallen == 500 * MiB && past.Sum == -259 * MiB && past.Up.Length == 30, "what came and what went are counted apart");
        Check(past.Folders.Sum(one => one.Bytes) + past.Rest == past.Sum && past.Rest == 7 * MiB && past.Folders[0].Path == @"C:\Backup", "the folders and the rest add up to the sum");
        now += 6;
        history.Sample(used);
        var old = history.Runs().First(one => one.Path == @"C:\Backup");
        Check(old.Ago == 7 && old.Fresh is > .3 and < .4 && history.Rate == 0, "a mark fades with time");
        Go(50 * MiB, @"C:\Users\me\Downloads", 1);
        Check(history.Runs().First(one => one.Path.EndsWith("Downloads")) is { Bytes: 50 * MiB, Minutes: 1, Ago: 0 }, "after a quiet time it is counted from the beginning");
        now += 12;
        Check(history.Runs().Count == 0 && history.Past(10).Grown == 0 && history.Past(60).Grown == 291 * MiB, "and is gone, while the longer time still has it");
        history.Add(@"C:\Old", (int)now, (int)now, 900 * MiB, sure: false);
        Check(history.Past(30).Folders.All(one => one.Path != @"C:\Old"), "a folder that has grown by more than the disk changed long ago");
        for (var i = 0; i < 40; i++) history.Add($@"C:\Cache\{i}", (int)now, (int)now, 2 * MiB);
        Check(history.Past(10).Folders is [{ Path: @"C:\Cache", Bytes: 80 * MiB }], "many little ones are told as the folder around them");
        for (var i = 0; i < 20_000; i++) history.Add($@"C:\Many\{i}", (int)now, (int)now, i);
        Check(history.Notes <= 4000, "its memory has a limit");
        now += 100;
        history.Sample(used);
        var was = history.Past(180).Up.Where(one => one > 0).ToArray();
        now += 1;
        history.Sample(used);
        Check(was.SequenceEqual(history.Past(180).Up.Where(one => one > 0)) && history.Past(180).Up.Length == 30, "the columns do not change while time goes");
        now += 400;
        history.Sample(used);
        Check(history.Past(180) is { Grown: 0, Fallen: 0, Known: 0 }, "after three hours nothing is left");
    }

    /// <summary>A map that is brought up to date has to be the one a new scan would make.</summary>
    private static void Follow(string folder)
    {
        var data = Directory.CreateDirectory(Path.Combine(folder, "data")).FullName;
        var disk = Directory.CreateDirectory(Path.Combine(folder, "disk")).FullName;
        var aside = Directory.CreateDirectory(Path.Combine(folder, "aside")).FullName;
        void Put(string path, int size)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(disk, path))!);
            File.WriteAllBytes(Path.Combine(disk, path), new byte[size]);
        }
        static Dictionary<string, long> Flat(DiskTreeNode tree)
        {
            var (all, stack) = (new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), new Stack<DiskTreeNode>([tree]));
            while (stack.TryPop(out var one))
            {
                if (one.Kind is "d" or "f") all[one.FullPath] = one.Size;
                foreach (var inside in one.Children) stack.Push(inside);
            }
            return all;
        }
        for (var i = 0; i < 6; i++) for (var j = 0; j < 5; j++) Put($"big{i}\\in{j}\\f{j}.bin", 90_000 + 7_000 * j);
        for (var i = 0; i < 30; i++) Put($"big1\\tiny{i}\\a.txt", 500 + i * 300);
        Put("apart.mp4", 400_000);

        var log = new AppLogger(Path.Combine(folder, "follow.log"));
        var source = new WindowsMapSource(disk, data, log);
        void Scan()
        {
            source.StartScan(tryAdmin: false);
            SpinWait.SpinUntil(() => !source.Running, 10_000);
        }
        Scan();
        var shot = source.Load();
        var update = new TreeUpdate(shot);
        IReadOnlyList<FolderMove> Renew()
        {
            update.Read(source.Changes.Take());
            return update.Apply();
        }
        // The news come a moment later than the change itself.
        bool Agrees()
        {
            var fresh = WindowsTreeScanner.Scan(disk, new ScanProgress(), CancellationToken.None);
            return SpinWait.SpinUntil(() =>
            {
                Thread.Sleep(40);
                Renew();
                var mine = Flat(shot.Tree!);
                return shot.Tree!.Size == fresh.Tree!.Size && shot.Tree.FileCount == fresh.Tree.FileCount && shot.ScannedBytes == fresh.ScannedBytes && Flat(fresh.Tree).All(one => mine.GetValueOrDefault(one.Key, -1) == one.Value);
            }, 5000);
        }
        Check(source.Changes.Complete && !source.Changes.Any, "after a scan every change is known");
        var (kept, film) = (shot.Tree!.Children.First(one => one.Name == "big2"), shot.Extensions.First(one => one.Ext == ".mp4").Size);
        Put("big2\\new.bin", 300_000);
        var told = source.Changes;
        SpinWait.SpinUntil(() => told.Any, 5000);
        var news = told.Take();
        Check(news.Times.Any(one => one.Value.Last >= one.Value.First && one.Value.First > 0), "it is known when a folder has changed");
        told.Return(news);
        Check(Agrees() && shot.Tree.Children.Contains(kept) && kept.Children[0].Name == "new.bin", "a new file comes on the map, and its folder stays the same object");
        File.Delete(Path.Combine(disk, "apart.mp4"));
        Check(Agrees() && film > 0 && shot.Extensions.All(one => one.Ext != ".mp4"), "a deleted file leaves the map and its type");
        Directory.Delete(Path.Combine(disk, "big0"), true);
        Check(Agrees() && !update.On(shot.Tree.Children.FirstOrDefault(one => one.Name == "big0") ?? new()), "a deleted folder leaves the map");
        Put("big1\\tiny3\\b.txt", 20_000);
        Check(Agrees(), "a folder too small for the map is counted");
        Put("big1\\tiny4\\grown.bin", 200_000);
        Check(Agrees(), "and comes on the map when it has grown");
        Directory.Move(Path.Combine(disk, "big3"), Path.Combine(aside, "big3"));
        Check(Agrees(), "a folder is moved away");
        Put("big4\\more.bin", 77_000);
        Directory.Delete(Path.Combine(disk, "big4"), true);
        Directory.Move(Path.Combine(aside, "big3"), Path.Combine(disk, "big4"));
        Check(Agrees(), "another folder comes whole into the place of the old one");
        Directory.Move(Path.Combine(disk, "big4"), Path.Combine(disk, "big5", "deep"));
        Check(Agrees(), "a folder is moved into another");

        var random = new Random(7);
        for (var round = 0; round < 6; round++)
        {
            for (var i = 0; i < 40; i++)
            {
                var all = Directory.GetDirectories(disk, "*", SearchOption.AllDirectories);
                var at = Path.GetRelativePath(disk, all[random.Next(all.Length)]);
                if (random.Next(4) > 0) { Put(Path.Combine(at, $"r{random.Next(30)}", $"{random.Next(9)}.dat"), random.Next(150_000)); continue; }
                var (from, to) = (Path.Combine(disk, at), Path.Combine(disk, $"m{random.Next(20)}"));
                if (random.Next(2) == 0) Directory.Delete(from, true);
                else if (!Directory.Exists(to)) Directory.Move(from, to);
            }
            Check(Agrees(), $"many changes at once, round {round}");
        }

        // What is on the map but not in its file is not lost: neither without saving, nor with it, nor over a new start.
        var read = source.ReadAt;
        void Reopen() { shot = source.Load(); update = new(shot); }
        Put("big2\\later.bin", 500_000);
        Check(Agrees() && source.Changes.Unsaved, "a change that is not in the file yet");
        Reopen();
        Check(source.Changes.Any && Agrees(), "an opened map takes it again");
        source.Keep(shot);
        Check(!source.Changes.Unsaved && source.ReadAt == read && source.Load().Tree!.Size == shot.Tree!.Size, "a kept map has the changes and the time of its scan");
        Put("big2\\last.bin", 600_000);
        Check(SpinWait.SpinUntil(() => source.Changes.Any, 5000), "a change before the end");
        Thread.Sleep(600); // The news come four times a second.
        source.Changes.Dispose();
        source = new(disk, data, log);
        source.Changes.Start();
        Reopen();
        Check(Agrees() && !source.Changes.Complete, "the next start takes it, but does not promise to know all");
        source.Changes.Begin();
        Put("big2\\meanwhile.bin", 650_000);
        Reopen();
        Check(Agrees(), "a scan that has failed takes no change away");
        Scan();
        Reopen();
        Check(source.Changes.Complete && Agrees(), "a new scan knows all again");
        source.Changes.Dispose();
    }

    private static void Migration(Func<string, string> folder)
    {
        static void Put(string directory, string name, string text, int day = 2)
        {
            File.WriteAllText(Path.Combine(directory, name), text);
            File.SetLastWriteTimeUtc(Path.Combine(directory, name), new DateTime(2026, 11, day, 0, 0, 0, DateTimeKind.Utc));
        }
        static string? Text(string directory, string name) =>
            File.Exists(Path.Combine(directory, name)) ? File.ReadAllText(Path.Combine(directory, name)) : null;

        var exe = folder("exe");
        foreach (var name in new[] { "config.json", "history.csv", "wsl-metrics.json", "wsl-tree.json", "windows-tree-C.json", "config.example.json", "monitor.log", "wsl-metrics.json.lock" }) Put(exe, name, "old " + name);
        var target = Path.Combine(folder("local"), "DiskSpaceMonitor");
        var result = DataMigration.Run(target, exe, null);
        Check(result.Directory == target && result.Error is null && Text(target, "config.json") == "old config.json" && Text(target, "windows-tree-C.json") is not null, "migration copies data");
        Check(Directory.GetFiles(target).Length == 6 && Directory.GetFiles(exe).Length == 8, "migration takes only data and leaves the originals");
        Put(target, "history.csv", "new");
        Put(exe, "config.json", "changed later", 20);
        Check(DataMigration.Run(target, exe).Error is null && Text(target, "history.csv") == "new" && Text(target, "config.json") == "old config.json", "migration runs once");

        var startup = folder("startup");
        Put(startup, "config.json", "from startup");
        target = folder("target-startup");
        DataMigration.Run(target, folder("exe-empty"), startup);
        Check(Text(target, "config.json") == "from startup", "migration falls back to the startup copy");
        target = folder("target-new");
        Check(DataMigration.Run(target, folder("exe-empty"), null).Error is null && File.Exists(Path.Combine(target, DataMigration.MarkerName)), "first start without old data");
        target = folder("same");
        Put(target, "config.json", "mine");
        DataMigration.Run(target, target + Path.DirectorySeparatorChar);
        Check(Text(target, "config.json") == "mine" && Text(target, "early-config.json") is null, "EXE inside the data directory");

        target = folder("target-early");
        Put(target, "config.json", "early", 1); Put(target, "wsl-metrics.json", "early metrics", 1); Put(target, "wsl-analysis-request.json", "early request", 1);
        DataMigration.Run(target, exe);
        Check(Text(target, "config.json") == "changed later" && Text(target, "early-config.json") == "early" && Text(target, "early-wsl-metrics.json") == "early metrics", "early data set aside");
        Check(Text(target, "wsl-analysis-request.json") is null && Text(target, "early-wsl-analysis-request.json") == "early request", "early and copied data do not mix");
        target = folder("target-newer");
        Put(target, "config.json", "newest", 25);
        DataMigration.Run(target, exe);
        Check(Text(target, "config.json") == "newest" && Text(target, "history.csv") is null, "newer data in the target stays");

        target = folder("target-failure");
        Put(target, "config.json", "early", 1); Put(target, "history.csv", "early", 1);
        using (File.Open(Path.Combine(target, "history.csv"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = DataMigration.Run(target, exe);
            Check(result.Error is not null && result.Directory == exe, "failed migration keeps working in the old directory");
        }
        Check(Text(target, "config.json") == "early" && Directory.GetFiles(target).Length == 2, "failed migration is undone");
        using (File.Open(Path.Combine(exe, "wsl-tree.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check(DataMigration.Run(target, exe).Error is not null && Directory.GetFiles(target).Length == 2, "unreadable original changes nothing");
        // The process was killed half way: a temporary file and a part of the final ones.
        Put(target, "wsl-tree.json.migrating", "half");
        Check(DataMigration.Run(target, exe).Error is null && Text(target, "config.json") == "changed later" && Text(target, "early-history.csv") == "early" &&
            Directory.GetFiles(target, "*.migrating").Length == 0, "migration succeeds next time");
        var file = Path.Combine(folder("blocked"), "file");
        File.WriteAllText(file, "");
        Check(DataMigration.Run(Path.Combine(file, "data"), exe) is { Error: not null } blocked && blocked.Directory == exe, "data directory cannot be created");

        Check(DataMigration.CommandDirectory("\"C:\\My Apps\\DiskSpaceMonitor.exe\" --x") == @"C:\My Apps" && DataMigration.CommandDirectory(@"C:\a b\x.exe") == @"C:\a b" &&
            DataMigration.CommandDirectory(null) is null && DataMigration.CommandDirectory("x.exe") is null, "startup command directory");
    }

    private static void Config(string directory)
    {
        var path = Path.Combine(directory, "config.json");
        var created = MonitorConfig.Load(path, out var problem);
        Check(problem is null && created.Drives.Count > 0 && File.Exists(path), "default settings created");
        File.WriteAllText(path, """{"Drives":["C:\\"],"WarningFreeGiB":50}""");
        Check(MonitorConfig.Load(path, out problem).WarningFreeGiB == 50 && problem is null, "settings read");
        File.WriteAllText(path, """{"WarningFreeGiB":50}""");
        Check(MonitorConfig.Load(path, out problem) is { WarningFreeGiB: 50, Drives.Count: > 0 } && problem is null, "settings without a list of disks mean every disk");
        File.WriteAllText(path, """{"Drives":["C:\"]}""");
        var loaded = MonitorConfig.Load(path, out problem);
        Check(problem is not null && loaded.WarningFreeGiB == 30 && loaded.Drives.Count > 0, "broken settings: defaults and a message");
        Check(File.ReadAllText(Path.Combine(directory, "config.broken.json")) == """{"Drives":["C:\"]}""", "broken settings kept");
        MonitorConfig.Load(path, out problem);
        Check(problem is null, "broken settings reported once");
        foreach (var bad in new[] { "", "null", """{"Drives":null}""", """{"Drives":[null]}""", """{"Drives":[],"WslDistribution":null}""", """{"Drives":[],"HistoryRetentionDays":2000000000}""", """{"Drives":[],"WarningFreeGiB":1}""" })
        {
            File.WriteAllText(path, bad);
            MonitorConfig.Load(path, out problem);
            Check(problem is not null, "bad settings rejected: " + bad);
        }
        Check(File.Exists(Path.Combine(directory, "config.broken-2.json")) && File.ReadAllText(Path.Combine(directory, "config.broken.json")).Length > 0, "second broken file does not replace the first");
        File.WriteAllText(path, "{}");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(MonitorConfig.Load(path, out problem).Drives.Count > 0 && problem is not null, "locked settings do not stop the start");
        Check(File.ReadAllText(path) == "{}", "locked settings left alone");
    }

    private static void History(string directory)
    {
        var path = Path.Combine(directory, "history.csv");
        var now = DateTimeOffset.UtcNow;
        string Line(DateTimeOffset time, double value) => $"{time:O},C:\\,{value.ToString("R", CultureInfo.InvariantCulture)}";
        var lines = new List<string> { "timestamp,name,used_gib" };
        for (var i = 40_000; i >= 0; i--) lines.Add(Line(now.AddMinutes(-i * 1.5), i));
        lines.Insert(5, "garbage");
        lines.Add(Line(now.AddYears(5), 1));
        File.WriteAllLines(path, lines);
        var store = new HistoryStore(path, 30);
        Check(store.CachedSamples is > 0 and < 10, "only minutes of history in memory");
        var kept = File.ReadAllLines(path);
        Check(kept[0] == lines[0] && kept.Length is > 28_790 and < 28_810 && DateTimeOffset.Parse(kept[1].Split(',')[0], CultureInfo.InvariantCulture) >= now.AddDays(-30), "expired lines removed from the file");
        Check(kept[^2] == lines[^2] && kept[^1] == lines[^1] && !File.Exists(path + ".tmp"), "remaining lines unchanged");

        var next = now.AddSeconds(40);
        store.Record(new Dictionary<string, double> { ["C:\\"] = 7.5 }, next);
        Check(File.ReadAllLines(path)[^1] == Line(next, 7.5), "future time in the file does not stop recording");
        store.Record(new Dictionary<string, double> { ["C:\\"] = 8 }, next.AddSeconds(5));
        Check(File.ReadAllLines(path).Length == kept.Length + 1, "at most one record in 30 seconds");
        store.Record(new Dictionary<string, double> { ["C:\\"] = 9 }, next.AddHours(-3));
        Check(File.ReadAllLines(path).Length == kept.Length + 2, "clock moved back does not stop recording");
        for (var i = 0; i < 200; i++) store.Record(new Dictionary<string, double> { ["C:\\"] = i }, next.AddMinutes(i));
        Check(store.CachedSamples <= 7, "memory stays bounded");
        store.Record(new Dictionary<string, double> { ["C:\\"] = 1 }, next.AddDays(29));
        Check(File.ReadAllLines(path).Length < 2_200, "old lines removed while running");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) _ = new HistoryStore(path, 30);
        Check(true, "locked history does not stop the start");
    }

    private static void Policy()
    {
        static TimeSpan Min(double minutes) => TimeSpan.FromMinutes(minutes);
        var policy = new AgentLaunchPolicy();
        Check(policy.ShouldCheck(Min(0)) && policy.Decide(Min(0), false) == LaunchDecision.Sleeping, "sleeping WSL is not started");
        Check(!policy.ShouldCheck(Min(0.4)) && policy.ShouldCheck(Min(0.5)), "list of distributions checked every 30 seconds");
        Check(policy.Decide(Min(0.5), true) == LaunchDecision.Start, "running WSL gets the agent");

        // Leaves again and again after one idle minute.
        var pauses = new List<double>();
        var now = Min(1);
        for (var i = 0; i < 8; i++)
        {
            policy.Started(now);
            now += Min(1.1);
            var pause = policy.Exited(now, AgentLaunchPolicy.IdleExitCode);
            pauses.Add(pause.TotalMinutes);
            if (policy.Decide(now + pause - Min(0.01), true) != LaunchDecision.Wait) pauses.Add(-1);
            now += pause;
            if (policy.Decide(now, true) != LaunchDecision.Start) pauses.Add(-2);
        }
        Check(pauses.SequenceEqual(new double[] { 2, 4, 8, 16, 32, 60, 60, 60 }), "idle pause doubles up to an hour");
        policy.Started(now);
        Check(policy.Exited(now + Min(30), AgentLaunchPolicy.IdleExitCode) == Min(2), "a useful run starts the pauses over");
        now += Min(30);
        Check(policy.ShouldCheck(now) && policy.Decide(now, false) == LaunchDecision.Sleeping && policy.Decide(now + Min(0.5), true) == LaunchDecision.Start, "WSL slept: the pause is over");
        policy.Started(now);
        Check(policy.Exited(now, AgentLaunchPolicy.AlreadyRunningExitCode) == Min(2), "lock held: check again in two minutes");
        policy.Started(now);
        Check(new[] { 1, 1, 1, 1, 1, 1 }.Select(code => policy.Exited(now, code).TotalSeconds).SequenceEqual(new double[] { 30, 60, 120, 240, 300, 300 }), "failures back off");
        policy.Reset();
        Check(policy.Decide(now, true) == LaunchDecision.Start, "a button cancels the pause");
    }

    private sealed class FakeWsl : IWslCommands
    {
        public List<string> Running { get; } = new();
        public int Lists, Paths, Starts, ExitCode;
        public bool Fails, Silent;
        public TaskCompletionSource? Gate;
        public string Command = "";
        public Process? Last;

        public Task<string> ResolveAsync(string configured) => Task.FromResult("Ubuntu");
        public async Task<IReadOnlyList<string>> RunningAsync()
        {
            Lists++;
            if (Gate is not null) await Gate.Task;
            if (Silent) throw new TimeoutException("wsl.exe");
            return Running.ToList();
        }
        public Task<string> ToLinuxPathAsync(string distribution, string windowsPath) { Paths++; return Task.FromResult("/mnt/x"); }
        public Process Start(string distribution, IEnumerable<string> command)
        {
            if (Fails) throw new InvalidOperationException("no python");
            Starts++;
            Command = string.Join(' ', command);
            // Lives until its stdin is closed or a line arrives, like the agent.
            return Last = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c set /p x= & exit {ExitCode}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        }
        public void Finish() { Last!.StandardInput.WriteLine("x"); Last.WaitForExit(); }
    }

    private static async Task Manager(string directory)
    {
        var now = TimeSpan.FromHours(1);
        var wsl = new FakeWsl();
        using var agent = new WslAgentManager("auto", "agent.py", directory, 5, new AppLogger(Path.Combine(directory, "monitor.log")), wsl, () => now);
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Sleeping && wsl is { Paths: 0, Starts: 0 } && agent.Distribution == "Ubuntu", "sleeping WSL: neither wslpath nor the agent is run");
        now += TimeSpan.FromSeconds(5);
        await agent.KeepRunningAsync();
        Check(wsl.Lists == 1, "sleeping WSL is not asked every five seconds");
        wsl.Running.Add("ubuntu");
        now += TimeSpan.FromSeconds(30);
        wsl.ExitCode = AgentLaunchPolicy.IdleExitCode;
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Running && wsl.Starts == 1 && wsl.Command.Contains("--exit-when-idle"), "WSL woke up: the agent starts");
        await agent.KeepRunningAsync();
        await agent.WakeAsync();
        Check(wsl is { Starts: 1, Lists: 2 }, "running agent is left alone");

        now += TimeSpan.FromMinutes(2);
        wsl.Finish();
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Left && wsl.Starts == 1, "agent left: not started again at once");
        wsl.Running.Clear();
        now += TimeSpan.FromSeconds(30);
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Sleeping, "then WSL fell asleep");
        await agent.WakeAsync();
        Check(agent.State == AgentState.Running && wsl.Starts == 2, "a button wakes sleeping WSL");
        now += TimeSpan.FromMinutes(2);
        agent.RequestTreeScan();
        wsl.Finish();
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Running && wsl.Starts == 3, "a request missed by a leaving agent is not lost");
        var previous = wsl.Last!.Id;
        await agent.RestartAsync();
        Check(wsl.Starts == 4 && wsl.Last.Id != previous, "restart replaces the agent");

        // The computer is busy and wsl.exe answers too late.
        now += TimeSpan.FromMinutes(6);
        wsl.ExitCode = AgentLaunchPolicy.IdleExitCode;
        await agent.RestartAsync();
        wsl.Finish();
        wsl.Silent = true;
        await agent.KeepRunningAsync();
        now += TimeSpan.FromSeconds(31);
        var asked = wsl.Lists;
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Left && wsl.Lists == asked + 1, "a late answer once or twice is not a failure");
        now += TimeSpan.FromSeconds(31);
        await agent.KeepRunningAsync();
        Check(agent is { State: AgentState.Unavailable, Status.Key: "wsl.silent", Step: "running", LastExit: null }, "three in a row are told about, with the place");
        wsl.Silent = false;
        now += TimeSpan.FromMinutes(6);
        await agent.KeepRunningAsync();
        Check(agent.State == AgentState.Sleeping, "it answers again");
        wsl.Starts = 4; // The counts below go on as before.

        wsl.ExitCode = 1;
        await agent.RestartAsync();
        wsl.Running.Add("Ubuntu");
        wsl.Finish();
        await agent.KeepRunningAsync();
        Check(agent is { State: AgentState.Unavailable, LastExit: 1, Step: "work" } && wsl.Starts == 5, "crashed agent waits before a retry");
        now += TimeSpan.FromSeconds(31);
        // A click while a background check hangs must still start the agent.
        wsl.Gate = new TaskCompletionSource();
        wsl.Running.Clear();
        var check = agent.KeepRunningAsync();
        var wake = agent.WakeAsync();
        Check(!wake.IsCompleted && agent.State == AgentState.Starting, "click waits for the running check");
        wsl.Gate.SetResult();
        await Task.WhenAll(check, wake);
        Check(agent.State == AgentState.Running && wsl.Starts == 6, "click is not lost behind a check");
        wsl.Fails = true;
        await agent.RestartAsync();
        Check(agent.State == AgentState.Unavailable && agent.Status is { Key: "wsl.unavailable" } why && !why.ToString().Contains("no python") && !agent.IsActive, "failed start is reported");
    }

    private static async Task Map(string directory)
    {
        var now = TimeSpan.FromHours(1);
        var wsl = new FakeWsl();
        var logger = new AppLogger(Path.Combine(directory, "monitor.log"));
        using var agent = new WslAgentManager("auto", "agent.py", directory, 5, logger, wsl, () => now);
        var source = new WslMapSource(agent, logger);
        await agent.KeepRunningAsync();
        Check(source.EmptyHint is not null, "map does not wake sleeping WSL and says so");
        source.StartScan(tryAdmin: false);
        await agent.KeepRunningAsync();
        Check(wsl.Starts == 1 && source.Running && source.EmptyHint is null, "scan button wakes WSL");
        wsl.Fails = true;
        await agent.RestartAsync();
        source.StartScan(tryAdmin: false);
        await agent.KeepRunningAsync();
        source.Update(null);
        Check(!source.Running && source.LastError is not null, "map shows why WSL did not start");
    }

    private static void Monitor(string directory)
    {
        var drive = Path.GetPathRoot(Environment.SystemDirectory)!;
        var logger = new AppLogger(Path.Combine(directory, "monitor.log"));
        var historyPath = Path.Combine(directory, "history.csv");
        var config = new MonitorConfig { Drives = { drive, "not a drive" }, WarningFreeGiB = 1e9, CriticalFreeGiB = 0, EmergencyFreeGiB = 0, AlertCooldownMinutes = 10 };
        var monitor = new SpaceMonitor(config, new HistoryStore(historyPath, 30), null, logger);
        var now = DateTimeOffset.UtcNow;
        var state = monitor.Poll(now);
        Check(state is { Error: null, Level: DangerLevel.Warning, WslStatus.Key: "wsl.off" } && state.MinFreeGiB == state.Drives[0].FreeGiB && state.Drives[0].TotalGiB > 0, "poll reads the disks");
        Check(state.Drives[1].Error is not null && state.Alerts.Count == 1, "poll survives a missing disk and raises an alert");
        Check(monitor.Poll(now.AddMinutes(5)).Alerts.Count == 0 && monitor.Poll(now.AddMinutes(11)).Alerts.Count == 1, "alerts are not repeated too often");
        Check(File.ReadAllLines(historyPath).Length == 4, "poll writes history");
        using (File.Open(historyPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(monitor.Poll(now.AddMinutes(12)) is { Error: null, MinFreeGiB: not null }, "locked history does not hide the disks");
        Check(!monitor.CanAnalyze(now), "no directory analysis without WSL");
    }
}
