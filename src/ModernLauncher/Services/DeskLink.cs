using ModernLauncher.Models;

namespace ModernLauncher.Services;

/// <summary>
/// <c>modernlauncher://open?workspace=…&amp;folder=…</c> links that other apps (e.g. a reminder's memo)
/// can use to bring up a workspace or virtual folder. A link only navigates: it never launches items
/// or commands, because any web page can also ask Windows to open this scheme. The one exception,
/// <c>arrange=1</c> (arrange the screen layout), always asks the user before anything starts.
/// </summary>
internal static class DeskLink
{
    public const string Scheme = "modernlauncher";
    private const int MaxLength = 2048;

    internal sealed record Request(Guid Workspace, Guid? Folder, bool Arrange = false);
    internal sealed record Target(LauncherPage Page, LauncherGroup? Folder, bool FolderMissing);

    /// <summary>IDs keep the link valid after renaming; the name is only there so people can read it.</summary>
    public static string Build(LauncherPage page, LauncherGroup? folder = null, bool arrange = false)
    {
        var query = "workspace=" + page.Id.ToString("D");
        if (folder is not null) query += "&folder=" + folder.Id.ToString("D");
        if (arrange) query += "&arrange=1";
        var label = folder is null ? page.Name : page.Name + " / " + folder.Name;
        return Scheme + "://open?" + query + "&name=" + Uri.EscapeDataString(label);
    }

    public static string? FindInArguments(IEnumerable<string> args)
        => args.FirstOrDefault(a => a.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase));

    public static bool TryParse(string? text, out Request request)
    {
        request = new Request(Guid.Empty, null);
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) return false;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("open", StringComparison.OrdinalIgnoreCase))
            return false;

        Guid? workspace = null;
        Guid? folder = null;
        var arrange = false;
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0]);
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
            if (key.Equals("workspace", StringComparison.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(value, out var id)) return false;
                workspace = id;
            }
            else if (key.Equals("arrange", StringComparison.OrdinalIgnoreCase)) arrange = value == "1";
            else if (key.Equals("folder", StringComparison.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(value, out var id)) return false;
                folder = id;
            }
        }
        if (workspace is null) return false;
        request = new Request(workspace.Value, folder, arrange);
        return true;
    }

    /// <summary>
    /// Folders can be dragged to another workspace, so a folder is looked up across all workspaces
    /// before falling back to the workspace in the link.
    /// </summary>
    public static Target? Resolve(LauncherState state, Request request)
    {
        if (request.Folder is { } folderId)
            foreach (var candidate in state.Pages)
                if (candidate.Groups.FirstOrDefault(g => g.Id == folderId && !g.IsDeskRoot) is { } folder)
                    return new Target(candidate, folder, false);

        var page = state.Pages.FirstOrDefault(p => p.Id == request.Workspace);
        return page is null ? null : new Target(page, null, request.Folder.HasValue);
    }
}
