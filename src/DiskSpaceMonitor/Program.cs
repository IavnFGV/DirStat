using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DiskSpaceMonitor;

internal static class AppInfo
{
    private static readonly Version AssemblyVersion = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);

    /// <summary>"1.1.0 (сборка 7)"; local builds without a build number show "1.1.0 (локальная сборка)".</summary>
    public static string Version { get; } = AssemblyVersion.Revision > 0
        ? $"{AssemblyVersion.ToString(3)} (сборка {AssemblyVersion.Revision})"
        : $"{AssemblyVersion.ToString(3)} (локальная сборка)";
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated helper launched through UAC by the disk map: scan, write the file, exit.
        // Runs before the single-instance check because the tray app is already running.
        if (args.Length > 0 && args[0] == WindowsTreeScanner.ScanArgument) return WindowsTreeScanner.RunCommandLine(args);
        Run();
        return 0;
    }

    private static void Run()
    {
        using var mutex = new Mutex(true, @"Local\DiskSpaceMonitor.SingleInstance", out var first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        var location = DataMigration.Run(DataMigration.DefaultDirectory(), AppContext.BaseDirectory, DataMigration.StartupDirectory());
        var logger = new AppLogger(Path.Combine(location.Directory, "monitor.log"));
        if (location.Message is not null) logger.Info("Data migration: " + location.Message);
        if (location.Error is not null) logger.Error("Data migration failed; using " + location.Directory, location.Error);
        try { Application.Run(new MonitorContext(location, logger)); }
        catch (Exception ex)
        {
            logger.Error("Application startup failed", ex);
            MessageBox.Show($"Не удалось запустить Disk Space Monitor: {ex.Message}\nПроверьте права записи в {location.Directory}.",
                "Disk Space Monitor", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class MonitorContext : ApplicationContext
{
    private readonly string dataDirectory;
    private readonly AppLogger logger;
    private readonly NotifyIcon tray;
    private readonly System.Windows.Forms.Timer timer;
    private readonly WslAgentManager? agent;
    private readonly SpaceMonitor monitor;
    private readonly MonitorConfig config;
    private readonly Dictionary<Color, Icon> icons = new();
    private readonly StatusForm statusForm = new();
    private DiskMapForm? mapForm;
    private WslMapSource? wslMapSource;
    private readonly ToolStripMenuItem startupItem;
    private readonly ToolStripMenuItem analysisItem;
    private bool blink;

    public MonitorContext(DataLocation location, AppLogger logger)
    {
        this.logger = logger;
        dataDirectory = location.Directory;
        var configPath = Path.Combine(dataDirectory, "config.json");
        config = MonitorConfig.Load(configPath, out var configProblem);
        logger.Info($"Application starting; data={dataDirectory}; drives={string.Join('|', config.Drives)}; WSL={config.WslEnabled}; distribution={config.WslDistribution}; interval={config.WslAgentIntervalSeconds}s");
        if (config.WslEnabled) agent = new WslAgentManager(config.WslDistribution, Path.Combine(AppContext.BaseDirectory, "wsl", "agent.py"), dataDirectory, config.WslAgentIntervalSeconds, logger);
        monitor = new SpaceMonitor(config, new HistoryStore(Path.Combine(dataDirectory, "history.csv"), config.HistoryRetentionDays, logger), agent, logger);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Показать состояние", null, (_, _) => ShowStatus());
        menu.Items.Add("Обновить сейчас", null, (_, _) => Refresh(true));
        menu.Items.Add("Запустить / перезапустить агент WSL", null, async (_, _) => { if (agent is not null) await agent.RestartAsync(); Refresh(true); });
        analysisItem = new ToolStripMenuItem("Анализировать каталоги WSL", null, (_, _) => RequestAnalysis());
        analysisItem.Enabled = agent is not null;
        menu.Items.Add(analysisItem);
        menu.Items.Add("Карта диска (WSL и Windows)…", null, (_, _) => ShowMap());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Открыть конфигурацию", null, (_, _) => Open(configPath));
        menu.Items.Add("Открыть каталог данных", null, (_, _) => Open(dataDirectory));
        startupItem = new ToolStripMenuItem("Автозапуск с Windows", null, (_, _) => ToggleStartup()) { Checked = IsStartupEnabled(), CheckOnClick = false };
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "Disk Space Monitor", Icon = IconFor(Color.LimeGreen) };
        tray.DoubleClick += (_, _) => ShowStatus();
        timer = new System.Windows.Forms.Timer { Interval = 5000 };
        timer.Tick += (_, _) => Refresh(false);
        timer.Start();
        Refresh(true);
        if (configProblem is not null)
        {
            logger.Error(configProblem);
            ShowWarning(configProblem);
        }
        if (location.Error is not null) ShowWarning($"Не удалось перенести данные в новую папку: {location.Error.Message} Работаю с папкой {dataDirectory}, при следующем запуске попробую снова.");
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Не удалось открыть", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("DiskSpaceMonitor") is string value && value.Contains(Environment.ProcessPath ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (IsStartupEnabled()) key.DeleteValue("DiskSpaceMonitor", false);
        else key.SetValue("DiskSpaceMonitor", $"\"{Environment.ProcessPath}\"");
        startupItem.Checked = IsStartupEnabled();
    }

    private void RequestAnalysis()
    {
        try { monitor.AnalyzeDirectories(DateTimeOffset.UtcNow); UpdateAnalysisItem(); }
        catch (Exception ex) { logger.Error("Could not request WSL directory analysis", ex); MessageBox.Show(ex.Message, "Ошибка анализа", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void UpdateAnalysisItem() => analysisItem.Enabled = monitor.CanAnalyze(DateTimeOffset.UtcNow);

    private void Refresh(bool force)
    {
        var state = monitor.Poll(DateTimeOffset.UtcNow);
        UpdateTray(state);
        foreach (var alert in state.Alerts) ShowWarning(alert);
        if (statusForm.Visible) UpdateStatusForm();
        if (force && statusForm.Visible) statusForm.Activate();
        wslMapSource?.Update(state.Wsl?.TreeScan, state.Wsl?.UsedGiB ?? 0);
        UpdateAnalysisItem();
    }

    private void ShowWarning(string message) => tray.ShowBalloonTip(5000, "Disk Space Monitor", message, ToolTipIcon.Warning);

    private void UpdateTray(MonitorState state)
    {
        blink = !blink;
        var color = state.Level switch
        {
            DangerLevel.Emergency => blink ? Color.Red : Color.White,
            DangerLevel.Critical => Color.Red,
            DangerLevel.Warning => Color.Gold,
            _ => Color.LimeGreen
        };
        var icon = IconFor(color);
        if (!ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;
        var freeText = state.MinFreeGiB is { } free ? $"{free:F1} GiB" : "нет данных";
        var text = state.Error is null ? $"Мин. остаток: {freeText}; WSL: {state.WslStatus}" : "Ошибка обновления: " + state.Error;
        tray.Text = text[..Math.Min(63, text.Length)];
    }

    private static Icon MakeIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 3, 3, 26, 26);
        g.DrawEllipse(Pens.Black, 3, 3, 26, 26);
        var handle = bitmap.GetHicon();
        using var source = Icon.FromHandle(handle);
        var result = (Icon)source.Clone();
        DestroyIcon(handle);
        return result;
    }

    private Icon IconFor(Color color)
    {
        if (!icons.TryGetValue(color, out var icon)) icons[color] = icon = MakeIcon(color);
        return icon;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    private void UpdateStatusForm()
    {
        var state = monitor.State;
        statusForm.UpdateData(state.Drives, state.Wsl, state.WslStatus, config, state.WslTrend, state.Vhdx);
    }

    private void ShowStatus()
    {
        UpdateStatusForm();
        statusForm.Show();
        statusForm.WindowState = FormWindowState.Normal;
        statusForm.Activate();
    }

    private void ShowMap()
    {
        if (mapForm is null)
        {
            var sources = new List<MapSource>();
            if (agent is not null) sources.Add(wslMapSource = new WslMapSource(agent, logger));
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                sources.Add(new WindowsMapSource(drive.Name, dataDirectory, logger));
            mapForm = new DiskMapForm(sources);
        }
        wslMapSource?.Update(monitor.State.Wsl?.TreeScan, monitor.State.Wsl?.UsedGiB ?? 0);
        mapForm.Show();
        if (mapForm.WindowState == FormWindowState.Minimized) mapForm.WindowState = FormWindowState.Normal;
        mapForm.Activate();
    }

    protected override void ExitThreadCore()
    {
        logger.Info("Application exiting");
        timer.Stop(); timer.Dispose();
        agent?.Dispose();
        tray.Visible = false; tray.Dispose();
        foreach (var icon in icons.Values) icon.Dispose();
        statusForm.Dispose();
        mapForm?.Dispose();
        base.ExitThreadCore();
    }
}
