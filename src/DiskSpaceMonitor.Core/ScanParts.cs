using System.Text.Json;

namespace DiskSpaceMonitor;

/// <summary>
/// The finished folders of a scan that runs in another process, with the rights of the administrator: a line for each, after a first line
/// with the names of all. The file only grows, so the reader takes what is new.
/// </summary>
public static class ScanParts
{
    private static readonly JsonSerializerOptions Options = new() { MaxDepth = 1024 };

    public static string PathOf(string output) => output + ".parts";

    public sealed class Writer(string output) : IDisposable
    {
        private StreamWriter? file;
        private bool named, failed;
        private int written;

        public void Add(ScanProgress progress)
        {
            if (failed) return;
            try
            {
                file ??= new StreamWriter(new FileStream(PathOf(output), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                if (!named && progress.Tops.Count > 0)
                {
                    file.WriteLine(JsonSerializer.Serialize(progress.Tops, Options));
                    named = true;
                }
                foreach (var top in named ? progress.Finished.Skip(written) : [])
                {
                    file.WriteLine(JsonSerializer.Serialize(top, Options));
                    written++;
                }
                file.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { failed = true; } // The scan itself goes on without it.
        }

        public void Dispose() => file?.Dispose();
    }

    public sealed class Reader(string output)
    {
        private readonly List<DiskTreeNode> finished = [];
        private long at;
        private bool failed;

        public IReadOnlyList<string> Tops { get; private set; } = [];
        public IReadOnlyList<DiskTreeNode> Finished => finished;

        /// <summary>Takes the lines that have come since the last time.</summary>
        public void Read()
        {
            if (failed) return;
            try
            {
                using var file = new FileStream(PathOf(output), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length <= at) return;
                file.Position = at;
                var fresh = new byte[file.Length - at];
                file.ReadExactly(fresh);
                for (var start = 0; ;)
                {
                    var end = Array.IndexOf(fresh, (byte)'\n', start);
                    if (end < 0) return; // The rest of this line is still to come.
                    Take(fresh.AsSpan(start, end - start));
                    at += end + 1 - start;
                    start = end + 1;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            catch (JsonException) { failed = true; } // The map comes at the end all the same.
        }

        private void Take(ReadOnlySpan<byte> line)
        {
            if (Tops.Count == 0) { Tops = JsonSerializer.Deserialize<string[]>(line, Options) ?? []; return; }
            if (JsonSerializer.Deserialize<DiskTreeNode>(line, Options) is not { } top) return;
            top.LinkParents();
            finished.Add(top);
        }
    }
}
