using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskSpaceMonitor;

public sealed class MonitorConfig
{
    public List<string> Drives { get; set; } = new();
    public string WslDistribution { get; set; } = "auto";
    public bool WslEnabled { get; set; } = true;
    public int WslAgentIntervalSeconds { get; set; } = 5;
    public double WarningFreeGiB { get; set; } = 30;
    public double CriticalFreeGiB { get; set; } = 15;
    public double EmergencyFreeGiB { get; set; } = 8;
    public double RapidGrowthGiBPerMinute { get; set; } = 1;
    public int AlertCooldownMinutes { get; set; } = 10;
    public int HistoryRetentionDays { get; set; } = 30;

    private static MonitorConfig CreateDefault() => new()
    {
        Drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList()
    };

    /// <summary>
    /// Never throws because of the file. A broken one is kept as config.broken.json and replaced with
    /// defaults, so the problem is reported once; one that cannot be read at all is left alone.
    /// </summary>
    public static MonitorConfig Load(string path, out Phrase? problem)
    {
        problem = null;
        if (!File.Exists(path)) return SaveDefault(path);
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            problem = new("config.broken");
            try
            {
                var broken = DataMigration.FreeName(Path.Combine(Path.GetDirectoryName(path)!, "config.broken.json"));
                File.Move(path, broken);
                problem = new("config.broken-kept", Path.GetFileName(broken));
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                return CreateDefault(); // Not saved: that would overwrite the only copy.
            }
            return SaveDefault(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = new("config.unread");
            return CreateDefault();
        }
    }

    private static MonitorConfig SaveDefault(string path)
    {
        var config = CreateDefault();
        config.Save(path); // The defaults work without a file too.
        return config;
    }

    /// <returns>False when the disk did not take it.</returns>
    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, JsonOptions.Pretty));
            File.Move(path + ".new", path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The limits of the first start; the disks and the rest stay.</summary>
    public void ResetChoices()
    {
        var fresh = new MonitorConfig();
        (WarningFreeGiB, CriticalFreeGiB, EmergencyFreeGiB, WslEnabled) = (fresh.WarningFreeGiB, fresh.CriticalFreeGiB, fresh.EmergencyFreeGiB, fresh.WslEnabled);
    }

    private static MonitorConfig Parse(string json)
    {
        var loaded = JsonSerializer.Deserialize<MonitorConfig>(json, JsonOptions.Default) ?? throw new InvalidDataException("Empty");
        if (loaded.Drives is null || loaded.Drives.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(loaded.WslDistribution) ||
            loaded.WslAgentIntervalSeconds < 2 || loaded.HistoryRetentionDays is < 1 or > 36500 || loaded.AlertCooldownMinutes < 0 ||
            loaded.EmergencyFreeGiB < 0 || loaded.CriticalFreeGiB < loaded.EmergencyFreeGiB || loaded.WarningFreeGiB < loaded.CriticalFreeGiB || loaded.RapidGrowthGiBPerMinute < 0)
            throw new InvalidDataException("Out of range");
        if (loaded.Drives.Count == 0) loaded.Drives = CreateDefault().Drives; // A file without the list means every disk.
        return loaded;
    }
}

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Default = new() { PropertyNameCaseInsensitive = true };
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
}

public enum DangerLevel { Normal, Warning, Critical, Emergency }

public sealed record UsageSample(DateTimeOffset Timestamp, double UsedGiB);

public sealed record Trend(double DeltaGiB, double GrowthGiBPerMinute, TimeSpan? Eta);

public static class Metrics
{
    public static DangerLevel Level(double freeGiB, MonitorConfig config) =>
        freeGiB < config.EmergencyFreeGiB ? DangerLevel.Emergency :
        freeGiB < config.CriticalFreeGiB ? DangerLevel.Critical :
        freeGiB < config.WarningFreeGiB ? DangerLevel.Warning : DangerLevel.Normal;

    public static double EffectiveWslFree(double availableGiB, double? hostFreeGiB) =>
        hostFreeGiB is >= 0 ? Math.Min(availableGiB, hostFreeGiB.Value) : availableGiB;

    public static Trend CalculateTrend(IReadOnlyList<UsageSample> samples, double freeGiB, DateTimeOffset now)
    {
        var recent = samples.Where(s => s.Timestamp >= now.AddMinutes(-5) && s.Timestamp <= now).OrderBy(s => s.Timestamp).ToList();
        if (recent.Count < 2) return new Trend(0, 0, null);
        var minutes = (recent[^1].Timestamp - recent[0].Timestamp).TotalMinutes;
        if (minutes <= 0) return new Trend(0, 0, null);
        var delta = recent[^1].UsedGiB - recent[0].UsedGiB;
        var rate = Math.Max(0, delta / minutes);
        return new Trend(delta, rate, rate > 0 && freeGiB > 0 ? TimeSpan.FromMinutes(freeGiB / rate) : null);
    }
}

public sealed class WslSnapshot
{
    public int SchemaVersion { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public string Hostname { get; set; } = "";
    /// <summary>The version of Python the agent works with.</summary>
    public string? Python { get; set; }
    public double TotalGiB { get; set; }
    public double UsedGiB { get; set; }
    public double AvailableGiB { get; set; }
    public double FreeGiB { get; set; }
    public double ReservedGiB { get; set; }
    public double UsedPercent { get; set; }
    public WriterInfo? TopWriter { get; set; }
    public double TotalWriteBytesPerSecond { get; set; }
    public List<WriterInfo> Processes { get; set; } = new();
    public List<DirectoryInfoResult> Directories { get; set; } = new();
    public DateTimeOffset? DirectoryAnalysisTimestamp { get; set; }
    public TreeScanStatus? TreeScan { get; set; }

    public static WslSnapshot Parse(string json)
    {
        var result = JsonSerializer.Deserialize<WslSnapshot>(json, JsonOptions.Default) ?? throw new InvalidDataException("Empty answer of the agent");
        if (result.SchemaVersion != 1 || result.Timestamp == default || result.TotalGiB < 0 || result.UsedGiB < 0 || result.AvailableGiB < 0 || result.FreeGiB < 0)
            throw new InvalidDataException("Unknown schema or wrong numbers");
        return result;
    }
}

public sealed class WriterInfo
{
    public int Pid { get; set; }
    public string Command { get; set; } = "";
    public double WriteBytesPerSecond { get; set; }
}

public sealed class DirectoryInfoResult
{
    public string Path { get; set; } = "";
    public double SizeGiB { get; set; }
    public string? Error { get; set; }
}
