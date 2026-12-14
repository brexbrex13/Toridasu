using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace ModernLauncher;

/// <summary>
/// A read-only window onto a registered real folder: browse, filter and open its files in place.
/// Nothing here is saved, and files are never moved, renamed or deleted.
/// </summary>
public partial class MainWindow
{
    internal const int BrowseVisibleLimit = 300;
    private string? _browseRoot;
    private string? _browsePath;
    private FolderListing.Result? _browseResult;
    private string _browseFilter = "";
    private bool _browseFilterFocused;
    private long _browseGeneration;
    /// <summary>Show only pictures, as thumbnails. Kept while the app runs; applies to folders that have pictures.</summary>
    private bool _browseImages;

    internal bool IsBrowsing => _browsePath is not null;
    internal bool IsBrowseLoaded => _browseResult is not null;

    internal void BrowseFolder(string target)
    {
        var path = LauncherService.NormalizePath(target);
        if (SearchBox.Text.Length > 0) SearchBox.Clear();
        _browseRoot = Path.TrimEndingDirectorySeparator(path);
        if (_browseRoot.Length == 2 && _browseRoot[1] == ':') _browseRoot += "\\";
        BrowseTo(_browseRoot);
    }

    private void BrowseTo(string path)
    {
        _browsePath = path;
        _browseResult = null;
        _browseFilter = "";
        var generation = ++_browseGeneration;
        RenderGroups();
        // Reading may block on a slow drive, so it runs off the UI thread; the result is applied back on it.
        FolderListing.ReadAsync(path).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation != _browseGeneration) return;
            _browseResult = task.IsCompletedSuccessfully ? task.Result
                : new FolderListing.Result(Array.Empty<FolderListing.Entry>(), false,
                    "フォルダを読めません: " + task.Exception?.GetBaseException().Message);
            RenderGroups();
        })), TaskScheduler.Default);
    }

    internal void CloseBrowse()
    {
        if (_browsePath is null) return;
        _browsePath = _browseRoot = null;
        _browseResult = null;
        _browseGeneration++;
        RenderGroups();
        SearchBox.Focus();
    }

    internal string FolderModeFor(string? linkMode) => linkMode ?? _state.FolderOpenMode;

    /// <summary>"開き方" for one folder link; the first choice follows the common setting.</summary>
    private System.Windows.Controls.MenuItem BuildFolderModeMenu(LauncherItem item)
    {
        var modes = new System.Windows.Controls.MenuItem { Header = "開き方" };
        var common = Ui.SettingsDialog.FolderModeChoices.First(c => c.Value == _state.FolderOpenMode).Label;
        var choices = new[] { ("共通設定に従う（" + common + "）", (string?)null) }
            .Concat(Ui.SettingsDialog.FolderModeChoices.Select(c => (c.Label, (string?)c.Value)));
        foreach (var (label, value) in choices)
        {
            var choice = new System.Windows.Controls.MenuItem { Header = label, IsCheckable = true, IsChecked = item.FolderOpenMode == value };
            var id = item.Id;
            choice.Click += (_, _) => Mutate(s => FindItem(s, id)!.FolderOpenMode = value, "このフォルダの開き方を変更しました");
            modes.Items.Add(choice);
        }
        return modes;
    }

    /// <summary>
    /// Opens a folder link the chosen way (the link's own setting first, then the common one).
    /// Returns false when the target is not a folder or Explorer is wanted, so the normal open runs.
    /// </summary>
    private bool TryBrowseInstead(string target, string? linkMode = null)
    {
        var mode = FolderModeFor(linkMode);
        if (mode == FolderModes.Explorer || !LauncherService.LooksLikeFolder(target)) return false;
        try { if (!Directory.Exists(LauncherService.NormalizePath(target))) return false; }
        catch (Exception) { return false; }
        if (mode == FolderModes.Browse) { BrowseFolder(target); return true; }
        if (string.IsNullOrWhiteSpace(_state.FilerPath))
        {
            SetStatus("ファイラーが設定されていないため、エクスプローラーで開きます（設定 → フォルダ）。");
            return false;
        }
        try
        {
            LauncherService.OpenWithFiler(_state.FilerPath, _state.FilerArguments, target);
            if (!_state.Pinned) HideLauncher();
        }
        catch (Exception ex) { SetStatus("ファイラーで開けません: " + ex.Message, persistent: true); }
        return true;
    }

    private void RenderBrowse()
    {
        if (_browsePath is not { } path || _browseRoot is not { } root) return;
        var shade = new Grid
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(65, 0, 0, 0)),
            Tag = "FolderBackdrop"
        };
        shade.MouseLeftButtonDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, shade)) { e.Handled = true; CloseBrowse(); }
        };
        var width = Math.Max(300, Math.Min(620, ActualWidth - 48));
        var height = Math.Max(240, ActualHeight - 70);
        var card = new Border
        {
            Width = width, Height = height, Padding = new Thickness(16),
            CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1),
            BorderBrush = Pal("PopupBorderBrush"),
            Background = Pal("PopupBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 7,
                Opacity = _state.DarkTheme ? 0.25 : 0.14, Color = System.Windows.Media.Colors.Black },
            Focusable = true, Tag = "FolderModal"
        };
        var layout = new DockPanel { Tag = "BrowseCard" };

        var header = new DockPanel { Height = 28, Margin = new Thickness(0, 0, 0, 8) };
        var close = IconButton("", "閉じる（外側クリック / Esc）");
        close.Click += (_, _) => CloseBrowse();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var explorer = MakeButton("エクスプローラーで開く", 0, 26);
        explorer.Padding = new Thickness(10, 2, 10, 2);
        explorer.Margin = new Thickness(6, 0, 6, 0);
        explorer.FontSize = 12;
        explorer.Click += (_, _) => OpenAndMaybeHide(path, "フォルダを開けません: ");
        DockPanel.SetDock(explorer, Dock.Right);
        header.Children.Add(explorer);
        var hasImages = _browseResult?.Entries.Any(e => !e.IsFolder && ImageLoader.IsImage(e.Path)) == true;
        var imagesOnly = _browseImages && hasImages;
        if (hasImages)
        {
            var toggle = MakeButton(imagesOnly ? "一覧" : "画像", 0, 26);
            toggle.Padding = new Thickness(10, 2, 10, 2);
            toggle.FontSize = 12;
            toggle.Tag = "BrowseImagesToggle";
            toggle.ToolTip = imagesOnly ? "すべての項目を一覧で表示" : "画像だけをサムネイルで表示";
            toggle.Click += (_, _) => { _browseImages = !imagesOnly; RenderGroups(); };
            DockPanel.SetDock(toggle, Dock.Right);
            header.Children.Add(toggle);
        }
        header.Children.Add(BuildBrowsePath(root, path));
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var filterRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        filterRow.Children.Add(new TextBlock { Text = "絞り込み", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Pal("MutedBrush"), Margin = new Thickness(2, 0, 8, 0) });
        var filter = new TextBox { Text = _browseFilter, Height = 32, Padding = new Thickness(10, 6, 10, 5),
            Tag = "BrowseFilter" };
        System.Windows.Automation.AutomationProperties.SetName(filter, "ファイル名で絞り込み");
        filterRow.Children.Add(filter);
        DockPanel.SetDock(filterRow, Dock.Top);
        layout.Children.Add(filterRow);

        var status = new TextBlock { FontSize = 11, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = Pal("MutedBrush"), Tag = "BrowseStatus" };
        DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(status);

        var rows = new StackPanel();
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows };
        layout.Children.Add(scroller);
        void Fill()
        {
            rows.Children.Clear();
            if (_browseResult is not { } result) { status.Text = "読み込み中…"; return; }
            var matches = result.Entries.Where(e => (_browseFilter.Length == 0 ||
                e.Name.Contains(_browseFilter, StringComparison.OrdinalIgnoreCase)) &&
                (!imagesOnly || (!e.IsFolder && ImageLoader.IsImage(e.Path)))).ToList();
            // ← → in the viewer go through the pictures listed here, in the same order.
            var images = matches.Where(e => !e.IsFolder && ImageLoader.IsImage(e.Path)).Select(e => e.Path).ToList();
            if (imagesOnly)
            {
                var grid = new WrapPanel { Tag = "BrowseImageGrid" };
                foreach (var entry in matches.Take(BrowseVisibleLimit)) grid.Children.Add(BuildBrowseThumbnail(entry, images));
                rows.Children.Add(grid);
            }
            else
                foreach (var entry in matches.Take(BrowseVisibleLimit)) rows.Children.Add(BuildBrowseRow(entry, images));
            var notes = new List<string>();
            if (result.Error is { } error) notes.Add(error);
            else if (result.Entries.Count == 0) notes.Add("このフォルダは空です。");
            else if (matches.Count == 0) notes.Add("一致する項目はありません。");
            else notes.Add(_browseFilter.Length == 0 ? $"{matches.Count} 件" : $"{matches.Count} 件 / {result.Entries.Count} 件");
            if (matches.Count > BrowseVisibleLimit) notes.Add($"先頭の {BrowseVisibleLimit} 件だけ表示しています。絞り込んでください。");
            if (result.Truncated) notes.Add($"項目が多いため、最初の {FolderListing.MaximumEntries} 件だけ読み込みました。");
            status.Text = string.Join(" ", notes);
        }
        Fill();
        filter.TextChanged += (_, _) => { _browseFilter = filter.Text.Trim(); Fill(); scroller.ScrollToTop(); };
        filter.GotKeyboardFocus += (_, _) => _browseFilterFocused = true;
        filter.LostKeyboardFocus += (_, _) => _browseFilterFocused = false;
        filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (rows.Children.OfType<Button>().FirstOrDefault() ??
                    rows.Children.OfType<WrapPanel>().FirstOrDefault()?.Children.OfType<Button>().FirstOrDefault()) is { } first)
            {
                first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
        };

        card.Child = layout;
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        shade.Children.Add(card);
        ModalHost.Children.Add(shade);
        ModalHost.Visibility = Visibility.Visible;
        // Re-renders (for example when recent files refresh) rebuild the card; keep typing where it was.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!filter.IsLoaded) return;
            if (_browseFilterFocused || Keyboard.FocusedElement is null or Window || ReferenceEquals(Keyboard.FocusedElement, SearchBox))
            {
                filter.Focus();
                filter.CaretIndex = filter.Text.Length;
            }
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private StackPanel BuildBrowsePath(string root, string path)
    {
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Tag = "BrowsePath" };
        var parts = new List<(string Name, string Path)> { (FolderTitle(root), root) };
        if (!string.Equals(root, path, StringComparison.OrdinalIgnoreCase))
        {
            var current = root;
            foreach (var part in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                parts.Add((part, current));
            }
        }
        for (var i = 0; i < parts.Count; i++)
        {
            var (name, target) = parts[i];
            if (i == parts.Count - 1)
            {
                steps.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold,
                    Foreground = Foreground, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = target, Margin = new Thickness(4, 0, 0, 0) });
                break;
            }
            var step = new Button
            {
                Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 },
                Style = (Style)FindResource("ChromeButton"), Foreground = Pal("MutedBrush"),
                Padding = new Thickness(6, 2, 6, 2), FontSize = 13, Height = 26, ToolTip = target
            };
            step.Click += (_, _) => BrowseTo(target);
            steps.Children.Add(step);
            steps.Children.Add(new TextBlock { Text = "›", Foreground = Pal("MutedBrush"),
                Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        return steps;
    }

    private static string FolderTitle(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private Button BuildBrowseThumbnail(FolderListing.Entry entry, List<string> images)
    {
        var tile = MakeButton("", 116, 124);
        tile.Background = System.Windows.Media.Brushes.Transparent;
        tile.Margin = new Thickness(0, 0, 6, 6);
        tile.Padding = new Thickness(4);
        tile.ToolTip = entry.Name + "\n" + entry.Modified.ToString("g");
        var stack = new StackPanel();
        var picture = new System.Windows.Controls.Image { Width = 104, Height = 90, Stretch = Stretch.Uniform };
        stack.Children.Add(picture);
        stack.Children.Add(new TextBlock { Text = entry.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        tile.Content = stack;
        _ = LoadThumbnailAsync(picture, entry.Path);
        AttachImageActions(tile, entry, images);
        return tile;
    }

    private static async Task LoadThumbnailAsync(System.Windows.Controls.Image image, string path)
        => image.Source = await ModernLauncher.Windows.ItemIconProvider.GetAsync(path, large: true);

    /// <summary>Click opens the chosen way; the menu offers both ways, whichever is set.</summary>
    private void AttachImageActions(Button button, FolderListing.Entry entry, List<string> images)
    {
        var index = Math.Max(0, images.IndexOf(entry.Path));
        button.Click += (_, _) => OpenImage(images, index);
        var menu = CreateMenu();
        AddMenu(menu, "ここで見る", () => ViewImages(images, index));
        AddMenu(menu, "標準アプリで開く", () => OpenAndMaybeHide(entry.Path, "開けません: "));
        AddMenu(menu, "このデスクにリンクを登録", () => RegisterFromBrowse(entry));
        button.ContextMenu = menu;
    }

    private Button BuildBrowseRow(FolderListing.Entry entry, List<string> images)
    {
        var row = MakeButton("", 0, 34);
        row.Background = System.Windows.Media.Brushes.Transparent;
        row.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch;
        row.Padding = new Thickness(6, 2, 8, 2);
        row.Margin = new Thickness(0, 0, 0, 1);
        row.ToolTip = entry.Path;
        var line = new DockPanel();
        var icon = new System.Windows.Controls.Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        line.Children.Add(icon);
        _ = LoadPreviewIconAsync(icon, entry.Path);
        var detail = new TextBlock
        {
            Text = entry.IsFolder ? "フォルダ" : entry.Modified.ToString("g"),
            FontSize = 11, Foreground = Pal("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        };
        DockPanel.SetDock(detail, Dock.Right);
        line.Children.Add(detail);
        line.Children.Add(new TextBlock { Text = entry.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis });
        row.Content = line;
        if (!entry.IsFolder && ImageLoader.IsImage(entry.Path))
        {
            AttachImageActions(row, entry, images);
            return row;
        }
        row.Click += (_, _) =>
        {
            if (entry.IsFolder) BrowseTo(entry.Path);
            else OpenAndMaybeHide(entry.Path, "開けません: ");
        };
        var menu = CreateMenu();
        AddMenu(menu, "開く", () => OpenAndMaybeHide(entry.Path, "開けません: "));
        AddMenu(menu, "このデスクにリンクを登録", () => RegisterFromBrowse(entry));
        row.ContextMenu = menu;
        return row;
    }

    private void RegisterFromBrowse(FolderListing.Entry entry)
    {
        var pageId = CurrentPage.Id;
        var deskId = CurrentDesk.Id;
        Mutate(s => FindGroup(s, pageId, deskId).Items.Add(new LauncherItem
            { Name = LauncherService.SuggestedName(entry.Path), Target = entry.Path }),
            "「" + entry.Name + "」をデスクに登録しました");
    }

    private void OpenAndMaybeHide(string target, string failure)
    {
        try
        {
            LauncherService.Open(target);
            if (!_state.Pinned) HideLauncher();
        }
        catch (Exception ex) { SetStatus(failure + ex.Message, persistent: true); }
    }

    private Button IconButton(string glyph, string tip)
    {
        var button = MakeButton(glyph, 28, 26);
        button.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        button.Padding = new Thickness(4);
        button.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }
}
