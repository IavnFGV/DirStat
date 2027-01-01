using System.IO;
using System.Text.Json;

namespace BusySunflower;

/// <summary>The choices of the user.</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public string? Pair { get; set; }
    public string Language { get; set; } = "System";
    public bool Animation { get; set; } = true;

    /// <summary>Look for a new version once a day.</summary>
    public bool CheckUpdates { get; set; } = true;

    /// <summary>The map opens over the whole screen, as it was left.</summary>
    public bool MapMaximized { get; set; }

    /// <summary>Left, top, width and height of that window when it is not over the whole screen.</summary>
    public double[]? MapPlace { get; set; }

    /// <summary>For how many minutes the changes are shown: one of <see cref="Spans"/>.</summary>
    public int ChangesMinutes { get; set; } = 30;

    internal static readonly int[] Spans = [10, 30, 60, 180];

    internal int Span => Spans.Contains(ChangesMinutes) ? ChangesMinutes : 30;

    /// <summary>The disk that was open last.</summary>
    public string? Disk { get; set; }

    /// <summary>Tell near the clock when space is running out.</summary>
    public bool Hints { get; set; } = true;

    /// <summary>For the journal: how the file was found, "read", "new" or "broken".</summary>
    internal string Found { get; private set; } = "new";

    /// <summary>Something has been chosen.</summary>
    internal Action? Saved { get; set; }

    /// <summary>False before the very first start.</summary>
    internal static bool Exist => File.Exists(AppFolder.Of("settings.json"));

    /// <summary>A file that cannot be understood is put aside, or the next Save would wipe it.</summary>
    public static AppSettings Load()
    {
        var file = AppFolder.Of("settings.json");
        try
        {
            if (!Exist) return new();
            try
            {
                var read = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) ?? throw new JsonException();
                read.Found = "read";
                return read;
            }
            catch (JsonException) { File.Move(file, AppFolder.Of("settings.broken.json"), overwrite: true); }
            return new() { Found = "broken" };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new() { Found = "broken" }; }
    }

    /// <returns>False when the disk did not take it: the choice lasts until the program ends.</returns>
    public bool Save()
    {
        try
        {
            Saved?.Invoke();
            Directory.CreateDirectory(AppFolder.Path);
            var file = AppFolder.Of("settings.json");
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(file + ".new", file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static T Choice<T>(string? name) where T : struct, Enum => Enum.TryParse<T>(name, out var value) && Enum.IsDefined(value) ? value : default;
}
