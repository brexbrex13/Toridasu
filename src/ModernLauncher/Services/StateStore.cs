using System.IO;
using System.Text.Json;
using ModernLauncher.Models;

namespace ModernLauncher.Services;

internal sealed class StateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private int? _backupVersion;
    public string FilePath { get; }
    /// <summary>Schema version the last Load migrated from, or null when it was already current.</summary>
    public int? MigratedFrom { get; private set; }
    /// <summary>Entries the last migration had to move to a nearby free cell.</summary>
    public int MigrationMoved { get; private set; }

    public StateStore(string? filePath = null)
    {
        FilePath = filePath ?? DefaultFilePath();
    }

    /// <summary>Everything is kept in the "data" folder next to the exe, so the app folder can simply be copied.</summary>
    public static string DataFolder => Path.Combine(
        Environment.ProcessPath is { } exe && Path.GetDirectoryName(exe) is { } folder ? folder : AppContext.BaseDirectory, "data");

    public static string DefaultFilePath() => Path.Combine(DataFolder, "launcher.json");

    public bool IsDefaultLocation => string.Equals(Path.GetFullPath(FilePath), Path.GetFullPath(DefaultFilePath()),
        StringComparison.OrdinalIgnoreCase);

    public void PrepareDataFolder() => Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

    public LauncherState Load()
    {
        if (!File.Exists(FilePath))
            return LauncherState.CreateDefault();

        // Invalid existing data is an error: never silently replace it with an empty state.
        var state = JsonSerializer.Deserialize<LauncherState>(File.ReadAllText(FilePath), Options)
            ?? throw new InvalidDataException("保存データが空です。");
        if (state.SchemaVersion is < 2 or > DeskLayout.CurrentSchema)
            throw new InvalidDataException("未対応の保存形式です。上書きせず終了します。");
        if (state.EmptyDoubleClickAction is not ("None" or "AddLink" or "AddFolder" or "Paste"))
            throw new InvalidDataException("未対応の空白ダブルクリック設定です。");
        // Added 2026-11-07: older data has no value, and an unknown one falls back instead of refusing to start.
        if (state.TabDoubleClickAction is not ("None" or "Rename" or "OpenAll")) state.TabDoubleClickAction = "Rename";
        if (state.TabMiddleClickAction is not ("None" or "Rename" or "OpenAll")) state.TabMiddleClickAction = "OpenAll";
        // Unknown per-click actions fall back to what the older settings meant, instead of refusing to start.
        static string? Known(string? value, params string[] allowed) => value is not null && allowed.Contains(value) ? value : null;
        string[] link = { "None", "Open", "OpenNew", "ShowInFolder", "Edit" }, folder = { "None", "Open", "OpenAll", "Rename" };
        state.LinkSingleAction = Known(state.LinkSingleAction, link);
        state.LinkDoubleAction = Known(state.LinkDoubleAction, link);
        state.LinkMiddleAction = Known(state.LinkMiddleAction, link);
        state.FolderSingleAction = Known(state.FolderSingleAction, folder);
        state.FolderDoubleAction = Known(state.FolderDoubleAction, folder);
        state.FolderMiddleAction = Known(state.FolderMiddleAction, folder);
        state.EmptyMiddleClickAction = Known(state.EmptyMiddleClickAction, "None", "AddLink", "AddFolder", "Paste") ?? "None";
        foreach (var item in state.Pages?.SelectMany(p => p.Groups ?? new()).SelectMany(g => g.Items ?? new()) ?? Enumerable.Empty<LauncherItem>())
        {
            if (item.Span is not null && DeskGrid.ClampSpan(item.Span) == 1) item.Span = null;
            if (item.IsSticky && !string.IsNullOrWhiteSpace(item.Target)) item.StickyColor = null;
            if (item.StickyColor is { } tint && !System.Text.RegularExpressions.Regex.IsMatch(tint, @"^#[0-9A-Fa-f]{6}\z"))
                item.StickyColor = "#FBBF24";
        }
        if (state.Tasks is null || state.Tasks.Any(t => t.Id == Guid.Empty || string.IsNullOrWhiteSpace(t.Title)))
            throw new InvalidDataException("タスクデータが不正です。");
        if (state.Pages is null || state.Pages.Count == 0 ||
            state.Pages.Any(p => p.Groups is null || p.Groups.Any(g => g.Items is null)))
            throw new InvalidDataException("保存データのタブ・グループ構造が不正です。");
        if (state.Pages.Any(p => p.Id == Guid.Empty ||
            p.Groups.Any(g => g.Id == Guid.Empty || g.Items.Any(i => i.Id == Guid.Empty))))
            throw new InvalidDataException("保存データの識別子が不正です。");

        DeskLayout.Validate(state);
        // A hand-edited color is only cosmetic: drop it instead of refusing to start.
        foreach (var page in state.Pages)
        {
            if (page.Color is { } color && !System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$"))
                page.Color = null;
            page.Notes ??= new List<NoteItem>();
            page.Notes.RemoveAll(n => n is null || string.IsNullOrWhiteSpace(n.Text));
            // Screen layouts (added 2026-11-08): a broken row is dropped, an unknown mode opens normally.
            page.Layout ??= new List<LayoutWindow>();
            page.Layout.RemoveAll(w => w is null || w.Width <= 0 || w.Height <= 0);
            foreach (var window in page.Layout)
            {
                window.Target ??= "";
                if (window.OpenMode is not (LayoutModes.Normal or LayoutModes.BrowserWindow)) window.OpenMode = LayoutModes.Normal;
            }
            foreach (var item in page.Groups.SelectMany(g => g.Items))
                if (item.FolderOpenMode is not null && !FolderModes.IsValid(item.FolderOpenMode)) item.FolderOpenMode = null;
        }
        // Display preferences fall back to their defaults rather than blocking startup.
        if (state.BrowseFolders && state.FolderOpenMode == FolderModes.Explorer) state.FolderOpenMode = FolderModes.Browse;
        state.BrowseFolders = false;
        if (!FolderModes.IsValid(state.FolderOpenMode)) state.FolderOpenMode = FolderModes.Explorer;
        if (state.TabPlacement is not ("Top" or "Bottom" or "Left" or "Right")) state.TabPlacement = "Top";
        state.FilerArguments ??= "\"%1\"";
        if (!Ui.Palette.IsValid(state.Theme)) state.Theme = Ui.Palette.Windows;
        if (state.MouseCall is not ("Both" or "Right" or "Middle" or "None")) state.MouseCall = "Both";
        state.Hotkey ??= "";
        if (state.Hotkey.Length > 0 && !HotkeyText.TryParse(state.Hotkey, out _, out _)) state.Hotkey = "Ctrl+Alt+Space";
        foreach (var item in state.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items))
            if (item.WindowStyle is not (null or "Normal" or "Maximized" or "Minimized")) item.WindowStyle = null;
        // Never leave every workspace archived: the window would have no tab to show.
        if (state.Pages.All(p => p.Archived)) state.Pages[0].Archived = false;
        if (state.Pages.FirstOrDefault(p => p.Id == state.ActivePageId) is { Archived: true })
            state.ActivePageId = state.Pages.First(p => !p.Archived).Id;
        state.Width = double.IsFinite(state.Width) ? Math.Clamp(state.Width, 440, 1600) : 650;
        state.Height = double.IsFinite(state.Height) ? Math.Clamp(state.Height, 380, 1300) : 550;
        MigratedFrom = null;
        MigrationMoved = 0;
        _backupVersion = null;
        if (state.SchemaVersion < DeskLayout.CurrentSchema)
        {
            // Nothing is written here: the original bytes are copied aside before the first save.
            _backupVersion = MigratedFrom = state.SchemaVersion;
            MigrationMoved = DeskLayout.EnsureRoots(state);
        }
        if (!state.Pages.Any(p => p.Id == state.ActivePageId))
            state.ActivePageId = state.Pages[0].Id;
        MapPaths(state, saving: false);
        return state;
    }

    // Only use relative paths inside the app's own directory. Keep runtime paths absolute
    // so the shell, search and layout code never depend on the process working directory.
    private void MapPaths(LauncherState state, bool saving)
    {
        var data = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        var root = data.Name.Equals("data", StringComparison.OrdinalIgnoreCase) ? data.Parent?.FullName : null;
        var assets = new ManagedAssetStore(FilePath);
        string Map(string path)
        {
            if (root is null || string.IsNullOrWhiteSpace(path)) return path;
            var value = path.Trim().Trim('"');
            if (saving ? !Path.IsPathFullyQualified(value) : !value.StartsWith(@".\", StringComparison.Ordinal))
                return path;
            try
            {
                var full = Path.GetFullPath(value, root);
                var relative = Path.GetRelativePath(root, full);
                if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(@"..\", StringComparison.Ordinal))
                    return path;
                return saving ? @".\" + (relative == "." ? "" : relative) : full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return path;
            }
        }

        if (state.FilerPath is { } filer) state.FilerPath = Map(filer);
        foreach (var page in state.Pages)
        {
            foreach (var window in page.Layout) window.Target = Map(window.Target);
            foreach (var item in page.Groups.SelectMany(g => g.Items))
            {
                item.Target = !saving && item.ManagedAssetPath is { } asset
                    ? assets.AssetPath(asset) ?? "" : Map(item.Target);
                if (item.OpenWith is { } program) item.OpenWith = Map(program);
                if (item.WorkingFolder is { } working) item.WorkingFolder = Map(working);
            }
        }
    }

    public static LauncherState Clone(LauncherState state)
        => JsonSerializer.Deserialize<LauncherState>(JsonSerializer.Serialize(state, Options), Options)
           ?? throw new InvalidDataException("データのコピーに失敗しました。");

    public void Save(LauncherState state)
    {
        var folder = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(folder);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            var portable = Clone(state);
            MapPaths(portable, saving: true);
            File.WriteAllText(temp, JsonSerializer.Serialize(portable, Options));
            if (_backupVersion is int version && File.Exists(FilePath))
            {
                // Keep the original pre-migration bytes in addition to the rolling backup.
                var backup = FilePath + ".v" + version + ".bak";
                if (!File.Exists(backup)) File.Copy(FilePath, backup);
                _backupVersion = null;
            }
            if (File.Exists(FilePath))
                File.Replace(temp, FilePath, FilePath + ".bak");
            else
                File.Move(temp, FilePath);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
