using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Models;
using ModernLauncher.Services;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DragEventArgs = System.Windows.DragEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ModernLauncher;

/// <summary>
/// Several links and folders on one desk: Ctrl+click to pick, Ctrl+A for all, Esc to clear.
/// Dragging a picked tile moves all of them, keeping their arrangement where there is room.
/// </summary>
public partial class MainWindow
{
    private const string MultiDragFormat = "ModernLauncher.MultipleIds";
    private readonly HashSet<Guid> _selection = new();
    private (Guid Page, Guid Desk)? _selectionDesk;

    internal IReadOnlyCollection<Guid> Selection => _selection;

    /// <summary>The selection belongs to one desk; looking at another one clears it.</summary>
    private void KeepSelectionFor(Guid pageId, Guid deskId)
    {
        if (_selectionDesk != (pageId, deskId)) _selection.Clear();
        _selectionDesk = (pageId, deskId);
        var present = DeskGrid.Entries(CurrentPage, CurrentDesk).Select(e => e.Id).ToHashSet();
        _selection.IntersectWith(present);
    }

    internal void ToggleSelection(Guid id)
    {
        if (!_selection.Remove(id)) _selection.Add(id);
        RenderGroups();
    }

    internal void SelectAll()
    {
        _selection.Clear();
        _selection.UnionWith(DeskGrid.Entries(CurrentPage, CurrentDesk).Select(e => e.Id));
        RenderGroups();
        if (_selection.Count > 0) SetStatus($"{_selection.Count} 件を選択しました（Esc で解除）");
    }

    internal bool ClearSelection()
    {
        if (_selection.Count == 0) return false;
        _selection.Clear();
        RenderGroups();
        return true;
    }

    private void MarkSelected(Button tile, Guid id)
    {
        if (!_selection.Contains(id)) return;
        var accent = (Pal("AccentBrush")).Color;
        tile.Background = new System.Windows.Media.SolidColorBrush(accent) { Opacity = 0.28 };
        System.Windows.Automation.AutomationProperties.SetItemStatus(tile, "選択中");
    }

    /// <summary>Ctrl+click picks instead of opening; right-click on a picked tile acts on the whole selection.</summary>
    private void EnableSelection(Button tile, Guid id)
    {
        tile.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            ToggleSelection(id);
        };
        tile.PreviewMouseRightButtonDown += (_, _) =>
        {
            if (_selection.Count > 1 && _selection.Contains(id)) tile.ContextMenu = BuildSelectionMenu();
        };
    }

    private List<(Guid Id, bool Folder)> SelectedEntries()
        => DeskGrid.Entries(CurrentPage, CurrentDesk).Where(e => _selection.Contains(e.Id))
            .OrderBy(e => e.Cell?.Row ?? int.MaxValue).ThenBy(e => e.Cell?.Column ?? int.MaxValue)
            .Select(e => (e.Id, e.IsFolder)).ToList();

    private ContextMenu BuildSelectionMenu()
    {
        var entries = SelectedEntries();
        var menu = CreateMenu();
        menu.Items.Add(new MenuItem { Header = $"選択した {entries.Count} 件", IsEnabled = false });
        var links = DeskGrid.Entries(CurrentPage, CurrentDesk).Where(e => e.Item is { IsSticky: false } && _selection.Contains(e.Id))
            .OrderBy(e => e.Cell?.Row ?? int.MaxValue).ThenBy(e => e.Cell?.Column ?? int.MaxValue).Select(e => e.Item!).ToList();
        if (links.Count > 0)
            AddMenu(menu, $"まとめて開く（リンク {links.Count} 件）", () => OpenItems("選択した項目", links));
        AddMenu(menu, "選択を解除", () => ClearSelection());
        ((MenuItem)menu.Items[^1]).InputGestureText = "Esc";
        menu.Items.Add(new Separator());
        AddMenu(menu, "削除", () => DeleteSelection(entries));
        ((MenuItem)menu.Items[^1]).InputGestureText = "Del";
        return menu;
    }

    /// <summary>Del key: same as the selection menu's 削除 (with confirmation).</summary>
    private bool DeleteSelectionByKey()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0) return false;
        DeleteSelection(entries);
        return true;
    }

    private void DeleteSelection(List<(Guid Id, bool Folder)> entries)
    {
        var folders = entries.Count(e => e.Folder);
        var message = $"選択した {entries.Count} 件を削除しますか？" +
            (folders > 0 ? "\n仮想フォルダは中身ごと削除します。" : "") + "\n元ファイルは削除しません。直後なら「元に戻す」で戻せます。";
        if (!Confirm(message)) return;
        var pageId = CurrentPage.Id;
        if (Mutate(s => RemoveEntries(s, pageId, entries), $"{entries.Count} 件を削除しました"))
            ClearSelection();
    }

    private static void RemoveEntries(LauncherState state, Guid pageId, IEnumerable<(Guid Id, bool Folder)> entries)
    {
        var groups = state.Pages.First(p => p.Id == pageId).Groups;
        var deleted = entries.Where(e => e.Folder).Select(e => e.Id).ToHashSet();
        while (true)
        {
            var count = deleted.Count;
            deleted.UnionWith(groups.Where(g => g.ParentId.HasValue && deleted.Contains(g.ParentId.Value)).Select(g => g.Id).ToList());
            if (count == deleted.Count) break;
        }
        groups.RemoveAll(g => deleted.Contains(g.Id));
        var items = entries.Where(e => !e.Folder).Select(e => e.Id).ToHashSet();
        foreach (var group in groups) group.Items.RemoveAll(i => items.Contains(i.Id));
    }

    private static string EncodeSelection(IEnumerable<(Guid Id, bool Folder)> entries)
        => string.Join(",", entries.Select(e => (e.Folder ? "f:" : "i:") + e.Id));

    private static List<(Guid Id, bool Folder)> DecodeSelection(System.Windows.IDataObject data)
    {
        var result = new List<(Guid, bool)>();
        if (!data.GetDataPresent(MultiDragFormat) || data.GetData(MultiDragFormat) is not string raw) return result;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (part.Length > 2 && Guid.TryParse(part[2..], out var id)) result.Add((id, part[0] == 'f'));
        return result;
    }

    /// <summary>Why the entries cannot go into a desk, or null when they can.</summary>
    private string? CannotMove(LauncherState state, IEnumerable<(Guid Id, bool Folder)> entries, Guid pageId, Guid deskId)
    {
        var page = state.Pages.First(p => p.Id == pageId);
        var desk = page.Groups.First(g => g.Id == deskId);
        foreach (var (id, folder) in entries.Where(e => e.Folder))
        {
            if (state.Pages.FirstOrDefault(p => p.Groups.Any(g => g.Id == id)) is not { } source) continue;
            var moving = source.Groups.First(g => g.Id == id);
            for (var at = desk; ; at = page.Groups.First(g => g.Id == at.ParentId))
            {
                if (at.Id == id) return "フォルダを自分の中へは移せません。";
                if (!at.ParentId.HasValue) break;
            }
            if (DeskLayout.Depth(page, desk) + DeskLayout.Height(source, moving) > DeskLayout.MaxFolderDepth)
                return "フォルダは2段までです。ここには移せません。";
        }
        return null;
    }

    /// <summary>
    /// Moves several entries into one desk. With a drop cell, the anchor lands there and the others keep their
    /// offsets from it where those cells are free, otherwise the nearest free cell.
    /// </summary>
    internal bool MoveEntries(List<(Guid Id, bool Folder)> entries, Guid pageId, Guid deskId, Guid? anchor, Cell? cell, int columns, string message)
    {
        if (CannotMove(_state, entries, pageId, deskId) is { } reason)
        {
            SetStatus(reason);
            return false;
        }
        var originals = _state.Pages.SelectMany(p => p.Groups.Where(g => !g.IsDeskRoot).Select(g => (g.Id, Cell: g.Column.HasValue && g.Row.HasValue ? new Cell(g.Column.Value, g.Row.Value) : (Cell?)null))
                .Concat(p.Groups.SelectMany(g => g.Items).Select(i => (i.Id, Cell: i.Column.HasValue && i.Row.HasValue ? new Cell(i.Column.Value, i.Row.Value) : (Cell?)null))))
            .ToDictionary(e => e.Id, e => e.Cell);
        var ordered = entries.OrderBy(e => e.Id == anchor ? 0 : 1).ToList();
        return Mutate(s =>
        {
            foreach (var (id, folder) in ordered) WorkspaceMoves.Move(s, id, folder, pageId, deskId);
            var page = s.Pages.First(p => p.Id == pageId);
            var desk = page.Groups.First(g => g.Id == deskId);
            if (cell is { } drop)
            {
                var moving = ordered.Select(e => e.Id).ToHashSet();
                var all = DeskGrid.Entries(page, desk);
                var occupied = DeskGrid.Occupied(all.Where(e => !moving.Contains(e.Id)));
                var origin = anchor is { } a && originals.GetValueOrDefault(a) is { } anchorCell ? anchorCell : drop;
                foreach (var (id, _) in ordered)
                {
                    var from = originals.GetValueOrDefault(id) ?? origin;
                    var wanted = new Cell(Math.Clamp(drop.Column + from.Column - origin.Column, 0, Math.Max(0, columns - 1)),
                        Math.Max(0, drop.Row + from.Row - origin.Row));
                    var moved = all.First(e => e.Id == id);
                    var placed = DeskGrid.NearestFree(occupied, wanted, columns, moved.Span);
                    moved.Cell = placed;
                    occupied.UnionWith(DeskGrid.Covered(placed, moved.Span));
                }
            }
            foreach (var (id, _) in ordered) BringToFront(s, pageId, deskId, id);
        }, message);
    }

    private bool DropSelection(DragEventArgs e, Guid pageId, Guid deskId, Cell? cell, int columns)
    {
        var entries = DecodeSelection(e.Data);
        if (entries.Count == 0) return false;
        e.Handled = true;
        var ok = MoveEntries(entries, pageId, deskId, DraggedId(e.Data), cell, columns, $"{entries.Count} 件を移動しました");
        e.Effects = ok ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
        if (ok) _selection.Clear();
        return true;
    }
}
