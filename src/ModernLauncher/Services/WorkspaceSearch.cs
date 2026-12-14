using System.IO;
using ModernLauncher.Models;

namespace ModernLauncher.Services;

/// <summary>Registered shortcuts and direct filesystem search; no indexing or file contents.</summary>
internal static class WorkspaceSearch
{
    public const int MaximumExaminedFiles = 30000;
    public const int MaximumFolderMatches = 500;

    internal sealed record Hit(
        string Name, string Target, string Workspace, string Group, string Detail, bool IsRegistered,
        Models.LauncherItem? Item = null, IntPtr Window = default)
    {
        /// <summary>Which list it came from, for the filter buttons above the results.</summary>
        public string Kind => Window != IntPtr.Zero ? KindWindow : IsRegistered ? KindLink : Workspace.Length == 0 ? KindHistory : KindFolder;
    }

    public const string KindLink = "Link";
    public const string KindWindow = "Window";
    public const string KindHistory = "History";
    public const string KindFolder = "Folder";

    internal sealed record FolderResults(
        IReadOnlyList<Hit> Hits, int ExaminedFiles, bool Incomplete, int UnreadableRoots);

    public static List<Hit> FindRegistered(LauncherState state, string query)
    {
        // A link found by its short name comes first: that is the name the user chose to call it by.
        var byAlias = new List<(int Rank, Hit Hit)>();
        var hits = new List<Hit>();
        var byMemo = new List<Hit>();
        foreach (var page in state.Pages)
        foreach (var group in page.Groups)
        foreach (var item in group.Items)
        {
            var alias = item.Alias?.Trim();
            if (!string.IsNullOrEmpty(alias) && alias.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                var rank = alias.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0
                    : alias.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
                byAlias.Add((rank, new Hit(item.Name, item.Target, page.Name, group.Name,
                    "呼び名「" + alias + "」", true, item)));
            }
            else if (item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                hits.Add(new Hit(item.Name, item.Target, page.Name, group.Name, "", true, item));
            else if (item.Target.Contains(query, StringComparison.OrdinalIgnoreCase))
                hits.Add(new Hit(item.Name, item.Target, page.Name, group.Name, "場所「" + item.Target + "」", true, item));
            else if (item.Memo is { } memo && memo.Contains(query, StringComparison.OrdinalIgnoreCase))
                byMemo.Add(new Hit(item.Name, item.Target, page.Name, group.Name, (item.IsSticky ? "本文「" : "メモ「") + MemoExcerpt(memo, query) + "」", true, item));
        }
        return byAlias.OrderBy(h => h.Rank).Select(h => h.Hit).Concat(hits).Concat(byMemo).ToList();
    }

    /// <summary>The words around the match, on one line, so the result row shows why it was found.</summary>
    internal static string MemoExcerpt(string memo, string query)
    {
        var line = string.Join(" ", memo.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var at = Math.Max(0, line.IndexOf(query, StringComparison.OrdinalIgnoreCase));
        var start = Math.Max(0, at - 10);
        var length = Math.Min(line.Length - start, query.Length + 30);
        return (start > 0 ? "…" : "") + line.Substring(start, length) + (start + length < line.Length ? "…" : "");
    }

    public static Task<FolderResults> FindInFoldersAsync(
        LauncherState state, string query, CancellationToken cancellationToken)
        => Task.Run(() => Scan(state, query, cancellationToken), cancellationToken);

    // Normalize aliases (e.g. C:\\Docs and C:\\Docs\\) before counting examined files.
    // Path.GetFullPath is lexical and does not access disconnected network shares.
    private static string? NormalizeRoot(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var root = target.Trim().Trim('"');
        if (root.Length == 0) return null;

        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            // An invalid registered target is not a searchable real folder.
            return null;
        }
    }

    private static FolderResults Scan(LauncherState state, string query, CancellationToken token)
    {
        var hits = new List<Hit>();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var examined = 0;
        var incomplete = false;
        var inaccessible = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false
        };

        foreach (var page in state.Pages)
        foreach (var group in page.Groups)
        foreach (var item in group.Items)
        {
            token.ThrowIfCancellationRequested();
            if (item.IsSticky) continue;
            var root = NormalizeRoot(item.Target);
            if (root is null || !roots.Add(root))
                continue;

            // Folder shortcuts (.lnk) deliberately are not followed.
            // Directory.Exists can block on disconnected UNC shares; runs off the UI thread.
            if (!Directory.Exists(root))
                continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (++examined > MaximumExaminedFiles)
                        return new FolderResults(hits, MaximumExaminedFiles, true, inaccessible);

                    var relative = Path.GetRelativePath(root, file);
                    if (!relative.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        !files.Add(file))
                        continue;

                    hits.Add(new Hit(Path.GetFileName(file), file, page.Name, group.Name,
                        relative, false));
                    if (hits.Count >= MaximumFolderMatches)
                        return new FolderResults(hits, examined, true, inaccessible);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException)
            {
                inaccessible++;
                incomplete = true;
            }
        }

        return new FolderResults(hits, examined, incomplete, inaccessible);
    }
}
