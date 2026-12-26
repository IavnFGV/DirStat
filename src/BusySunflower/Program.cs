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
        // Before the common watch: that one may start another copy.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => services.Run.Exit("crash");
        Crash.Watch(services.Journal, demo || rescue ? null : Crash.Restart);
        if (rescue)
        {
            services.Run.Start("rescue", "crash");
            var ended = services.Rescue();
            services.Run.Exit("person");
            return ended;
        }

        // One program near the clock for one folder of data. A second start shows the window of the first.
        var copy = (demo ? ".Demo" : "") + AppFolder.Mark;
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BusySunflower.Show" + copy, out var first);
        if (!first) { show.Set(); return 0; }
        // The installer asks for this before it replaces the files.
        using var leave = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\BusySunflower.Exit.{Environment.ProcessId}");
        var updated = arguments.Contains("--updated");
        services.Run.Start(demo ? "demo" : updated ? "updated" : "usual", updated ? "update" : arguments.Contains(StartupRegistration.Argument) ? "windows" : "person");
        var app = new App(services, demo, updated);
        var shown = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(app.ShowMap), null, Timeout.Infinite, false);
        var left = ThreadPool.RegisterWaitForSingleObject(leave, (_, _) => app.Dispatcher.BeginInvoke(() => app.End("installer")), null, Timeout.Infinite, true);
        try
        {
            var code = app.Run();
            services.Run.Exit("unknown"); // Only when nobody has told the reason.
            return code;
        }
        finally { shown.Unregister(null); left.Unregister(null); }
    }
}
