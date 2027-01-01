using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DiskSpaceMonitor;

/// <summary>Live counters of a running scan; written by the scan threads, read for display only.</summary>
public sealed class ScanProgress
{
    public long Files;
    public long Bytes;
    public string? CurrentPath;
    /// <summary>Bytes of every FileKind.</summary>
    public long[] Kinds = new long[FileKinds.Count];

    /// <summary>The folders at the top of the disk in the order they are being read. Empty until the top itself has been read.</summary>
    public IReadOnlyList<string> Tops { get; internal set; } = [];
    private readonly List<DiskTreeNode> finished = [];

    /// <summary>The folders at the top that have been read to the end, in that order. They do not change any more.</summary>
    public IReadOnlyList<DiskTreeNode> Finished { get { lock (finished) return [.. finished]; } }

    internal void Finish(DiskTreeNode top) { lock (finished) finished.Add(top); }

    /// <summary>All of the disk is known now, its parts are not needed any more.</summary>
    internal void Forget() { lock (finished) finished.Clear(); }
}

/// <summary>
/// Builds the pruned tree the same way as wsl/treescan.py: the largest files of each
/// directory are kept while walking, then everything below a size threshold is folded
/// into one "small items" node per directory.
/// </summary>
public sealed class TreeAccumulator
{
    public const int KeepFilesPerDirectory = 24;
    public const long MaxNodesHint = 60000;
    public const long MinThreshold = 64 * 1024;
    public const int MaxExtensions = 300;

    public sealed class Dir
    {
        public Dir(string name) { Name = name; }
        public string Name { get; }
        public List<Dir> Dirs { get; } = new();
        public PriorityQueue<(long Size, string Name, string Ext), long> Top { get; } = new();
        public long Small, SmallCount, Files, Size, Count;
    }

    /// <summary>Totals of one thread. A directory is filled by one thread only, so nothing here is locked.</summary>
    public sealed class Tally
    {
        internal readonly Dictionary<string, (long Size, long Count)> Extensions = new(StringComparer.Ordinal);
        public long Files { get; internal set; }
        public long Bytes { get; internal set; }

        internal void Add(string ext, long size, long count) =>
            Extensions[ext] = Extensions.TryGetValue(ext, out var stat) ? (stat.Size + size, stat.Count + count) : (size, count);
    }

    private readonly Tally total = new();

    public TreeAccumulator(string rootName) { Root = new Dir(rootName); }

    public Dir Root { get; }
    public long Files => total.Files;
    public long Bytes => total.Bytes;

    public static Dir AddDir(Dir parent, string name)
    {
        var dir = new Dir(name);
        parent.Dirs.Add(dir);
        return dir;
    }

    public void AddFile(Dir dir, string name, long size, string ext) => AddFile(total, dir, name, size, ext);

    /// <summary>Adds the totals of a finished thread.</summary>
    public void Merge(Tally tally)
    {
        total.Files += tally.Files; total.Bytes += tally.Bytes;
        foreach (var (ext, stat) in tally.Extensions) total.Add(ext, stat.Size, stat.Count);
    }

    public static void AddFile(Tally tally, Dir dir, string name, long size, string ext)
    {
        tally.Files++; tally.Bytes += size; dir.Files++;
        tally.Add(ext, size, 1);
        if (dir.Top.Count < KeepFilesPerDirectory) { dir.Top.Enqueue((size, name, ext), size); return; }
        if (size > dir.Top.Peek().Size)
        {
            var evicted = dir.Top.Dequeue();
            dir.Small += evicted.Size; dir.SmallCount++;
            dir.Top.Enqueue((size, name, ext), size);
        }
        else { dir.Small += size; dir.SmallCount++; }
    }

    /// <summary>One folder that has been read to the end, while the others are still being read.</summary>
    public static DiskTreeNode Part(Dir dir, long threshold)
    {
        Weigh(dir);
        var node = Emit(dir, threshold);
        node.LinkParents();
        return node;
    }

    // Parents come before their children, so reverse order is bottom-up.
    private static void Weigh(Dir root)
    {
        var all = new List<Dir> { root };
        for (var i = 0; i < all.Count; i++) all.AddRange(all[i].Dirs);
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var dir = all[i];
            dir.Size = dir.Small + dir.Top.UnorderedItems.Sum(item => item.Element.Size) + dir.Dirs.Sum(d => d.Size);
            dir.Count = dir.Files + dir.Dirs.Sum(d => d.Count);
        }
    }

    public DiskTreeSnapshot Build(string root, long? usedBytes)
    {
        Weigh(Root);
        var threshold = Math.Max(MinThreshold, Bytes / MaxNodesHint);
        var tree = Emit(Root, threshold);
        var unaccounted = usedBytes is { } used ? used - Bytes : 0;
        if (unaccounted > threshold)
        {
            tree.Children.Add(new DiskTreeNode { Kind = "u", Size = unaccounted });
            tree.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
            tree.Size += unaccounted;
        }
        var ranked = total.Extensions.OrderByDescending(e => e.Value.Size).ToList();
        var list = ranked.Take(MaxExtensions).Select(e => new ExtensionStat { Ext = e.Key, Size = e.Value.Size, Count = e.Value.Count }).ToList();
        if (ranked.Count > MaxExtensions)
            list.Add(new ExtensionStat { Ext = FileTypes.OtherTypes, Size = ranked.Skip(MaxExtensions).Sum(e => e.Value.Size), Count = ranked.Skip(MaxExtensions).Sum(e => e.Value.Count) });
        tree.LinkParents();
        return new DiskTreeSnapshot
        {
            SchemaVersion = 1, Root = root, Timestamp = DateTimeOffset.UtcNow, ScannedBytes = Bytes, ScannedFiles = Files,
            UnaccountedBytes = Math.Max(0, unaccounted), Extensions = list, Tree = tree
        };
    }

    private static DiskTreeNode Emit(Dir dir, long threshold)
    {
        var node = new DiskTreeNode { Name = dir.Name, Size = dir.Size, Kind = "d", FileCount = dir.Count };
        long small = dir.Small, smallCount = dir.SmallCount;
        foreach (var child in dir.Dirs)
        {
            if (child.Size >= threshold) node.Children.Add(Emit(child, threshold));
            else { small += child.Size; smallCount += child.Count; }
        }
        foreach (var (item, _) in dir.Top.UnorderedItems)
        {
            if (item.Size >= threshold) node.Children.Add(new DiskTreeNode { Name = item.Name, Size = item.Size, Kind = "f", Extension = item.Ext });
            else { small += item.Size; smallCount++; }
        }
        if (small > 0) node.Children.Add(new DiskTreeNode { Kind = "o", Size = small, FileCount = smallCount });
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        return node;
    }
}

/// <summary>
/// Scans a Windows volume with the normal directory API (no MFT reading). Without
/// elevation, protected folders are skipped and their space shows as "unaccounted";
/// elevated with SeBackupPrivilege, almost everything is readable.
/// </summary>
public static class WindowsTreeScanner
{
    private const int RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;
    public const string ScanArgument = "--scan-tree";

    // Four threads read a warm SSD 2.5-3 times faster than one; eight add almost nothing.
    private const int MaxThreads = 4;

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static DiskTreeSnapshot Scan(string root, ScanProgress progress, CancellationToken cancel)
    {
        var watch = Stopwatch.StartNew();
        root = Path.GetFullPath(root);
        var accumulator = new TreeAccumulator(root);
        // Only NTFS promises that equal ids mean one file under several names.
        var links = VolumeFormat(root) == "NTFS" ? new LinkSet() : null;
        var used = Used(root);
        var part = Math.Max(TreeAccumulator.MinThreshold, (used ?? 0) / PartNodesHint);
        var queue = new ConcurrentStack<(string Path, TreeAccumulator.Dir Dir, Top? Top)>();
        queue.Push((root, accumulator.Root, null));
        using var available = new SemaphoreSlim(1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var pending = 1; // directories queued or being read; zero means the walk is over
        var threads = Math.Clamp(Environment.ProcessorCount, 1, MaxThreads);
        long duplicates = 0, cloudFiles = 0, cloudBytes = 0;
        var errors = 0;
        var samples = new List<string>();

        void Walk()
        {
            using var reader = new DirectoryReader();
            var entries = new List<DirectoryReader.Entry>();
            var tally = new TreeAccumulator.Tally();
            var kinds = new long[FileKinds.Count];
            long duplicate = 0, cloudCount = 0, cloudSize = 0;
            while (true)
            {
                available.Wait(stop.Token);
                if (!queue.TryPop(out var next)) break; // woken up only because the walk is over
                var (path, dir, top) = next;
                progress.CurrentPath = path;
                try { reader.Read(path, entries); }
                catch (Win32Exception ex)
                {
                    lock (samples)
                    {
                        errors++;
                        if (samples.Count < 20) samples.Add($"{path}: {ex.Message}");
                    }
                }
                long filesBefore = tally.Files, bytesBefore = tally.Bytes;
                // The stack gives the last one first, so this is the order of reading.
                if (top == null) progress.Tops = [.. entries.Where(entry => entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0).Select(entry => entry.Name).Reverse()];
                foreach (var entry in entries)
                {
                    var reparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (entry.IsDirectory)
                    {
                        // Junctions, symlinks and mounted volumes point elsewhere: do not count twice.
                        if (reparse) continue;
                        Interlocked.Increment(ref pending);
                        var inside = TreeAccumulator.AddDir(dir, entry.Name);
                        if (top != null) Interlocked.Increment(ref top.Pending);
                        queue.Push((Path.Join(path, entry.Name), inside, top ?? new Top(inside)));
                        available.Release();
                        continue;
                    }
                    if (Weigh(entry) is not { } file)
                    {
                        cloudCount++; cloudSize += entry.Length; // OneDrive placeholder: not on this disk
                        continue;
                    }
                    var (size, type) = file;
                    if (size > 0 && links?.Add(entry.Id) == false) { duplicate += size; continue; }
                    kinds[(int)FileKinds.OfType(type)] += size;
                    TreeAccumulator.AddFile(tally, dir, entry.Name, size, type);
                }
                Interlocked.Add(ref progress.Files, tally.Files - filesBefore);
                Interlocked.Add(ref progress.Bytes, tally.Bytes - bytesBefore);
                for (var i = 0; i < kinds.Length; i++)
                    if (kinds[i] > 0) { Interlocked.Add(ref progress.Kinds[i], kinds[i]); kinds[i] = 0; }
                if (top != null && Interlocked.Decrement(ref top.Pending) == 0) progress.Finish(TreeAccumulator.Part(top.Dir, part));
                if (Interlocked.Decrement(ref pending) == 0) { available.Release(threads); }
            }
            lock (samples)
            {
                accumulator.Merge(tally);
                duplicates += duplicate; cloudFiles += cloudCount; cloudBytes += cloudSize;
            }
        }

        var workers = Enumerable.Range(0, threads).Select(_ => Task.Factory.StartNew(() =>
        {
            try { Walk(); }
            catch { stop.Cancel(); throw; } // The others must not wait for a thread that is gone.
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { Task.WaitAll(workers); }
        catch (AggregateException ex)
        {
            cancel.ThrowIfCancellationRequested();
            var cause = ex.Flatten().InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) ?? ex;
            throw new IOException(cause.Message, cause);
        }
        used = Used(root);
        // Only a whole-volume scan can be compared with the volume's used space.
        var snapshot = accumulator.Build(root, string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase) ? used : null);
        snapshot.ReadOrder = [.. progress.Finished.Select(top => top.Name)];
        snapshot.DurationSeconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        snapshot.ErrorCount = errors;
        snapshot.ErrorSamples = samples;
        snapshot.HardLinkDuplicateBytes = duplicates;
        snapshot.CloudFiles = cloudFiles;
        snapshot.CloudBytes = cloudBytes;
        snapshot.Elevated = IsElevated();
        return snapshot;
    }

    /// <summary>What a file takes on the disk and its type, or null for a file that is only in the cloud.</summary>
    internal static (long Size, string Type)? Weigh(DirectoryReader.Entry entry) =>
        ((int)entry.Attributes & (RecallOnOpen | RecallOnDataAccess)) != 0 || (entry.Attributes & FileAttributes.Offline) != 0 ? null
        : (entry.Attributes & FileAttributes.ReparsePoint) != 0 ? (0, FileTypes.NotFile) : (entry.Allocated, FileTypes.Extension(entry.Name));

    private const int PartNodesHint = 20000; // A finished folder is only drawn, so it is coarser than the whole tree.

    /// <summary>A folder at the top of the disk: when nothing of it is queued or being read, it is finished.</summary>
    private sealed class Top(TreeAccumulator.Dir dir)
    {
        internal readonly TreeAccumulator.Dir Dir = dir;
        internal int Pending = 1;
    }

    /// <summary>Taken space of the disk, or null when it does not say.</summary>
    public static long? Used(string root)
    {
        try { var drive = new DriveInfo(root); return drive.TotalSize - drive.TotalFreeSpace; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>File ids already counted. Split into parts so that threads rarely wait for each other.</summary>
    private sealed class LinkSet
    {
        private readonly HashSet<long>[] parts = Enumerable.Range(0, 64).Select(_ => new HashSet<long>()).ToArray();

        public bool Add(long id)
        {
            var part = parts[id & 63];
            lock (part) return part.Add(id);
        }
    }

    private static string? VolumeFormat(string root)
    {
        try { return new DriveInfo(root).DriveFormat; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Administrators hold SeBackupPrivilege but it is disabled by default. Enabled, it lets
    /// directory enumeration (opened with FILE_FLAG_BACKUP_SEMANTICS by .NET) bypass ACLs,
    /// so protected folders such as System Volume Information become countable.
    /// </summary>
    public static bool EnableBackupPrivilege()
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out var token)) return false;
        using (token)
        {
            if (!LookupPrivilegeValueW(null, "SeBackupPrivilege", out var luid)) return false;
            var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0x2 };
            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() == 0; // ERROR_NOT_ALL_ASSIGNED when the token lacks it
        }
    }

    /// <summary>
    /// Entry point of the elevated helper: DiskSpaceMonitor.exe --scan-tree C: --output file.
    /// Writes progress to file.progress while running and errors to file.error.
    /// </summary>
    public static int RunCommandLine(string[] args)
    {
        var root = ArgumentValue(args, ScanArgument);
        var output = ArgumentValue(args, "--output");
        if (root is null || output is null) return 2;
        if (root.Length == 2 && root[1] == ':') root += "\\";
        var progressPath = output + ".progress";
        var errorPath = output + ".error";
        try { File.Delete(errorPath); } catch (IOException) { }
        var progress = new ScanProgress();
        using var parts = new ScanParts.Writer(output);
        using var done = new CancellationTokenSource();
        var reporter = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                try { WriteProgress(progressPath, progress); parts.Add(progress); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { await Task.Delay(400, done.Token); } catch (OperationCanceledException) { }
            }
        });
        try
        {
            var backup = EnableBackupPrivilege();
            var snapshot = Scan(root, progress, CancellationToken.None);
            snapshot.BackupPrivilege = backup;
            snapshot.Save(output);
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(errorPath, ex.Message); } catch (IOException) { }
            return 1;
        }
        finally
        {
            done.Cancel();
            reporter.Wait(2000);
            try { File.Delete(progressPath); } catch (IOException) { }
            parts.Dispose();
            try { File.Delete(ScanParts.PathOf(output)); } catch (IOException) { } // The whole tree has it all.
        }
    }

    public static void WriteProgress(string path, ScanProgress progress)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new { files = progress.Files, bytes = progress.Bytes, path = progress.CurrentPath, kinds = progress.Kinds }));
        File.Move(temp, path, true);
    }

    public static ScanProgress? ReadProgress(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(WslAgentManager.ReadShared(path));
            var root = document.RootElement;
            return new ScanProgress
            {
                Files = root.GetProperty("files").GetInt64(), Bytes = root.GetProperty("bytes").GetInt64(),
                CurrentPath = root.TryGetProperty("path", out var p) ? p.GetString() : null,
                Kinds = root.TryGetProperty("kinds", out var kinds) ? [.. kinds.EnumerateArray().Select(one => one.GetInt64())] : []
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static string? ArgumentValue(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);
}
