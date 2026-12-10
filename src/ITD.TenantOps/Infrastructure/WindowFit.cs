using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ITD.TenantOps.Infrastructure;

/// <summary>
/// Keeps a window's content inside the screen's work area.
/// <list type="bullet">
/// <item>With display scaling of 125–150 % a 1080p screen has only about 680–820 logical pixels of height,
/// so the initial size is clamped to the work area.</item>
/// <item>A maximized window can extend past the monitor's work area (under the taskbar), which hid the wizard's
/// footer buttons. When maximized, the content gets a margin equal to whatever part lies outside the work area.</item>
/// </list>
/// </summary>
public static class WindowFit
{
    public static void Apply(Window window)
    {
        var area = SystemParameters.WorkArea;
        var maxWidth = area.Width - 24;
        var maxHeight = area.Height - 24;
        if (window.MinWidth > maxWidth) window.MinWidth = maxWidth;
        if (window.MinHeight > maxHeight) window.MinHeight = maxHeight;
        if (window.Width > maxWidth) window.Width = maxWidth;
        if (window.Height > maxHeight) window.Height = maxHeight;

        void Schedule() => window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FitMaximized(window));
        window.StateChanged += (_, _) => Schedule();
        window.SizeChanged += (_, _) => Schedule();
        window.LocationChanged += (_, _) => Schedule();
        window.Loaded += (_, _) => Schedule();
    }

    private static void FitMaximized(Window window)
    {
        if (window.Content is not FrameworkElement root) return;
        if (window.WindowState != WindowState.Maximized)
        {
            if (root.Margin != default) root.Margin = default;
            return;
        }
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref info)) return;

        root.Margin = default;
        root.UpdateLayout();
        if (!root.IsVisible || root.ActualWidth <= 0) return;
        var topLeft = root.PointToScreen(new Point(0, 0));
        var bottomRight = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(window);
        var work = info.Work;
        root.Margin = new Thickness(
            Math.Max(0, work.Left - topLeft.X) / dpi.DpiScaleX,
            Math.Max(0, work.Top - topLeft.Y) / dpi.DpiScaleY,
            Math.Max(0, bottomRight.X - work.Right) / dpi.DpiScaleX,
            Math.Max(0, bottomRight.Y - work.Bottom) / dpi.DpiScaleY);
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
