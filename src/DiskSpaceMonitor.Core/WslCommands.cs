using System.Diagnostics;
using System.Text;

namespace DiskSpaceMonitor;

/// <summary>The calls to wsl.exe the agent manager needs; tests replace them.</summary>
public interface IWslCommands
{
    /// <summary>Turns "auto" into a distribution name. Does not wake WSL.</summary>
    Task<string> ResolveAsync(string configured);
    /// <summary>Names of the running distributions. Does not wake WSL.</summary>
    Task<IReadOnlyList<string>> RunningAsync();
    /// <summary>Converts a Windows path. WAKES the distribution.</summary>
    Task<string> ToLinuxPathAsync(string distribution, string windowsPath);
    /// <summary>Starts a program with stdin redirected. WAKES the distribution.</summary>
    Process Start(string distribution, IEnumerable<string> command);
}

/// <summary>What is wrong with WSL. The user gets the phrase; the words of wsl.exe itself are only for the local log.</summary>
public sealed class WslTrouble(string key, string? detail = null) : Exception(detail is null ? key : $"{key}: {detail}")
{
    public string Key => key;

    public static Phrase Of(Exception error) => new(error switch
    {
        WslTrouble known => known.Key,
        TimeoutException => "wsl.silent",
        System.ComponentModel.Win32Exception => "wsl.none", // There is no wsl.exe.
        _ => "wsl.unavailable",
    });
}

public sealed class WslCommands : IWslCommands
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>To repeat a failure another program may answer instead, for example slowly: tests/fake-wsl.cmd.</summary>
    private static string Exe => Environment.GetEnvironmentVariable("BUSY_SUNFLOWER_WSL") is { Length: > 0 } other ? other : "wsl.exe";

    /// <summary>"2.6.1.0", "old" for one that does not tell, or "none". Does not wake WSL.</summary>
    public static async Task<string> VersionAsync()
    {
        try
        {
            var (code, output, _) = await RunAsync("--version");
            var version = System.Text.RegularExpressions.Regex.Match(string.Join('\n', WslDiscovery.ParseList(output)), @"\d+(\.\d+){2,3}");
            return code == 0 && version.Success ? version.Value : "old";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException or IOException or InvalidOperationException or WslTrouble) { return ex is TimeoutException ? "silent" : "none"; }
    }

    public async Task<string> ResolveAsync(string configured)
    {
        if (!string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase)) return configured;
        var (code, output, _) = await RunAsync("--list", "--quiet");
        if (code != 0) throw new WslTrouble("wsl.no-list");
        return WslDiscovery.Choose(WslDiscovery.ParseList(output));
    }

    // The exit code is ignored: with nothing running wsl.exe may print a sentence and fail.
    // Neither looks like a distribution name, so the answer is still "not running".
    public async Task<IReadOnlyList<string>> RunningAsync() =>
        WslDiscovery.ParseList((await RunAsync("--list", "--running", "--quiet")).Output);

    public async Task<string> ToLinuxPathAsync(string distribution, string windowsPath)
    {
        // --exec: no shell in between, so spaces, brackets and $ in a user folder name stay as they are.
        var (code, output, error) = await RunAsync("-d", distribution, "--exec", "wslpath", "-a", "-u", WslDiscovery.NormalizeWindowsPath(windowsPath));
        // Linux programs answer in UTF-8 whatever the Windows code page is.
        var value = Encoding.UTF8.GetString(output).Trim();
        if (code != 0 || value.Length == 0) throw new WslTrouble("wsl.no-path", string.Join(' ', WslDiscovery.ParseList(error)));
        return value;
    }

    public Process Start(string distribution, IEnumerable<string> command)
    {
        var info = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var argument in new[] { "-d", distribution, "--exec" }.Concat(command)) info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    private static async Task<(int Code, byte[] Output, byte[] Error)> RunAsync(params string[] arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(Exe, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        process.Start();
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token),
                process.StandardError.BaseStream.CopyToAsync(error, timeout.Token), process.WaitForExitAsync(timeout.Token));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            throw new TimeoutException("wsl.exe");
        }
        return (process.ExitCode, output.ToArray(), error.ToArray());
    }
}

public static class WslDiscovery
{
    public static string NormalizeWindowsPath(string path) => Path.GetFullPath(path).Replace('\\', '/');

    public static IReadOnlyList<string> ParseList(byte[] output)
    {
        var isUtf16 = output.Length >= 2 && (output[0] == 0xff && output[1] == 0xfe ||
            output.Where((_, index) => index % 2 == 1).Count(value => value == 0) > output.Length / 6);
        var text = isUtf16 ? Encoding.Unicode.GetString(output) : Encoding.UTF8.GetString(output);
        return text.TrimStart('\ufeff').Split(new[] { '\r', '\n', '\0' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static string Choose(IReadOnlyList<string> names)
    {
        var selected = names.FirstOrDefault(name => !name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase));
        return selected ?? throw new WslTrouble("wsl.none");
    }
}
