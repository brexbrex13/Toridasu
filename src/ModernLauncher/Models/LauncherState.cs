namespace ModernLauncher.Models;

public sealed class LauncherState
{
    public int SchemaVersion { get; set; } = 2;
    public List<LauncherPage> Pages { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public Guid ActivePageId { get; set; }
    public double Width { get; set; } = 650;
    public double Height { get; set; } = 550;
    public bool DarkTheme { get; set; } = true;
    /// <summary>Color theme: Windows (standard), Calm or Classic. Brightness is <see cref="DarkTheme"/>.</summary>
    public string Theme { get; set; } = "Windows";
    public bool Pinned { get; set; }
    public string EmptyDoubleClickAction { get; set; } = "None";
    /// <summary>Kept for older builds; the per-click actions below are the source of truth when set.</summary>
    public bool DoubleClickFolders { get; set; }
    /// <summary>Kept for older builds; the per-click actions below are the source of truth when set.</summary>
    public bool DoubleClickItems { get; set; }
    // Per-click actions (2026-11-07). Null means "not chosen yet": derived from the two flags above.
    public string? LinkSingleAction { get; set; }
    public string? LinkDoubleAction { get; set; }
    public string? LinkMiddleAction { get; set; }
    public string? FolderSingleAction { get; set; }
    public string? FolderDoubleAction { get; set; }
    public string? FolderMiddleAction { get; set; }
    public string EmptyMiddleClickAction { get; set; } = "None";

    [System.Text.Json.Serialization.JsonIgnore] public string LinkSingle => LinkSingleAction ?? (DoubleClickItems ? "None" : "Open");
    [System.Text.Json.Serialization.JsonIgnore] public string LinkDouble => LinkDoubleAction ?? (DoubleClickItems ? "Open" : "None");
    [System.Text.Json.Serialization.JsonIgnore] public string LinkMiddle => LinkMiddleAction ?? "None";
    [System.Text.Json.Serialization.JsonIgnore] public string FolderSingle => FolderSingleAction ?? (DoubleClickFolders ? "None" : "Open");
    [System.Text.Json.Serialization.JsonIgnore] public string FolderDouble => FolderDoubleAction ?? (DoubleClickFolders ? "Open" : "None");
    [System.Text.Json.Serialization.JsonIgnore] public string FolderMiddle => FolderMiddleAction ?? "None";
    /// <summary>Tab double-click / middle-click: None, Rename or OpenAll. Unknown values are read as the default.</summary>
    public string TabDoubleClickAction { get; set; } = "Rename";
    public string TabMiddleClickAction { get; set; } = "OpenAll";
    /// <summary>Read only for data saved by 2026-11-06 builds; replaced by <see cref="FolderOpenMode"/> on load.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BrowseFolders { get; set; }
    /// <summary>How a real-folder link opens unless the link says otherwise: Explorer, Browse (in place) or Filer.</summary>
    public string FolderOpenMode { get; set; } = FolderModes.Explorer;
    /// <summary>A file manager used by the "Filer" mode. "%1" in the arguments is the folder path.</summary>
    public string? FilerPath { get; set; }
    public string FilerArguments { get; set; } = "\"%1\"";
    /// <summary>Top, Bottom, Left or Right.</summary>
    public string TabPlacement { get; set; } = "Top";
    /// <summary>How a tab's color shows: Fill (the whole tab is tinted) or Dot (a small dot before the name).</summary>
    public string TabColorStyle { get; set; } = "Fill";
    /// <summary>Wheel switching goes from the last tab back to the first.</summary>
    public bool WrapTabs { get; set; } = true;
    public bool NotesOpen { get; set; }
    /// <summary>Global shortcut such as "Ctrl+Alt+Space"; empty turns it off.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>Hold a mouse button and turn the wheel: Both (right or middle), Right, Middle or None.</summary>
    public string MouseCall { get; set; } = "Both";
    public bool HintsSeen { get; set; }
    /// <summary>Clicking a program link brings its open window to the front instead of starting another copy.</summary>
    public bool SwitchToRunning { get; set; } = true;
    /// <summary>How a picture opens from "中身をここで見る": Viewer (inside the launcher) or App (the usual app).</summary>
    public string ImageOpenMode { get; set; } = "Viewer";

    public static LauncherState CreateDefault()
    {
        // Starts empty so the desk shows how to add things; no placeholder folders to delete first.
        var page = new LauncherPage { Name = "メイン", Groups = new List<LauncherGroup>() };
        return new LauncherState
        {
            Pages = new List<LauncherPage> { page },
            ActivePageId = page.Id
        };
    }
}

public sealed class LauncherPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新しいタブ";
    /// <summary>Optional tab color ("#RRGGBB"); null shows no color.</summary>
    public string? Color { get; set; }
    /// <summary>Hidden from the tab strip until restored; nothing inside is changed.</summary>
    public bool Archived { get; set; }
    /// <summary>A short to-do list for this workspace.</summary>
    public List<NoteItem> Notes { get; set; } = new();
    /// <summary>"画面配置": windows to open and place for this workspace. Empty means the workspace has none.</summary>
    public List<LayoutWindow> Layout { get; set; } = new();
    public List<LauncherGroup> Groups { get; set; } = new();
}

public sealed class LauncherGroup
{
    public bool AutoPosition { get; set; }
    public int ZIndex { get; set; }
    public long? DeskOrder { get; set; }
    public bool IsDeskRoot { get; set; }
    public Guid? ParentId { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public string ViewMode { get; set; } = "Free";
    public string Density { get; set; } = "Large";
    public int? Column { get; set; }
    public int? Row { get; set; }
    public double? PopupWidth { get; set; }
    public double? PopupHeight { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新しいグループ";
    public string Accent { get; set; } = "#60A5FA";
    public List<LauncherItem> Items { get; set; } = new();
}

public sealed class LauncherItem
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StickyColor { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSticky => StickyColor is not null;
    public string? ManagedAssetPath { get; set; }
    public bool AutoPosition { get; set; }
    public int ZIndex { get; set; }
    public long? DeskOrder { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public int? Column { get; set; }
    public int? Row { get; set; }
    /// <summary>Enlarged tile: 2 or 3 cells per side (4× / 9× the area). Null is a normal one-cell tile.</summary>
    public int? Span { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>Optional short name used only by search, e.g. "見積".</summary>
    public string? Alias { get; set; }
    /// <summary>A free note on what this link is (e.g. what a downloaded tool does). Shown on hover and searched.</summary>
    public string? Memo { get; set; }
    /// <summary>When the program is already open: Switch, New, or null to follow <see cref="LauncherState.SwitchToRunning"/>.</summary>
    public string? RunningMode { get; set; }
    /// <summary>For a real-folder link: Explorer, Browse or Filer. Null follows the common setting.</summary>
    public string? FolderOpenMode { get; set; }
    /// <summary>Open the target with this program instead of its usual one. "%1" in <see cref="Arguments"/> is the target.</summary>
    public string? OpenWith { get; set; }
    public string? Arguments { get; set; }
    /// <summary>Null starts in the target's own folder.</summary>
    public string? WorkingFolder { get; set; }
    /// <summary>Normal, Maximized or Minimized; null is normal.</summary>
    public string? WindowStyle { get; set; }
    public bool RunAsAdmin { get; set; }
}

/// <summary>One window of a workspace's screen layout. Positions are screen pixels, as Windows reports them.</summary>
public sealed class LayoutWindow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>A file, folder, program or URL.</summary>
    public string Target { get; set; } = "";
    /// <summary>Shown on the layout band; null shows a name made from the target.</summary>
    public string? Name { get; set; }
    /// <summary>Normal, or BrowserWindow: open a URL in a new browser window so it can be placed.</summary>
    public string OpenMode { get; set; } = LayoutModes.Normal;
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1000;
    public int Height { get; set; } = 700;
    public bool Maximized { get; set; }
    /// <summary>False until a position is remembered (a link moved here starts without one): it is opened, not moved.</summary>
    public bool HasPosition { get; set; } = true;
    /// <summary>Unchecked windows stay in the list but are not opened or placed.</summary>
    public bool Enabled { get; set; } = true;
}

public static class LayoutModes
{
    public const string Normal = "Normal";
    public const string BrowserWindow = "BrowserWindow";
}

public sealed class NoteItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public static class FolderModes
{
    public const string Explorer = "Explorer";
    public const string Browse = "Browse";
    public const string Filer = "Filer";
    public static bool IsValid(string? mode) => mode is Explorer or Browse or Filer;
}
