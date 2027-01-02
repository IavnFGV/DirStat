using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BusySunflower;

/// <summary>
/// Whether other windows hide the whole of this one. Windows does not tell that, and WPF goes on drawing. It is costly above all when its
/// Direct3D device has failed, for example after the question about the rights: WPF may then make the device anew for every picture.
/// </summary>
internal static class Covering
{
    /// <summary>Asks Windows about the windows that lie above. When in doubt the window can be seen.</summary>
    internal static bool Hidden(Visual inside)
    {
        if (PresentationSource.FromVisual(inside) is not HwndSource { Handle: var window } || !Place(window, out var own)) return false;
        var left = CreateRectRgn(own.Left, own.Top, own.Right, own.Bottom);
        try
        {
            for (var above = GetWindow(window, Previous); above != 0; above = GetWindow(above, Previous))
            {
                if (!IsWindowVisible(above) || IsIconic(above) || !Solid(above) || !Place(above, out var place)) continue;
                var part = CreateRectRgn(place.Left, place.Top, place.Right, place.Bottom);
                var rest = CombineRgn(left, left, part, Difference);
                DeleteObject(part);
                if (rest == Nothing) return true;
            }
            return false;
        }
        finally { DeleteObject(left); }
    }

    // A layered window may be transparent, one with a shape has holes, a cloaked one is on another desktop or asleep.
    private static bool Solid(nint window)
    {
        if ((GetWindowLongW(window, ExtendedStyle) & (Layered | Transparent)) != 0) return false;
        if (DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked != 0) return false;
        return GetWindowRgnBox(window, out _) == 0;
    }

    /// <summary>As it is seen, without the invisible edges for the mouse.</summary>
    private static bool Place(nint window, out Edges place) =>
        DwmGetWindowAttribute(window, FrameBounds, out place, Marshal.SizeOf<Edges>()) == 0 && place.Right > place.Left && place.Bottom > place.Top;

    private const uint Previous = 3;
    private const int ExtendedStyle = -20, Layered = 0x80000, Transparent = 0x20, FrameBounds = 9, Cloaked = 14, Difference = 4, Nothing = 1;

    [StructLayout(LayoutKind.Sequential)] private struct Edges { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int what);
    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(nint window, out Edges box);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int what, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int what, out Edges value, int size);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint to, nint one, nint other, int how);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint what);
}
