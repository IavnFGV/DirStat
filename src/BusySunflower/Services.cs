using System.IO;
using System.Text.Json;
using BusyGarden.Support;
using BusyGarden.Wpf;
using BusyGarden.Wpf.Pages;

namespace BusySunflower;

/// <summary>Updates, the journal and messages to the developer. Made before anything else, so that a failure has where to be written.</summary>
internal sealed class Services : IDisposable
{
    internal const string InstallId = "{0B6E4D1A-7C35-4F92-A8E4-51D9C27F3B60}";
    private readonly UpdateSchedule schedule;

    internal AppInfo App { get; }
    internal Journal Journal { get; }
    internal UpdateChecker Checker { get; }
    internal UpdateDownload Download { get; }
    internal UpdateInstall Install { get; }
    internal Feedback Feedback { get; }

    /// <summary>Whether the program may look for a new version by itself.</summary>
    internal Func<bool> Daily { get; set; } = () => true;

    /// <summary>It has become known whether there is a new version.</summary>
    internal event Action? Checked;

    /// <summary>The program has asked by itself, so the page does not know the answer yet.</summary>
    internal event Action? Found;

    internal Services(bool demo)
    {
        var folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        App = AppInfo.From(typeof(Services).Assembly, "busy-sunflower", "IavnFGV/DirStat", "BusySunflower", AppFolder.Path, InstallId) with
        {
            ReportSettings = Path.Combine(folder, "report-hub.json"),
            InstallRoot = Path.GetDirectoryName(folder) ?? folder,
            ExeName = "BusySunflower.exe",
        };
        Journal = new Journal(App);
        Checker = new UpdateChecker(App);
        schedule = new UpdateSchedule(Checker, () => Daily());
        schedule.Checked += Find;
        Download = new UpdateDownload(App, Journal);
        Install = new UpdateInstall(App, Journal, demo);
        Feedback = new Feedback(App, Journal);
    }

    internal bool HasUpdate => Checker.State == UpdateState.Available;

    internal UpdateSource Source => new(App, Checker) { Download = Download, Install = Install };

    /// <summary>After the start and then once a day, without words if there is no network.</summary>
    internal void Start()
    {
        if (App.Version.Released) schedule.Start();
    }

    internal void Find()
    {
        Found?.Invoke();
        Told();
    }

    internal void Told() => Checked?.Invoke();

    /// <summary>After a failure: only the way to a new version and to the developer.</summary>
    internal int Rescue()
    {
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        Speech.Load(typeof(Services).Assembly);
        Theme.Attach(app, "sunflower");
        return app.Run(new RescueWindow(Phrases.Name, Source, Feedback, Speech.Text("feedback.journal")));
    }

    public void Dispose() => schedule.Dispose();

    /// <param name="problem">A word of the program, never a text from outside: that one may hold a path or a name.</param>
    /// <param name="more">Numbers and choices, never names of files, folders or disks.</param>
    internal void Log(string operation, string? problem = null, params (string Name, object Value)[] more) => Journal.Add(new JournalEvent(Guid.NewGuid().ToString(), problem == null ? "succeeded" : "failed",
        operation, problem == null ? null : new EventError(problem, null, null), Attributes: more.Length == 0 ? null : more.ToDictionary(one => one.Name, one => JsonSerializer.SerializeToElement(one.Value))));

    internal void Log(string operation, Exception error) => Journal.Add(new JournalEvent(Guid.NewGuid().ToString(), "failed", operation, Crash.Describe(error)));
}
