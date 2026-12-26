using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>Settings, the journal, the history and the maps. The folder has its name from before the program was called Busy Sunflower.</summary>
internal static class AppFolder
{
    internal static string Path { get; set; } = DataMigration.DefaultDirectory(); // By LOCALAPPDATA: the test of the installer gives its own folder.

    internal static string Of(string name) => System.IO.Path.Combine(Path, name);
}
