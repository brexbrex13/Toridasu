using System.IO;
using System.Windows;
using System.Windows.Controls;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using ModernLauncher.Windows;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher;

/// <summary>
/// "画面配置": the windows a workspace works with and where they go, shown as their own band at the top of the
/// desk (apart from ordinary links). Arranging opens or reuses each window and places it; capturing takes the
/// current windows; the editor fixes rows one by one.
/// </summary>
public partial class MainWindow
{
    private bool _layoutRunning;

    internal string StatusMessage => StatusText.Text;

    /// <summary>Checks supply the open windows and the arranging here, so they never touch real windows.</summary>
    internal Func<List<LayoutCandidate>>? LayoutCandidatesForTest { get; set; }
    internal Func<IReadOnlyList<LayoutWindow>, List<LayoutRunner.Outcome>>? LayoutRunForTest { get; set; }
    internal Action<Window>? LayoutCaptureForTest { get; set; }
    internal Action<Window>? LayoutEditForTest { get; set; }
    internal Func<IReadOnlyList<LayoutWindow>, Dictionary<Guid, WindowPlacer.Bounds>>? LayoutLocateForTest { get; set; }

    /// <summary>"位置を記憶": the band's windows that are open now keep where they are as their place.</summary>
    internal void RememberPositions(Guid pageId)
    {
        if (_state.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page || page.Layout.Count == 0) return;
        var windows = page.Layout.Select(Copy).ToList();
        var found = LayoutLocateForTest is { } locate ? locate(windows) : LayoutRunner.Locate(windows);
        if (found.Count == 0)
        {
            SetStatus("画面配置の窓が開いていません。窓を開いて好きな位置に置いてから押してください", persistent: true);
            return;
        }
        Mutate(s =>
        {
            foreach (var row in s.Pages.First(p => p.Id == pageId).Layout)
            {
                if (!found.TryGetValue(row.Id, out var bounds)) continue;
                row.X = bounds.X; row.Y = bounds.Y; row.Width = bounds.Width; row.Height = bounds.Height;
                row.Maximized = bounds.Maximized;
                row.HasPosition = true;
            }
        }, null);
        var missing = windows.Where(w => !found.ContainsKey(w.Id)).Select(LayoutName).ToList();
        SetStatus($"{found.Count} 個の窓の位置を記憶しました" +
                  (missing.Count > 0 ? "。開いていない窓: " + string.Join("、", missing) : ""), persistent: missing.Count > 0);
    }

    /// <summary>A desk link becomes a window of the layout: opened by "並べる", placed once its position is remembered.</summary>
    internal void MoveLinkToLayout(Guid itemId)
    {
        if (FindItem(_state, itemId) is not { IsSticky: false } item) return;
        var pageId = _state.Pages.First(p => p.Groups.Any(g => g.Items.Any(i => i.Id == itemId))).Id;
        Mutate(s =>
        {
            var page = s.Pages.First(p => p.Id == pageId);
            foreach (var group in page.Groups) group.Items.RemoveAll(i => i.Id == itemId);
            page.Layout.Add(new LayoutWindow
            {
                Name = item.Name, Target = item.Target, HasPosition = false,
                OpenMode = LayoutRunner.IsWeb(item.Target) ? LayoutModes.BrowserWindow : LayoutModes.Normal
            });
        }, null);
        SetStatus("「" + item.Name + "」を画面配置へ移動しました。開いて好きな位置に置いたら、帯の「位置を記憶」を押してください", persistent: true);
    }

    /// <summary>"デスクへ戻す": a layout window becomes an ordinary link on the desk again.</summary>
    private void MoveLayoutToDesk(Guid pageId, Guid windowId)
    {
        if (_state.Pages.FirstOrDefault(p => p.Id == pageId)?.Layout.FirstOrDefault(w => w.Id == windowId) is not { } window) return;
        if (window.Target.Trim().Length == 0) { SetStatus("起動先が入っていない窓はデスクへ戻せません（「編集…」で入れてください）"); return; }
        var name = LayoutName(window);
        Mutate(s =>
        {
            var page = s.Pages.First(p => p.Id == pageId);
            page.Layout.RemoveAll(w => w.Id == windowId);
            page.Groups.First(g => g.IsDeskRoot).Items.Add(new LauncherItem { Name = name, Target = window.Target.Trim() });
        }, "「" + name + "」をデスクへ戻しました");
    }

    /// <summary>Arranges every ticked window of the workspace, or only <paramref name="only"/>.</summary>
    internal void ArrangeLayout(Guid pageId, Guid? only = null)
    {
        if (_state.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return;
        if (page.Layout.Count == 0) { SetStatus("画面配置に窓がありません（デスクの右クリック「今の画面を取り込む…」）"); return; }
        if (_layoutRunning) { SetStatus("画面を並べている途中です"); return; }
        var windows = page.Layout.Where(w => only.HasValue ? w.Id == only : w.Enabled).Select(Copy).ToList();
        if (windows.Count == 0) { SetStatus("「使う」にチェックの入った窓がありません（画面配置の「編集…」）"); return; }
        if (LayoutRunForTest is { } run) { ReportLayout(run(windows)); return; }
        _layoutRunning = true;
        if (!_state.Pinned) HideLauncher();
        SetStatus("画面を並べています…");
        Task.Run(() => LayoutRunner.Run(windows, message => Dispatcher.BeginInvoke(new Action(() => SetStatus(message)))))
            .ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
            {
                _layoutRunning = false;
                ReportLayout(task.IsCompletedSuccessfully ? task.Result : new());
            })), TaskScheduler.Default);
    }

    private void ReportLayout(List<LayoutRunner.Outcome> outcomes)
    {
        var placed = outcomes.Count(o => o.Placed);
        var failed = outcomes.Where(o => !o.Placed).ToList();
        if (failed.Count == 0) { SetStatus($"{placed} 個の窓を並べました"); return; }
        var lines = failed.Select(o => "・" + LayoutName(o.Window) + ": " + o.Message);
        SetStatus($"{placed} 個を並べました。並べられなかった窓があります（画面配置の「編集…」で直せます）\n" + string.Join("\n", lines), persistent: true);
    }

    internal static string LayoutName(LayoutWindow window) =>
        !string.IsNullOrWhiteSpace(window.Name) ? window.Name.Trim() : NameFor(window.Target, window.OpenMode);

    private static string NameFor(string target, string mode)
    {
        target = target.Trim();
        if (target.Length == 0) return mode == LayoutModes.BrowserWindow ? "ブラウザー" : "（起動先なし）";
        if (LayoutRunner.IsWeb(target)) return Uri.TryCreate(target, UriKind.Absolute, out var uri) ? uri.Host : target;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        return name.Length == 0 ? target : name;
    }

    private static LayoutWindow Copy(LayoutWindow w) => new()
    {
        Id = w.Id, Target = w.Target, Name = w.Name, OpenMode = w.OpenMode, X = w.X, Y = w.Y, Width = w.Width, Height = w.Height,
        Maximized = w.Maximized, Enabled = w.Enabled, HasPosition = w.HasPosition
    };

    /// <summary>Where a file seen in a window title is looked for: this workspace's real folders, then the usual places.</summary>
    private static List<string> FileSearchFolders(LauncherPage page)
    {
        var folders = page.Groups.SelectMany(g => g.Items).Where(i => !i.IsSticky).Select(i => LauncherService.NormalizePath(i.Target))
            .Where(t => Path.IsPathFullyQualified(t) && Directory.Exists(t)).ToList();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        folders.Add(Path.Combine(home, "Downloads"));
        return folders;
    }

    /// <summary>Open windows other than the launcher's, each with its best guess of what it shows.</summary>
    private List<LayoutCandidate> LayoutCandidates(LauncherPage page)
    {
        if (LayoutCandidatesForTest is { } supply) return supply();
        if (_preview) return new();
        var folders = WindowPlacer.ExplorerFolders();
        var links = page.Groups.SelectMany(g => g.Items).Where(i => !i.IsSticky).ToList();
        var searchIn = FileSearchFolders(page);
        var known = page.Layout.Select(w => w.Target).Where(t => t.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<LayoutCandidate>();
        foreach (var window in WindowSwitcher.List())
        {
            if (WindowPlacer.Read(window.Handle) is not { } bounds) continue;
            var browser = WindowPlacer.IsBrowser(window.ProgramPath);
            var (target, mode, linked) = GuessTarget(window.Title, window.ProgramPath,
                folders.TryGetValue(window.Handle, out var folder) ? folder : null,
                browser, browser ? WindowContent.BrowserAddress(window.Handle) : null,
                browser || window.ProcessId == 0 ? Array.Empty<string>() : ProcessFiles.Opened(window.ProcessId), links,
                name => WindowContent.FindFile(name, searchIn));
            result.Add(new LayoutCandidate(window.Handle, window.Title, window.Program, target, mode, bounds,
                linked || (target.Length > 0 && known.Contains(target))));
        }
        return result;
    }

    /// <summary>
    /// What a window most likely shows: an Explorer folder; a web page (read from the address bar); the file the
    /// program was started with when the title names it; a file named in the title (a link of this workspace
    /// first, else found on disk); or else the program itself.
    /// </summary>
    internal static (string Target, string Mode, bool Linked) GuessTarget(string title, string? program, string? folder, bool browser,
        string? address, IReadOnlyList<string> opened, IEnumerable<LauncherItem> links, Func<string, string?> findFile)
    {
        static string Plain(string target) => Path.TrimEndingDirectorySeparator(LauncherService.NormalizePath(target));
        if (folder is not null)
            return (folder, LayoutModes.Normal, links.Any(l => string.Equals(Plain(l.Target), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)));
        if (browser) return (address ?? "", LayoutModes.BrowserWindow, false);
        if (ProcessFiles.MatchTitle(title, opened) is { } started)
            return (started, LayoutModes.Normal, links.Any(l => string.Equals(Plain(l.Target), Plain(started), StringComparison.OrdinalIgnoreCase)));
        foreach (var link in links)
        {
            if (LayoutRunner.IsWeb(link.Target)) continue;
            var name = Path.GetFileNameWithoutExtension(Plain(link.Target));
            if (name.Length >= 2 && title.Contains(name, StringComparison.OrdinalIgnoreCase)) return (link.Target, LayoutModes.Normal, true);
        }
        foreach (var name in WindowContent.FileNamesInTitle(title))
            if (findFile(name) is { } file) return (file, LayoutModes.Normal, false);
        return (program ?? "", LayoutModes.Normal, false);
    }

    /// <summary>The name a captured window gets on the band: the file or folder name, the site, or the program's name.</summary>
    internal static string CapturedName(LayoutCandidate window) =>
        window.Target.Length == 0 || window.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && window.Program.Length > 0
            ? (window.OpenMode == LayoutModes.BrowserWindow ? window.Program : window.Program.Length > 0 ? window.Program : NameFor(window.Target, window.OpenMode))
            : NameFor(window.Target, window.OpenMode);

    internal void CaptureLayout(Guid pageId)
    {
        if (_dialogOpen || _state.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return;
        var candidates = LayoutCandidates(page);
        List<LayoutCandidate>? chosen;
        _dialogOpen = true;
        try { chosen = LayoutCaptureDialog.Show(this, page.Name, candidates, LayoutCaptureForTest); }
        finally { _dialogOpen = false; }
        if (chosen is not { Count: > 0 }) return;
        var added = 0;
        var updated = 0;
        Mutate(s =>
        {
            var layout = s.Pages.First(p => p.Id == pageId).Layout;
            foreach (var window in chosen)
            {
                // The same file, folder, page or program already in the layout gets the new position.
                var row = window.Target.Length > 0
                    ? layout.FirstOrDefault(w => string.Equals(w.Target, window.Target, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (row is null)
                {
                    row = new LayoutWindow { Target = window.Target, OpenMode = window.OpenMode, Name = CapturedName(window) };
                    layout.Add(row);
                    added++;
                }
                else updated++;
                row.X = window.Bounds.X; row.Y = window.Bounds.Y; row.Width = window.Bounds.Width; row.Height = window.Bounds.Height;
                row.Maximized = window.Bounds.Maximized;
                LayoutRunner.Remember(row.Id, window.Handle);
            }
        }, null);
        var missing = chosen.Count(c => c.Target.Length == 0);
        SetStatus($"画面配置に {added} 個を追加、{updated} 個を更新しました" +
                  (missing > 0 ? $"。{missing} 個は開く場所が分からなかったので、「編集…」で入れてください" : ""), persistent: missing > 0);
    }

    internal void EditLayout(Guid pageId)
    {
        if (_dialogOpen || _state.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return;
        var actions = new LayoutEditActions(
            page.Groups.SelectMany(g => g.Items).Where(i => !i.IsSticky).ToList(),
            () => LayoutCandidates(page),
            (window, report) =>
            {
                if (LayoutRunForTest is { } run) { report(run(new[] { window }).FirstOrDefault()?.Message ?? ""); return; }
                Task.Run(() => LayoutRunner.RunOne(window)).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
                    report(task.IsCompletedSuccessfully ? task.Result.Message : "並べられませんでした"))), TaskScheduler.Default);
            });
        List<LayoutWindow>? edited;
        _dialogOpen = true;
        try { edited = LayoutEditDialog.Show(this, page.Name, page.Layout.Select(Copy).ToList(), actions, LayoutEditForTest); }
        finally { _dialogOpen = false; }
        if (edited is null) return;
        Mutate(s => s.Pages.First(p => p.Id == pageId).Layout = edited,
            edited.Count == 0 ? "画面配置を空にしました" : "画面配置を保存しました");
    }

    private void RemoveLayoutWindow(Guid pageId, Guid windowId, string name) =>
        Mutate(s => s.Pages.First(p => p.Id == pageId).Layout.RemoveAll(w => w.Id == windowId), "「" + name + "」を画面配置から外しました");

    private Task LoadBandIconAsync(System.Windows.Controls.Image image, TextBlock symbol, string target) =>
        ItemIconProvider.GetAsync(target).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!task.IsCompletedSuccessfully || task.Result is not { } icon) return;
            image.Source = icon;
            symbol.Visibility = Visibility.Collapsed;
        })), TaskScheduler.Default);

    internal const double LayoutTileWidth = 92;
    internal const double LayoutTileHeight = 80;

    /// <summary>
    /// The band at the top of the desk: the windows this workspace arranges, apart from ordinary links, with
    /// "並べる / 取り込む / 編集" on its header. Clicking a window arranges just that one.
    /// </summary>
    private Border BuildLayoutBand(LauncherPage page, double width)
    {
        var perRow = Math.Max(1, (int)((width - 26) / (LayoutTileWidth + 4)));
        var tileRows = (page.Layout.Count + perRow - 1) / perRow;
        var band = new Border
        {
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = Pal("CardBorderBrush"),
            Background = Pal("CardBrush"), Padding = new Thickness(12, 6, 8, 6), Margin = new Thickness(8, 4, 8, 6),
            Height = 6 + 30 + tileRows * (LayoutTileHeight + 4) + 6 + 2, Tag = "LayoutBand"
        };
        var stack = new StackPanel();
        var header = new DockPanel { Height = 30 };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        Button Tool(string text, string tip, string tag, Action action)
        {
            var button = MakeButton(text, 0, 26);
            button.Padding = new Thickness(10, 0, 10, 0);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.FontSize = 12;
            button.ToolTip = tip;
            button.Tag = tag;
            button.Click += (_, _) => action();
            tools.Children.Add(button);
            return button;
        }
        var pageId = page.Id;
        Tool("並べる", "画面配置の窓を開いて、保存した位置に並べます", "LayoutArrange", () => ArrangeLayout(pageId));
        Tool("位置を記憶", "画面配置の窓の、今の位置と大きさを覚えます", "LayoutRemember", () => RememberPositions(pageId));
        Tool("取り込む…", "今開いている窓を画面配置に入れます", "LayoutCapture", () => CaptureLayout(pageId));
        Tool("編集…", "窓ごとに起動先・位置・大きさを直します", "LayoutEdit", () => EditLayout(pageId));
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Pal("TextBrush"), FontSize = 12 };
        title.Inlines.Add(new System.Windows.Documents.Run("  ") { FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") });
        title.Inlines.Add(new System.Windows.Documents.Run("画面配置") { FontWeight = FontWeights.SemiBold });
        title.Inlines.Add(new System.Windows.Documents.Run($"   窓 {page.Layout.Count} 個 · クリックでその窓だけ並べます")
            { Foreground = Pal("MutedBrush"), FontSize = 11 });
        header.Children.Add(title);
        stack.Children.Add(header);

        var tiles = new WrapPanel();
        foreach (var window in page.Layout)
        {
            var name = LayoutName(window);
            // A plain symbol shows until the real icon arrives (and stays when there is none, e.g. no address yet).
            var symbol = new TextBlock
            {
                Text = window.OpenMode == LayoutModes.BrowserWindow || LayoutRunner.IsWeb(window.Target) ? ""
                    : LauncherService.LooksLikeFolder(window.Target) ? "" : "",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 22,
                Foreground = Pal("AccentBrush"), HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new System.Windows.Controls.Image { Width = 28, Height = 28 };
            if (window.Target.Trim().Length > 0) _ = LoadBandIconAsync(icon, symbol, window.Target);
            var picture = new Grid { Width = 28, Height = 28, Margin = new Thickness(0, 4, 0, 4) };
            picture.Children.Add(symbol);
            picture.Children.Add(icon);
            var content = new StackPanel();
            content.Children.Add(picture);
            content.Children.Add(new TextBlock { Text = name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center, MaxWidth = LayoutTileWidth - 8 });
            if (!window.HasPosition)
                content.Children.Add(new TextBlock { Text = "位置未設定", FontSize = 10, Foreground = Pal("MutedBrush"),
                    TextAlignment = TextAlignment.Center, Tag = "NoPosition" });
            var tile = new Button
            {
                Content = content, Width = LayoutTileWidth, Height = LayoutTileHeight, Margin = new Thickness(0, 0, 4, 4),
                Style = (Style)FindResource("TileButton"), Background = System.Windows.Media.Brushes.Transparent,
                Opacity = window.Enabled ? 1 : 0.45, Tag = window.Id,
                ToolTip = name + "\n" + (window.Target.Length > 0 ? window.Target : "（起動先なし。「編集…」で入れてください）") +
                          (window.HasPosition ? $"\n位置 {window.X},{window.Y} · {window.Width}×{window.Height}" + (window.Maximized ? "（最大化）" : "")
                              : "\n位置はまだ覚えていません。開いて好きな位置に置き、「位置を記憶」を押してください") +
                          (window.Enabled ? "" : "\n「使う」がオフ: 「並べる」では開きません")
            };
            var id = window.Id;
            tile.Click += (_, _) => ArrangeLayout(pageId, id);
            var menu = CreateMenu();
            AddMenu(menu, "この窓だけ並べる", () => ArrangeLayout(pageId, id));
            AddMenu(menu, "画面配置を編集…", () => EditLayout(pageId));
            menu.Items.Add(new Separator());
            AddMenu(menu, "デスクへ戻す", () => MoveLayoutToDesk(pageId, id));
            AddMenu(menu, "画面配置から外す", () => RemoveLayoutWindow(pageId, id, name));
            tile.ContextMenu = menu;
            tiles.Children.Add(tile);
        }
        stack.Children.Add(tiles);
        band.Child = stack;
        return band;
    }
}
