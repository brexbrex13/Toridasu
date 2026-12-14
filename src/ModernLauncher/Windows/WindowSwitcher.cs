using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ModernLauncher.Windows;

/// <summary>Top-level windows the user can switch to, like Alt+Tab shows them.</summary>
internal static class WindowSwitcher
{
    internal sealed record OpenWindow(IntPtr Handle, string Title, string? ProgramPath, string Program, uint ProcessId = 0);

    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    /// <summary>In Z-order, so the first window of a program is the one used most recently.</summary>
    public static List<OpenWindow> List()
    {
        var own = Environment.ProcessId;
        var paths = new Dictionary<uint, string?>();
        var result = new List<OpenWindow>();
        EnumWindows((handle, _) =>
        {
            if (!IsSwitchable(handle)) return true;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == own) return true;
            var title = Text(handle);
            if (title.Length == 0) return true;
            if (!paths.TryGetValue(pid, out var path)) paths[pid] = path = ProcessPath(pid);
            result.Add(new OpenWindow(handle, title, path, ProgramName(path), pid));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>The most recently used window of a program, or null when it has none open.</summary>
    public static OpenWindow? FindFor(string programPath)
    {
        string full;
        try { full = Path.GetFullPath(programPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return List().FirstOrDefault(w => w.ProgramPath is { } path && string.Equals(path, full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Brings a window to the front; a minimized one is restored, a maximized one stays maximized.</summary>
    public static bool Activate(IntPtr handle)
    {
        if (!IsWindow(handle)) return false;
        if (IsIconic(handle)) ShowWindow(handle, SwRestore);
        return SetForegroundWindow(handle);
    }

    private static bool IsSwitchable(IntPtr handle)
    {
        if (!IsWindowVisible(handle) || GetWindow(handle, GwOwner) != IntPtr.Zero) return false;
        if ((GetWindowLongPtr(handle, GwlExStyle).ToInt64() & WsExToolWindow) != 0) return false;
        // Windows on another virtual desktop and suspended store apps are "cloaked": present but not shown.
        if (DwmGetWindowAttribute(handle, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        var name = new StringBuilder(64);
        GetClassName(handle, name, name.Capacity);
        return !ShellClasses.Contains(name.ToString());
    }

    private static string Text(IntPtr handle)
    {
        var length = GetWindowTextLength(handle);
        if (length <= 0) return "";
        var text = new StringBuilder(length + 1);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString().Trim();
    }

    private static string? ProcessPath(uint pid)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    /// <summary>The program's own description ("Google Chrome") or, without one, its file name.</summary>
    private static string ProgramName(string? path)
    {
        if (path is null) return "";
        lock (Descriptions)
        {
            if (Descriptions.TryGetValue(path, out var known)) return known;
            string name;
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { name = ""; }
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path);
            return Descriptions[path] = name;
        }
    }

    private const int GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const int DwmwaCloaked = 14;
    private const int SwRestore = 9;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, int command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder name, int count);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
