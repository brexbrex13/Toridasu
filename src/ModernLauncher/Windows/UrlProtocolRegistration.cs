using Microsoft.Win32;
using ModernLauncher.Services;

namespace ModernLauncher.Windows;

/// <summary>
/// Per-user registration of the <c>modernlauncher:</c> scheme (HKCU, no administrator rights).
/// Registered only after the user first copies a link, and refreshed at startup so a moved
/// portable copy keeps working.
/// </summary>
internal static class UrlProtocolRegistration
{
    public const string DefaultKeyPath = @"Software\Classes\" + DeskLink.Scheme;

    public static string CommandFor(string executable) => "\"" + executable + "\" \"%1\"";

    public static string? RegisteredCommand(string keyPath = DefaultKeyPath)
    {
        using var command = Registry.CurrentUser.OpenSubKey(keyPath + @"\shell\open\command");
        return command?.GetValue("") as string;
    }

    public static void Register(string executable, string keyPath = DefaultKeyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        var wanted = CommandFor(executable);
        if (RegisteredCommand(keyPath) == wanted) return;
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue("", "URL:ModernLauncher");
        key.SetValue("URL Protocol", "");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", wanted);
    }

    public static void RefreshIfRegistered(string executable, string keyPath = DefaultKeyPath)
    {
        if (RegisteredCommand(keyPath) is { } current && current != CommandFor(executable))
            Register(executable, keyPath);
    }
}
