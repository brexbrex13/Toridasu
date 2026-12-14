using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ModernLauncher.Windows;

/// <summary>Fixed prototype shortcuts; registrations are removed on disposal.</summary>
internal sealed class GlobalHotkeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private readonly HwndSource _source;
    private readonly IntPtr _handle;
    private readonly List<int> _registered = new();

    public event Action? WorkspaceRequested;

    public bool WorkspaceEnabled { get; }

    public GlobalHotkeys(Window window, string hotkey)
    {
        _handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_handle)
            ?? throw new Win32Exception("ウィンドウハンドルがありません。");
        _source.AddHook(WndProc);
        WorkspaceEnabled = Services.HotkeyText.TryParse(hotkey, out var modifiers, out var key) && Register(1, modifiers, key);
    }

    private bool Register(int id, uint modifiers, uint key)
    {
        if (!RegisterHotKey(_handle, id, modifiers | ModNoRepeat, key))
            return false;
        _registered.Add(id);
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmHotkey)
            return IntPtr.Zero;

        switch (wParam.ToInt32())
        {
            case 1:
                WorkspaceRequested?.Invoke();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _registered)
            UnregisterHotKey(_handle, id);
        _registered.Clear();
        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
