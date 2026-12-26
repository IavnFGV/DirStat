using System.IO;
using DiskSpaceMonitor;
using Microsoft.Win32;

namespace BusySunflower;

/// <summary>Start together with Windows: a line in HKCU, under the name the program had before.</summary>
internal static class StartupRegistration
{
    /// <summary>Tells the journal that Windows has started the program, not the user.</summary>
    internal const string Argument = "--with-windows";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DiskSpaceMonitor";

    internal static bool IsEnabled()
    {
        try
        {
            return Line() is { } line && (line.Equals(Command, StringComparison.OrdinalIgnoreCase) || line.Equals(Exe, StringComparison.OrdinalIgnoreCase)); // The first build wrote no argument.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    internal static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
            else key.DeleteValue(ValueName, false);
            return IsEnabled() == enabled;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The earlier program started with Windows: now this one does. A line of the first build gets its argument.</summary>
    internal static void TakeOver()
    {
        if (DataMigration.StartupDirectory() != null && !string.Equals(Line(), Command, StringComparison.OrdinalIgnoreCase)) SetEnabled(true);
    }

    private static string? Line()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(ValueName) as string;
    }

    private static string Exe => $"\"{Environment.ProcessPath}\"";
    private static string Command => $"{Exe} {Argument}";
}
