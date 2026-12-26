using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BusySunflower;

/// <summary>
/// Shows a window with its picture already in it. WPF draws in another thread, so Windows shows the window sooner than its first picture; of a hidden window
/// it may have thrown the picture away, and WPF draws only what has changed. An empty window would be seen for some 50 ms.
/// So the window is shown beyond the edge of the screens and comes to its place when Windows has the picture. tests/first_frame.py looks at that.
/// </summary>
internal static class FirstFrame
{
    private const int Patience = 1000, Points = 64;
    private const int ScreensTop = 77, ScreensHeight = 79, NoSize = 1, OnlyMove = 0x14, WholeContent = 2; // OnlyMove: its place among the windows stays, it is not activated.

    /// <summary>For FrameFlight.Open: it keeps the window cloaked during this call and uncloaks it soon after.</summary>
    /// <param name="row">The height of the row at the top: there are always buttons in it, so it is never of one colour.</param>
    internal static async Task Show(Window window, double row)
    {
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var place)) return;
        SetWindowPos(handle, 0, place.Left, GetSystemMetrics(ScreensTop) + GetSystemMetrics(ScreensHeight) + 100, 0, 0, NoSize | OnlyMove);
        try
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // It is uncloaked before that.
            await Drawn(window, handle, place.Right - place.Left, (int)(row * VisualTreeHelper.GetDpi(window).DpiScaleY));
        }
        finally { SetWindowPos(handle, 0, place.Left, place.Top, place.Right - place.Left, place.Bottom - place.Top, OnlyMove); }
    }

    private static async Task Drawn(Window window, IntPtr handle, int width, int height)
    {
        var (all, ready, clock) = ((UIElement)window.Content, new TaskCompletionSource(), System.Diagnostics.Stopwatch.StartNew());
        void Look(object? sender, EventArgs e)
        {
            if (Has(handle, width, height) || clock.ElapsedMilliseconds > Patience) ready.TrySetResult();
            else all.Opacity = all.Opacity < 1 ? 1 : .999; // All of it has changed, so all of it is drawn anew.
        }
        CompositionTarget.Rendering += Look;
        await ready.Task;
        CompositionTarget.Rendering -= Look;
        all.Opacity = 1;
    }

    /// <summary>Whether Windows has a picture of the window: an empty one is of one colour.</summary>
    private static bool Has(IntPtr handle, int width, int height)
    {
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var before = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(handle, memory, WholeContent)) return true; // It cannot be told, so nobody waits.
            var first = GetPixel(memory, width / 2, height / 2);
            return Enumerable.Range(1, Points - 1).Any(i => GetPixel(memory, width * i / Points, height / 2) != first);
        }
        finally
        {
            SelectObject(memory, before);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private readonly record struct Edges(int Left, int Top, int Right, int Bottom);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Edges place);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int what);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr canvas, int what);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr canvas, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr canvas, IntPtr what);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr what);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr canvas, int x, int y);
}
