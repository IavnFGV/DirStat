using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BusySunflower;

/// <summary>What is done when a small motion costs too much: first the window is drawn without the video card, then the motion stops.</summary>
internal enum Saving { None, NoCard, Still }

/// <summary>
/// Decides by the processor time alone, whatever the reason is. Usually the thread of WPF that draws takes 5–12 % of a core for the flower,
/// but once WPF began to make its Direct3D device anew for every picture, and it was 27–73 %.
/// </summary>
internal sealed class CostJudge
{
    internal const double Much = .2, Period = 10;
    private const int Patience = 3;
    private double since = double.NaN, spentThen, seen;
    private int dear;

    internal Saving Saving { get; private set; }

    /// <param name="now">Seconds.</param>
    /// <param name="spent">Seconds of the processor that the drawing has taken since the beginning.</param>
    /// <returns>The share of a core when a new saving has begun, otherwise null.</returns>
    internal double? Look(double now, double spent)
    {
        // Nothing has moved for a while: what was spent then does not count.
        if (!(now - seen < 3)) (since, dear) = (double.NaN, 0);
        seen = now;
        if (double.IsNaN(since)) { (since, spentThen) = (now, spent); return null; }
        if (now - since < Period) return null;
        var share = (spent - spentThen) / (now - since);
        (since, spentThen) = (now, spent);
        dear = share > Much ? dear + 1 : 0; // Opening a map or a busy computer is dear once, not for half a minute.
        if (dear < Patience || Saving == Saving.Still) return null;
        (Saving, dear) = (Saving + 1, 0);
        return share;
    }
}

/// <summary>The same for the whole program: every small picture that moves reports here once a second. A saving lasts until the program ends.</summary>
internal static class DrawingCost
{
    private static CostJudge judge = new();
    private static nint[]? threads;

    internal static Saving Saving => judge.Saving;
    /// <summary>A saving has begun, and this share of a core was the reason.</summary>
    internal static event Action<Saving, double>? Saved;
    /// <summary>For the tests: seconds of the processor.</summary>
    internal static Func<double>? Pretended { get; set; }

    internal static void Look(Visual picture, double now)
    {
        if (judge.Look(now, (Pretended ?? Spent)()) is { } share) Saved?.Invoke(judge.Saving, share);
        // Every window with something that moves, also one that is opened later.
        if (judge.Saving != Saving.None && PresentationSource.FromVisual(picture) is HwndSource { CompositionTarget: { RenderMode: not RenderMode.SoftwareOnly } target }) target.RenderMode = RenderMode.SoftwareOnly;
    }

    internal static void Forget() => (judge, Pretended) = (new(), null);

    /// <summary>The time of the threads that wpfgfx has started: that is where WPF draws. 0 when they cannot be found, then nothing is ever saved.</summary>
    internal static double Spent()
    {
        if (threads is not { Length: > 0 }) threads = Find(); // It begins with the first window.
        var all = 0L;
        foreach (var thread in threads)
            if (GetThreadTimes(thread, out _, out _, out var kernel, out var user)) all += kernel + user;
        return all / 1e7;
    }

    private static nint[] Find()
    {
        using var own = Process.GetCurrentProcess();
        if (own.Modules.Cast<ProcessModule>().FirstOrDefault(one => one.ModuleName.StartsWith("wpfgfx", StringComparison.OrdinalIgnoreCase)) is not { } library) return [];
        var found = new List<nint>();
        foreach (ProcessThread one in own.Threads)
        {
            var thread = OpenThread(0x40, false, one.Id);
            if (thread == 0) continue;
            if (NtQueryInformationThread(thread, 9, out var start, nint.Size, 0) == 0 && start >= library.BaseAddress && start < library.BaseAddress + library.ModuleMemorySize) found.Add(thread);
            else CloseHandle(thread);
        }
        return [.. found]; // Kept open: they live as long as the program.
    }

    [DllImport("kernel32.dll")] private static extern nint OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint what);
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(nint thread, out long created, out long ended, out long kernel, out long user);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationThread(nint thread, int what, out nint value, int size, nint returned);
}
