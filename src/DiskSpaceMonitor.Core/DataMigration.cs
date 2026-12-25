using Microsoft.Win32;

namespace DiskSpaceMonitor;

/// <summary>Where the app keeps its files, and what happened to the old ones.</summary>
public sealed record DataLocation(string Directory, string? Message = null, Exception? Error = null);

/// <summary>
/// Data used to live beside the EXE. On the first start it is copied (never moved) to the data
/// directory. A marker written last says it is done, so an interrupted copy simply starts over.
/// </summary>
public static class DataMigration
{
    public const string MarkerName = "data-migrated.txt";
    private const string TempSuffix = ".migrating";
    private static readonly string[] Patterns = { "config.json", "history.csv", "wsl-*.json", "windows-tree-*.json" };

    /// <summary>%LOCALAPPDATA%\DiskSpaceMonitor. The variable comes first so that a test run can point elsewhere.</summary>
    public static string DefaultDirectory()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!Path.IsPathFullyQualified(local ?? "")) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local!, "DiskSpaceMonitor");
    }

    /// <summary>Directory of the EXE registered to start with Windows, or null.</summary>
    public static string? StartupDirectory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return CommandDirectory(key?.GetValue("DiskSpaceMonitor") as string);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    public static string? CommandDirectory(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        var path = command[0] == '"' ? command[1..].Split('"')[0] : command;
        return Path.IsPathFullyQualified(path) ? Path.GetDirectoryName(path) : null;
    }

    /// <summary>
    /// Returns the directory to work in: normally <paramref name="target"/>. If copying fails, that is
    /// the old directory: nothing is lost, and the next start tries again.
    /// </summary>
    public static DataLocation Run(string target, params string?[] oldDirectories)
    {
        string? source = null;
        try
        {
            var marker = Path.Combine(target, MarkerName);
            if (File.Exists(marker)) return new DataLocation(target);
            source = oldDirectories.FirstOrDefault(directory => directory is not null && !SamePath(directory, target) && DataFiles(directory).Count > 0);
            Directory.CreateDirectory(target);
            foreach (var leftover in Directory.GetFiles(target, "*" + TempSuffix)) File.Delete(leftover);
            var early = DataFiles(target);
            string? message = null;
            if (source is not null)
            {
                var files = DataFiles(source);
                if (early.Count > 0 && early.Max(File.GetLastWriteTimeUtc) > files.Max(File.GetLastWriteTimeUtc))
                    message = $"Data in {target} is newer than in {source}; nothing copied";
                else
                {
                    CopyAll(files, early, target);
                    message = $"Copied {files.Count} data files from {source}; set aside {early.Count} earlier files";
                }
            }
            File.WriteAllText(marker, $"{DateTimeOffset.UtcNow:O} {message ?? "No earlier data"}{Environment.NewLine}");
            return new DataLocation(target, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new DataLocation(source ?? target, null, ex);
        }
    }

    private static List<string> DataFiles(string directory) => Directory.Exists(directory)
        ? Patterns.SelectMany(pattern => Directory.GetFiles(directory, pattern)).ToList()
        : new List<string>();

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void CopyAll(List<string> files, List<string> early, string target)
    {
        var undo = new Stack<Action>();
        try
        {
            // The slow part that can fail (space, access) touches nothing that exists.
            foreach (var file in files)
            {
                var temp = Path.Combine(target, Path.GetFileName(file) + TempSuffix);
                undo.Push(() => File.Delete(temp));
                File.Copy(file, temp, true);
            }
            // All early files go together: metrics and requests of two versions must not mix.
            foreach (var file in early)
            {
                var aside = FreeName(Path.Combine(target, "early-" + Path.GetFileName(file)));
                File.Move(file, aside);
                undo.Push(() => File.Move(aside, file));
            }
            foreach (var file in files)
            {
                var final = Path.Combine(target, Path.GetFileName(file));
                File.Move(final + TempSuffix, final);
                undo.Push(() => File.Delete(final));
            }
        }
        catch
        {
            foreach (var action in undo)
                try { action(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>The path itself, or name-2, name-3… if it is taken.</summary>
    internal static string FreeName(string path)
    {
        var candidate = path;
        for (var i = 2; File.Exists(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}-{i}{Path.GetExtension(path)}");
        return candidate;
    }
}
