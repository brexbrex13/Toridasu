using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

using Point = System.Windows.Point;

namespace ModernLauncher.Windows;

/// <summary>Test-only pointer placement within the current monitor's work area.</summary>
internal static class PopupPositionProbe
{
    public static void Place(Window window, int x, int y)
    {
        var source = PresentationSource.FromVisual(window);
        var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var pointer = fromDevice.Transform(new Point(x, y));

        var monitor = MonitorFromPoint(new MousePoint(x, y), 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return;

        var start = fromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
        var end = fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height))
            return;

        var proposedTop = pointer.Y + 12;
        if (proposedTop + height > end.Y)
            proposedTop = pointer.Y - height - 12;

        window.Left = Math.Clamp(pointer.X - width / 2, start.X, Math.Max(start.X, end.X - width));
        window.Top = Math.Clamp(proposedTop, start.Y, Math.Max(start.Y, end.Y - height));
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct MousePoint
    {
        public readonly int X;
        public readonly int Y;
        public MousePoint(int x, int y) { X = x; Y = y; }
    }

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
    private static extern IntPtr MonitorFromPoint(MousePoint point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
