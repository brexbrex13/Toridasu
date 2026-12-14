using System.Diagnostics;
using System.IO;

namespace ModernLauncher.Windows;

/// <summary>What Windows already knows about a file, shown when hovering a link.</summary>
internal sealed record FileDetails(string? ShortcutTarget, string? Comment, string? Description, string? Company,
    string? Version, DateTime? Modified, string? DownloadedFrom)
{
    private static readonly Dictionary<string, FileDetails?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Kept for the session, like thumbnails. Runs off the UI thread: a network path can be slow.</summary>
    public static Task<FileDetails?> GetAsync(string target)
    {
        lock (Cache) if (Cache.TryGetValue(target, out var known)) return Task.FromResult(known);
        return Task.Run(() =>
        {
            var details = Read(target);
            lock (Cache) Cache[target] = details;
            return details;
        });
    }

    internal static FileDetails? Read(string target)
    {
        try
        {
            var path = Services.LauncherService.NormalizePath(target);
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
            string? linked = null, comment = null;
            var file = path;
            if (ShortcutInfo.Read(path) is { } shortcut)
            {
                comment = Blank(shortcut.Comment);
                if (shortcut.Target.Length > 0)
                {
                    linked = shortcut.Target;
                    if (File.Exists(linked)) file = linked;
                }
            }
            string? description = null, company = null, version = null;
            if (Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll")
            {
                var info = FileVersionInfo.GetVersionInfo(file);
                description = Blank(info.FileDescription);
                company = Blank(info.CompanyName);
                version = Blank(info.ProductVersion) ?? Blank(info.FileVersion);
            }
            return new FileDetails(linked, comment, description, company, version,
                File.GetLastWriteTime(file), DownloadSourceOf(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Files from the internet carry a hidden "Zone.Identifier" note (the one behind the download warning),
    /// often with the page and the address they came from. Unzipping with Explorer copies it to the contents.
    /// </summary>
    internal static string? DownloadSourceOf(string file)
    {
        try { return ParseZone(File.ReadAllText(file + ":Zone.Identifier")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The page it was downloaded from, else the file's address, else just "the internet".</summary>
    internal static string? ParseZone(string text)
    {
        string? Value(string key) => text.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..].Trim() is { Length: > 0 } v
            && !v.Equals("about:internet", StringComparison.OrdinalIgnoreCase) ? v : null;
        if ((Value("ReferrerUrl") ?? Value("HostUrl")) is { } url) return url;
        return Value("ZoneId") is "3" or "4" ? "インターネット（取得元の記録なし）" : null;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
