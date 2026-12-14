using System.Windows;
using System.Windows.Controls;
using ModernLauncher.Services;
using ModernLauncher.Windows;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher;

/// <summary>
/// "最近使ったもの": what Windows remembers outside the launcher (opened files, started programs, downloads),
/// shown as a list the search box filters. Also feeds name matches into the ordinary search.
/// </summary>
public partial class MainWindow
{
    internal const string HistoryRecent = "Recent";
    internal const string HistoryPrograms = "Programs";
    internal const string HistoryDownloads = "Downloads";

    private static readonly (string Kind, string Label)[] HistoryKinds =
        { (HistoryRecent, "開いたファイル"), (HistoryPrograms, "起動したアプリ"), (HistoryDownloads, "ダウンロード") };

    private string? _historyKind;
    private readonly Dictionary<string, (List<WindowsHistory.Entry> Entries, DateTime Read)> _history = new();
    private readonly HashSet<string> _historyLoading = new();

    /// <summary>Checks supply the entries here, so they never read this PC's own history.</summary>
    internal Func<string, List<WindowsHistory.Entry>>? HistoryForTest { get; set; }

    internal string? HistoryKind => _historyKind;

    internal void ToggleHistory()
    {
        if (_historyKind is null) ShowHistory(HistoryRecent);
        else CloseHistory();
    }

    internal void ShowHistory(string kind)
    {
        if (_openDeskId.HasValue) OpenDesk(null);
        _historyKind = kind;
        _searchIndex = 0;
        _searchSheet = 0;
        LoadHistory(kind, fresh: true);
        UpdateHistoryButton();
        RenderGroups();
        SearchBox.Focus();
    }

    private void CloseHistory()
    {
        _historyKind = null;
        _searchIndex = 0;
        UpdateHistoryButton();
        RenderGroups();
    }

    private void UpdateHistoryButton()
    {
        HistoryButton.Background = _historyKind is not null ? Pal("HoverBrush") : System.Windows.Media.Brushes.Transparent;
        // The search box filters the history while it is shown; its hint says so.
        SearchHint.Text = _historyKind is not null ? "最近使ったものを絞り込み" : "検索（リンク・付箋など） / ! コマンド";
    }

    /// <summary>Read off the UI thread; reading again after a minute catches what was opened meanwhile.</summary>
    private void LoadHistory(string kind, bool fresh = false)
    {
        if (_history.TryGetValue(kind, out var known) &&
            DateTime.UtcNow - known.Read < (fresh ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(1))) return;
        if (HistoryForTest is { } supply) { _history[kind] = (supply(kind), DateTime.UtcNow); return; }
        if (_preview) { _history[kind] = (new(), DateTime.UtcNow); return; }
        if (!_historyLoading.Add(kind)) return;
        _ = Task.Run(() => kind switch
        {
            HistoryPrograms => WindowsHistory.StartedPrograms(),
            HistoryDownloads => WindowsHistory.Downloads(),
            _ => WindowsHistory.RecentItems()
        }).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
        {
            _historyLoading.Remove(kind);
            _history[kind] = (task.IsCompletedSuccessfully ? task.Result : new(), DateTime.UtcNow);
            if (_historyKind == kind || SearchBox.Text.Trim().Length > 0) RenderGroups();
        })), TaskScheduler.Default);
    }

    private static WorkspaceSearch.Hit HistoryHit(WindowsHistory.Entry entry, string? kindLabel, DateTime now)
    {
        var parts = new List<string>();
        if (kindLabel is not null) parts.Add(kindLabel);
        parts.Add(TimeText.Age(entry.When, now));
        if (entry.Note.Length > 0) parts.Add(entry.Note);
        if (LauncherService.ParentFolder(entry.Path) is { } folder) parts.Add(folder);
        return new WorkspaceSearch.Hit(entry.Name, entry.Path, "", "", string.Join(" · ", parts), false);
    }

    private static bool Matches(WindowsHistory.Entry entry, string query) =>
        query.Length == 0 || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Note.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>For the ordinary search: opened files and started programs whose name matches, a few of each.</summary>
    private List<WorkspaceSearch.Hit> HistoryMatches(string query)
    {
        var hits = new List<WorkspaceSearch.Hit>();
        var now = DateTime.Now;
        foreach (var (kind, label) in new[] { (HistoryRecent, "最近開いた"), (HistoryPrograms, "最近起動した") })
        {
            LoadHistory(kind);
            if (!_history.TryGetValue(kind, out var known)) continue;
            hits.AddRange(known.Entries.Where(e => e.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(10).Select(e => HistoryHit(e, label, now)));
        }
        return hits;
    }

    private void RenderHistory(string query)
    {
        var kind = _historyKind!;
        LoadHistory(kind);
        var loaded = _history.TryGetValue(kind, out var known);
        var now = DateTime.Now;
        var hits = loaded ? known.Entries.Where(e => Matches(e, query)).Select(e => HistoryHit(e, null, now)).ToList() : new();

        var switcher = Chips(HistoryKinds.Select(k => (k.Label, k.Kind)), kind, ShowHistory, "History");

        var heading = !loaded ? "読み込み中…"
            : (query.Length > 0 ? $"「{query}」に一致 {hits.Count}件" : $"{hits.Count}件 · 検索欄に入力すると絞り込めます") + kind switch
            {
                HistoryPrograms => "（エクスプローラーやスタートから起動した exe）",
                HistoryDownloads => "（ダウンロードフォルダの直下）",
                _ => "（Windows の「最近使った項目」）"
            };
        // An empty list usually means Windows is told not to keep it; say where that switch is.
        if (loaded && known.Entries.Count == 0)
            heading = kind switch
            {
                HistoryPrograms => "記録がありません（Windows の設定 → プライバシー → 全般「アプリの起動を追跡する」がオフの可能性があります）",
                HistoryDownloads => "ダウンロードフォルダは空です",
                _ => "記録がありません（Windows の設定 → 個人用設定 → スタート「最近開いた項目を表示する」がオフの可能性があります）"
            };
        RenderHitList(hits, query, heading, "最近使ったものを閉じる", CloseHistory, switcher);
    }
}
