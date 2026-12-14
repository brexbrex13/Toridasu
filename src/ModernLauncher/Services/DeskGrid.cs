using ModernLauncher.Models;

namespace ModernLauncher.Services;

internal readonly record struct Cell(int Column, int Row);

/// <summary>Sizes for one display density. A tile is centred inside its cell.</summary>
internal sealed record DeskMetrics(double CellWidth, double CellHeight, double TileWidth, double TileHeight,
    double IconSize, double FontSize, int Lines);

/// <summary>One link or virtual folder placed on a desk.</summary>
internal sealed class DeskEntry
{
    public LauncherGroup? Folder { get; init; }
    public LauncherItem? Item { get; init; }
    public Guid Id => Folder?.Id ?? Item!.Id;
    public bool IsFolder => Folder is not null;
    public long Order => (Folder is not null ? Folder.DeskOrder : Item!.DeskOrder) ?? long.MaxValue;
    /// <summary>Cells per side: 1 normally, 2 or 3 for a link the user enlarged. Folders are always 1.</summary>
    public int Span => DeskGrid.ClampSpan(Item?.Span);

    public Cell? Cell
    {
        get
        {
            var column = Folder is not null ? Folder.Column : Item!.Column;
            var row = Folder is not null ? Folder.Row : Item!.Row;
            return column.HasValue && row.HasValue ? new Cell(column.Value, row.Value) : null;
        }
        set
        {
            if (Folder is not null) { Folder.Column = value?.Column; Folder.Row = value?.Row; }
            else { Item!.Column = value?.Column; Item.Row = value?.Row; }
        }
    }
}

/// <summary>
/// Snap-to-cell placement. Positions are saved as cell addresses, never as pixels, so changing the
/// window size or density keeps every item where it was. Two entries never share a cell.
/// </summary>
internal static class DeskGrid
{
    /// <summary>Below this the window refuses to shrink further.</summary>
    public const double MinimumScale = 0.6;
    /// <summary>Below this names are hidden and shown as tool tips instead.</summary>
    public const double NameScale = 0.75;
    public const int MaxIndex = 999;
    public const int MaxSpan = 3;

    public static int ClampSpan(int? span) => span is >= 2 and <= MaxSpan ? span.Value : 1;

    /// <summary>The cells a tile of <paramref name="span"/>×<paramref name="span"/> covers from its top-left cell.</summary>
    public static IEnumerable<Cell> Covered(Cell origin, int span)
    {
        for (var row = 0; row < span; row++)
        for (var column = 0; column < span; column++)
            yield return new Cell(origin.Column + column, origin.Row + row);
    }

    /// <summary>Every cell taken by the placed entries, including the extra cells of enlarged links.</summary>
    public static HashSet<Cell> Occupied(IEnumerable<DeskEntry> entries)
    {
        var occupied = new HashSet<Cell>();
        foreach (var entry in entries)
            if (entry.Cell is { } cell) occupied.UnionWith(Covered(cell, entry.Span));
        return occupied;
    }

    private static bool Fits(ISet<Cell> occupied, Cell origin, int span, int width) =>
        origin.Column >= 0 && origin.Row >= 0 && origin.Column + span <= width && origin.Row + span - 1 <= MaxIndex &&
        Covered(origin, span).All(c => !occupied.Contains(c));
    public static readonly string[] Densities = { "Large", "Medium", "Small" };

    // Large matches the v4 tiles exactly. The others were tuned on screen (see the PR).
    public static DeskMetrics Metrics(string? density) => density switch
    {
        "Medium" => new(78, 66, 72, 60, 28, 11, 2),
        "Small" => new(70, 50, 66, 46, 24, 10.5, 1),
        _ => new(91, 78, 83, 70, 36, 11.5, 2)
    };

    public static List<DeskEntry> Entries(LauncherPage page, LauncherGroup desk)
    {
        var parent = desk.IsDeskRoot ? null : (Guid?)desk.Id;
        return page.Groups.Where(g => !g.IsDeskRoot && g.ParentId == parent)
            .Select(g => new DeskEntry { Folder = g })
            .Concat(desk.Items.Select(i => new DeskEntry { Item = i }))
            .OrderBy(e => e.Order).ToList();
    }

    public static (int Columns, int Rows) Extent(IEnumerable<DeskEntry> entries)
    {
        var columns = 0;
        var rows = 0;
        foreach (var entry in entries)
        {
            if (entry.Cell is not { } cell) continue;
            columns = Math.Max(columns, cell.Column + entry.Span);
            rows = Math.Max(rows, cell.Row + entry.Span);
        }
        return (columns, rows);
    }

    public static int FitCount(double length, double cell) => Math.Max(1, (int)Math.Floor(length / cell));

    /// <summary>Scale that shows every used cell inside the available area (never above 1).</summary>
    public static double Scale(DeskMetrics metrics, (int Columns, int Rows) extent, double width, double height)
    {
        var scale = 1d;
        if (extent.Columns * metrics.CellWidth > width) scale = Math.Min(scale, width / (extent.Columns * metrics.CellWidth));
        if (extent.Rows * metrics.CellHeight > height) scale = Math.Min(scale, height / (extent.Rows * metrics.CellHeight));
        return Math.Max(0.05, scale);
    }

    public static Cell FromPoint(double x, double y, DeskMetrics metrics)
        => new(Math.Clamp((int)Math.Floor(x / metrics.CellWidth), 0, MaxIndex),
            Math.Clamp((int)Math.Floor(y / metrics.CellHeight), 0, MaxIndex));

    /// <summary>
    /// The free cell closest to <paramref name="wanted"/> (straight-line distance, ties go to the
    /// upper-left). Columns stay within <paramref name="columns"/> unless the wanted cell is beyond it.
    /// </summary>
    public static Cell NearestFree(ISet<Cell> occupied, Cell wanted, int columns, int span = 1)
    {
        var width = Math.Max(Math.Max(Math.Max(1, columns), wanted.Column + 1), span);
        if (Fits(occupied, wanted, span, width)) return wanted;
        Cell? best = null;
        var bestDistance = int.MaxValue;
        var limit = int.MaxValue;
        for (var ring = 1; ring <= MaxIndex && ring <= limit; ring++)
        {
            for (var row = wanted.Row - ring; row <= wanted.Row + ring; row++)
            for (var column = wanted.Column - ring; column <= wanted.Column + ring; column++)
            {
                if (Math.Max(Math.Abs(row - wanted.Row), Math.Abs(column - wanted.Column)) != ring) continue;
                if (row < 0 || row > MaxIndex || column < 0 || column >= width) continue;
                var cell = new Cell(column, row);
                if (!Fits(occupied, cell, span, width)) continue;
                var distance = (row - wanted.Row) * (row - wanted.Row) + (column - wanted.Column) * (column - wanted.Column);
                if (best is null || distance < bestDistance ||
                    distance == bestDistance && (row < best.Value.Row || row == best.Value.Row && column < best.Value.Column))
                {
                    best = cell;
                    bestDistance = distance;
                }
            }
            // A cell in a later ring can still be nearer, up to ring * sqrt(2).
            if (best is not null && limit == int.MaxValue) limit = (int)Math.Ceiling(Math.Sqrt(bestDistance));
        }
        return best ?? throw new InvalidOperationException("空いているマスがありません。");
    }

    public static Cell FirstFree(ISet<Cell> occupied, int columns, int span = 1)
    {
        columns = Math.Max(span, Math.Max(1, columns));
        for (var index = 0; ; index++)
        {
            var cell = new Cell(index % columns, index / columns);
            if (cell.Row > MaxIndex) throw new InvalidOperationException("空いているマスがありません。");
            if (Fits(occupied, cell, span, columns)) return cell;
        }
    }

    /// <summary>Keeps valid, unique cells and gives the rest the first free cells in reading order.</summary>
    public static void AssignCells(LauncherPage page, LauncherGroup desk, int columns)
    {
        var occupied = new HashSet<Cell>();
        var entries = Entries(page, desk);
        foreach (var entry in entries)
        {
            if (entry.Cell is not { } cell || cell.Column is < 0 or > MaxIndex || cell.Row is < 0 or > MaxIndex ||
                cell.Row + entry.Span - 1 > MaxIndex || Covered(cell, entry.Span).Any(occupied.Contains))
            {
                entry.Cell = null;
                continue;
            }
            occupied.UnionWith(Covered(cell, entry.Span));
        }
        foreach (var entry in entries.Where(e => e.Cell is null))
        {
            var cell = FirstFree(occupied, columns, entry.Span);
            occupied.UnionWith(Covered(cell, entry.Span));
            entry.Cell = cell;
        }
    }

    /// <summary>"詰めて並べ直す": keep the reading order, remove the gaps.</summary>
    public static void Compact(LauncherPage page, LauncherGroup desk, int columns)
    {
        columns = Math.Max(1, columns);
        var ordered = Entries(page, desk)
            .OrderBy(e => e.Cell?.Row ?? int.MaxValue).ThenBy(e => e.Cell?.Column ?? int.MaxValue)
            .ThenBy(e => e.Order).ToList();
        // Filling in reading order gives the same result as before when every tile is one cell.
        var occupied = new HashSet<Cell>();
        foreach (var entry in ordered)
        {
            var cell = FirstFree(occupied, columns, entry.Span);
            occupied.UnionWith(Covered(cell, entry.Span));
            entry.Cell = cell;
        }
    }

    /// <summary>
    /// v3 → v4. Each old relative position is mapped onto the Large grid of the board it was drawn on
    /// at the saved window size. On collisions the front-most entry keeps its cell. Old X/Y stay as
    /// they are so an older build can still read the backup. Returns how many entries moved.
    /// </summary>
    public static int MigrateFromCoordinates(LauncherState state)
    {
        var large = Metrics("Large");
        // Window chrome around the desk viewport: 1px border, 10px side margins, header 44 + tabs 32 + 6.
        var viewportWidth = Math.Max(300, state.Width - 22);
        var viewportHeight = Math.Max(180, state.Height - 84);
        var moved = 0;
        foreach (var page in state.Pages)
        foreach (var desk in page.Groups)
        {
            var entries = Entries(page, desk);
            double boardWidth, boardHeight;
            if (desk.IsDeskRoot)
            {
                boardWidth = viewportWidth;
                boardHeight = viewportHeight;
            }
            else
            {
                var size = FolderPopupLayout.Fit(LegacyPopupSize(desk, entries.Count),
                    new System.Windows.Size(Math.Max(1, state.Width - 2), Math.Max(1, state.Height - 2)));
                boardWidth = size.Width - 42;
                boardHeight = size.Height - 42 - 32;
            }
            var columns = FitCount(boardWidth, large.CellWidth);
            var rows = FitCount(boardHeight, large.CellHeight);
            if (desk.ViewMode != "List" && entries.Count > Math.Min(24, columns * rows))
                rows = FitCount(boardHeight - 26, large.CellHeight); // The old pager took this much space.
            var occupied = new HashSet<Cell>();
            static double? X(DeskEntry e) => e.IsFolder ? e.Folder!.X : e.Item!.X;
            static double? Y(DeskEntry e) => e.IsFolder ? e.Folder!.Y : e.Item!.Y;
            var manual = entries.Where(e => !(e.IsFolder ? e.Folder!.AutoPosition : e.Item!.AutoPosition) &&
                    X(e).HasValue && Y(e).HasValue)
                .OrderByDescending(e => e.IsFolder ? e.Folder!.ZIndex : e.Item!.ZIndex).ThenBy(e => e.Order).ToList();
            foreach (var entry in manual)
            {
                // Old X/Y ran from 0 (left/top tile) to 1 (right/bottom tile) across the board, so
                // they map onto the cells that fit there; an edge tile stays in the edge cell.
                var wanted = new Cell(
                    (int)Math.Round(X(entry)!.Value * (columns - 1), MidpointRounding.AwayFromZero),
                    (int)Math.Round(Y(entry)!.Value * (rows - 1), MidpointRounding.AwayFromZero));
                var cell = NearestFree(occupied, wanted, columns);
                if (cell != wanted) moved++;
                occupied.Add(cell);
                entry.Cell = cell;
            }
            foreach (var entry in entries.Except(manual))
            {
                var cell = FirstFree(occupied, columns);
                occupied.Add(cell);
                entry.Cell = cell;
            }
            if (desk.ViewMode == "Grid") desk.ViewMode = "Free";
        }
        return moved;
    }

    private static System.Windows.Size LegacyPopupSize(LauncherGroup folder, int entryCount)
    {
        var width = Math.Max(430, Math.Clamp(entryCount, 4, 6) * 91 + 40);
        var height = Math.Max(320, Math.Ceiling(entryCount / Math.Max(1, Math.Floor((width - 40) / 91d))) * 78 + 88);
        return new System.Windows.Size(folder.PopupWidth ?? width, folder.PopupHeight ?? height);
    }
}
