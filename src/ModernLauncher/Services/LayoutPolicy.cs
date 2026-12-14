using ModernLauncher.Models;

namespace ModernLauncher.Services;

/// <summary>Capacity of the fixed shell. Desks shrink to fit, down to <see cref="DeskGrid.MinimumScale"/>.</summary>
internal static class LayoutPolicy
{
    // Window chrome around the desk viewport (border, margins, header and tab rows).
    public const double ChromeWidth = 22;
    public const double ChromeHeight = 84;
    /// <summary>A tab column on the left or right, instead of the 32px tab row.</summary>
    public const double TabColumnWidth = 124;
    public const double TabRowHeight = 32;
    /// <summary>The notes panel beside the desk, including its gap.</summary>
    public const double NotesWidth = 236;

    public static int MaximumSearchItems(double viewportHeight)
        // Result surface padding/border (26) + a single toolbar (28 + 10).
        => Math.Max(1, (int)Math.Floor((viewportHeight - 64) / 46));

    /// <summary>Space taken around the desk, which depends on where the tabs are and whether notes are open.</summary>
    public static (double Width, double Height) Chrome(LauncherState state)
    {
        var vertical = state.TabPlacement is "Left" or "Right";
        return (ChromeWidth + (vertical ? TabColumnWidth : 0) + (state.NotesOpen ? NotesWidth : 0),
            ChromeHeight - (vertical ? TabRowHeight : 0));
    }

    public static bool CanFitAll(LauncherState state, double width, double height)
    {
        if (width < 440 || height < 380) return false;
        var chrome = Chrome(state);
        var viewportWidth = width - chrome.Width;
        var viewportHeight = height - chrome.Height;
        foreach (var page in state.Pages.Where(p => !p.Archived))
        {
            var root = page.Groups.FirstOrDefault(g => g.IsDeskRoot);
            if (root is null || root.ViewMode == "List") continue;
            var metrics = DeskGrid.Metrics(root.Density);
            var extent = DeskGrid.Extent(DeskGrid.Entries(page, root));
            if (extent.Columns * metrics.CellWidth * DeskGrid.MinimumScale > viewportWidth ||
                extent.Rows * metrics.CellHeight * DeskGrid.MinimumScale > viewportHeight)
                return false;
        }
        return true;
    }

    /// <summary>The smallest window that shows every desk at the minimum scale.</summary>
    public static (double Width, double Height) MinimumWindow(LauncherState state)
    {
        double width = 440, height = 380;
        var chrome = Chrome(state);
        foreach (var page in state.Pages.Where(p => !p.Archived))
        {
            var root = page.Groups.FirstOrDefault(g => g.IsDeskRoot);
            if (root is null || root.ViewMode == "List") continue;
            var metrics = DeskGrid.Metrics(root.Density);
            var extent = DeskGrid.Extent(DeskGrid.Entries(page, root));
            width = Math.Max(width, Math.Ceiling(extent.Columns * metrics.CellWidth * DeskGrid.MinimumScale + chrome.Width));
            height = Math.Max(height, Math.Ceiling(extent.Rows * metrics.CellHeight * DeskGrid.MinimumScale + chrome.Height));
        }
        return (width, height);
    }
}
