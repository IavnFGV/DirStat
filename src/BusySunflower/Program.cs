using System.Windows.Threading;
using BusyGarden.Support;
using DiskSpaceMonitor;

namespace BusySunflower;

internal static class Program
{
    [STAThread]
    public static int Main(string[] arguments)
    {
        // The map has started this one with the rights of the administrator: read a disk, write the file and leave.
        if (arguments.Length > 0 && arguments[0] == WindowsTreeScanner.ScanArgument) return WindowsTreeScanner.RunCommandLine(arguments);
        var demo = arguments.Contains("--demo");
        if (demo) AppFolder.Path = AppFolder.Of("demo");
        // Answers come back to this thread from the very beginning, not only when the message loop runs.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (arguments is ["--shot", var folder, ..]) return Pictures.Make(folder);

        using var services = new Services(demo);
        var rescue = arguments.Contains(Crash.Argument);
        Crash.Watch(services.Journal, demo || rescue ? null : Crash.Restart);
        if (rescue) return services.Rescue();

        // One program near the clock for one folder of data. A second start shows the window of the first.
        var copy = demo ? ".Demo" : "";
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BusySunflower.Show" + copy, out var first);
        if (!first) { show.Set(); return 0; }
        // The installer asks for this before it replaces the files.
        using var leave = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\BusySunflower.Exit.{Environment.ProcessId}");
        var app = new App(services, demo, arguments.Contains("--updated"));
        var shown = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(app.ShowMap), null, Timeout.Infinite, false);
        var left = ThreadPool.RegisterWaitForSingleObject(leave, (_, _) => app.Dispatcher.BeginInvoke(app.End), null, Timeout.Infinite, true);
        try { return app.Run(); }
        finally { shown.Unregister(null); left.Unregister(null); }
    }
}
