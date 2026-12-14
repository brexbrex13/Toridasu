using System.IO;
using ModernLauncher.Models;

namespace ModernLauncher.Services;

/// <summary>"まとめて開く": the links directly on one desk, and which of them start programs.</summary>
internal static class OpenAll
{
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msc", ".scr", ".appref-ms", ".jar", ".py", ".pyw"
    };

    /// <summary>Links directly on the desk (not inside sub-folders), in on-screen reading order.</summary>
    public static List<LauncherItem> Targets(LauncherPage page, LauncherGroup desk)
        => DeskGrid.Entries(page, desk).Where(e => e.Item is { IsSticky: false })
            .OrderBy(e => e.Cell?.Row ?? int.MaxValue).ThenBy(e => e.Cell?.Column ?? int.MaxValue)
            .Select(e => e.Item!).ToList();

    /// <summary>
    /// True when opening the target runs a program rather than showing a document, folder or page.
    /// Shortcuts are judged by what they point to; one that cannot be read counts as a program so
    /// the user is asked rather than surprised.
    /// </summary>
    public static bool IsProgram(string target, Func<string, string?>? shortcutTarget = null)
    {
        var value = target.Trim().Trim('"');
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile) return false;
        string extension;
        try { extension = Path.GetExtension(Environment.ExpandEnvironmentVariables(value)); }
        catch (ArgumentException) { return false; }
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = (shortcutTarget ?? ReadShortcut)(value);
            // Shortcuts to store apps and other shell items have no file path: treat them as programs.
            return string.IsNullOrEmpty(resolved) || IsProgram(resolved, _ => null);
        }
        return ProgramExtensions.Contains(extension);
    }

    private static string? ReadShortcut(string path)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null || !File.Exists(path)) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic link = shell.CreateShortcut(path);
                try { return (string)link.TargetPath; }
                finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link); }
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception) { return null; }
    }
}
