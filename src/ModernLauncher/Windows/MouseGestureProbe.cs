using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ModernLauncher.Windows;

/// <summary>Test-only global gesture probe. Never consumes mouse input.</summary>
internal sealed class MouseGestureProbe : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;
    private const int VkRightButton = 0x02;
    private const int VkMiddleButton = 0x04;
    private readonly HookProc _callback;
    private IntPtr _hook;

    public event Action<Gesture>? GestureDetected;

    public MouseGestureProbe()
    {
        _callback = OnHook;
        _hook = SetWindowsHookEx(WhMouseLl, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "マウスフックの登録に失敗しました。");
    }

    private IntPtr OnHook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message == new IntPtr(WmMouseWheel))
        {
            try
            {
                var button = (GetAsyncKeyState(VkRightButton) & 0x8000) != 0
                    ? "右"
                    : (GetAsyncKeyState(VkMiddleButton) & 0x8000) != 0 ? "中" : null;
                if (button is not null)
                {
                    var info = Marshal.PtrToStructure<MouseHookData>(data);
                    GestureDetected?.Invoke(new Gesture(button, info.Point.X, info.Point.Y));
                }
            }
            catch (Exception)
            {
                // Never throw across the unmanaged hook callback boundary.
            }
        }

        // Important: do not suppress the original wheel input.
        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        GC.KeepAlive(_callback);
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData
    {
        public MousePoint Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr instance, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}

internal readonly record struct Gesture(string Button, int ScreenX, int ScreenY);
