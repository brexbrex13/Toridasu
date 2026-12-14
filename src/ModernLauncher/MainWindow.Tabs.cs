using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using ModernLauncher.Models;
using ModernLauncher.Services;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher;

/// <summary>The tab strip: placement (top, bottom, left, right), archived workspaces and the tab menu.</summary>
public partial class MainWindow
{
    private const double HorizontalTabWidth = 92;
    private const double VerticalTabWidth = 112;

    internal static bool IsVertical(LauncherState state) => state.TabPlacement is "Left" or "Right";

    /// <summary>The tab strip scrolls (drag along it), so any number of tabs fits.</summary>
    private static bool TabsFit(LauncherState state, double width, double height) => true;

    private void ApplyTabPlacement()
    {
        var vertical = IsVertical(_state);
        DockPanel.SetDock(TabStrip, _state.TabPlacement switch
        {
            "Bottom" => Dock.Bottom, "Left" => Dock.Left, "Right" => Dock.Right, _ => Dock.Top
        });
        TabHost.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        TabScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        TabScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        TabStrip.Height = vertical ? double.NaN : 32;
        TabStrip.Width = vertical ? VerticalTabWidth + 12 : double.NaN;
        TabHost.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        TabHost.Margin = _state.TabPlacement switch
        {
            "Left" => new Thickness(10, 6, 0, 6),
            "Right" => new Thickness(0, 6, 10, 6),
            _ => new Thickness(12, 1, 12, 2)
        };
    }

    private void RenderTabs()
    {
        ApplyTabPlacement();
        var vertical = IsVertical(_state);
        TabHost.Children.Clear();
        var tabsMenu = CreateMenu();
        AddMenu(tabsMenu, "ワークスペースを追加…", () => OnAddPage(this, new RoutedEventArgs()));
        AddArchiveMenu(tabsMenu);
        TabStrip.ContextMenu = tabsMenu;
        foreach (var page in _state.Pages.Where(p => !p.Archived))
        {
            var active = page.Id == _state.ActivePageId;
            // Trim inside the fixed tab width instead of letting long Japanese names clip mid-glyph.
            var title = new TextBlock { Text = page.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center };
            object content = title;
            // The whole tab is tinted unless the dot was chosen in the settings.
            var tint = _state.TabColorStyle != "Dot" && page.Color is not null;
            if (page.Color is { } color && !tint)
            {
                var row = new DockPanel { Tag = "TabColor" };
                var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = BrushFor(color),
                    Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(title);
                content = row;
            }
            if (page.Layout.Count > 0)
            {
                // Tabs with a screen layout carry a small window mark, so they stand apart from the others.
                var mark = new TextBlock
                {
                    Text = "\uE7C4", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.85, Tag = "TabLayoutMark"
                };
                var withMark = new DockPanel();
                DockPanel.SetDock(mark, Dock.Right);
                withMark.Children.Add(mark);
                withMark.Children.Add((UIElement)content);
                content = withMark;
            }
            var button = new Button
            {
                Content = content,
                Width = vertical ? VerticalTabWidth : HorizontalTabWidth,
                Height = 26,
                Padding = new Thickness(10, 2, 10, 2),
                Margin = vertical ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 4, 0),
                HorizontalContentAlignment = vertical ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center,
                Style = (Style)FindResource("ChromeButton"),
                Background = tint ? TabTint(page.Color!, active)
                    : active ? Pal("SelectedBrush") : System.Windows.Media.Brushes.Transparent,
                FontWeight = tint && active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Pal(active ? "SelectedTextBrush" : "TabTextBrush"),
                ToolTip = page.Layout.Count > 0 ? $"{page.Name}\n画面配置あり（窓 {page.Layout.Count} 個）"
                    : page.Name.Length > (vertical ? 7 : 5) ? page.Name : null,
                Tag = page.Id
            };
            var id = page.Id;
            button.Click += (_, _) =>
            {
                if (_tabReorder) return; // While reordering, tabs are only dragged.
                // A tab click means "show that desk", so the history list steps aside.
                if (_historyKind is not null) { _historyKind = null; UpdateHistoryButton(); }
                Mutate(s => s.ActivePageId = id, null);
            };
            button.ContextMenu = BuildTabMenu(page);
            ToolTipService.SetInitialShowDelay(button, 250); // Long names are cut; hovering shows them quickly.
            ConfigureTabClicks(button, id);
            ConfigureTabDrop(button, id);
            if (_tabReorder) ConfigureTabReorder(button, id);
            TabHost.Children.Add(button);
        }
        if (_tabReorder)
        {
            // While reordering, the "+" makes way for the button that ends it.
            var done = new Wpf.Ui.Controls.Button
            {
                Content = "完了", Height = 26, Padding = new Thickness(12, 0, 12, 0), Tag = "EndReorder",
                Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, HorizontalAlignment = System.Windows.HorizontalAlignment.Left
            };
            done.Click += (_, _) => EndTabReorder();
            TabHost.Children.Add(done);
            return;
        }
        var add = new Button
        {
            Content = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Width = 26, Height = 26, Padding = new Thickness(0), Style = (Style)FindResource("ChromeButton"),
            ToolTip = "ワークスペースを追加", Tag = "AddWorkspace",
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        System.Windows.Automation.AutomationProperties.SetName(add, "ワークスペースを追加");
        add.Click += (_, _) => { if (!_tabScrollDragged) OnAddPage(this, new RoutedEventArgs()); };
        TabHost.Children.Add(add);
    }

    private System.Windows.Point _tabScrollStart;
    private double _tabScrollOffset;
    private bool _tabScrollPending;
    private bool _tabScrollDragged;

    /// <summary>When the tabs do not fit, dragging along the strip scrolls it (instead of moving the window).</summary>
    private void ConfigureTabScroll()
    {
        bool Overflows() => TabScroll.ScrollableWidth > 0.5 || TabScroll.ScrollableHeight > 0.5;
        TabScroll.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _tabScrollDragged = false;
            if (_tabReorder) { _tabScrollPending = false; return; } // The drag moves a tab, not the strip.
            _tabScrollPending = Overflows();
            _tabScrollStart = e.GetPosition(TabScroll);
            _tabScrollOffset = IsVertical(_state) ? TabScroll.VerticalOffset : TabScroll.HorizontalOffset;
        };
        TabScroll.PreviewMouseMove += (_, e) =>
        {
            if (!_tabScrollPending || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(TabScroll);
            var vertical = IsVertical(_state);
            var delta = vertical ? now.Y - _tabScrollStart.Y : now.X - _tabScrollStart.X;
            if (!_tabScrollDragged && Math.Abs(delta) < SystemParameters.MinimumHorizontalDragDistance * 2) return;
            if (!_tabScrollDragged)
            {
                _tabScrollDragged = true;
                _windowGrabPending = false;
                TabScroll.CaptureMouse(); // Takes the press away from the tab, so letting go does not switch tabs.
            }
            if (vertical) TabScroll.ScrollToVerticalOffset(_tabScrollOffset - delta);
            else TabScroll.ScrollToHorizontalOffset(_tabScrollOffset - delta);
            e.Handled = true;
        };
        TabScroll.PreviewMouseLeftButtonUp += (_, e) =>
        {
            _tabScrollPending = false;
            if (!_tabScrollDragged) return;
            TabScroll.ReleaseMouseCapture();
            e.Handled = true;
        };
    }

    /// <summary>Frequent actions first; color, order and links in sub-menus; delete last.</summary>
    /// <summary>A tab's own color, see-through so the text stays readable; stronger on the tab that is open.</summary>
    internal static System.Windows.Media.SolidColorBrush TabTint(string color, bool active)
    {
        var parsed = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
        parsed.A = active ? (byte)0x8C : (byte)0x3A;
        var brush = new System.Windows.Media.SolidColorBrush(parsed);
        brush.Freeze();
        return brush;
    }

    private ContextMenu BuildTabMenu(LauncherPage page)
    {
        var id = page.Id;
        var menu = CreateMenu();
        // Grouped: open / how the tab looks / extras / hide and delete. Adding a workspace is the "＋" button.
        AddMenu(menu, "まとめて開く", () => OpenAllOnDesk(id, page.Groups.First(g => g.IsDeskRoot).Id));
        AddMenu(menu, "今の画面配置を記憶する…", () => CaptureLayout(id));
        menu.Items.Add(new Separator());
        AddMenu(menu, "名前を変更…", () => RenamePage(id));
        menu.Items.Add(BuildTabColorMenu(id, page.Color));
        AddMenu(menu, "並べ替え…", StartTabReorder);
        menu.Items.Add(new Separator());
        AddLinkMenu(menu, id, null, "便利な機能", page.Layout.Count > 0);
        menu.Items.Add(new Separator());
        AddMenu(menu, "アーカイブ（タブを隠す）", () => ArchivePage(id));
        AddMenu(menu, "削除", () => DeletePage(id));
        return menu;
    }

    /// <summary>What the middle button went down on; a wheel turn in between (the call gesture) clears it.</summary>
    private object? _middlePressed;

    /// <summary>Runs <paramref name="action"/> on a middle click that started and ended on the same thing.</summary>
    private void ConfigureMiddleClick(UIElement element, object key, Func<bool> applies, Action action)
    {
        element.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && applies()) _middlePressed = key;
        };
        element.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || !Equals(_middlePressed, key)) return;
            _middlePressed = null;
            e.Handled = true;
            Dispatcher.BeginInvoke(action);
        };
    }

    /// <summary>Double / middle click on a tab run the actions chosen in settings (rename, open all).</summary>
    private void ConfigureTabClicks(Button button, Guid id)
    {
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2 || _state.TabDoubleClickAction == "None") return;
            // Handling the second press keeps the button from also raising Click.
            e.Handled = true;
            Dispatcher.BeginInvoke(new Action(() => RunTabAction(_state.TabDoubleClickAction, id)));
        };
        ConfigureMiddleClick(button, id, () => _state.TabMiddleClickAction != "None",
            () => RunTabAction(_state.TabMiddleClickAction, id));
    }

    private void RunTabAction(string action, Guid id)
    {
        var page = _state.Pages.FirstOrDefault(p => p.Id == id && !p.Archived);
        if (page is null) return;
        if (action == "Rename") RenamePage(id);
        else if (action == "OpenAll") OpenAllOnDesk(id, page.Groups.First(g => g.IsDeskRoot).Id, confirm: true);
    }

    private static void AddSubMenu(MenuItem parent, string title, Action action)
    {
        var option = new MenuItem { Header = title };
        option.Click += (_, _) => action();
        parent.Items.Add(option);
    }

    /// <summary>"アーカイブ済み" lists hidden workspaces to restore or delete.</summary>
    private void AddArchiveMenu(ContextMenu menu)
    {
        var archived = _state.Pages.Where(p => p.Archived).ToList();
        var list = new MenuItem { Header = $"アーカイブ済み（{archived.Count}）", IsEnabled = archived.Count > 0, Tag = "ArchiveMenu" };
        foreach (var page in archived)
        {
            var id = page.Id;
            var entry = new MenuItem { Header = page.Name };
            AddSubMenu(entry, "戻す", () => RestorePage(id));
            AddSubMenu(entry, "削除", () => DeletePage(id));
            list.Items.Add(entry);
        }
        menu.Items.Add(list);
    }

    internal void ArchivePage(Guid id)
    {
        var visible = _state.Pages.Where(p => !p.Archived).ToList();
        if (visible.Count <= 1)
        {
            SetStatus("最後のタブはアーカイブできません。");
            return;
        }
        var name = visible.First(p => p.Id == id).Name;
        Mutate(s =>
        {
            var page = s.Pages.First(p => p.Id == id);
            page.Archived = true;
            if (s.ActivePageId == id)
            {
                // Move to the neighbour so the strip does not jump back to the first tab.
                var at = visible.FindIndex(p => p.Id == id);
                s.ActivePageId = visible[at + 1 < visible.Count ? at + 1 : at - 1].Id;
            }
        }, "「" + name + "」をアーカイブしました。「…」→「アーカイブ済み」から戻せます");
    }

    internal void RestorePage(Guid id)
    {
        var name = _state.Pages.First(p => p.Id == id).Name;
        Mutate(s =>
        {
            s.Pages.First(p => p.Id == id).Archived = false;
            s.ActivePageId = id;
        }, "「" + name + "」を戻しました");
    }
}
