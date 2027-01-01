using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskSpaceMonitor;

/// <summary>Folders where something has changed. Replaced are those that have come whole, with all that is in them, by a move or a new name.</summary>
/// <param name="Times">The first and the last minute of the changes, by the clock of <see cref="ChangeHistory"/>. Folders whose time is not known are not here.</param>
public sealed record DiskChanges(IReadOnlyCollection<string> Dirty, IReadOnlyCollection<string> Replaced, IReadOnlyDictionary<string, (int First, int Last)> Times)
{
    public bool Any => Dirty.Count > 0;
}

/// <summary>
/// Windows tells what changes on a disk, and the names of the changed folders gather here. Nothing is read: that is left to
/// <see cref="TreeUpdate"/>, when somebody looks at the map. Names stay until the map with them is saved, so they can be taken again.
/// </summary>
public sealed class DiskFollower : IDisposable
{
    /// <summary>More folders than this are not worth remembering: it is time to read the disk anew.</summary>
    private const int Most = 20_000;

    private sealed class Names
    {
        internal readonly HashSet<string> Dirty = new(StringComparer.OrdinalIgnoreCase), Replaced = new(StringComparer.OrdinalIgnoreCase);
        internal void Add(Names other) { Dirty.UnionWith(other.Dirty); Replaced.UnionWith(other.Replaced); }
        internal void Clear() { Dirty.Clear(); Replaced.Clear(); }
    }

    private readonly object gate = new();
    private readonly string root, kept;
    private readonly AppLogger logger;
    // Waiting: not on the map yet. Shown: on the map, but not in its file. Before: what the running scan will make needless, if it succeeds.
    private readonly Names waiting = new(), shown = new(), before = new();
    private Dictionary<string, (int First, int Last)> times = new(StringComparer.OrdinalIgnoreCase); // Of the waiting ones.
    private int turn; // Grows when names leave the waiting ones.
    private List<FolderEvents> watchers = [];
    private DateTime? scanSince;
    private bool missed = true, missedBefore, ended;

    /// <param name="cache">The file of the map; the names that are left at the exit lie beside it.</param>
    public DiskFollower(string root, string cache, AppLogger logger)
    {
        this.root = root;
        this.logger = logger;
        kept = cache + ".changes";
    }

    public bool Works { get { lock (gate) return watchers.Count > 0; } }

    /// <summary>Every change since the last scan is known.</summary>
    public bool Complete { get { lock (gate) return watchers.Count > 0 && !missed; } }

    public bool Any { get { lock (gate) return waiting.Dirty.Count > 0; } }

    /// <summary>The map has changes that are not in its file.</summary>
    public bool Unsaved { get { lock (gate) return shown.Dirty.Count > 0; } }

    /// <summary>Begins to listen, if it does not yet. May wait for the disk.</summary>
    public void Start()
    {
        lock (gate)
        {
            if (ended || watchers.Count > 0) return;
            TakeKept();
            // An open watch would not let Windows eject a disk.
            if (Ejected(root)) { logger.Info($"{root} can be unplugged, its changes are not followed"); return; }
            try
            {
                // Folders apart from files: only so it is known what has come whole.
                watchers.Add(Watcher(FolderEvents.Kinds.Files | FolderEvents.Kinds.Size, false));
                watchers.Add(Watcher(FolderEvents.Kinds.Folders, true));
            }
            catch (Win32Exception ex)
            {
                Stop();
                logger.Error($"Changes of {root} cannot be followed", ex);
            }
        }
    }

    private FolderEvents Watcher(FolderEvents.Kinds kinds, bool folders)
    {
        // Changes come in rows from one folder: it is not looked up again until the names have been taken.
        var (last, at, minute) = ("", -1, -1);
        return new(root, kinds, (what, name) =>
        {
            var cut = name.LastIndexOf('\\');
            var folder = cut < 0 ? default : name[..cut];
            var now = ChangeHistory.Minute;
            lock (gate)
            {
                // Folders that live for a moment leave nothing behind.
                if (folders && what == FolderEvents.What.Left) Drop(name);
                else if (folders && what is (FolderEvents.What.Came or FolderEvents.What.NewName)) Add(waiting.Replaced, name);
                if (at == turn && minute == now && folder.SequenceEqual(last)) return;
                if (Add(waiting.Dirty, folder) is { } path) times[path] = (times.TryGetValue(path, out var known) ? known.First : now, now);
                (last, at, minute) = (folder.ToString(), turn, now);
            }
        }, Failed);
    }

    private string Full(ReadOnlySpan<char> name) => Path.Join(root, name);

    /// <returns>The whole path, or null when there are too many of them. A folder that waits since an unknown time has no time.</returns>
    private string? Add(HashSet<string> names, ReadOnlySpan<char> name)
    {
        var path = Full(name);
        if (names.Contains(path)) return times.ContainsKey(path) ? path : null;
        if (waiting.Dirty.Count + waiting.Replaced.Count >= Most) { missed = true; return null; }
        names.Add(path);
        return path;
    }

    private void Drop(ReadOnlySpan<char> name)
    {
        var path = Full(name);
        if (waiting.Dirty.Remove(path)) turn++;
        times.Remove(path);
        waiting.Replaced.Remove(path);
    }

    private void Failed(Win32Exception? error)
    {
        lock (gate)
        {
            missed = true;
            if (error == null) return; // It listens on.
            Stop();
        }
        logger.Error($"Changes of {root} are not followed any more", error);
    }

    /// <summary>A scan begins: what has changed before is in it, what changes from now on may be not.</summary>
    public void Begin()
    {
        lock (gate)
        {
            before.Add(waiting);
            before.Add(shown);
            waiting.Clear();
            times.Clear();
            turn++;
            shown.Clear();
            if (scanSince == null) missedBefore = missed;
            missed = watchers.Count == 0;
            scanSince = DateTime.Now.AddMilliseconds(-100); // The clock of the files is coarser.
        }
    }

    /// <summary>The map is being opened from its file.</summary>
    /// <param name="written">The time of the file.</param>
    public void Opened(DateTime? written)
    {
        lock (gate)
        {
            waiting.Add(shown);
            shown.Clear();
            if (scanSince is not { } since) return;
            if (!(written >= since))
            {
                waiting.Add(before); // The scan has failed, and the map is the old one.
                missed |= missedBefore;
            }
            before.Clear();
            scanSince = null;
        }
    }

    public DiskChanges Take()
    {
        lock (gate)
        {
            var taken = new DiskChanges([.. waiting.Dirty], [.. waiting.Replaced], times);
            times = new(StringComparer.OrdinalIgnoreCase);
            shown.Add(waiting);
            waiting.Clear();
            turn++;
            return taken;
        }
    }

    /// <summary>What was taken has not come on the map.</summary>
    public void Return(DiskChanges taken)
    {
        lock (gate)
        {
            waiting.Dirty.UnionWith(taken.Dirty);
            waiting.Replaced.UnionWith(taken.Replaced);
            foreach (var path in taken.Dirty)
                if (taken.Times.TryGetValue(path, out var old)) times[path] = (old.First, times.TryGetValue(path, out var late) ? late.Last : old.Last);
                else times.Remove(path);
        }
    }

    /// <summary>The map has been saved with all that it shows.</summary>
    public void Saved() { lock (gate) shown.Clear(); }

    private void TakeKept()
    {
        try
        {
            if (!File.Exists(kept)) return;
            foreach (var line in File.ReadAllLines(kept))
                if (line.Length > 1) (line[0] == '+' ? waiting.Replaced : waiting.Dirty).Add(line[1..]);
            File.Delete(kept);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.Error("The kept changes cannot be read", ex); }
    }

    private void Stop()
    {
        var old = watchers;
        watchers = [];
        // Not here: it waits for its own events, and they wait for the lock.
        if (old.Count > 0) Task.Run(() => { foreach (var one in old) one.Dispose(); });
    }

    /// <summary>The program ends: what is not in the file of the map is kept for the next start.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (ended) return;
            ended = true;
            Stop();
            waiting.Add(shown);
            waiting.Add(before);
            if (waiting.Dirty.Count == 0) return;
            try { File.WriteAllLines(kept, waiting.Dirty.Select(one => " " + one).Concat(waiting.Replaced.Select(one => "+" + one))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.Error("The changes cannot be kept", ex); }
        }
    }

    // ---------------------------------------------------------------- disks that are unplugged
    /// <summary>Windows offers to eject it.</summary>
    private static bool Ejected(string root)
    {
        if (Path.GetPathRoot(root) is not [var letter, ':', ..]) return true; // A folder of the net.
        // No rights are needed when nothing is going to be read from the volume itself.
        using var volume = CreateFileW($@"\\.\{letter}:", 0, 3, 0, 3, 0, 0);
        // STORAGE_HOTPLUG_INFO: the size, then bytes for the medium that is taken out, the locked one and the device that is unplugged.
        var info = new byte[8];
        return !volume.IsInvalid && DeviceIoControl(volume, 0x2D0C14, 0, 0, info, info.Length, out _, 0) && (info[4] != 0 || info[6] != 0);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
