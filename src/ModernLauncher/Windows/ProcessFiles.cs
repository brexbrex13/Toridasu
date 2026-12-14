using System.IO;
using System.Runtime.InteropServices;

namespace ModernLauncher.Windows;

/// <summary>
/// The files a program was started with. Opening a file by double-click starts the program with the file's full
/// path in its command line (Notepad, Paint, many viewers), which is the exact location the title leaves out.
/// Reading another program's command line needs no administrator rights.
/// </summary>
internal static class ProcessFiles
{
    public static List<string> Opened(uint processId)
    {
        if (CommandLine(processId) is not { } line) return new();
        return Arguments(line).Skip(1)
            .Select(a => a.Trim().Trim('"'))
            .Where(a => a.Length > 3 && !a.StartsWith('-') && !a.StartsWith('/') && Path.IsPathFullyQualified(a))
            .Where(a => { try { return File.Exists(a) || Directory.Exists(a); } catch (Exception) { return false; } })
            .ToList();
    }

    /// <summary>A file of the command line whose name is in the window title (with or without its extension).</summary>
    internal static string? MatchTitle(string title, IEnumerable<string> files) =>
        files.FirstOrDefault(f => title.Contains(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)) ??
        files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) is { Length: >= 2 } name && title.Contains(name, StringComparison.OrdinalIgnoreCase));

    internal static List<string> Arguments(string commandLine)
    {
        var list = CommandLineToArgvW(commandLine, out var count);
        if (list == IntPtr.Zero) return new();
        try
        {
            var result = new List<string>(count);
            for (var i = 0; i < count; i++) result.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size)) ?? "");
            return result;
        }
        finally { LocalFree(list); }
    }

    private static string? CommandLine(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            // ProcessCommandLineInformation: a UNICODE_STRING followed by the text it points to.
            NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out var needed);
            if (needed <= 0 || needed > 1 << 20) return null;
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, needed, out _) != 0) return null;
                var length = Marshal.ReadInt16(buffer);
                var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return length > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, (ushort)length / 2) : null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseHandle(process); }
    }

    private const int ProcessCommandLineInformation = 60;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
