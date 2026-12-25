using System.Globalization;
using System.Text;

namespace DiskSpaceMonitor;

/// <summary>
/// Usage history: everything within the retention period stays in the CSV file,
/// only the last minutes needed for the growth rate stay in memory.
/// </summary>
public sealed class HistoryStore
{
    private const string Header = "timestamp,name,used_gib";
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(30);
    private readonly string path;
    private readonly Dictionary<string, List<UsageSample>> samples = new(StringComparer.OrdinalIgnoreCase);
    private readonly int retentionDays;
    private readonly AppLogger? logger;
    private DateTimeOffset lastWrite;
    private DateTimeOffset lastPrune;

    public HistoryStore(string path, int retentionDays, AppLogger? logger = null)
    {
        this.path = path;
        this.retentionDays = retentionDays;
        this.logger = logger;
        var now = lastPrune = DateTimeOffset.UtcNow;
        if (!File.Exists(path)) return;
        try
        {
            var expired = false;
            var cutoff = now.AddDays(-retentionDays);
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                if (!TryParse(line, out var name, out var sample)) continue;
                if (sample.Timestamp < cutoff) { expired = true; continue; }
                // A time from the future (the clock was wrong once) must not hold back new records.
                if (sample.Timestamp > now) continue;
                if (sample.Timestamp > lastWrite) lastWrite = sample.Timestamp;
                if (sample.Timestamp >= now - Recent) Add(name, sample);
            }
            foreach (var list in samples.Values) list.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            if (expired) Prune(now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger?.Error("History could not be read", ex); }
    }

    /// <summary>Samples held in memory, for tests and diagnostics.</summary>
    public int CachedSamples => samples.Values.Sum(list => list.Count);

    private static bool TryParse(string line, out string name, out UsageSample sample)
    {
        name = ""; sample = null!;
        var fields = line.Split(',');
        if (fields.Length != 3 || !DateTimeOffset.TryParse(fields[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp) ||
            !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var used)) return false;
        name = fields[1];
        sample = new UsageSample(timestamp, used);
        return true;
    }

    private void Add(string name, UsageSample sample)
    {
        if (!samples.TryGetValue(name, out var list)) samples[name] = list = new();
        list.Add(sample);
    }

    public IReadOnlyList<UsageSample> GetRecent(string name, DateTimeOffset now) =>
        samples.TryGetValue(name, out var list)
            ? list.Where(s => s.Timestamp >= now - Recent && s.Timestamp <= now).ToList()
            : Array.Empty<UsageSample>();

    public void Record(IReadOnlyDictionary<string, double> current, DateTimeOffset now)
    {
        // If the clock was moved back, lastWrite is in the future: write instead of waiting for it.
        if (now >= lastWrite && now - lastWrite < WriteInterval) return;
        lastWrite = now;
        foreach (var pair in current) Add(pair.Key, new UsageSample(now, pair.Value));
        foreach (var list in samples.Values) list.RemoveAll(s => s.Timestamp < now - Recent || s.Timestamp > now);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) File.WriteAllText(path, Header + "\n", Encoding.UTF8);
        File.AppendAllLines(path, current.Select(pair => $"{now:O},{pair.Key},{pair.Value.ToString("R", CultureInfo.InvariantCulture)}"), Encoding.UTF8);
        if (now.UtcDateTime.Date > lastPrune.UtcDateTime.Date) { lastPrune = now; Prune(now); }
    }

    /// <summary>Drops expired lines by copying the file line by line; memory use does not depend on its size.</summary>
    private void Prune(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-retentionDays);
        var temp = path + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temp, false, Encoding.UTF8))
            {
                writer.WriteLine(Header);
                foreach (var line in File.ReadLines(path).Skip(1))
                    if (TryParse(line, out _, out var sample) && sample.Timestamp >= cutoff) writer.WriteLine(line);
            }
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Old lines are harmless; the next day or the next start tries again.
            logger?.Error("Old history lines were not removed", ex);
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
