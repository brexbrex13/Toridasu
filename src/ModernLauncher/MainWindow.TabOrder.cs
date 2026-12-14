using System.Windows;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;

namespace ModernLauncher;

/// <summary>
/// "並べ替え": while it is on, tabs are dragged into a new order (and clicking them does nothing else);
/// "完了" or Esc ends it. Outside this mode a drag on the tab strip keeps its usual meaning.
/// </summary>
public partial class MainWindow
{
    private bool _tabReorder;
    private Guid? _reorderDragged;
    private TabInsertAdorner? _reorderMarker;

    internal bool IsReorderingTabs => _tabReorder;

    internal void StartTabReorder()
    {
        _tabReorder = true;
        RenderTabs();
        SetStatus("タブをドラッグして並べ替えます。終わったら「完了」か Esc", persistent: true);
    }

    internal void EndTabReorder()
    {
        if (!_tabReorder) return;
        _tabReorder = false;
        _reorderDragged = null;
        HideReorderMarker();
        RenderTabs();
        SetStatus("並べ替えを終えました");
    }

    /// <summary>A tab in reorder mode: pressing picks it up, a line shows where it will land, releasing puts it there.</summary>
    private void ConfigureTabReorder(Button button, Guid id)
    {
        button.Cursor = System.Windows.Input.Cursors.SizeAll;
        button.ToolTip = "ドラッグして並べ替え";
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _reorderDragged = id;
            button.Opacity = 0.45;
            button.CaptureMouse();
            ShowReorderMarker(e.GetPosition(TabHost));
            e.Handled = true;
        };
        button.PreviewMouseMove += (_, e) =>
        {
            if (_reorderDragged == id) ShowReorderMarker(e.GetPosition(TabHost));
        };
        button.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_reorderDragged != id) return;
            e.Handled = true;
            var gap = GapAt(e.GetPosition(TabHost));
            _reorderDragged = null;
            button.ReleaseMouseCapture();
            HideReorderMarker();
            if (!MovePageToGap(id, gap)) RenderTabs();
        };
        button.LostMouseCapture += (_, _) =>
        {
            button.Opacity = 1;
            if (_reorderDragged == id) { _reorderDragged = null; HideReorderMarker(); }
        };
    }

    private List<(Guid Id, Rect Bounds)> TabBounds() =>
        TabHost.Children.OfType<Button>().Where(b => b.Tag is Guid)
            .Select(b => ((Guid)b.Tag, b.TransformToAncestor(TabHost).TransformBounds(new Rect(b.RenderSize)))).ToList();

    /// <summary>The gap a point falls into: 0 is before the first tab, N after the last. Each tab splits at its middle.</summary>
    private int GapAt(System.Windows.Point point)
    {
        var vertical = IsVertical(_state);
        var tabs = TabBounds();
        for (var i = 0; i < tabs.Count; i++)
        {
            var b = tabs[i].Bounds;
            var mid = vertical ? b.Top + b.Height / 2 : b.Left + b.Width / 2;
            if ((vertical ? point.Y : point.X) < mid) return i;
        }
        return tabs.Count;
    }

    private void ShowReorderMarker(System.Windows.Point point)
    {
        var tabs = TabBounds();
        if (tabs.Count == 0 || _reorderDragged is not { } dragged) return;
        var vertical = IsVertical(_state);
        BringGapIntoView(point, vertical);
        var gap = GapAt(point);
        var from = tabs.FindIndex(t => t.Id == dragged);
        // Right beside itself nothing would change, so no line there.
        var noChange = gap == from || gap == from + 1;
        double Start(Rect r) => vertical ? r.Top : r.Left;
        double End(Rect r) => vertical ? r.Bottom : r.Right;
        var pos = gap == 0 ? Start(tabs[0].Bounds) - 2
            : gap == tabs.Count ? End(tabs[^1].Bounds) + 2
            : (End(tabs[gap - 1].Bounds) + Start(tabs[gap].Bounds)) / 2;
        var across = tabs[Math.Min(gap, tabs.Count - 1)].Bounds;
        if (_reorderMarker is null)
        {
            if (System.Windows.Documents.AdornerLayer.GetAdornerLayer(TabHost) is not { } layer) return;
            _reorderMarker = new TabInsertAdorner(TabHost);
            layer.Add(_reorderMarker);
        }
        _reorderMarker.Update(noChange ? null : (pos, vertical ? across.Left : across.Top, vertical ? across.Right : across.Bottom),
            vertical, Pal("AccentBrush"));
    }

    /// <summary>For tests: holds a tab as if dragged to a gap and reports whether the line is shown.</summary>
    internal bool PreviewReorderGap(Guid id, int gap)
    {
        var tabs = TabBounds();
        _reorderDragged = id;
        var vertical = IsVertical(_state);
        var b = gap < tabs.Count ? tabs[gap].Bounds : tabs[^1].Bounds;
        var point = gap < tabs.Count
            ? new System.Windows.Point(vertical ? b.Left + 4 : b.Left + 2, vertical ? b.Top + 2 : b.Top + 4)
            : new System.Windows.Point(vertical ? b.Left + 4 : b.Right - 2, vertical ? b.Bottom - 2 : b.Top + 4);
        ShowReorderMarker(point);
        return _reorderMarker?.HasLine == true;
    }

    internal void CancelReorderPreview() { _reorderDragged = null; HideReorderMarker(); }

    private void HideReorderMarker()
    {
        if (_reorderMarker is null) return;
        System.Windows.Documents.AdornerLayer.GetAdornerLayer(TabHost)?.Remove(_reorderMarker);
        _reorderMarker = null;
    }

    /// <summary>Near either edge of a strip that overflows, the strip scrolls so far tabs can be reached.</summary>
    private void BringGapIntoView(System.Windows.Point point, bool vertical)
    {
        var inView = TabHost.TranslatePoint(point, TabScroll);
        const double edge = 24, step = 12;
        if (vertical)
        {
            if (inView.Y < edge) TabScroll.ScrollToVerticalOffset(TabScroll.VerticalOffset - step);
            else if (inView.Y > TabScroll.ViewportHeight - edge) TabScroll.ScrollToVerticalOffset(TabScroll.VerticalOffset + step);
        }
        else
        {
            if (inView.X < edge) TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - step);
            else if (inView.X > TabScroll.ViewportWidth - edge) TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset + step);
        }
    }

    /// <summary>Moves a tab into a gap between the visible tabs (0 = first, N = after the last). False when nothing moves.</summary>
    internal bool MovePageToGap(Guid id, int gap)
    {
        var visible = _state.Pages.Where(p => !p.Archived).ToList();
        var from = visible.FindIndex(p => p.Id == id);
        if (from < 0 || gap < 0 || gap > visible.Count || gap == from || gap == from + 1) return false;
        return Mutate(s =>
        {
            var shown = s.Pages.Where(p => !p.Archived).ToList();
            var page = shown[from];
            s.Pages.Remove(page);
            if (gap >= shown.Count) s.Pages.Insert(s.Pages.IndexOf(shown[^1]) + 1, page);
            else s.Pages.Insert(s.Pages.IndexOf(shown[gap]), page);
        }, null);
    }
}

/// <summary>The accent line drawn between tabs while one is being dragged.</summary>
internal sealed class TabInsertAdorner : System.Windows.Documents.Adorner
{
    private (double Pos, double From, double To)? _line;
    private bool _vertical;
    private System.Windows.Media.Brush _brush = System.Windows.Media.Brushes.DodgerBlue;

    public TabInsertAdorner(UIElement host) : base(host) => IsHitTestVisible = false;

    public bool HasLine => _line is not null;

    public void Update((double Pos, double From, double To)? line, bool vertical, System.Windows.Media.Brush brush)
    {
        _line = line;
        _vertical = vertical;
        _brush = brush;
        InvalidateVisual();
    }

    protected override void OnRender(System.Windows.Media.DrawingContext dc)
    {
        if (_line is not { } l) return;
        const double t = 3;
        var rect = _vertical
            ? new Rect(l.From, l.Pos - t / 2, Math.Max(0, l.To - l.From), t)
            : new Rect(l.Pos - t / 2, l.From, t, Math.Max(0, l.To - l.From));
        dc.DrawRoundedRectangle(_brush, null, rect, t / 2, t / 2);
    }
}
