using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>Where the program works, for the journal: Windows, its screens and WSL. No paths and no names.</summary>
internal static class Place
{
    private const double LittleGiB = 1;

    /// <summary>Asks wsl.exe, so not for the thread of the windows.</summary>
    internal static async Task<(string, object)[]> LookAsync(bool dark, bool demo) =>
    [
        ("windows", Environment.OSVersion.Version.ToString()),
        ("language", CultureInfo.InstalledUICulture.Name),
        ("screens", Screens()),
        ("dark", dark),
        ("contrast", System.Windows.SystemParameters.HighContrast),
        ("cores", Environment.ProcessorCount),
        ("little_space", LittleSpace()),
        ("wsl", demo ? "made up" : await WslCommands.VersionAsync()),
    ];

    /// <summary>"2560x1440@150 1920x1080@100": the size in pixels and the scale, the main screen first.</summary>
    internal static string Screens()
    {
        var found = new List<(bool Main, string Text)>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new Info { Size = Marshal.SizeOf<Info>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                if (GetDpiForMonitor(monitor, 0, out var dpi, out _) != 0) dpi = 96;
                found.Add(((info.Flags & 1) != 0, $"{info.Right - info.Left}x{info.Bottom - info.Top}@{dpi * 100 / 96}"));
            }
            return true;
        }, 0);
        return string.Join(' ', found.OrderByDescending(one => one.Main).Take(8).Select(one => one.Text));
    }

    private static object LittleSpace()
    {
        try { return new DriveInfo(Path.GetPathRoot(AppFolder.Path)!).AvailableFreeSpace < LittleGiB * (1L << 30); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return "unknown"; }
    }

    private delegate bool Each(nint monitor, nint context, nint area, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        internal int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint context, nint area, Each each, nint data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref Info info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
}
