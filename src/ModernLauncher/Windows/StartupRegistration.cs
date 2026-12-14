using Microsoft.Win32;

namespace ModernLauncher.Windows;

/// <summary>
/// "Windows の起動時に起動": a per-user Run entry (HKCU, no administrator rights). The launcher
/// then starts hidden in the tray. The entry is refreshed at startup so a moved copy keeps working.
/// </summary>
internal static class StartupRegistration
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "ModernLauncher";
    public const string StartupArgument = "--startup";

    public static string CommandFor(string executable) => "\"" + executable + "\" " + StartupArgument;

    public static bool IsEnabled(string keyPath = DefaultKeyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(ValueName) is string;
    }

    public static void Enable(string executable, string keyPath = DefaultKeyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue(ValueName, CommandFor(executable));
    }

    public static void Disable(string keyPath = DefaultKeyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static void RefreshIfEnabled(string executable, string keyPath = DefaultKeyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key?.GetValue(ValueName) is string current && current != CommandFor(executable))
            Enable(executable, keyPath);
    }
}
