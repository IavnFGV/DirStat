using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;
using BusyGarden.Wpf;

namespace BusySunflower;

/// <summary>
/// A window whose own row stands in place of the title. It is still a window of Windows: it is dragged by the empty place, snaps to the
/// edges, grows by a double click and shows the choice of places over the button that maximizes it.
/// </summary>
internal sealed class FrameButtons : StackPanel
{
    private const int HitTest = 0x84, Down = 0xA1, Up = 0xA2, Leave = 0x2A2, GrowPlace = 9;
    private const double Resize = 6;
    private readonly Window window;
    private readonly Button hide, grow, close;
    private readonly Path sign;

    /// <param name="row">The height of the row at the top, the window is dragged by it.</param>
    internal FrameButtons(Window window, double row)
    {
        this.window = window;
        Orientation = Orientation.Horizontal;
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = row - Resize, ResizeBorderThickness = new(Resize), GlassFrameThickness = new(0, 0, 0, 1), CornerRadius = new(0), UseAeroCaptionButtons = false });
        (hide, _) = Make("M0,5 H10");
        (grow, sign) = Make("");
        (close, _) = Make("M0,0 L10,10 M10,0 L0,10");
        close.SetResourceReference(StyleProperty, "FrameClose");
        hide.Click += (_, _) => window.WindowState = WindowState.Minimized;
        grow.Click += (_, _) => Grow();
        close.Click += (_, _) => window.Close();
        window.StateChanged += (_, _) => Fit();
        window.DpiChanged += (_, _) => Dispatcher.BeginInvoke(Fit);
        window.SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!.AddHook(Hook);
            Fit();
        };
        Fit();
    }

    private (Button, Path) Make(string lines)
    {
        var path = new Path { Data = Geometry.Parse(lines), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        path.SetResourceReference(StyleProperty, "Icon");
        var button = new Button { Content = path };
        button.SetResourceReference(StyleProperty, "FrameButton");
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        Children.Add(button);
        return (button, path);
    }

    internal void Reword()
    {
        foreach (var (button, words) in new[] { (hide, "frame.hide"), (grow, window.WindowState == WindowState.Maximized ? "frame.restore" : "frame.grow"), (close, "frame.close") })
        {
            button.ToolTip = Speech.Text(words);
            AutomationProperties.SetName(button, Speech.Text(words));
        }
    }

    private void Grow() => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Fit()
    {
        var whole = window.WindowState == WindowState.Maximized;
        sign.Data = Geometry.Parse(whole ? "M0,2.5 H7.5 V10 H0 Z M2.5,2.5 V0 H10 V7.5 H7.5" : "M0,0 H10 V10 H0 Z");
        // Windows makes a maximized window larger than the screen by its frame, and here the frame is a part of the picture.
        var over = 0d;
        if (whole && new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero)
        {
            var dpi = GetDpiForWindow(handle);
            over = (GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi)) * 96d / dpi;
        }
        if (window.Content is FrameworkElement content) content.Margin = new(over);
        Reword();
    }

    private IntPtr Hook(IntPtr handle, int message, IntPtr word, IntPtr place, ref bool handled)
    {
        if (message == HitTest)
        {
            var over = grow.IsVisible && Over(place);
            grow.Tag = over ? "Over" : null; // The mouse belongs to Windows there, so the button does not see it.
            if (!over) return IntPtr.Zero;
            handled = true;
            return GrowPlace;
        }
        if (message == Leave) grow.Tag = null;
        if (message is Down or Up && word == GrowPlace)
        {
            handled = true;
            if (message == Up) Grow();
        }
        return IntPtr.Zero;
    }

    private bool Over(IntPtr place)
    {
        var both = place.ToInt64();
        var at = grow.PointFromScreen(new((short)(both & 0xFFFF), (short)(both >> 16 & 0xFFFF)));
        return at.X >= 0 && at.X < grow.ActualWidth && at.Y >= (window.WindowState == WindowState.Maximized ? 0 : Resize) && at.Y < grow.ActualHeight;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
