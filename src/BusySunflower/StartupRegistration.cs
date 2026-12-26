using System.IO;
using DiskSpaceMonitor;
using Microsoft.Win32;

namespace BusySunflower;

/// <summary>Start together with Windows: a line in HKCU, under the name the program had before.</summary>
internal static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DiskSpaceMonitor";

    internal static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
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

    /// <summary>The earlier program started with Windows: now this one does.</summary>
    internal static void TakeOver()
    {
        if (DataMigration.StartupDirectory() != null && !IsEnabled()) SetEnabled(true);
    }

    private static string Command => $"\"{Environment.ProcessPath}\"";
}
