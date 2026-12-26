using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>Settings, the journal, the history and the maps. The folder has its name from before the program was called Busy Sunflower.</summary>
internal static class AppFolder
{
    internal static string Path { get; set; } = DataMigration.DefaultDirectory(); // By LOCALAPPDATA: the test of the installer gives its own folder.

    /// <summary>The folder of a usual start: its journal goes into a report from the made-up disks too.</summary>
    internal static string Usual { get; set; } = Path;

    /// <summary>Another folder for each trial (LOCALAPPDATA): such a copy works beside the installed one. Empty for the usual folder.</summary>
    internal static string Mark => string.Equals(Usual, System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskSpaceMonitor"), StringComparison.OrdinalIgnoreCase) ? ""
        : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Usual.ToUpperInvariant())))[..16];

    internal static string Of(string name) => System.IO.Path.Combine(Path, name);
}
