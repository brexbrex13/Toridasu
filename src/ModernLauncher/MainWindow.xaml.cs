using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using ModernLauncher.Windows;

using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using IDataObject = System.Windows.IDataObject;
using DataFormats = System.Windows.DataFormats;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ModernLauncher;

public partial class MainWindow : Window
{
    private const string ItemDragFormat = "ModernLauncher.InternalItemId";
    private StateStore _store = new();
    private readonly bool _preview;
    private readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private LauncherState _state = LauncherState.CreateDefault();
    private MouseGestureProbe? _probe;
    private GlobalHotkeys? _hotkeys;
    private CancellationTokenSource? _searchCancellation;
    private List<WorkspaceSearch.Hit> _folderHits = new();
    private string _folderSearchStatus = "";
    private long _searchGeneration;
    private System.Windows.Forms.NotifyIcon? _tray;
    private bool _ready;
    private bool _quitting;
    private bool _dialogOpen;
    private bool _dragging;
    private bool _windowGrabPending;
    private System.Windows.Point _windowGrabOrigin;
    private bool _restorePending;
    private bool _fixingSize;
    private double _validWidth = 650;
    private double _validHeight = 550;

    /// <summary>Started at Windows sign-in: load, then go straight to the tray.</summary>
    internal bool StartHidden { get; init; }

    public MainWindow() : this(new StateStore(), false) { }

    internal MainWindow(StateStore store, bool preview)
    {
        _store = store;
        _preview = preview;
        ThemeManager.Prepare();
        InitializeComponent();
        DeskOptionsButton.Click += (_, _) =>
        {
            if (DeskOptionsButton.ContextMenu is { } menu)
            {
                menu.PlacementTarget = DeskOptionsButton;
                menu.IsOpen = true;
            }
        };
        NotesButton.Click += (_, _) => ToggleNotes();
        HistoryButton.Click += (_, _) => ToggleHistory();
        SearchClearButton.Click += (_, _) => ExitSearch();
        ConfigureTabScroll();
        _tabHoverTimer.Tick += OnTabHover;
        _resizeTimer.Tick += OnResizeTimer;
        _searchTimer.Tick += OnSearchTimer;
        _toastTimer.Tick += (_, _) => DismissStatus();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_preview && _store.IsDefaultLocation)
        {
            try { _store.PrepareDataFolder(StateStore.LegacyFilePath); }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    "data フォルダを用意できません。exe を書き込める場所（Program Files 以外）に置いてください。\n" +
                    StateStore.DataFolder + "\n" + ex.Message, "Toridasu", MessageBoxButton.OK, MessageBoxImage.Error);
                RequestExit();
                return;
            }
        }
        try
        {
            _state = _store.Load();
            DeskLayout.EnsureRoots(_state);
            Width = _state.Width;
            Height = _state.Height;
            _validWidth = Width;
            _validHeight = Height;

            if (!LayoutPolicy.CanFitAll(_state, Width, Height))
            {
                // View-only recovery: grow the window so every desk reaches the minimum scale.
                // If the screen is too small the desk is drawn smaller still; data is never changed.
                var minimum = LayoutPolicy.MinimumWindow(_state);
                var area = SystemParameters.WorkArea;
                Width = Math.Min(Math.Max(Width, minimum.Width), Math.Max(440, area.Width));
                Height = Math.Min(Math.Max(Height, minimum.Height), Math.Max(380, area.Height));
                _validWidth = Width;
                _validHeight = Height;
            }
            if (!TabsFit(_state, Width, Height))
            {
                // Existing data remains intact. This is a view-only recovery size.
                Width = Math.Max(Width, 900);
                Height = Math.Max(Height, 850);
                _validWidth = Width;
                _validHeight = Height;
                if (!TabsFit(_state, Width, Height))
                {
                    System.Windows.MessageBox.Show(
                        "保存済みの配置が表示領域に収まりません。データを保護するため起動を中断します。",
                        "Toridasu", MessageBoxButton.OK, MessageBoxImage.Error);
                    RequestExit();
                    return;
                }
            }

            _ready = true;
            if (!_preview) BuildTray();
            ApplyTheme();
            Render();
            if (!StartHidden) MeasureStartup();
            if (_store.MigratedFrom.HasValue)
                SetStatus(_store.MigrationMoved > 0
                    ? $"新しい配置方式へ移行しました。重なっていた {_store.MigrationMoved} 件を近くの空きマスへ移しました。"
                    : "新しい配置方式へ移行しました。", persistent: _store.MigrationMoved > 0);
            if (_store.ImportedFrom is { } old)
                SetStatus("以前の保存先のデータを data フォルダへ引き継ぎました。元のフォルダは不要なら削除できます: " + old, persistent: true);
            if (_pendingLink is { } pendingLink)
            {
                _pendingLink = null;
                Dispatcher.BeginInvoke(new Action(() => OpenFromLink(pendingLink)));
            }
            if (_preview) return;
            var problem = ApplyCallSettings();
            if (problem is not null) SetStatus(problem, persistent: true);
            else if (!_store.MigratedFrom.HasValue && _store.ImportedFrom is null) SetStatus("準備完了 · " + CallHint());
            if (StartHidden)
            {
                HideLauncher();
                Opacity = 1;
                ShowActivated = true;
            }
        }
        catch (Exception ex)
        {
            if (_preview) throw new InvalidOperationException("プレビューを開始できません。", ex);
            System.Windows.MessageBox.Show(
                "保存データを読み込めません。上書きせず終了します。\n" + _store.FilePath + "\n" + ex.Message,
                "Toridasu", MessageBoxButton.OK, MessageBoxImage.Error);
            RequestExit();
        }
    }

    private void BuildTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("ランチャーを開く", null, (_, _) => Dispatcher.BeginInvoke(
            new Action(() => ShowLauncher())));
        menu.Items.Add("終了", null, (_, _) => Dispatcher.BeginInvoke(
            new Action(RequestExit)));
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
                ?? System.Drawing.SystemIcons.Application,
            Text = "Toridasu",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(() => ShowLauncher()));
    }

    private void OnGlobalGesture(Gesture gesture)
    {
        if (IsVisible || _restorePending || !_ready)
            return;
        if ((_state.MouseCall == "Right" && gesture.Button != "右") || (_state.MouseCall == "Middle" && gesture.Button != "中"))
            return;

        _restorePending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                ShowLauncher(gesture.ScreenX, gesture.ScreenY);
            }
            finally
            {
                _restorePending = false;
            }
        }));
    }

    internal void RestoreFromSecondaryLaunch(string? message = null)
    {
        if (message is null) ShowLauncher();
        else OpenFromLink(message);
    }

    private void ShowLauncher(int? screenX = null, int? screenY = null)
    {
        if (!_ready)
            return;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        MeasureShow(watch);
        WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Show();

        if (screenX.HasValue && screenY.HasValue)
            PopupPositionProbe.Place(this, screenX.Value, screenY.Value);

        Activate();
        if (_openDeskId.HasValue) { FocusActiveModal(); return; }
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void HideLauncher()
    {
        if (!_ready || _dialogOpen || _dragging)
            return;

        Hide();
        ShowInTaskbar = false;
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_preview) return;
        if (!_ready || _state.Pinned || _dialogOpen || _dragging)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_state.Pinned && !_dialogOpen && !_dragging && IsVisible && !IsActive)
                HideLauncher();
        }), DispatcherPriority.Background);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_preview) return;
        if (!_quitting)
        {
            e.Cancel = true;
            HideLauncher();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        _tabHoverTimer.Stop();
        _resizeTimer.Stop();
        _searchTimer.Stop();
        _searchCancellation?.Cancel();
        StopCallInputs();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
    }

    private void RequestExit()
    {
        _quitting = true;
        System.Windows.Application.Current.Shutdown();
    }

    private void OnHide(object sender, RoutedEventArgs e) => HideLauncher();

    private void OnTitleDrag(object sender, MouseButtonEventArgs e)
    {
        _windowGrabPending = !_dragging && e.ClickCount == 1 &&
            e.LeftButton == MouseButtonState.Pressed &&
            CanGrabWindow(e.OriginalSource as DependencyObject);
        if (_windowGrabPending)
            _windowGrabOrigin = e.GetPosition(Shell);
        // Do not call DragMove() on mouse down: a click may be part of a double-click.
    }

    internal static bool ExceedsWindowGrabThreshold(
        System.Windows.Point start, System.Windows.Point current, double horizontal, double vertical)
        => Math.Abs(current.X - start.X) >= horizontal ||
           Math.Abs(current.Y - start.Y) >= vertical;

    private void OnWindowGrabMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_windowGrabPending) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _windowGrabPending = false;
            return;
        }
        if (!ExceedsWindowGrabThreshold(_windowGrabOrigin, e.GetPosition(Shell),
                SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance))
            return;

        _windowGrabPending = false;
        e.Handled = true;
        try { DragMove(); }
        catch (InvalidOperationException) { /* The mouse button may have been released during the transition. */ }
    }

    private void OnWindowGrabUp(object sender, MouseButtonEventArgs e) => _windowGrabPending = false;
    private void OnWindowGrabLeave(object sender, System.Windows.Input.MouseEventArgs e) => _windowGrabPending = false;

    internal bool CanGrabWindow(DependencyObject? source)
    {
        var insideFolder = false;
        for (; source is not null;
             source = VisualTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.Selector
                or System.Windows.Controls.Primitives.RangeBase
                or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.ResizeGrip
                or MenuItem) return false;
            if (source is FrameworkElement element && element.Tag?.ToString() == "FolderModal") insideFolder = true;
            if (source == Shell) return ModalHost.Visibility != Visibility.Visible || insideFolder;
        }
        return false;
    }

    private void OnTogglePin(object sender, RoutedEventArgs e)
        => Mutate(s => s.Pinned = !s.Pinned);

    private void OnToggleSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (SearchBox.Text.Trim().StartsWith('!') && e.Key == Key.Enter)
        {
            ExecuteCommand(SearchBox.Text.Trim()); e.Handled = true; return;
        }
        if (_searchHits.Count > 0 && (SearchBox.Text.Trim().Length > 0 || _historyKind is not null) &&
            !SearchBox.Text.Trim().StartsWith('!'))
        {
            if (e.Key is Key.Down or Key.Up)
            {
                _searchIndex = Math.Clamp(_searchIndex + (e.Key == Key.Down ? 1 : -1), 0, _searchHits.Count - 1);
                _searchSheet = _searchIndex / LayoutPolicy.MaximumSearchItems(Viewport.ActualHeight);
                RenderGroups(); e.Handled = true; return;
            }
            if (e.Key == Key.Enter)
            {
                var chosen = _searchHits[_searchIndex];
                if (chosen.Window != IntPtr.Zero) SwitchToWindow(chosen.Window);
                else Launch(chosen.Item ?? new LauncherItem { Target = chosen.Target });
                e.Handled = true; return;
            }
        }
        if (e.Key != Key.Escape) return;
        if (_tourStep.HasValue) EndTour();
        else if (_tabReorder) EndTabReorder();
        else if (_viewerFiles is not null) CloseViewer();
        else if (SearchBox.Text.Length > 0) ExitSearch();
        else if (_historyKind is not null) CloseHistory();
        else if (_selection.Count > 0) ClearSelection();
        else if (_browsePath is not null) CloseBrowse();
        else if (_openDeskId.HasValue) CloseDesk();
        else HideLauncher();
        e.Handled = true;
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        // The viewer turns pages wherever the focus is, so the search box cannot swallow the arrows.
        if (_viewerFiles is not null && e.Key is Key.Left or Key.Right)
        {
            StepViewer(e.Key == Key.Right ? 1 : -1);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape) OnSearchKey(sender, e);
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control &&
            Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            Undo(); e.Handled = true; return;
        }
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control &&
            (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase || ReferenceEquals(Keyboard.FocusedElement, SearchBox)) &&
            SearchBox.Text.Length == 0 && _browsePath is null)
        {
            SelectAll(); e.Handled = true; return;
        }
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control &&
            Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase && _browsePath is null)
        {
            // Paste on the shown desk: files and folders become links, screenshots and URLs go to the library.
            ImportClipboard(CurrentPage.Id, CurrentDesk.Id);
            e.Handled = true; return;
        }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None &&
            Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase && DeleteSelectionByKey())
        {
            e.Handled = true; return;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_openDeskId.HasValue) OpenDesk(null);
            SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true;
        }
    }

    private void ExitSearch()
    {
        _searchFilter = FilterAll;
        SearchBox.Clear();
        _searchHits.Clear();
        SearchBox.Focus();
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Also covers the tab strip moving sides, which changes the desk area without resizing the window.
        if (_ready && !_fixingSize) RenderGroups();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        CancelFolderSearch();
        _searchSheet = 0;
        _searchIndex = 0;
        var query = SearchBox.IsVisible ? SearchBox.Text.Trim() : "";
        if (SearchBox.Text.Trim().Length == 0) _searchFilter = FilterAll; // Leaving the search starts the next one from "すべて".
        if (_historyKind is not null) { RenderGroups(); return; } // The history list filters itself; no folder scan.
        if (query.Length >= 2 && !query.StartsWith('!'))
        {
            _folderSearchStatus = "フォルダ内を検索中…";
            _searchTimer.Start();
        }
        else if (query.Length > 0)
        {
            _folderSearchStatus = "2文字以上でフォルダの中も検索します";
        }
        RenderGroups();
    }

    private void CancelFolderSearch()
    {
        _searchTimer.Stop();
        _searchCancellation?.Cancel();
        _searchCancellation = null;
        _folderHits = new List<WorkspaceSearch.Hit>();
        _folderSearchStatus = "";
        _searchGeneration++;
    }

    private async void OnSearchTimer(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        var query = SearchBox.Text.Trim();
        if (!SearchBox.IsVisible || query.Length < 2 || query.StartsWith('!')) return;

        var serial = _searchGeneration;
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        try
        {
            var snapshot = StateStore.Clone(_state);
            var result = await WorkspaceSearch.FindInFoldersAsync(snapshot, query, cancellation.Token);
            if (cancellation.IsCancellationRequested || serial != _searchGeneration ||
                !SearchBox.IsVisible || !string.Equals(query, SearchBox.Text.Trim(), StringComparison.Ordinal))
                return;

            _folderHits = result.Hits.ToList();
            _folderSearchStatus = result.Incomplete
                ? $"フォルダ内 {result.Hits.Count}件（検索上限・一部未読込）"
                : $"フォルダ内 {result.Hits.Count}件";
            RenderGroups();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (serial == _searchGeneration && !cancellation.IsCancellationRequested)
            {
                _folderSearchStatus = "フォルダ内を検索できません: " + ex.Message;
                RenderGroups();
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            cancellation.Dispose();
        }
    }

    private void OnAddPage(object sender, RoutedEventArgs e)
    {
        var answer = AskWorkspace();
        if (answer is not { } chosen) return;
        // From a folder: what is inside it is laid out (as dropping a folder's contents does); an empty folder
        // is registered itself.
        var contents = new List<string>();
        if (chosen.Folder is { } baseFolder && baseFolder != TextPromptDialog.FromScreen)
        {
            try { contents = FolderListing.RegisterCandidates(baseFolder, FolderContentsLimit); }
            catch (Exception) { contents = new List<string>(); }
            if (contents.Count == 0) contents.Add(baseFolder);
        }
        Mutate(s =>
        {
            // No placeholder folder: an empty desk shows how to add things.
            var root = new LauncherGroup { Name = chosen.Name, IsDeskRoot = true };
            foreach (var target in contents)
                root.Items.Add(new LauncherItem { Name = LauncherService.SuggestedName(target), Target = target });
            var page = new LauncherPage { Name = chosen.Name, Groups = new List<LauncherGroup> { root } };
            s.Pages.Add(page);
            s.ActivePageId = page.Id;
        }, chosen.Folder is null ? "ワークスペースを追加しました"
            : chosen.Folder == TextPromptDialog.FromScreen ? null
            : contents.Count >= FolderContentsLimit ? $"フォルダの中身から {contents.Count} 件を並べました（多いので先頭 {FolderContentsLimit} 件まで）"
            : "フォルダの中身を並べてワークスペースを作りました");
        if (chosen.Folder == TextPromptDialog.FromScreen) CaptureLayout(_state.ActivePageId);
    }

    private void RenamePage(Guid id)
    {
        var name = Ask("ワークスペース名", "新しい名前", _state.Pages.First(p => p.Id == id).Name);
        if (name is not null)
            Mutate(s => s.Pages.First(p => p.Id == id).Name = name);
    }

    private void DeletePage(Guid id)
    {
        if (_state.Pages.Count(p => !p.Archived) == 1 && _state.Pages.Any(p => p.Id == id && !p.Archived))
        {
            SetStatus("最後のタブは削除できません。");
            return;
        }

        if (!Confirm("このワークスペースと、中のリンク・仮想フォルダをすべて削除しますか？"))
            return;

        Mutate(s =>
        {
            s.Pages.RemoveAll(p => p.Id == id);
            foreach (var task in s.Tasks.Where(t => t.PageId == id))
                task.PageId = null;
            if (s.ActivePageId == id)
                s.ActivePageId = s.Pages.First(p => !p.Archived).Id;
        });
    }

    private void RenameGroup(Guid pageId, Guid groupId)
    {
        var initial = _state.Pages.First(p => p.Id == pageId).Groups.First(g => g.Id == groupId).Name;
        var name = Ask("フォルダ名", "新しい名前", initial);
        if (name is not null)
            Mutate(s => FindGroup(s, pageId, groupId).Name = name);
    }

    private void AddManualItem(Guid pageId, Guid groupId)
    {
        var target = Ask("リンクを追加", "ファイル・フォルダ・アプリのパス、またはURL");
        if (target is null) return;
        var name = Ask("表示名", "デスクに表示する名前", LauncherService.SuggestedName(target));
        if (name is null) return;

        Mutate(s => FindGroup(s, pageId, groupId).Items.Add(
            new LauncherItem { Name = name, Target = target }), "リンクを追加しました");
    }

    internal bool EditItem(Guid id, Action<Window>? onShown = null)
    {
        if (FindItem(_state, id) is not { } item || _dialogOpen) return false;
        if (item.IsSticky) return ShowSticky(item, null, onShown);
        ItemEditValues? values;
        _dialogOpen = true;
        try { values = ItemEditDialog.Show(this, ItemEditValues.From(item), onShown); }
        finally { _dialogOpen = false; }
        return values is not null && Mutate(s => values.ApplyTo(FindItem(s, id)!),
            LauncherService.HasOptions(FindItemOrNew(values)) ? "起動オプションを保存しました" : "保存しました");
    }

    private static LauncherItem FindItemOrNew(ItemEditValues values)
    {
        var probe = new LauncherItem();
        values.ApplyTo(probe);
        return probe;
    }

    internal void RenameItem(Guid id)
    {
        if (FindItem(_state, id) is not { } item) return;
        var name = Ask("名前を変更", "デスクに表示する名前", item.Name);
        if (name is null || name.Trim().Length == 0 || name.Trim() == item.Name) return;
        Mutate(s => FindItem(s, id)!.Name = name.Trim(), "名前を変更しました");
    }

    private void DeleteItem(Guid id)
    {
        if (!Confirm(FindItem(_state, id)?.IsSticky == true ? "この付箋を削除しますか？" : "このリンクを削除しますか？ 元ファイル・保管ファイルは残ります。")) return;
        Mutate(s =>
        {
            foreach (var group in s.Pages.SelectMany(p => p.Groups))
                group.Items.RemoveAll(i => i.Id == id);
        });
    }

    /// <summary>Whether this link brings an open window forward: its own choice first, then the common setting.</summary>
    internal bool SwitchesToRunning(LauncherItem item) => item.RunningMode switch
    {
        "Switch" => true,
        "New" => false,
        _ => _state.SwitchToRunning
    };

    /// <summary>Cheap enough for every tile: the shortcut itself is read only when the menu item is used.</summary>
    private static bool MayBeProgram(string target) =>
        target.Trim().Trim('"').EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
        target.Trim().Trim('"').EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    private void Launch(LauncherItem item, bool startNew = false)
    {
        if (_dragging) return;
        if (item.IsSticky) { EditItem(item.Id); return; }
        // A link told to use a specific program skips the folder modes.
        if (string.IsNullOrWhiteSpace(item.OpenWith) && TryBrowseInstead(item.Target, item.FolderOpenMode)) return;
        // Shift+click always starts a new copy, for when a second window is wanted.
        if (!startNew && SwitchesToRunning(item) && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 &&
            LauncherService.SwitchableProgram(item) is { } program &&
            Windows.WindowSwitcher.FindFor(program) is { } open && SwitchToWindow(open.Handle))
            return;
        try
        {
            LauncherService.Open(item);
            if (!_state.Pinned)
                HideLauncher();
        }
        catch (Exception ex)
        {
            SetStatus("起動できません: " + ex.Message, persistent: true);
            Notice("起動エラー", ex.Message);
        }
    }

    private bool SwitchToWindow(IntPtr handle)
    {
        if (!Windows.WindowSwitcher.Activate(handle))
        {
            SetStatus("そのウィンドウはもう閉じられています");
            _openWindows = null;
            RenderGroups();
            return false;
        }
        if (!_state.Pinned) HideLauncher();
        return true;
    }

    private List<Windows.WindowSwitcher.OpenWindow>? _openWindows;
    private DateTime _openWindowsRead;

    /// <summary>Read again after a moment, not on every key press or arrow move.</summary>
    private List<WorkspaceSearch.Hit> FindWindows(string query)
    {
        if (_preview) return new(); // Checks and screenshots stay the same whatever else is open.
        if (_openWindows is null || DateTime.UtcNow - _openWindowsRead > TimeSpan.FromSeconds(2))
        {
            _openWindows = Windows.WindowSwitcher.List();
            _openWindowsRead = DateTime.UtcNow;
        }
        return _openWindows
            .Where(w => w.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        w.Program.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (w.ProgramPath is { } path && System.IO.Path.GetFileName(path).Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Select(w => new WorkspaceSearch.Hit(w.Title, w.ProgramPath ?? "", "", "", "開いているウィンドウ · " + w.Program, false, null, w.Handle))
            .ToList();
    }

    /// <summary>Tests answer the workspace dialog through this instead of a real window.</summary>
    internal Func<(string Name, string? Folder)?>? WorkspacePromptForTest { get; set; }

    private (string Name, string? Folder)? AskWorkspace()
    {
        if (WorkspacePromptForTest is { } answer) return answer();
        _dialogOpen = true;
        try { return TextPromptDialog.AskWorkspace(this); }
        finally { _dialogOpen = false; }
    }

    private string? Ask(string title, string caption, string initial = "", bool allowEmpty = false)
    {
        _dialogOpen = true;
        try { return TextPromptDialog.Ask(this, title, caption, initial, allowEmpty); }
        finally { _dialogOpen = false; }
    }

    private bool Confirm(string message)
    {
        _dialogOpen = true;
        try { return ConfirmDialog.YesNo(this, "確認", message); }
        finally { _dialogOpen = false; }
    }

    private void Notice(string title, string message)
    {
        var wasOpen = _dialogOpen;
        _dialogOpen = true;
        try { ConfirmDialog.Notify(this, title, message); }
        finally { _dialogOpen = wasOpen; }
    }

    private bool Mutate(Action<LauncherState> change, string? message = "保存しました")
    {
        try
        {
            var proposed = StateStore.Clone(_state);
            change(proposed);
            DeskLayout.EnsureRoots(proposed, FitColumns);
            DeskLayout.Validate(proposed);
            // A desk that was already over the limit (e.g. a small screen) may still be edited.
            if (!TabsFit(proposed, ActualWidth, ActualHeight) ||
                !LayoutPolicy.CanFitAll(proposed, ActualWidth, ActualHeight) &&
                LayoutPolicy.CanFitAll(_state, ActualWidth, ActualHeight))
            {
                SetStatus("表示領域に収まりません。ウィンドウを広げるか配置を整理してください。");
                return false;
            }

            proposed.Width = ActualWidth;
            proposed.Height = ActualHeight;
            _store.Save(proposed);
            var undoable = RememberForUndo(_state, proposed);
            _state = proposed;
            ApplyTheme();
            Render();
            if (message is not null) SetStatus(message, undo: undoable);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("保存できません: " + ex.Message, persistent: true);
            Notice("データ保存エラー", ex.Message);
            return false;
        }
    }


    private static LauncherGroup FindGroup(LauncherState s, Guid pageId, Guid groupId)
        => s.Pages.First(p => p.Id == pageId).Groups.First(g => g.Id == groupId);

    private static LauncherItem? FindItem(LauncherState s, Guid id)
        => s.Pages.SelectMany(p => p.Groups)
            .SelectMany(g => g.Items).FirstOrDefault(i => i.Id == id);

    internal static readonly (string Name, string Value)[] TabColors =
    {
        ("青", "#60A5FA"), ("緑", "#34D399"), ("黄", "#FBBF24"), ("紫", "#C084FC"), ("赤", "#FB7185"), ("水色", "#22D3EE")
    };

    private MenuItem BuildTabColorMenu(Guid pageId, string? current)
    {
        var colors = new MenuItem { Header = "色" };
        foreach (var (name, value) in new[] { ("なし", (string?)null) }.Concat(TabColors.Select(c => (c.Name, (string?)c.Value))))
        {
            var choice = new MenuItem { Header = name, IsCheckable = true,
                IsChecked = string.Equals(current, value, StringComparison.OrdinalIgnoreCase) };
            if (value is not null)
                choice.Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = BrushFor(value) };
            choice.Click += (_, _) => Mutate(s => s.Pages.First(p => p.Id == pageId).Color = value,
                value is null ? "タブの色をなしにしました" : "タブの色を「" + name + "」にしました");
            colors.Items.Add(choice);
        }
        return colors;
    }

    private static string AccentFor(int index) => new[]
        { "#60A5FA", "#34D399", "#FBBF24", "#C084FC", "#FB7185", "#22D3EE" }[index % 6];

    internal static SolidColorBrush BrushFor(string color)
        => new((Color)ColorConverter.ConvertFromString(color));

    /// <summary>A palette brush; colors live only in <see cref="Palette"/>.</summary>
    private static SolidColorBrush Pal(string key) => ThemeManager.Brush(key);

    private string _appliedTheme = "";

    private void ApplyTheme()
    {
        // Re-theming walks WPF-UI's dictionaries, so only do it when the choice changed.
        var wanted = _state.Theme + "/" + _state.DarkTheme;
        if (wanted != _appliedTheme)
        {
            ThemeManager.Apply(_state.Theme, _state.DarkTheme);
            _appliedTheme = wanted;
        }
        PinButton.Content = _state.Pinned ? "\uE840" : "\uE718";
        PinButton.ToolTip = _state.Pinned ? "固定中（クリックして解除）" : "クリックして固定";
        // Keep the pressed look while pinned, not only while hovered or focused.
        if (_state.Pinned)
        {
            PinButton.Background = Pal("SelectedBrush");
            PinButton.Foreground = Pal("AccentBrush");
        }
        else
        {
            PinButton.ClearValue(BackgroundProperty);
            PinButton.ClearValue(ForegroundProperty);
        }
    }

    private void Render()
    {
        if (!_ready) return;

        RenderTabs();
        UpdateNotesButton();
        RenderGroups();
    }

    private void RenderGroups()
    {
        if (!_ready) return;
        GroupHost.Children.Clear();
        ModalHost.Children.Clear();
        ModalHost.Visibility = Visibility.Collapsed;
        var query = SearchBox.Text.Trim();
        if (query.StartsWith('!')) { RenderCommands(query); return; }
        if (_historyKind is not null) { RenderHistory(query); return; }
        if (query.Length > 0) { RenderSearch(query); return; }
        RenderDesk();
    }

    internal const string FilterAll = "All";
    private string _searchFilter = FilterAll;
    internal string SearchFilter => _searchFilter;

    private static readonly (string Kind, string Label)[] SearchKinds =
    {
        (WorkspaceSearch.KindLink, "登録リンク・付箋"), (WorkspaceSearch.KindWindow, "ウィンドウ"),
        (WorkspaceSearch.KindHistory, "最近使ったもの"), (WorkspaceSearch.KindFolder, "フォルダ内")
    };

    private void RenderSearch(string query)
    {
        var registered = WorkspaceSearch.FindRegistered(_state, query);
        var windows = FindWindows(query);
        var history = HistoryMatches(query);
        var combined = registered.Concat(windows).Concat(history).Concat(_folderHits).ToList();
        // One button per kind that found something (and the chosen one, even when it is now empty).
        var chips = new List<(string Label, string Value)> { ($"すべて {combined.Count}", FilterAll) };
        foreach (var (kind, label) in SearchKinds)
        {
            var count = combined.Count(h => h.Kind == kind);
            if (count > 0 || kind == _searchFilter) chips.Add(($"{label} {count}", kind));
        }
        var shown = _searchFilter == FilterAll ? combined : combined.Where(h => h.Kind == _searchFilter).ToList();
        RenderHitList(shown, query,
            string.IsNullOrWhiteSpace(_folderSearchStatus) ? "一致した文字を強調しています" : _folderSearchStatus,
            "検索を閉じる", ExitSearch,
            Chips(chips, _searchFilter, value => { _searchFilter = value; _searchIndex = 0; RenderGroups(); SearchBox.Focus(); }, "SearchFilter"));
    }

    /// <summary>A row of toggle buttons, used by the search results and the history list alike.</summary>
    private WrapPanel Chips(IEnumerable<(string Label, string Value)> items, string selected, Action<string> choose, string tagPrefix)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (label, value) in items)
        {
            var button = MakeButton(label, 0, 28);
            button.Padding = new Thickness(12, 2, 12, 2);
            button.Margin = new Thickness(0, 0, 6, 4);
            button.FontSize = 12;
            button.Tag = tagPrefix + value;
            if (value == selected)
            {
                button.Background = Pal("SelectedRowBrush");
                button.FontWeight = FontWeights.SemiBold;
            }
            button.Click += (_, _) => choose(value);
            panel.Children.Add(button);
        }
        return panel;
    }

    /// <summary>Adds text with every occurrence of the query drawn in the accent colour, so it is clear why a row matched.</summary>
    private static void AddHighlighted(System.Windows.Documents.InlineCollection inlines, string text, string query, double size, System.Windows.Media.Brush brush)
    {
        var at = 0;
        while (query.Length > 0 && at < text.Length)
        {
            var found = text.IndexOf(query, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            if (found > at) inlines.Add(new System.Windows.Documents.Run(text[at..found]) { FontSize = size, Foreground = brush });
            inlines.Add(new System.Windows.Documents.Run(text.Substring(found, query.Length))
                { FontSize = size, Foreground = Pal("AccentBrush"), FontWeight = FontWeights.SemiBold });
            at = found + query.Length;
        }
        if (at < text.Length) inlines.Add(new System.Windows.Documents.Run(text[at..]) { FontSize = size, Foreground = brush });
    }

    /// <summary>A file dragged in while a list is shown means "register it": go back to the desk so it can be dropped.</summary>
    internal void LeaveListsForDrop()
    {
        if (_historyKind is not null) { _historyKind = null; UpdateHistoryButton(); }
        if (SearchBox.Text.Length > 0) SearchBox.Clear();
        else RenderGroups();
    }

    /// <summary>Search results and the history view share one list: arrows move, Enter opens, pages when long.</summary>
    private void RenderHitList(List<WorkspaceSearch.Hit> combined, string query, string headingText, string closeName, Action close,
        UIElement? above = null)
    {
        _searchHits = combined;
        _searchIndex = Math.Clamp(_searchIndex, 0, Math.Max(0, combined.Count - 1));
        var limit = Math.Max(1, LayoutPolicy.MaximumSearchItems(Viewport.ActualHeight) - (above is null ? 0 : 1));
        _searchSheet = _searchIndex / limit;
        var rows = new StackPanel();
        if (above is not null) rows.Children.Add(above);
        var tools = new Grid { Height = 28, Margin = new Thickness(0, 0, 0, 10) };
        tools.ColumnDefinitions.Add(new ColumnDefinition());
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = new TextBlock
        {
            Text = headingText,
            Foreground = Pal("MutedBrush"),
            FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0)
        };
        heading.ToolTip = heading.Text;
        tools.Children.Add(heading);
        if (combined.Count > limit)
        {
            var pager = BuildPager(_searchSheet, (combined.Count + limit - 1) / limit,
                n => { _searchSheet = n; _searchIndex = n * limit; RenderGroups(); });
            Grid.SetColumn(pager, 1);
            tools.Children.Add(pager);
        }
        var closeSearch = MakeButton("", 28, 28);
        closeSearch.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        closeSearch.Padding = new Thickness(4);
        closeSearch.Margin = new Thickness(6, 0, 0, 0);
        closeSearch.ToolTip = closeName + "（Esc）";
        System.Windows.Automation.AutomationProperties.SetName(closeSearch, closeName);
        closeSearch.Click += (_, _) => close();
        Grid.SetColumn(closeSearch, 2);
        tools.Children.Add(closeSearch);
        rows.Children.Add(tools);

        _searchSheet = Math.Clamp(_searchSheet, 0, Math.Max(0, (combined.Count - 1) / limit));
        foreach (var hit in combined.Skip(_searchSheet * limit).Take(limit))
        {
            var button = MakeButton("", 0, 42);
            // Only the keyboard selection is filled; a filled background on every row hid which one Enter opens.
            button.Background = ReferenceEquals(hit, combined[_searchIndex])
                ? Pal("SelectedRowBrush")
                : System.Windows.Media.Brushes.Transparent;
            button.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 0, 0, 2);
            if (hit.Item is { IsSticky: true } note) SetStickyTip(button, note);
            else button.ToolTip = hit.Target;
            var label = new TextBlock
            {
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 13,
                Foreground = Pal("TextBrush")
            };
            AddHighlighted(label.Inlines, hit.Name, query, 13, Pal("TextBrush"));
            var where = hit.Workspace.Length == 0 ? "" : $"{hit.Workspace} / {hit.Group}";
            var detail = where.Length > 0 && hit.Detail.Length > 0 ? where + " · " + hit.Detail : where + hit.Detail;
            AddHighlighted(label.Inlines, "   " + detail, query, 11, Pal("MutedBrush"));
            if (hit.Item?.StickyColor is { } color)
            {
                var row = new DockPanel();
                row.Children.Add(StickyIcon(color, 18, new Thickness(0, 0, 7, 0)));
                row.Children.Add(label);
                button.Content = row;
            }
            else button.Content = label;
            var target = hit.Target;
            if (hit.Item?.IsSticky != true && LauncherService.ParentFolder(target) is not null)
            {
                var context = CreateMenu();
                AddMenu(context, "ファイルの場所を開く", () =>
                {
                    try { LauncherService.ShowInFolder(target); }
                    catch (Exception ex) { SetStatus("ファイルの場所を開けません: " + ex.Message, persistent: true); }
                });
                button.ContextMenu = context;
            }
            button.Click += (_, _) =>
            {
                if (hit.Window != IntPtr.Zero) { SwitchToWindow(hit.Window); return; }
                if (hit.Item is { } registered) { Launch(registered); return; }
                if (TryBrowseInstead(target)) return;
                try
                {
                    LauncherService.Open(target);
                    if (!_state.Pinned) HideLauncher();
                }
                catch (Exception ex) { SetStatus("開けません: " + ex.Message, persistent: true); }
            };
            rows.Children.Add(button);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Pal("CardBorderBrush"),
            Background = Pal("CardBrush"),
            Padding = new Thickness(12),
            Child = rows,
            AllowDrop = true,
            Tag = "HitList"
        };
        card.DragEnter += (_, e) =>
        {
            if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) && !e.Data.GetDataPresent(System.Windows.DataFormats.UnicodeText)) return;
            // Swapping the list for the desk inside its own drag event is unsafe; do it right after.
            Dispatcher.BeginInvoke(new Action(LeaveListsForDrop));
        };
        GroupHost.Children.Add(card);
    }

    /// <summary>The double-click event runs its own action only when it differs from the single-click one.</summary>
    internal static bool RunsOnDoubleClick(string single, string twice) => twice != "None" && twice != single;

    private void RunLinkAction(string action, LauncherItem item)
    {
        switch (action)
        {
            case "Open": Launch(item); break;
            case "OpenNew": Launch(item, startNew: true); break;
            case "Edit": EditItem(item.Id); break;
            case "ShowInFolder":
                try { LauncherService.ShowInFolder(item.Target); }
                catch (Exception ex) { SetStatus("ファイルの場所を開けません: " + ex.Message, persistent: true); }
                break;
        }
    }

    private Button BuildItem(LauncherItem item, DeskMetrics? metrics = null, bool showName = true)
    {
        metrics ??= DeskGrid.Metrics("Large");
        if (item.IsSticky) return BuildSticky(item, metrics, showName);
        var stack = new StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new TextBlock
        {
            Text = Uri.TryCreate(item.Target, UriKind.Absolute, out var uri)
                   && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? "\uE774" : "\uE8A5",
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = metrics.IconSize,
            FontWeight = FontWeights.Medium,
            Foreground = Pal("AccentBrush"),
            TextAlignment = TextAlignment.Center, Width = metrics.IconSize, Height = metrics.IconSize,
            Margin = new Thickness(0, 0, 0, 3)
        });
        _ = LoadItemIconAsync(stack, item.Target, metrics.IconSize);

        if (showName)
            stack.Children.Add(NameBlock(item.Name, metrics, Pal("TextBrush")));

        var button = new Button
        {
            Content = stack,
            Style = (Style)FindResource("TileButton"),
            Background = System.Windows.Media.Brushes.Transparent,
            ToolTip = ItemTip(item),
            Tag = item.Id
        };
        ToolTipService.SetShowDuration(button, 20000); // Long enough to read a memo.
        ToolTipService.SetInitialShowDelay(button, 200); // Quicker than the system default, to glance at the memo.
        button.Click += (_, _) => RunLinkAction(_state.LinkSingle, item);
        button.MouseDoubleClick += (_, e) =>
        {
            // The first click already ran the single-click action; the same action is not repeated.
            if (e.ChangedButton != MouseButton.Left || _dragging || !RunsOnDoubleClick(_state.LinkSingle, _state.LinkDouble)) return;
            e.Handled = true;
            RunLinkAction(_state.LinkDouble, item);
        };
        ConfigureMiddleClick(button, item.Id, () => _state.LinkMiddle != "None", () => RunLinkAction(_state.LinkMiddle, item));

        // Grouped: ways to open / about this link / where it sits (the desk adds the icon size) / delete.
        var menu = CreateMenu();
        if (MayBeProgram(item.Target))
            AddMenu(menu, "もう1つ起動", () => Launch(item, startNew: true));
        if (LauncherService.LooksLikeFolder(item.Target) && FolderModeFor(item.FolderOpenMode) != Models.FolderModes.Browse)
            AddMenu(menu, "中身をここで見る", () => BrowseFolder(item.Target));
        if (ImageLoader.IsImage(item.Target))
            AddMenu(menu, "ここで見る", () => ViewImageWithNeighbours(item.Target));
        if (LauncherService.LooksLikeFolder(item.Target))
            menu.Items.Add(BuildFolderModeMenu(item));
        menu.Items.Add(new Separator());
        AddMenu(menu, "名前を変更…", () => RenameItem(item.Id));
        AddMenu(menu, "編集…", () => EditItem(item.Id));
        if (LauncherService.ParentFolder(item.Target) is not null)
            AddMenu(menu, "ファイルの場所を開く", () =>
            {
                try { LauncherService.ShowInFolder(item.Target); }
                catch (Exception ex) { SetStatus("ファイルの場所を開けません: " + ex.Message, persistent: true); }
            });
        if (ManagedPath(item) is { } managedPath)
        {
            var vault = new MenuItem { Header = "保管ファイル" };
            var openVault = new MenuItem { Header = "保管場所を開く" };
            openVault.Click += (_, _) =>
            {
                try { LauncherService.Open(System.IO.Path.GetDirectoryName(managedPath)!); }
                catch (Exception ex) { SetStatus("保管場所を開けません: " + ex.Message, persistent: true); }
            };
            vault.Items.Add(openVault);
            var retire = new MenuItem { Header = "保管ファイルもごみ箱へ移す…" };
            retire.Click += (_, _) => RetireManagedAsset(item.Id);
            vault.Items.Add(retire);
            menu.Items.Add(vault);
        }
        menu.Items.Add(new Separator());
        // Only offered once the workspace has a screen layout; one is started from the desk or tab menu.
        if (_state.Pages.FirstOrDefault(p => p.Groups.Any(g => g.Items.Any(i => i.Id == item.Id))) is { Layout.Count: > 0 })
            AddMenu(menu, "画面配置へ移動", () => MoveLinkToLayout(item.Id));
        menu.Items.Add(new Separator());
        AddMenu(menu, "削除", () => DeleteItem(item.Id));
        button.ContextMenu = menu;
        return button;
    }

    /// <summary>
    /// What it is at a glance: name, short name, memo and where it points. Everything else Windows knows
    /// about the file is shown at the bottom of the edit dialog.
    /// </summary>
    private static System.Windows.Controls.ToolTip ItemTip(LauncherItem item)
    {
        var lines = new StackPanel { MaxWidth = 380 };
        TextBlock Line(string text, bool muted = false, double size = 12)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new Thickness(0, 1, 0, 1) };
            if (muted) block.Foreground = Pal("MutedBrush");
            return block;
        }
        lines.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(item.Alias)) lines.Children.Add(Line("呼び名: " + item.Alias, muted: true));
        if (!string.IsNullOrWhiteSpace(item.Memo)) lines.Children.Add(Line(item.Memo.Trim()));
        lines.Children.Add(Line(item.Target, muted: true, size: 11));
        return new System.Windows.Controls.ToolTip { Content = lines };
    }

    private static async Task LoadItemIconAsync(StackPanel stack, string target, double size)
    {
        var image = await ItemIconProvider.GetAsync(target, large: size > 56);
        if (image is null) return;
        stack.Children.RemoveAt(0);
        stack.Children.Insert(0, new System.Windows.Controls.Image
        {
            Source = image, Width = size, Height = size, Margin = new Thickness(0, 0, 0, 3)
        });
    }

    private static TextBlock NameBlock(string text, DeskMetrics metrics, System.Windows.Media.Brush? foreground)
    {
        var lineHeight = Math.Round(metrics.FontSize * 1.13); // 13px at the Large size, as before.
        var block = new TextBlock
        {
            Text = text,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = metrics.TileWidth - 4, Height = lineHeight * metrics.Lines,
            TextWrapping = metrics.Lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            LineHeight = lineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            FontSize = metrics.FontSize
        };
        if (foreground is not null) block.Foreground = foreground;
        return block;
    }

    private ContextMenu CreateMenu()
    {
        // Menus are popups that inherit fonts from the button they open from; the header buttons use the icon font.
        var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 13 };
        menu.Opened += (_, _) => TidySeparators(menu);
        return menu;
    }

    /// <summary>Menus are assembled in parts; a group that ended up empty must not leave two lines in a row.</summary>
    internal static void TidySeparators(ItemsControl menu)
    {
        Separator? pending = null;
        var anyShown = false;
        foreach (var entry in menu.Items.OfType<FrameworkElement>())
        {
            if (entry is Separator line)
            {
                line.Visibility = Visibility.Collapsed;
                if (anyShown) pending = line;
                continue;
            }
            if (entry.Visibility != Visibility.Visible) continue;
            if (pending is not null) { pending.Visibility = Visibility.Visible; pending = null; }
            anyShown = true;
        }
    }

    private static void AddMenu(ContextMenu menu, string title, Action action)
    {
        var option = new MenuItem { Header = title };
        option.Click += (_, _) => action();
        menu.Items.Add(option);
    }

    private Button MakeButton(string label, double width, double height)
    {
        return new Button
        {
            Content = label,
            Width = width > 0 ? width : double.NaN,
            Height = height,
            Style = (Style)FindResource("ChromeButton"),
            Background = Pal("ButtonFillBrush"),
            Foreground = Pal("TextBrush")
        };
    }

    private static List<string> ReadExternalTargets(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) &&
            data.GetData(DataFormats.FileDrop) is string[] files)
            return files.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Text })
        {
            if (data.GetDataPresent(format) && data.GetData(format) is string raw)
            {
                var target = raw.Trim();
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    return new List<string> { uri.AbsoluteUri };
            }
        }

        return new List<string>();
    }

    private void OnWindowWheel(object sender, MouseWheelEventArgs e)
    {
        _middlePressed = null; // A wheel turn while the middle button is down is the call gesture, not a click.
        if (SearchBox.IsVisible && SearchBox.Text.Length > 0)
        {
            e.Handled = true;
            return;
        }
        if (_browsePath is not null || _viewerFiles is not null) return; // Let the file list scroll / the viewer turn pages.
        if (_historyKind is not null) return; // Let the history list scroll; tabs stay put.
        if (IsWithinTag(e.OriginalSource as DependencyObject, "NotesPanel")) return; // Scroll the notes, not the tabs.
        if (_openDeskId.HasValue) { e.Handled = true; return; }
        var visible = _state.Pages.Where(p => !p.Archived).ToList();
        if (visible.Count <= 1) return;
        e.Handled = true;
        var index = visible.FindIndex(p => p.Id == _state.ActivePageId);
        var next = index + (e.Delta < 0 ? 1 : -1);
        if (next < 0 || next >= visible.Count)
        {
            if (!_state.WrapTabs) return; // Stop at the ends when wrapping is off.
            next = (next + visible.Count) % visible.Count;
        }
        var id = visible[next].Id;
        Mutate(s => s.ActivePageId = id, "タブを切り替えました");
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_ready || _fixingSize) return;

        // Growing is always allowed, even when the desk was already below the minimum scale.
        if ((LayoutPolicy.CanFitAll(_state, ActualWidth, ActualHeight) ||
             ActualWidth >= _validWidth - 0.5 && ActualHeight >= _validHeight - 0.5) &&
            TabsFit(_state, ActualWidth, ActualHeight))
        {
            _validWidth = ActualWidth;
            _validHeight = ActualHeight;
            _resizeTimer.Stop();
            _resizeTimer.Start();
        }
        else
        {
            _fixingSize = true;
            Width = _validWidth;
            Height = _validHeight;
            _fixingSize = false;
            SetStatus("デスクの項目が小さくなりすぎるため、これ以上は縮められません。");
        }
    }

    private void OnResizeTimer(object? sender, EventArgs e)
    {
        _resizeTimer.Stop();
        if (_dragging || !_ready || !double.IsFinite(ActualWidth) || !double.IsFinite(ActualHeight))
            return;
        try
        {
            var next = StateStore.Clone(_state);
            next.Width = ActualWidth;
            next.Height = ActualHeight;
            _store.Save(next);
            _state = next;
        }
        catch (Exception ex) { SetStatus("サイズを保存できません: " + ex.Message, persistent: true); }
    }

    /// <summary>Bottom gap of the toast: higher while the recent-files strip is shown, so it never covers it.</summary>
    private double _toastBottom = 14;

    private void SetStatus(string text, bool persistent = false, bool undo = false)
    {
        _toastTimer.Stop();
        StatusText.Text = text;
        UndoButton.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
        StatusToast.Visibility = Visibility.Visible;
        // Routine confirmations (e.g. "配置を保存しました") get a small pill that fades on its own;
        // messages that stay until closed keep the full size and the close button.
        var compact = !persistent;
        StatusCloseButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        StatusToast.Padding = compact ? new Thickness(12, 3, undo ? 4 : 12, 3) : new Thickness(12, 8, 6, 8);
        StatusToast.CornerRadius = new CornerRadius(compact ? 14 : 10);
        StatusToast.Margin = new Thickness(18, 0, 18, _toastBottom);
        StatusText.FontSize = compact ? 11.5 : 12;
        UndoButton.Height = compact ? 22 : 28;
        UndoButton.Margin = new Thickness(compact ? 6 : 10, 0, 0, 0);
        // Leave a little more time to reach the undo button.
        _toastTimer.Interval = TimeSpan.FromSeconds(undo ? 5 : 2.5);
        if (!persistent) _toastTimer.Start();
    }

    private void DismissStatus()
    {
        _toastTimer.Stop();
        StatusToast.Visibility = Visibility.Collapsed;
    }

    private void OnDismissStatus(object sender, RoutedEventArgs e) => DismissStatus();
}
