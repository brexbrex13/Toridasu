using System.IO;
using ModernLauncher.Models;

namespace ModernLauncher.Services;

internal static class DeskLayout
{
    public const int CurrentSchema = 4;
    /// <summary>Columns used for automatic placement when no window size is known.</summary>
    public const int DefaultColumns = 6;

    /// <summary>
    /// Adds missing desk roots and orders, migrates older data to cell addresses and gives every new
    /// entry a free cell. <paramref name="columns"/> says how many columns a desk shows at scale 1.
    /// Returns how many entries the migration had to move to another cell.
    /// </summary>
    public static int EnsureRoots(LauncherState state, Func<LauncherPage, LauncherGroup, int>? columns = null)
    {
        foreach (var page in state.Pages)
        {
            if (!page.Groups.Any(g => g.IsDeskRoot))
                page.Groups.Add(new LauncherGroup { Name = page.Name, IsDeskRoot = true });
            foreach (var desk in page.Groups)
            {
                var folders = page.Groups.Where(g => !g.IsDeskRoot &&
                    g.ParentId == (desk.IsDeskRoot ? null : (Guid?)desk.Id)).ToList();
                var next = folders.Select(g => g.DeskOrder ?? -1)
                    .Concat(desk.Items.Select(i => i.DeskOrder ?? -1)).DefaultIfEmpty(-1).Max() + 1;
                foreach (var folder in folders) folder.DeskOrder ??= next++;
                foreach (var item in desk.Items) item.DeskOrder ??= next++;
            }
        }
        var moved = state.SchemaVersion < CurrentSchema ? DeskGrid.MigrateFromCoordinates(state) : 0;
        FlattenDeepFolders(state);
        state.SchemaVersion = CurrentSchema;
        foreach (var page in state.Pages)
        foreach (var desk in page.Groups)
        {
            if (desk.ViewMode == "Grid") desk.ViewMode = "Free";
            DeskGrid.AssignCells(page, desk, columns?.Invoke(page, desk) ?? DefaultColumns);
        }
        return moved;
    }

    /// <summary>Folders nest two levels deep at most: desk → folder → sub-folder.</summary>
    public const int MaxFolderDepth = 2;

    /// <summary>Desk root is 0, a folder on the desk is 1, a folder inside it is 2.</summary>
    public static int Depth(LauncherPage page, LauncherGroup group)
    {
        var depth = 0;
        for (var current = group; !current.IsDeskRoot && current.ParentId is { } parent; depth++)
            current = page.Groups.FirstOrDefault(g => g.Id == parent) ?? page.Groups.First(g => g.IsDeskRoot);
        return group.IsDeskRoot ? 0 : depth + 1;
    }

    /// <summary>Levels a folder occupies including its sub-folders (a folder without sub-folders is 1).</summary>
    public static int Height(LauncherPage page, LauncherGroup folder)
        => 1 + page.Groups.Where(g => g.ParentId == folder.Id).Select(g => Height(page, g)).DefaultIfEmpty(0).Max();

    /// <summary>Whether <paramref name="folder"/> may be placed on <paramref name="desk"/> without a third level.</summary>
    public static bool CanHold(LauncherPage page, LauncherGroup desk, LauncherGroup folder)
        => Depth(page, desk) + Height(page, folder) <= MaxFolderDepth;

    /// <summary>
    /// Folders deeper than two levels (from older data) move up to sit directly in their top-level
    /// folder. Links, IDs and contents stay with them.
    /// </summary>
    public static void FlattenDeepFolders(LauncherState state)
    {
        foreach (var page in state.Pages)
            while (page.Groups.FirstOrDefault(g => !g.IsDeskRoot && Depth(page, g) > MaxFolderDepth) is { } deep)
            {
                var top = deep;
                while (page.Groups.FirstOrDefault(g => g.Id == top.ParentId) is { IsDeskRoot: false } parent)
                    top = parent;
                deep.ParentId = top.Id;
                deep.Column = null;
                deep.Row = null;
            }
    }

    public static void Validate(LauncherState state)
    {
        var ids = new HashSet<Guid>();
        foreach (var page in state.Pages)
        {
            if (!ids.Add(page.Id) || page.Groups.Count(g => g.IsDeskRoot) > 1)
                throw new InvalidDataException("デスクの識別子・ルートが重複しています。");
            foreach (var group in page.Groups)
            {
                if (!ids.Add(group.Id) || group.IsDeskRoot && group.ParentId.HasValue)
                    throw new InvalidDataException("仮想フォルダの構造が不正です。");
                var visited = new HashSet<Guid> { group.Id };
                var parent = group.ParentId;
                while (parent.HasValue)
                {
                    var ancestor = page.Groups.FirstOrDefault(g => g.Id == parent);
                    if (ancestor is null || ancestor.IsDeskRoot || !visited.Add(ancestor.Id))
                        throw new InvalidDataException("仮想フォルダの親が不正、または循環しています。");
                    parent = ancestor.ParentId;
                }
                if (group.ViewMode is not ("Free" or "Grid" or "List"))
                    throw new InvalidDataException("未対応の表示方法です。");
                if (!DeskGrid.Densities.Contains(group.Density))
                    throw new InvalidDataException("未対応のアイコンサイズです。");
                ValidatePosition(group.X, group.Y);
                ValidateCell(group.Column, group.Row);
                ValidatePopupSize(group);
                foreach (var item in group.Items)
                {
                    if (!ids.Add(item.Id)) throw new InvalidDataException("リンクの識別子が重複しています。");
                    ValidatePosition(item.X, item.Y);
                    ValidateCell(item.Column, item.Row);
                }
            }
        }
    }

    private static void ValidatePopupSize(LauncherGroup group)
    {
        if (!group.PopupWidth.HasValue && !group.PopupHeight.HasValue) return;
        if (group.PopupWidth is not double width || group.PopupHeight is not double height ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width < FolderPopupLayout.MinimumWidth || width > 1600 ||
            height < FolderPopupLayout.MinimumHeight || height > 1300)
            throw new InvalidDataException("仮想フォルダの表示サイズが不正です。");
    }

    private static void ValidatePosition(double? x, double? y)
    {
        if (x.HasValue != y.HasValue || x.HasValue &&
            (!double.IsFinite(x.Value) || !double.IsFinite(y!.Value) ||
             x < 0 || x > 1 || y < 0 || y > 1))
            throw new InvalidDataException("リンクの座標が表示領域外です。");
    }

    private static void ValidateCell(int? column, int? row)
    {
        if (column.HasValue != row.HasValue ||
            column is < 0 or > DeskGrid.MaxIndex || row is < 0 or > DeskGrid.MaxIndex)
            throw new InvalidDataException("リンクの番地が不正です。");
    }
}
