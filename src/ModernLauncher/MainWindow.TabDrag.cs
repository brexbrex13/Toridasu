using System.Windows;
using System.Windows.Threading;
using ModernLauncher.Models;
using ModernLauncher.Services;
using Button = System.Windows.Controls.Button;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;

namespace ModernLauncher;

public partial class MainWindow
{
    private readonly DispatcherTimer _tabHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Guid? _tabHoverId;

    private void ConfigureTabDrop(Button button, Guid pageId)
    {
        button.AllowDrop = true;
        button.DragOver += (_, e) => HandleTabDragOver(button, pageId, e);
        button.DragLeave += (_, _) => { if (_tabHoverId == pageId) StopTabHover(); };
        button.Drop += (_, e) => DropOnTab(pageId, e);
    }

    private void HandleTabDragOver(Button button, Guid pageId, DragEventArgs e)
    {
        DeskDragOver(e);
        if (_state.ActivePageId == pageId || _tabHoverId == pageId || e.Effects == DragDropEffects.None) return;
        StopTabHover();
        _tabHoverId = pageId;
        button.Background = Pal("DropTargetBrush");
        _tabHoverTimer.Start();
    }

    private void StopTabHover()
    {
        _tabHoverTimer.Stop();
        if (_tabHoverId.HasValue && TabHost.Children.OfType<Button>().FirstOrDefault(b => b.Tag is Guid id && id == _tabHoverId) is { } tab)
            tab.Background = _tabHoverId == _state.ActivePageId ? Pal("SelectedBrush")
                : System.Windows.Media.Brushes.Transparent;
        _tabHoverId = null;
    }

    private bool ForwardTabDrag(DragEventArgs e, bool drop)
    {
        // A small window can place the folder card over the tab strip.
        // Only exposed backdrop may forward to the tabs behind the overlay.
        if (ActiveFolderCard() is { } card && new Rect(card.RenderSize).Contains(e.GetPosition(card)))
            return false;
        var point = e.GetPosition(TabHost);
        var tab = TabHost.Children.OfType<Button>().FirstOrDefault(b =>
            new Rect(b.TranslatePoint(new System.Windows.Point(), TabHost), b.RenderSize).Contains(point));
        if (tab?.Tag is not Guid pageId) return false;
        if (drop) DropOnTab(pageId, e);
        else HandleTabDragOver(tab, pageId, e);
        return true;
    }

    private void DropOnTab(Guid pageId, DragEventArgs e)
    {
        StopTabHover();
        e.Handled = true;
        if (DecodeSelection(e.Data) is { Count: > 0 } several)
        {
            var root = _state.Pages.First(p => p.Id == pageId).Groups.First(g => g.IsDeskRoot).Id;
            var moved = MoveEntries(several, pageId, root, null, null, 1, $"{several.Count} 件をワークスペースへ移動しました");
            e.Effects = moved ? DragDropEffects.Move : DragDropEffects.None;
            if (moved) { _selection.Clear(); Mutate(s => s.ActivePageId = pageId, null); OpenDesk(null); }
            return;
        }
        var kind = e.Data.GetDataPresent(FolderDragFormat) ? FolderDragFormat : ItemDragFormat;
        bool success;
        if (e.Data.GetData(kind) is string raw && Guid.TryParse(raw, out var id))
        {
            success = Mutate(s =>
            {
                var root = s.Pages.First(p => p.Id == pageId).Groups.First(g => g.IsDeskRoot);
                WorkspaceMoves.Move(s, id, kind == FolderDragFormat, pageId, root.Id);
                BringToFront(s, pageId, root.Id, id);
                s.ActivePageId = pageId;
            }, "ワークスペースへ移動しました");
            e.Effects = success ? DragDropEffects.Move : DragDropEffects.None;
        }
        else
        {
            var targets = ReadExternalTargets(e.Data);
            success = targets.Count > 0 && Mutate(s =>
            {
                var root = s.Pages.First(p => p.Id == pageId).Groups.First(g => g.IsDeskRoot);
                root.Items.AddRange(targets.Select(t => new LauncherItem { Name = LauncherService.SuggestedName(t), Target = t }));
                s.ActivePageId = pageId;
            }, "リンクを登録しました");
            e.Effects = success ? DragDropEffects.Copy : DragDropEffects.None;
        }
        if (success) OpenDesk(null);
    }

    private void OnTabHover(object? sender, EventArgs e)
    {
        _tabHoverTimer.Stop();
        if (!_tabHoverId.HasValue || !_state.Pages.Any(p => p.Id == _tabHoverId)) return;
        // View-only until Drop commits a move. A cancelled internal drag restores its source view.
        PreviewWorkspace(_tabHoverId.Value);
    }

    internal void PreviewWorkspace(Guid pageId)
    {
        _state.ActivePageId = pageId;
        _openDeskId = null;
        SearchBox.Clear();
        Render();
    }

    internal void BeginWorkspaceDrag() => _dragging = true;

    internal void EndWorkspaceDrag(Guid sourcePage, Guid? sourceFolder, bool committed)
    {
        try
        {
            if (!committed)
            {
                _state.ActivePageId = sourcePage;
                _deskPageId = sourcePage;
                _openDeskId = sourceFolder;
                Render();
            }
        }
        finally { _dragging = false; StopTabHover(); }
    }
}
