using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using FontFamily = System.Windows.Media.FontFamily;
using Panel = System.Windows.Controls.Panel;

namespace ModernLauncher;

public partial class MainWindow
{
    private const string FolderDragFormat = "ModernLauncher.VirtualFolderId";
    private Guid? _openDeskId;
    private Guid _deskPageId;
    private int _searchSheet;
    private int _searchIndex;
    private List<WorkspaceSearch.Hit> _searchHits = new();

    private LauncherPage CurrentPage => _state.Pages.First(p => p.Id == _state.ActivePageId);
    private LauncherGroup CurrentDesk => _openDeskId.HasValue
        ? CurrentPage.Groups.First(g => g.Id == _openDeskId)
        : CurrentPage.Groups.First(g => g.IsDeskRoot);
    private readonly Dictionary<Guid, FrameworkElement> _folderTiles = new();

    private readonly Dictionary<Guid, Rect> _folderAnchors = new();
    private bool _closingFolder;

    private void OpenDesk(Guid? id)
    {
        if (id.HasValue && _folderTiles.TryGetValue(id.Value, out var tile) && tile.IsVisible)
        {
            var bounds = tile.TransformToAncestor(Shell).TransformBounds(new Rect(tile.RenderSize));
            _folderAnchors[id.Value] = new Rect(bounds.X + (bounds.Width - 40) / 2, bounds.Y + 4, 40, 40);
        }
        _closingFolder = false;
        _openDeskId = id;
        RenderGroups();
        if (id.HasValue)
        {
            if (!_preview && SystemParameters.ClientAreaAnimation && ActiveFolderCard() is { } card)
                AnimateFolder(card, id.Value, false, null);
            FocusActiveModal();
        }
        else SearchBox.Focus();
    }

    private Border? ActiveFolderCard()
        => ModalHost.Children.OfType<Grid>().LastOrDefault()?.Children.OfType<Border>().FirstOrDefault();

    private void CloseDesk()
    {
        if (!_openDeskId.HasValue || _closingFolder) return;
        var closed = _openDeskId.Value;
        var parent = CurrentDesk.ParentId;
        void Finish()
        {
            if (_openDeskId != closed) return;
            OpenDesk(parent);
            if (_folderTiles.TryGetValue(closed, out var tile)) tile.Focus();
        }
        if (!_preview && SystemParameters.ClientAreaAnimation && ActiveFolderCard() is { } card)
        {
            _closingFolder = true;
            AnimateFolder(card, closed, true, Finish);
        }
        else Finish();
    }

    private void AnimateFolder(Border card, Guid id, bool closing, Action? completed)
    {
        var anchor = _folderAnchors.GetValueOrDefault(id, new Rect(card.Margin.Left, card.Margin.Top, 40, 40));
        var scale = new ScaleTransform();
        var translate = new TranslateTransform();
        var group = new TransformGroup(); group.Children.Add(scale); group.Children.Add(translate);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = group;
        var sx = Math.Max(0.08, anchor.Width / card.Width);
        var sy = Math.Max(0.08, anchor.Height / card.Height);
        var dx = anchor.X + anchor.Width / 2 - card.Margin.Left - card.Width / 2;
        var dy = anchor.Y + anchor.Height / 2 - card.Margin.Top - card.Height / 2;
        var duration = TimeSpan.FromMilliseconds(closing ? 150 : 220);
        DoubleAnimation Motion(double from, double to) => new(from, to, duration)
            { EasingFunction = new CubicEase { EasingMode = closing ? EasingMode.EaseIn : EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion(closing ? 1 : sx, closing ? sx : 1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion(closing ? 1 : sy, closing ? sy : 1));
        translate.BeginAnimation(TranslateTransform.XProperty, Motion(closing ? 0 : dx, closing ? dx : 0));
        translate.BeginAnimation(TranslateTransform.YProperty, Motion(closing ? 0 : dy, closing ? dy : 0));
        var fade = Motion(closing ? 1 : 0.2, closing ? 0 : 1);
        if (completed is not null) fade.Completed += (_, _) => completed();
        card.BeginAnimation(OpacityProperty, fade);
    }

    private void FocusActiveModal()
    {
        if (ModalHost.Children.OfType<Grid>().LastOrDefault()?.Children.OfType<Border>().FirstOrDefault() is { } card)
            card.Focus();
    }

    private void RenderDesk()
    {
        if (_deskPageId != CurrentPage.Id ||
            _openDeskId.HasValue && !CurrentPage.Groups.Any(g => g.Id == _openDeskId))
        {
            _deskPageId = CurrentPage.Id;
            _openDeskId = null;
            _browsePath = _browseRoot = null;
        }
        var width = Math.Max(300, DeskViewportWidth());
        var height = Math.Max(180, Viewport.ActualHeight);
        _folderTiles.Clear();
        KeepSelectionFor(CurrentPage.Id, CurrentDesk.Id);
        var deskHost = new DockPanel();
        if (_state.NotesOpen)
        {
            // Added first so the panel runs the full height.
            var notes = BuildNotesPanel();
            DockPanel.SetDock(notes, Dock.Right);
            deskHost.Children.Add(notes);
        }
        _toastBottom = 14;
        StatusToast.Margin = new Thickness(18, 0, 18, _toastBottom);
        if (CurrentPage.Layout.Count > 0)
        {
            // Windows this workspace arranges sit in their own band, apart from ordinary links.
            var band = BuildLayoutBand(CurrentPage, width);
            DockPanel.SetDock(band, Dock.Top);
            deskHost.Children.Add(band);
            height = Math.Max(180, height - band.Height - band.Margin.Top - band.Margin.Bottom);
        }
        deskHost.Children.Add(BuildDeskSurface(null, width, height, false));
        GroupHost.Children.Add(deskHost);
        if (!_state.HintsSeen && !_tourStep.HasValue) StartTour();
        var chain = new List<LauncherGroup>();
        var parent = _openDeskId;
        while (parent.HasValue)
        {
            var folder = CurrentPage.Groups.First(g => g.Id == parent);
            chain.Insert(0, folder);
            parent = folder.ParentId;
        }
        foreach (var folder in chain)
        {
            var top = folder.Id == _openDeskId;
            var shade = new Grid
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(folder == chain[0] ? 65 : 14), 0, 0, 0)),
                IsHitTestVisible = top, Tag = "FolderBackdrop"
            };
            shade.MouseLeftButtonDown += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, shade)) { e.Handled = true; CloseDesk(); }
            };
            // Backdrop drops are rejected; they neither close the folder nor move links behind it.
            shade.AllowDrop = true;
            shade.PreviewDragOver += (_, e) => { if (!ForwardTabDrag(e, false)) StopTabHover(); };
            shade.PreviewDrop += (_, e) => ForwardTabDrag(e, true);
            shade.DragOver += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
            shade.Drop += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
            var folderEntries = DeskGrid.Entries(CurrentPage, folder);
            var anchor = _folderAnchors.GetValueOrDefault(folder.Id, new Rect(ActualWidth / 2, 90, 40, 40));
            System.Windows.Size HostSize() => new(Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 2));
            var placement = FolderPopupLayout.Place(anchor, HostSize(), FolderPopupLayout.RequestedSize(folder, folderEntries.Count, DeskGrid.Extent(folderEntries)));
            var cardWidth = placement.Width;
            var cardHeight = placement.Height;
            var card = new Border
            {
                Width = cardWidth, Height = cardHeight, Padding = new Thickness(20),
                CornerRadius = new CornerRadius(24), BorderThickness = new Thickness(1),
                BorderBrush = Pal("PopupBorderBrush"),
                Background = Pal("PopupBrush"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(placement.X, placement.Y, 0, 0),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 7,
                    Opacity = _state.DarkTheme ? 0.25 : 0.14, Color = System.Windows.Media.Colors.Black },
                Focusable = true, IsEnabled = top, Tag = "FolderModal"
            };
            var content = new Grid();
            // A parent card behind an open sub-folder shows only its header, so nothing shows through.
            content.Children.Add(top ? BuildDeskSurface(folder.Id, cardWidth - 42, cardHeight - 42, true)
                : BuildModalHeader(folder));
            if (top)
            {
                // Capture resizing in a Thumb so it never triggers window grabbing or link dragging.
                var resize = new Thumb
                {
                    Width = 22, Height = 22,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -12, -12),
                    Cursor = System.Windows.Input.Cursors.SizeNWSE,
                    ToolTip = "ドラッグしてこのフォルダの表示サイズを変更"
                };
                var grip = new FrameworkElementFactory(typeof(TextBlock));
                grip.SetValue(TextBlock.TextProperty, "◢");
                grip.SetValue(TextBlock.ForegroundProperty, Foreground);
                grip.SetValue(TextBlock.FontSizeProperty, 19d);
                grip.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
                grip.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Bottom);
                resize.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = grip };
                var resized = false;
                var previewWidth = cardWidth;
                var previewHeight = cardHeight;
                resize.DragDelta += (_, e) =>
                {
                    var wanted = new System.Windows.Size(card.Width + e.HorizontalChange, card.Height + e.VerticalChange);
                    var adjusted = FolderPopupLayout.Place(anchor, HostSize(), wanted);
                    if (Math.Abs(card.Width - adjusted.Width) < 0.1 &&
                        Math.Abs(card.Height - adjusted.Height) < 0.1) return;
                    card.Width = adjusted.Width;
                    card.Height = adjusted.Height;
                    card.Margin = new Thickness(adjusted.X, adjusted.Y, 0, 0);
                    // The canvas and pager use explicit dimensions. Refresh them as the
                    // border changes rather than leaving a stale fixed-size desk inside it.
                    // Keep the Thumb itself alive so WPF retains mouse capture.
                    // Coalesce tiny increments to avoid repeatedly loading icon visuals.
                    if (Math.Abs(adjusted.Width - previewWidth) >= 10 ||
                        Math.Abs(adjusted.Height - previewHeight) >= 10)
                    {
                        content.Children.RemoveAt(0);
                        content.Children.Insert(0, BuildDeskSurface(folder.Id,
                            adjusted.Width - 42, adjusted.Height - 42, true));
                        previewWidth = adjusted.Width;
                        previewHeight = adjusted.Height;
                    }
                    resized = true;
                };
                resize.DragCompleted += (_, _) =>
                {
                    if (!resized) return;
                    var pageId = CurrentPage.Id;
                    var saved = Mutate(state =>
                    {
                        var target = FindGroup(state, pageId, folder.Id);
                        target.PopupWidth = Math.Round(card.Width);
                        target.PopupHeight = Math.Round(card.Height);
                    }, "フォルダの表示サイズを保存しました");
                    if (!saved) RenderGroups();
                };
                content.Children.Add(resize);
            }
            card.Child = content;
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            shade.Children.Add(card);
            ModalHost.Children.Add(shade);
        }
        ModalHost.Visibility = chain.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_browsePath is not null) { RenderBrowse(); RenderViewerIfOpen(); return; }
        if (_viewerFiles is not null) { RenderViewerIfOpen(); return; }
        if (chain.Count > 0) FocusActiveModal();
    }

    /// <summary>
    /// Folder card header: a path such as "プロジェクトA › 見積 › 2026年度" and a close button.
    /// The workspace and parent names go back to that level.
    /// </summary>
    private DockPanel BuildModalHeader(LauncherGroup folder)
    {
        var header = new DockPanel { Height = 28, Margin = new Thickness(0, 0, 0, 4), VerticalAlignment = VerticalAlignment.Top };
        var close = MakeButton("", 28, 26);
        close.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        close.Padding = new Thickness(4);
        close.ToolTip = "フォルダを閉じる（外側クリック / Esc）";
        close.Click += (_, _) => CloseDesk();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);

        var path = new StackPanel { Orientation = Orientation.Horizontal, Tag = "FolderPath" };
        var page = CurrentPage;
        var ancestors = new List<LauncherGroup>();
        for (var parent = folder.ParentId; parent.HasValue;)
        {
            var group = page.Groups.First(g => g.Id == parent);
            ancestors.Insert(0, group);
            parent = group.ParentId;
        }
        void Step(string text, Guid? target, string tip)
        {
            var step = new Button
            {
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 },
                Style = (Style)FindResource("ChromeButton"), Foreground = Pal("MutedBrush"),
                Padding = new Thickness(6, 2, 6, 2), FontSize = 13, Height = 26, ToolTip = tip
            };
            step.Click += (_, _) => OpenDesk(target);
            path.Children.Add(step);
            path.Children.Add(new TextBlock { Text = "›", Foreground = Pal("MutedBrush"),
                Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        Step(page.Name, null, page.Name + " のデスクへ戻る");
        foreach (var ancestor in ancestors) Step(ancestor.Name, ancestor.Id, ancestor.Name + " へ戻る");
        path.Children.Add(new TextBlock { Text = folder.Name, Foreground = Foreground, FontSize = 16,
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 0, 0) });
        header.Children.Add(path);
        return header;
    }

    private FrameworkElement BuildDeskSurface(Guid? folderId, double width, double height, bool isModal)
    {
        var page = CurrentPage;
        var desk = folderId.HasValue ? page.Groups.First(g => g.Id == folderId)
            : page.Groups.First(g => g.IsDeskRoot);
        var root = new DockPanel();
        if (isModal)
        {
            var header = BuildModalHeader(desk);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
        }
        var metrics = DeskGrid.Metrics(desk.Density);
        var entries = DeskGrid.Entries(page, desk)
            .OrderBy(e => e.Cell?.Row ?? int.MaxValue).ThenBy(e => e.Cell?.Column ?? int.MaxValue).ToList();
        var list = desk.ViewMode == "List";
        var boardWidth = width;
        var boardHeight = height - (isModal ? 32 : 0);

        // No paging: the whole desk is shown, scaled down when the used cells do not fit.
        const double listRow = 40, listMinimumWidth = 180;
        var listRows = Math.Max(1, (int)(boardHeight / listRow));
        var listColumns = Math.Max(1, (entries.Count + listRows - 1) / listRows);
        var scale = list
            ? Math.Min(1, boardWidth / (listColumns * listMinimumWidth))
            : DeskGrid.Scale(metrics, DeskGrid.Extent(entries), boardWidth, boardHeight);
        var showName = list || scale >= DeskGrid.NameScale;
        var canvas = new Canvas
        {
            Width = boardWidth / scale, Height = boardHeight / scale,
            Background = System.Windows.Media.Brushes.Transparent, AllowDrop = true
        };
        if (scale < 1) canvas.LayoutTransform = new ScaleTransform(scale, scale);
        var columns = DeskGrid.FitCount(canvas.Width, metrics.CellWidth);
        var rows = DeskGrid.FitCount(canvas.Height, metrics.CellHeight);

        var context = CreateMenu();
        AddMenu(context, "リンクを追加…", () => AddManualItem(page.Id, desk.Id));
        if (DeskLayout.Depth(page, desk) < DeskLayout.MaxFolderDepth)
            AddMenu(context, "仮想フォルダを追加…", () => AddDeskFolder(folderId));
        AddMenu(context, "付箋を追加…", () => AddSticky(page.Id, desk.Id));
        context.Items.Add(new System.Windows.Controls.Separator());
        AddImportMenu(context, page.Id, desk.Id);
        if (desk.IsDeskRoot) AddMenu(context, "今の画面を取り込む…（画面配置）", () => CaptureLayout(page.Id));
        context.Items.Add(BuildPlacementMenu(page.Id, desk));
        canvas.ContextMenu = context;
        if (!isModal)
        {
            // "…" holds one-off actions only; preferences are in the settings window (gear).
            var options = CreateMenu();
            AddMenu(options, "付箋を追加…", () => AddSticky(CurrentPage.Id, CurrentDesk.Id));
            options.Items.Add(new System.Windows.Controls.Separator());
            AddMenu(options, "使い方ツアー", StartTour);
            // The library and its trash both live inside the data folder, so one entry opens all of them.
            AddMenu(options, "データフォルダを開く", OpenDataFolder);
            AddArchiveMenu(options);
            options.Items.Add(new System.Windows.Controls.Separator());
            AddMenu(options, "設定…", OpenSettings);
            DeskOptionsButton.ContextMenu = options;
        }

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2 || e.ChangedButton != MouseButton.Left ||
                !ReferenceEquals(e.OriginalSource, canvas) || _dragging) return;
            var action = _state.EmptyDoubleClickAction;
            if (action == "None") return;
            e.Handled = true;
            RunEmptyAction(action, page.Id, desk.Id, folderId);
        };
        // Middle click on the blank desk itself (not on a tile).
        var blankPressed = false;
        canvas.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) blankPressed = ReferenceEquals(e.OriginalSource, canvas);
        };
        ConfigureMiddleClick(canvas, "blank:" + desk.Id, () => blankPressed && _state.EmptyMiddleClickAction != "None",
            () => RunEmptyAction(_state.EmptyMiddleClickAction, page.Id, desk.Id, folderId));

        // While dragging, show the cell the entry will snap to (the nearest free one).
        var marker = new Border
        {
            Width = metrics.CellWidth - 4, Height = metrics.CellHeight - 4, CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            BorderBrush = Pal("AccentBrush"),
            Background = new SolidColorBrush((Pal("AccentBrush")).Color) { Opacity = 0.14 },
            Tag = "DropCell"
        };
        Panel.SetZIndex(marker, int.MaxValue);
        canvas.Children.Add(marker);
        Cell DropCell(DragEventArgs e)
        {
            var wanted = DeskGrid.FromPoint(e.GetPosition(canvas).X, e.GetPosition(canvas).Y, metrics);
            wanted = new Cell(Math.Min(wanted.Column, columns - 1), Math.Min(wanted.Row, rows - 1));
            var dragged = DraggedId(e.Data);
            var occupied = DeskGrid.Occupied(entries.Where(x => x.Id != dragged));
            return DeskGrid.NearestFree(occupied, wanted, columns, DraggedSpan(e));
        }
        int DraggedSpan(DragEventArgs e) => DraggedId(e.Data) is { } id
            ? DeskGrid.ClampSpan(entries.FirstOrDefault(x => x.Id == id)?.Item?.Span ?? FindItemSpan(id)) : 1;
        canvas.DragOver += (_, e) =>
        {
            DeskDragOver(e);
            if (list || e.Effects == DragDropEffects.None) { marker.Visibility = Visibility.Collapsed; return; }
            var cell = DropCell(e);
            var span = DraggedSpan(e);
            marker.Width = metrics.CellWidth * span - 4;
            marker.Height = metrics.CellHeight * span - 4;
            Canvas.SetLeft(marker, cell.Column * metrics.CellWidth + 2);
            Canvas.SetTop(marker, cell.Row * metrics.CellHeight + 2);
            marker.Visibility = Visibility.Visible;
        };
        canvas.DragLeave += (_, _) => marker.Visibility = Visibility.Collapsed;
        canvas.Drop += (_, e) =>
        {
            marker.Visibility = Visibility.Collapsed;
            if (DropSelection(e, page.Id, desk.Id, list ? null : DropCell(e), columns)) return;
            DropOnDesk(desk.Id, e, list ? null : DropCell(e), columns);
        };

        var index = 0;
        var listWidth = canvas.Width / listColumns;
        foreach (var entry in entries)
        {
            var folder = entry.Folder;
            var item = entry.Item;
            Button tile;
            if (folder is not null)
            {
                tile = new Button { Width = metrics.TileWidth, Height = metrics.TileHeight,
                    Style = (Style)FindResource("TileButton"), Background = System.Windows.Media.Brushes.Transparent };
                var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var preview = BuildFolderPreview(folder);
                if (metrics.IconSize < 36)
                    preview.LayoutTransform = new ScaleTransform(metrics.IconSize / 36, metrics.IconSize / 36);
                content.Children.Add(preview);
                if (showName)
                {
                    var name = NameBlock(folder.Name, metrics, null);
                    name.Margin = new Thickness(0, 3, 0, 0);
                    content.Children.Add(name);
                }
                tile.Content = content;
                tile.ToolTip = folder.Name + " · 仮想フォルダ";
                tile.Click += (_, _) => { if (!_dragging) RunFolderAction(_state.FolderSingle, page.Id, folder.Id); };
                tile.MouseDoubleClick += (_, e) =>
                {
                    if (e.ChangedButton != MouseButton.Left || _dragging ||
                        !RunsOnDoubleClick(_state.FolderSingle, _state.FolderDouble)) return;
                    e.Handled = true;
                    RunFolderAction(_state.FolderDouble, page.Id, folder.Id);
                };
                ConfigureMiddleClick(tile, folder.Id, () => _state.FolderMiddle != "None",
                    () => RunFolderAction(_state.FolderMiddle, page.Id, folder.Id));
                _folderTiles[folder.Id] = tile;
                var menu = CreateMenu();
                AddMenu(menu, "まとめて開く", () => OpenAllOnDesk(page.Id, folder.Id));
                AddMenu(menu, "名前を変更…", () => RenameGroup(page.Id, folder.Id));
                if (folder.PopupWidth.HasValue || folder.PopupHeight.HasValue)
                    AddMenu(menu, "表示サイズを自動に戻す", () => Mutate(state =>
                    {
                        var target = FindGroup(state, page.Id, folder.Id);
                        target.PopupWidth = null;
                        target.PopupHeight = null;
                    }, "フォルダの表示サイズを自動に戻しました"));
                AddLinkMenu(menu, page.Id, folder.Id);
                menu.Items.Add(new System.Windows.Controls.Separator());
                AddMenu(menu, "削除", () => RemoveDeskFolder(folder.Id));
                tile.ContextMenu = menu;
            }
            else
            {
                var itemMetrics = list ? metrics : SpanMetrics(metrics, entry.Span);
                tile = BuildItem(item!, itemMetrics, showName);
                tile.Width = itemMetrics.TileWidth;
                tile.Height = itemMetrics.TileHeight;
                if (!list) AddSpanMenu(tile.ContextMenu, page.Id, desk.Id, item!.Id, entry.Span);
            }
            tile.Tag = entry.Id;
            tile.Foreground = Foreground;
            if (list)
            {
                tile.Margin = new Thickness(4);
                tile.Width = listWidth - 8; tile.Height = 32;
                tile.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                if (folder is not null)
                {
                    var preview = BuildFolderPreview(folder);
                    preview.LayoutTransform = new ScaleTransform(0.55, 0.55);
                    preview.Margin = new Thickness(0, 0, 10, 0);
                    row.Children.Add(preview);
                }
                else if (item?.StickyColor is { } color)
                    row.Children.Add(StickyIcon(color, 22, new Thickness(0, 0, 10, 0)));
                else
                {
                    var icon = new System.Windows.Controls.Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) };
                    row.Children.Add(icon);
                    _ = LoadPreviewIconAsync(icon, item!.Target);
                }
                row.Children.Add(new TextBlock { Text = folder?.Name ?? item!.Name, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(40, listWidth - 8 - 60) });
                tile.Content = row;
                Canvas.SetLeft(tile, index / listRows * listWidth);
                Canvas.SetTop(tile, index % listRows * listRow);
            }
            else
            {
                var cell = entry.Cell ?? new Cell(index % columns, index / columns);
                // An enlarged tile keeps the same outer gap as a normal one, so it lines up with the grid.
                Canvas.SetLeft(tile, cell.Column * metrics.CellWidth + (metrics.CellWidth - metrics.TileWidth) / 2);
                Canvas.SetTop(tile, cell.Row * metrics.CellHeight + (metrics.CellHeight - metrics.TileHeight) / 2);
            }
            EnableDeskDrag(tile, entry.Id, folder is not null);
            if (desk.Id == CurrentDesk.Id)
            {
                EnableSelection(tile, entry.Id);
                MarkSelected(tile, entry.Id);
            }
            canvas.Children.Add(tile);
            index++;
        }
        if (entries.Count == 0) canvas.Children.Add(BuildEmptyDeskGuide(page.Id, desk, folderId));
        root.Children.Add(canvas);
        return root;
    }

    private System.Windows.Controls.MenuItem BuildPlacementMenu(Guid pageId, LauncherGroup desk)
    {
        var placement = new System.Windows.Controls.MenuItem { Header = "配置・表示" };
        foreach (var (text, mode) in new[] { ("デスク表示", "Free"), ("リスト表示", "List") })
        {
            var entry = new System.Windows.Controls.MenuItem { Header = text, IsCheckable = true, IsChecked = desk.ViewMode == mode };
            entry.Click += (_, _) => Mutate(s => FindGroup(s, pageId, desk.Id).ViewMode = mode);
            placement.Items.Add(entry);
        }
        var density = new System.Windows.Controls.MenuItem { Header = "アイコンサイズ" };
        foreach (var (text, value) in new[] { ("大", "Large"), ("中", "Medium"), ("小", "Small") })
        {
            var entry = new System.Windows.Controls.MenuItem { Header = text, IsCheckable = true, IsChecked = desk.Density == value };
            entry.Click += (_, _) => Mutate(s => FindGroup(s, pageId, desk.Id).Density = value,
                "アイコンサイズを「" + text + "」にしました");
            density.Items.Add(entry);
        }
        placement.Items.Add(density);
        var compact = new System.Windows.Controls.MenuItem { Header = "詰めて並べ直す", IsEnabled = desk.ViewMode != "List" };
        compact.Click += (_, _) =>
        {
            if (!Confirm("左上から隙間なく並べ直しますか？ 直後なら「元に戻す」（Ctrl+Z）で戻せます。")) return;
            Mutate(s =>
            {
                var page = s.Pages.First(p => p.Id == pageId);
                var target = FindGroup(s, pageId, desk.Id);
                DeskGrid.Compact(page, target, FitColumns(page, target));
            }, "詰めて並べ直しました");
        };
        placement.Items.Add(compact);
        return placement;
    }

    /// <summary>How many columns a desk shows at full size: new entries are placed within them.</summary>
    /// <summary>Tile sizes for a link enlarged to span×span cells. Gaps between cells stay the same.</summary>
    private static DeskMetrics SpanMetrics(DeskMetrics metrics, int span) => span <= 1 ? metrics : metrics with
    {
        TileWidth = metrics.CellWidth * span - (metrics.CellWidth - metrics.TileWidth),
        TileHeight = metrics.CellHeight * span - (metrics.CellHeight - metrics.TileHeight),
        // The icon takes the space the name does not need, so a 4x tile shows a clearly bigger icon.
        IconSize = Math.Floor(Math.Min(metrics.CellWidth * span - (metrics.CellWidth - metrics.TileWidth) - 16,
            metrics.CellHeight * span - (metrics.CellHeight - metrics.TileHeight) - 2 * Math.Round((metrics.FontSize + span - 1) * 1.13) - 14)),
        FontSize = metrics.FontSize + span - 1,
        Lines = 2
    };

    private int? FindItemSpan(Guid id) => _state.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items)
        .FirstOrDefault(i => i.Id == id)?.Span;

    private static readonly (string Text, int Span)[] SpanChoices =
        { ("標準（1マス）", 1), ("4倍（2×2マス）", 2), ("9倍（3×3マス）", 3) };

    /// <summary>"このアイコンの大きさ": enlarge one link so often-used ones stand out. Inserted above the closing separator.</summary>
    private void AddSpanMenu(ContextMenu menu, Guid pageId, Guid deskId, Guid itemId, int current)
    {
        var sizes = new System.Windows.Controls.MenuItem { Header = "このアイコンの大きさ" };
        foreach (var (text, span) in SpanChoices)
        {
            var option = new System.Windows.Controls.MenuItem { Header = text, IsCheckable = true, IsChecked = span == current };
            option.Click += (_, _) => SetItemSpan(pageId, deskId, itemId, span, text);
            sizes.Items.Add(option);
        }
        var closing = menu.Items.OfType<System.Windows.Controls.Separator>().LastOrDefault();
        menu.Items.Insert(closing is null ? menu.Items.Count : menu.Items.IndexOf(closing), sizes);
    }

    private void SetItemSpan(Guid pageId, Guid deskId, Guid itemId, int span, string text)
    {
        Mutate(s =>
        {
            var page = s.Pages.First(p => p.Id == pageId);
            var desk = FindGroup(s, pageId, deskId);
            desk.Items.First(i => i.Id == itemId).Span = span == 1 ? null : span;
            // Only the resized link moves: it stays put if the larger area is free, otherwise it goes to the nearest place that is.
            var entries = DeskGrid.Entries(page, desk);
            var entry = entries.First(e => e.Id == itemId);
            entry.Cell = DeskGrid.NearestFree(DeskGrid.Occupied(entries.Where(e => e.Id != itemId)),
                entry.Cell ?? new Cell(0, 0), FitColumns(page, desk), entry.Span);
        }, "アイコンの大きさを「" + text + "」にしました");
    }

    private int FitColumns(LauncherPage page, LauncherGroup desk)
    {
        var metrics = DeskGrid.Metrics(desk.Density);
        if (desk.IsDeskRoot) return DeskGrid.FitCount(Math.Max(300, DeskViewportWidth()), metrics.CellWidth);
        var entries = DeskGrid.Entries(page, desk);
        var requested = FolderPopupLayout.RequestedSize(desk, entries.Count, DeskGrid.Extent(entries));
        var size = ActualWidth > 0
            ? FolderPopupLayout.Fit(requested, new System.Windows.Size(Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 2)))
            : requested;
        return DeskGrid.FitCount(size.Width - 42, metrics.CellWidth);
    }

    private static Guid? DraggedId(System.Windows.IDataObject data)
    {
        var format = data.GetDataPresent(FolderDragFormat) ? FolderDragFormat
            : data.GetDataPresent(ItemDragFormat) ? ItemDragFormat : null;
        return format is not null && data.GetData(format) is string raw && Guid.TryParse(raw, out var id) ? id : null;
    }

    private StackPanel BuildPager(int current, int total, Action<int> go)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 26 };
        var previous = MakeButton("\uE76B", 30, 26);
        var next = MakeButton("\uE76C", 30, 26);
        previous.FontFamily = next.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        previous.ToolTip = "前のページ"; next.ToolTip = "次のページ";
        previous.IsEnabled = current > 0; next.IsEnabled = current + 1 < total;
        previous.Click += (_, _) => go(current - 1); next.Click += (_, _) => go(current + 1);
        panel.Children.Add(previous);
        panel.Children.Add(new TextBlock { Text = $"  {current + 1} / {total}  ", Foreground = Foreground,
            VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(next);
        return panel;
    }

    private FrameworkElement BuildFolderPreview(LauncherGroup folder)
    {
        var frame = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Padding = new Thickness(5),
            Background = Pal("FolderPreviewBrush"),
            IsHitTestVisible = false
        };
        var previews = folder.Items.Take(4).ToList();
        var childFolders = CurrentPage.Groups.Count(g => g.ParentId == folder.Id);
        if (previews.Count == 0 && childFolders == 0)
        {
            frame.Child = new TextBlock { Text = "\uE8B7", FontSize = 24, TextAlignment = TextAlignment.Center,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = BrushFor(folder.Accent) };
            return frame;
        }
        var preview = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2 };
        foreach (var previewItem in previews)
        {
            if (previewItem.StickyColor is { } color)
            {
                preview.Children.Add(StickyIcon(color, 13, new Thickness(1)));
                continue;
            }
            var image = new System.Windows.Controls.Image { Width = 13, Height = 13, Margin = new Thickness(1) };
            preview.Children.Add(image);
            _ = LoadPreviewIconAsync(image, previewItem.Target);
        }
        for (var i = 0; i < Math.Min(childFolders, 4 - previews.Count); i++)
            preview.Children.Add(new TextBlock { Text = "\uE8B7", FontSize = 12,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = BrushFor(folder.Accent),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        frame.Child = preview;
        return frame;
    }

    private static async Task LoadPreviewIconAsync(System.Windows.Controls.Image image, string target)
        => image.Source = await ModernLauncher.Windows.ItemIconProvider.GetAsync(target);

    private void EnableDeskDrag(Button tile, Guid id, bool folder)
    {
        Point origin = default;
        tile.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(tile);
        tile.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragging) return;
            var now = e.GetPosition(tile);
            if (Math.Abs(now.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var sourcePage = _state.ActivePageId;
            var sourceFolder = _openDeskId;
            var effect = DragDropEffects.None;
            BeginWorkspaceDrag();
            try
            {
                var data = new DataObject(folder ? FolderDragFormat : ItemDragFormat, id.ToString());
                // Dragging a picked tile carries the whole selection; the dragged one is the anchor.
                if (_selection.Count > 1 && _selection.Contains(id)) data.SetData(MultiDragFormat, EncodeSelection(SelectedEntries()));
                effect = DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
            }
            finally
            {
                EndWorkspaceDrag(sourcePage, sourceFolder, effect != DragDropEffects.None);
            }
        };
    }

    private static void DeskDragOver(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(FolderDragFormat) || e.Data.GetDataPresent(ItemDragFormat)
            ? DragDropEffects.Move : ReadExternalTargets(e.Data).Count > 0
                ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropOnDesk(Guid destinationId, DragEventArgs e, Cell? cell, int columns)
    {
        e.Handled = true;
        var pageId = CurrentPage.Id;
        var format = e.Data.GetDataPresent(FolderDragFormat) ? FolderDragFormat : ItemDragFormat;
        if (e.Data.GetData(format) is string raw && Guid.TryParse(raw, out var id))
        {
            var targetDesk = FindGroup(_state, pageId, destinationId);
            var sameDesk = format == FolderDragFormat
                ? CurrentPage.Groups.Any(g => g.Id == id && g.ParentId == (targetDesk.IsDeskRoot ? null : (Guid?)targetDesk.Id))
                : targetDesk.Items.Any(i => i.Id == id);
            if (format == FolderDragFormat && !sameDesk &&
                _state.Pages.FirstOrDefault(p => p.Groups.Any(g => g.Id == id)) is { } sourcePage &&
                DeskLayout.Depth(CurrentPage, targetDesk) + DeskLayout.Height(sourcePage, sourcePage.Groups.First(g => g.Id == id)) > DeskLayout.MaxFolderDepth)
            {
                SetStatus("フォルダは2段までです。ここには移せません。");
                e.Effects = DragDropEffects.None;
                return;
            }
            if (cell is null && sameDesk)
            {
                SetStatus("リスト表示では位置を変えられません。デスク表示に切り替えてください。");
                e.Effects = DragDropEffects.None;
                return;
            }
            var ok = Mutate(s =>
            {
                var page = s.Pages.First(p => p.Id == pageId);
                var destination = FindGroup(s, pageId, destinationId);
                WorkspaceMoves.Move(s, id, format == FolderDragFormat, pageId, destination.Id);
                if (cell is { } wanted) PlaceAt(page, destination, id, wanted, columns);
                BringToFront(s, pageId, destination.Id, id);
            }, "配置を保存しました");
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        }
        else
        {
            var targets = ReadExternalTargets(e.Data);
            if (targets.Count == 1 && DeskGrid.Entries(CurrentPage, FindGroup(_state, pageId, destinationId)).Count == 0 &&
                IsDirectory(targets[0]))
            {
                // Ask after the drop has finished, so Explorer is not left waiting on a dialog.
                e.Effects = DragDropEffects.Copy;
                var folder = targets[0];
                Dispatcher.BeginInvoke(new Action(() => OfferFolderContents(pageId, destinationId, folder, cell, columns)));
                return;
            }
            var ok = targets.Count > 0 && Mutate(s =>
            {
                var page = s.Pages.First(p => p.Id == pageId);
                var dest = FindGroup(s, pageId, destinationId);
                foreach (var target in targets)
                    dest.Items.Add(new LauncherItem { Name = LauncherService.SuggestedName(target), Target = target });
                // A single drop lands where it was dropped; several go to the first free cells.
                if (targets.Count == 1 && cell is { } wanted) PlaceAt(page, dest, dest.Items[^1].Id, wanted, columns);
                foreach (var added in dest.Items.TakeLast(targets.Count)) BringToFront(s, pageId, dest.Id, added.Id);
            }, $"{targets.Count}件のリンクを登録しました");
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        }
    }

    internal const int FolderContentsLimit = 24;

    private static bool IsDirectory(string path)
    {
        try { return System.IO.Directory.Exists(path); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// A folder dropped on an empty desk: register the folder itself, or lay out what is inside it.
    /// Only links are added; nothing in the folder is moved or opened.
    /// </summary>
    internal void OfferFolderContents(Guid pageId, Guid deskId, string folder, Cell? cell, int columns)
    {
        var name = LauncherService.SuggestedName(folder);
        List<string> contents;
        try { contents = FolderListing.RegisterCandidates(folder, FolderContentsLimit); }
        catch (Exception) { contents = new List<string>(); }
        var answer = MessageBoxResult.Yes;
        if (contents.Count > 0)
        {
            _dialogOpen = true;
            try
            {
                answer = ConfirmDialog.Show(this, "フォルダを登録",
                    $"「{name}」をこのデスクに登録します。\n中のファイル・フォルダ（{contents.Count} 件" +
                    (contents.Count >= FolderContentsLimit ? "まで" : "") + "）を並べて登録することもできます。",
                    new ConfirmDialog.Choice("キャンセル", MessageBoxResult.Cancel),
                    new ConfirmDialog.Choice("中身を並べる", MessageBoxResult.No),
                    new ConfirmDialog.Choice("フォルダだけ登録", MessageBoxResult.Yes, Primary: true));
            }
            finally { _dialogOpen = false; }
        }
        if (answer == MessageBoxResult.Cancel) return;
        var targets = answer == MessageBoxResult.No ? contents : new List<string> { folder };
        Mutate(s =>
        {
            var page = s.Pages.First(p => p.Id == pageId);
            var dest = FindGroup(s, pageId, deskId);
            foreach (var target in targets)
                dest.Items.Add(new LauncherItem { Name = LauncherService.SuggestedName(target), Target = target });
            if (targets.Count == 1 && cell is { } wanted) PlaceAt(page, dest, dest.Items[^1].Id, wanted, columns);
            foreach (var added in dest.Items.TakeLast(targets.Count)) BringToFront(s, pageId, dest.Id, added.Id);
        }, targets.Count == 1 ? "「" + name + "」を登録しました" : $"「{name}」の中身 {targets.Count} 件を登録しました");
    }

    private static void PlaceAt(LauncherPage page, LauncherGroup desk, Guid id, Cell wanted, int columns)
    {
        var entries = DeskGrid.Entries(page, desk);
        var occupied = DeskGrid.Occupied(entries.Where(e => e.Id != id));
        var entry = entries.First(e => e.Id == id);
        entry.Cell = DeskGrid.NearestFree(occupied, wanted, columns, entry.Span);
    }

    /// <summary>
    /// Opens every link directly on a desk. Programs and scripts are opened only after the user
    /// says so, because one click would otherwise start several of them at once.
    /// </summary>
    private void RunFolderAction(string action, Guid pageId, Guid folderId)
    {
        switch (action)
        {
            case "Open": OpenDesk(folderId); break;
            case "OpenAll": OpenAllOnDesk(pageId, folderId, confirm: true); break;
            case "Rename": RenameGroup(pageId, folderId); break;
        }
    }

    private void RunEmptyAction(string action, Guid pageId, Guid deskId, Guid? folderId)
    {
        switch (action)
        {
            case "AddLink": AddManualItem(pageId, deskId); break;
            case "AddFolder": AddDeskFolder(folderId); break;
            case "Paste": ImportClipboard(pageId, deskId); break;
        }
    }

    /// <param name="confirm">Ask first even for a few links (tab double / middle click can happen by accident).</param>
    private void OpenAllOnDesk(Guid pageId, Guid deskId, bool confirm = false)
    {
        if (_dialogOpen) return;
        var page = _state.Pages.First(p => p.Id == pageId);
        var desk = FindGroup(_state, pageId, deskId);
        var name = desk.IsDeskRoot ? page.Name : desk.Name;
        var items = OpenAll.Targets(page, desk);
        if (items.Count == 0)
        {
            SetStatus("「" + name + "」には開くリンクがありません。サブフォルダの中身は開きません。");
            return;
        }
        OpenItems(name, items, confirm);
    }

    /// <summary>Opens links in order; programs and scripts only after the user agrees.</summary>
    private void OpenItems(string name, List<LauncherItem> items, bool confirm = false)
    {
        if (_dialogOpen) return;
        var programs = items.Where(i => OpenAll.IsProgram(i.Target)).ToList();
        var chosen = items;
        _dialogOpen = true;
        try
        {
            if (programs.Count > 0)
            {
                var listed = string.Join("\n", programs.Take(5).Select(p => "・" + p.Name)) +
                    (programs.Count > 5 ? $"\n・ほか {programs.Count - 5} 件" : "");
                var answer = ConfirmDialog.Show(this, "まとめて開く",
                    $"「{name}」の {items.Count} 件を開きます。\nアプリ・スクリプトが {programs.Count} 件含まれています。\n\n{listed}\n\nアプリも開きますか？",
                    new ConfirmDialog.Choice("キャンセル", MessageBoxResult.Cancel),
                    new ConfirmDialog.Choice("アプリも開く", MessageBoxResult.Yes),
                    new ConfirmDialog.Choice("アプリ以外だけ開く", MessageBoxResult.No, Primary: true));
                if (answer == MessageBoxResult.Cancel) return;
                if (answer == MessageBoxResult.No) chosen = items.Except(programs).ToList();
            }
            else if ((confirm || items.Count >= 8) &&
                     !ConfirmDialog.YesNo(this, "まとめて開く", $"「{name}」の {items.Count} 件を開きますか？", "開く", "キャンセル"))
                return;
        }
        finally { _dialogOpen = false; }

        if (chosen.Count == 0)
        {
            SetStatus("アプリ以外に開く項目がありません。");
            return;
        }
        var failed = new List<string>();
        foreach (var item in chosen)
        {
            try { LauncherService.Open(item); }
            catch (Exception) { failed.Add(item.Name); }
        }
        var opened = chosen.Count - failed.Count;
        if (failed.Count == 0) SetStatus($"{opened} 件を開きました");
        else SetStatus($"{opened} 件を開きました。開けなかった {failed.Count} 件: " +
                       string.Join("、", failed.Take(5)) + (failed.Count > 5 ? " ほか" : ""), persistent: true);
        if (opened > 0 && !_state.Pinned) HideLauncher();
    }

    private void AddDeskFolder(Guid? parentId)
    {
        var parentDesk = parentId.HasValue ? CurrentPage.Groups.First(g => g.Id == parentId) : CurrentPage.Groups.First(g => g.IsDeskRoot);
        if (DeskLayout.Depth(CurrentPage, parentDesk) >= DeskLayout.MaxFolderDepth)
        {
            SetStatus("フォルダは2段までです。この中にはフォルダを作れません。");
            return;
        }
        var name = Ask("仮想フォルダ", "名前");
        if (name is null) return;
        var pageId = CurrentPage.Id;
        Mutate(s => s.Pages.First(p => p.Id == pageId).Groups.Add(new LauncherGroup
            { Name = name, ParentId = parentId, Accent = AccentFor(CurrentPage.Groups.Count) }));
    }

    private static void BringToFront(LauncherState state, Guid pageId, Guid deskId, Guid id)
    {
        var page = state.Pages.First(p => p.Id == pageId);
        var desk = page.Groups.First(g => g.Id == deskId);
        var folders = page.Groups.Where(g => !g.IsDeskRoot && g.ParentId == (desk.IsDeskRoot ? null : (Guid?)deskId)).ToList();
        var next = folders.Select(g => g.ZIndex).Concat(desk.Items.Select(i => i.ZIndex)).DefaultIfEmpty(0).Max();
        if (next == int.MaxValue)
        {
            // Compact only the stacking ranks, preserving order and all free coordinates.
            var ordered = folders.Select(g => (Id: g.Id, Z: g.ZIndex)).Concat(desk.Items.Select(i => (Id: i.Id, Z: i.ZIndex)))
                .OrderBy(e => e.Z).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var group = folders.FirstOrDefault(g => g.Id == ordered[i].Id);
                if (group is not null) group.ZIndex = i;
                else desk.Items.First(item => item.Id == ordered[i].Id).ZIndex = i;
            }
            next = ordered.Count;
        }
        var folder = folders.FirstOrDefault(g => g.Id == id);
        if (folder is not null) folder.ZIndex = next + 1;
        else desk.Items.First(i => i.Id == id).ZIndex = next + 1;
    }


    private void RemoveDeskFolder(Guid id)
    {
        if (!Confirm("この仮想フォルダと、中のサブフォルダ・リンクを削除しますか？ 元のファイルは削除しません。")) return;
        var pageId = CurrentPage.Id;
        Mutate(s =>
        {
            var groups = s.Pages.First(p => p.Id == pageId).Groups;
            var deleted = new HashSet<Guid> { id };
            while (true)
            {
                var children = groups.Where(g => g.ParentId.HasValue && deleted.Contains(g.ParentId.Value))
                    .Select(g => g.Id).ToList();
                var count = deleted.Count;
                deleted.UnionWith(children);
                if (count == deleted.Count) break;
            }
            groups.RemoveAll(g => deleted.Contains(g.Id));
        });
    }

    private void RenderCommands(string query)
    {
        var commands = new[] { ("!open ", "ファイル・フォルダ・URL・アプリ名を指定して実行"),
            ("!cmd ", "コマンドプロンプトで実行"), ("!ps ", "PowerShellで実行") };
        var rows = new StackPanel();
        foreach (var command in commands.Where(c => c.Item1.StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || query.StartsWith(c.Item1, StringComparison.OrdinalIgnoreCase)))
        {
            var button = MakeButton(command.Item1 + " — " + command.Item2, 0, 32);
            button.Margin = new Thickness(0, 0, 0, 5);
            button.Click += (_, _) => { SearchBox.Text = command.Item1; SearchBox.CaretIndex = SearchBox.Text.Length; SearchBox.Focus(); };
            rows.Children.Add(button);
        }
        var execute = MakeButton("入力したコマンドを実行…", 0, 36);
        execute.Click += (_, _) => ExecuteCommand(SearchBox.Text.Trim());
        rows.Children.Add(execute);
        GroupHost.Children.Add(rows);
    }

    private void ExecuteCommand(string text)
    {
        var split = text.IndexOf(' ');
        if (split < 0 || string.IsNullOrWhiteSpace(text[(split + 1)..]))
        { SetStatus("候補を選んでから、続けて実行する内容を入力してください。"); return; }
        var verb = text[..split].ToLowerInvariant();
        if (verb is not ("!open" or "!cmd" or "!ps")) { SetStatus("未対応のコマンドです。"); return; }
        if (!Confirm("次のコマンドを実行しますか？\n" + text)) return;
        try
        {
            var argument = text[(split + 1)..];
            if (verb == "!open") LauncherService.Open(argument);
            else
            {
                var process = new System.Diagnostics.ProcessStartInfo(verb == "!cmd" ? "cmd.exe" : "powershell.exe")
                    { UseShellExecute = false };
                process.ArgumentList.Add(verb == "!cmd" ? "/k" : "-NoExit");
                if (verb == "!ps") process.ArgumentList.Add("-Command");
                process.ArgumentList.Add(argument);
                System.Diagnostics.Process.Start(process);
            }
            SetStatus("コマンドを実行しました");
        }
        catch (Exception ex) { SetStatus("実行できません: " + ex.Message, persistent: true); }
    }
}
