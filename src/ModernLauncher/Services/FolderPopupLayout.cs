using System.Windows;
using Size = System.Windows.Size;
using ModernLauncher.Models;

namespace ModernLauncher.Services;

internal static class FolderPopupLayout
{
    public const double MinimumWidth = 340;
    public const double MinimumHeight = 270;
    private const double Edge = 14;

    public static Size RequestedSize(LauncherGroup folder, int entryCount, (int Columns, int Rows) extent = default)
    {
        var metrics = DeskGrid.Metrics(folder.Density);
        var columns = Math.Max(Math.Clamp(entryCount, 4, 6), extent.Columns);
        var automaticWidth = Math.Max(430, columns * metrics.CellWidth + 42);
        var fit = DeskGrid.FitCount(automaticWidth - 42, metrics.CellWidth);
        var rows = Math.Max(Math.Ceiling(entryCount / (double)fit), extent.Rows);
        var automaticHeight = Math.Max(320, rows * metrics.CellHeight + 42 + 32 + 4);
        return new Size(folder.PopupWidth ?? automaticWidth, folder.PopupHeight ?? automaticHeight);
    }

    /// <summary>Columns a folder shows at scale 1, used to place new entries.</summary>
    public static int Columns(LauncherGroup folder, int entryCount, (int Columns, int Rows) extent = default)
        => DeskGrid.FitCount(RequestedSize(folder, entryCount, extent).Width - 42, DeskGrid.Metrics(folder.Density).CellWidth);

    // Saved dimensions are preferences: the current window may temporarily be too small.
    public static Size Fit(Size requested, Size host)
    {
        var maxWidth = Math.Max(1, host.Width - Edge * 2);
        var maxHeight = Math.Max(1, host.Height - Edge * 2);
        return new Size(
            Math.Clamp(requested.Width, Math.Min(MinimumWidth, maxWidth), maxWidth),
            Math.Clamp(requested.Height, Math.Min(MinimumHeight, maxHeight), maxHeight));
    }

    public static Rect Place(Rect anchor, Size host, Size requested)
    {
        var fitted = Fit(requested, host);
        var width = fitted.Width;
        var height = fitted.Height;
        var left = Math.Clamp(anchor.X + anchor.Width / 2 - width / 2, Edge,
            Math.Max(Edge, host.Width - width - Edge));
        var below = anchor.Bottom + 12;
        var above = anchor.Top - height - 12;
        var top = below + height <= host.Height - Edge ? below : above >= Edge ? above
            : Math.Clamp(anchor.Y + anchor.Height / 2 - height / 2, Edge,
                Math.Max(Edge, host.Height - height - Edge));
        return new Rect(left, top, width, height);
    }
}
