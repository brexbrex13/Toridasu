using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace ModernLauncher.Windows;

/// <summary>
/// What a window shows, found from outside: a browser's address (read from its address bar the way screen
/// readers do) and the file a program has open (its name from the title, then looked up in likely folders).
/// </summary>
internal static partial class WindowContent
{
    /// <summary>The page address in a browser window, or null when it cannot be read within a moment.</summary>
    public static string? BrowserAddress(IntPtr handle)
    {
        var read = Task.Run(() =>
        {
            try
            {
                var window = AutomationElement.FromHandle(handle);
                var bar = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                return bar?.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) == true
                    ? NormalizeAddress(((ValuePattern)pattern).Current.Value) : null;
            }
            catch (Exception) { return null; } // The window closed, or the browser does not expose its bar.
        });
        return read.Wait(TimeSpan.FromSeconds(2)) ? read.Result : null;
    }

    /// <summary>Address bars hide "https://"; text with spaces is a search being typed, not an address.</summary>
    internal static string? NormalizeAddress(string? text)
    {
        var value = text?.Trim() ?? "";
        if (value.Length == 0 || value.Contains(' ')) return null;
        if (Regex.IsMatch(value, "^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase)) return value;
        return Regex.IsMatch(value, @"^[^/\s]+\.[^/\s]{2,}(/|$)") ? "https://" + value : null;
    }

    /// <summary>
    /// File names in a title such as "見積書.xlsx - Excel" or "● memo.txt — Notepad++": the parts that end in an
    /// extension, without the "modified" marks some editors add.
    /// </summary>
    internal static List<string> FileNamesInTitle(string title)
    {
        var names = new List<string>();
        foreach (var part in TitleSeparators().Split(title))
        {
            var name = part.Trim().TrimStart('*', '●', '•', ' ').TrimEnd('*', ' ');
            if (name.Length > 2 && FileName().IsMatch(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0) names.Add(name);
        }
        return names;
    }

    public const int MaximumExaminedFiles = 20000;

    /// <summary>The newest file with this name under the folders, looked at in order; null when none is found.</summary>
    public static string? FindFile(string name, IEnumerable<string> folders)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        // Every file looked at counts toward the limit, so a huge folder cannot make capturing hang.
        var examined = 0;
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (examined >= MaximumExaminedFiles) break;
            if (!Directory.Exists(folder)) continue;
            FileInfo? newest = null;
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                {
                    if (++examined >= MaximumExaminedFiles) break;
                    if (file.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                        (newest is null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc)) newest = file;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (newest is not null) return newest.FullName;
        }
        return null;
    }

    [GeneratedRegex(@"\s[-–—|]\s")]
    private static partial Regex TitleSeparators();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,6}$")]
    private static partial Regex FileName();
}
