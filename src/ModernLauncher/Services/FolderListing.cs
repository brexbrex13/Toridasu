using System.IO;

namespace ModernLauncher.Services;

/// <summary>Reads one level of a real folder for display. Only names and dates; never changes anything.</summary>
internal static class FolderListing
{
    public const int MaximumEntries = 2000;

    internal sealed record Entry(string Name, string Path, bool IsFolder, DateTime Modified);

    internal sealed record Result(IReadOnlyList<Entry> Entries, bool Truncated, string? Error);

    public static Task<Result> ReadAsync(string folder, CancellationToken token = default)
        => Task.Run(() => Read(folder, MaximumEntries, token), token);

    public static Result Read(string folder, int maximum = MaximumEntries, CancellationToken token = default)
    {
        var entries = new List<Entry>();
        var truncated = false;
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists) return new Result(entries, false, "フォルダが見つかりません。ドライブが外れていないか確認してください。");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                ReturnSpecialDirectories = false
            };
            foreach (var info in directory.EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (entries.Count >= maximum) { truncated = true; break; }
                var name = info.Name;
                if (name.StartsWith("~$", StringComparison.Ordinal)) continue;
                entries.Add(new Entry(name, info.FullName, info is DirectoryInfo, info.LastWriteTime));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            return new Result(entries, truncated, "フォルダを読めません: " + ex.Message);
        }
        var sorted = entries.OrderByDescending(e => e.IsFolder)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new Result(sorted, truncated, null);
    }

    /// <summary>Top-level entries to register when a folder is dropped on an empty desk.</summary>
    public static List<string> RegisterCandidates(string folder, int maximum)
        => Read(folder, maximum * 4).Entries.Take(maximum).Select(e => e.Path).ToList();
}
