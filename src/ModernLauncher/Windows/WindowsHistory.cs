using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModernLauncher.Windows;

/// <summary>
/// What Windows itself remembers, independent of the launcher: recently used items, programs started from
/// Explorer, and the Downloads folder. Everything here is read-only and needs no administrator rights.
/// </summary>
internal static partial class WindowsHistory
{
    internal sealed record Entry(string Name, string Path, DateTime When, string Note);

    public const int MaximumRecent = 300;
    public const int MaximumDownloads = 200;

    /// <summary>Windows' "最近使った項目": a shortcut per opened file or folder, touched each time it is opened.</summary>
    public static List<Entry> RecentItems()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        var result = new List<Entry>();
        if (!Directory.Exists(folder)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in new DirectoryInfo(folder).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(MaximumRecent))
        {
            if (ShortcutInfo.Read(link.FullName) is not { Target.Length: > 0 } shortcut || !seen.Add(shortcut.Target)) continue;
            if (!LooksPresent(shortcut.Target)) continue;
            result.Add(new Entry(DisplayName(shortcut.Target), shortcut.Target, link.LastWriteTime, ""));
        }
        return result;
    }

    /// <summary>
    /// Programs started from Explorer (double-click, Start menu), with how often and when last.
    /// Read from the UserAssist key: not a documented format, but unchanged since Windows 7. Empty when
    /// "アプリの起動を追跡する" is off in Windows' privacy settings.
    /// </summary>
    public static List<Entry> StartedPrograms()
    {
        var result = new List<Entry>();
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count");
        if (key is null) return result;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name) is not byte[] data || ParseUserAssist(name, data, KnownFolder) is not { } entry) continue;
            if (entry.Path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase) || !seen.Add(entry.Path)) continue;
            if (!File.Exists(entry.Path)) continue;
            result.Add(entry);
        }
        return result.OrderByDescending(e => e.When).ToList();
    }

    /// <summary>Files and folders at the top of the Downloads folder (an unzipped tool is usually a folder there).</summary>
    public static List<Entry> Downloads()
    {
        var folder = KnownFolder("374DE290-123F-4565-9164-39C4925E467B");
        var result = new List<Entry>();
        if (folder is null || !Directory.Exists(folder)) return result;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options)
            .Where(e => !e.Name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) && !e.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            .Select(e => (Info: e, When: e.CreationTime > e.LastWriteTime ? e.CreationTime : e.LastWriteTime))
            .OrderByDescending(e => e.When).Take(MaximumDownloads);
        foreach (var (info, when) in entries)
        {
            var from = info is FileInfo ? FileDetails.DownloadSourceOf(info.FullName) : null;
            result.Add(new Entry(info.Name, info.FullName, when, from is null ? "" : SiteOf(from)));
        }
        return result;
    }

    /// <summary>One UserAssist value: a ROT13 path (often starting with a known-folder ID) and 72 bytes of counters.</summary>
    internal static Entry? ParseUserAssist(string encodedName, byte[] data, Func<string, string?> knownFolder)
    {
        if (data.Length < 68) return null;
        var path = Rot13(encodedName);
        var match = KnownFolderPrefix().Match(path);
        if (match.Success)
        {
            if (knownFolder(match.Groups[1].Value) is not { } root) return null;
            path = System.IO.Path.Join(root, path[match.Length..]);
        }
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !System.IO.Path.IsPathFullyQualified(path)) return null;
        var count = BitConverter.ToInt32(data, 4);
        var stamp = BitConverter.ToInt64(data, 60);
        if (stamp <= 0) return null;
        DateTime when;
        try { when = DateTime.FromFileTime(stamp); }
        catch (ArgumentOutOfRangeException) { return null; }
        return new Entry(DisplayName(path), path, when, count > 0 ? $"{count}回起動" : "");
    }

    internal static string Rot13(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            span[i] = c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c
            };
        }
    });

    /// <summary>"example.com" out of a download address, for a short note under the name.</summary>
    internal static string SiteOf(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : source;

    private static string DisplayName(string path)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        return name.Length == 0 ? path : name;
    }

    /// <summary>Local items that are gone are left out; network paths are not checked, since that can hang.</summary>
    private static bool LooksPresent(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return File.Exists(path) || Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static string? KnownFolder(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out var pointer) != 0) return null;
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    [GeneratedRegex(@"^\{([0-9A-Fa-f-]{36})\}\\?")]
    private static partial Regex KnownFolderPrefix();

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
