using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ModernLauncher.Windows;

/// <summary>
/// Reads and sets where other programs' windows are, for the screen layouts. Works in real screen pixels
/// (per-monitor DPI), so a layout saved on one monitor comes back the same on mixed-DPI setups.
/// </summary>
internal static class WindowPlacer
{
    internal readonly record struct Bounds(int X, int Y, int Width, int Height, bool Maximized);

    public static Bounds? Read(IntPtr handle)
    {
        using var _ = new PerMonitorScope();
        if (!IsWindow(handle) || !GetWindowRect(handle, out var rect)) return null;
        return new Bounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, IsZoomed(handle));
    }

    /// <summary>
    /// Restores the window, moves it, then maximizes it on that monitor when asked. A position that is on no
    /// monitor any more (a screen was unplugged) is moved onto the main screen instead of being lost off-screen.
    /// </summary>
    public static bool Place(IntPtr handle, Bounds target)
    {
        using var _ = new PerMonitorScope();
        if (!IsWindow(handle)) return false;
        var bounds = OnScreen(target);
        if (IsIconic(handle) || IsZoomed(handle)) ShowWindow(handle, SwRestore);
        var moved = SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, SwpNoZOrder | SwpNoActivate);
        if (bounds.Maximized) ShowWindow(handle, SwMaximize);
        return moved;
    }

    /// <summary>Whether a window ended up where it was put (some programs move themselves back right after).</summary>
    public static bool IsAt(IntPtr handle, Bounds target, int tolerance = 8)
    {
        if (Read(handle) is not { } now) return false;
        if (target.Maximized) return now.Maximized;
        var expected = OnScreen(target);
        return Math.Abs(now.X - expected.X) <= tolerance && Math.Abs(now.Y - expected.Y) <= tolerance &&
               Math.Abs(now.Width - expected.Width) <= tolerance && Math.Abs(now.Height - expected.Height) <= tolerance;
    }

    internal static Bounds OnScreen(Bounds target)
    {
        var rect = new Rect { Left = target.X, Top = target.Y, Right = target.X + target.Width, Bottom = target.Y + target.Height };
        if (MonitorFromRect(ref rect, MonitorDefaultToNull) != IntPtr.Zero) return target;
        var primary = MonitorFromRect(ref rect, MonitorDefaultToPrimary);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(primary, ref info)) return target with { X = 0, Y = 0 };
        var area = info.Work;
        var width = Math.Min(target.Width, area.Right - area.Left);
        var height = Math.Min(target.Height, area.Bottom - area.Top);
        return target with { X = area.Left + 40, Y = area.Top + 40, Width = width, Height = height };
    }

    /// <summary>The folder each Explorer window shows, by window handle (Explorer's own list of its windows).</summary>
    public static Dictionary<IntPtr, string> ExplorerFolders()
    {
        var result = new Dictionary<IntPtr, string>();
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return result;
            dynamic shell = Activator.CreateInstance(type)!;
            foreach (dynamic window in shell.Windows())
            {
                try
                {
                    var handle = new IntPtr((long)window.HWND);
                    string? path = window.Document?.Folder?.Self?.Path;
                    // With tabs, several entries share one window; the first is kept.
                    if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) result.TryAdd(handle, path);
                }
                catch (Exception) { /* A window closing while it is read, or an Internet Explorer leftover. */ }
            }
        }
        catch (Exception) { /* No shell automation available: folders are matched by title only. */ }
        return result;
    }

    /// <summary>The program Windows opens a file with, for telling its new window apart.</summary>
    public static string? AssociatedProgram(string file)
    {
        var program = new StringBuilder(1024);
        return File.Exists(file) && FindExecutable(file, null, program).ToInt64() > 32 && program.Length > 0 ? program.ToString() : null;
    }

    private static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "vivaldi", "opera" };

    public static bool IsBrowser(string? programPath) =>
        programPath is not null && (Browsers.Contains(Path.GetFileNameWithoutExtension(programPath).ToLowerInvariant()) ||
                                    string.Equals(programPath, DefaultBrowser(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The default web browser's program, from the user's choice for https links.</summary>
    public static string? DefaultBrowser()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is not string progId) return null;
            using var command = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command");
            return command?.GetValue(null) is string line ? ProgramOf(line) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <summary>"C:\…\chrome.exe" --single-argument %1 → C:\…\chrome.exe</summary>
    internal static string? ProgramOf(string commandLine)
    {
        var text = commandLine.Trim();
        var path = text.StartsWith('"') ? text[1..Math.Max(1, text.IndexOf('"', 1))] : text.Split(' ')[0];
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>Asks for a new window rather than a new tab, so the page gets a window of its own to place.</summary>
    internal static string NewWindowArguments(string browser, string url)
    {
        var name = Path.GetFileNameWithoutExtension(browser).ToLowerInvariant();
        var flag = name == "firefox" ? "-new-window" : "--new-window";
        return flag + " \"" + url.Replace("\"", "%22") + "\"";
    }

    /// <summary>Window positions are read and set as real pixels, whatever the launcher's own DPI mode.</summary>
    private readonly struct PerMonitorScope : IDisposable
    {
        private readonly IntPtr _previous;
        public PerMonitorScope() => _previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        public void Dispose() { if (_previous != IntPtr.Zero) SetThreadDpiAwarenessContext(_previous); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    private const int SwRestore = 9;
    private const int SwMaximize = 3;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNull = 0;
    private const uint MonitorDefaultToPrimary = 1;

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindExecutable(string file, string? directory, StringBuilder result);
}
