using System.Diagnostics;
using System.IO;
using ModernLauncher.Models;

namespace ModernLauncher.Windows;

/// <summary>
/// "画面を並べる", done together rather than one by one: windows already open are placed at once; the rest are
/// opened a few at a time and each new window is matched to its row as it appears; one short check at the end
/// puts back any window its program moved. Runs off the UI thread.
/// </summary>
internal static class LayoutRunner
{
    internal sealed record Outcome(LayoutWindow Window, bool Placed, string Message);

    public static readonly TimeSpan WaitForWindow = TimeSpan.FromSeconds(15);
    /// <summary>Programs opened at the same time; more at once can make the PC sluggish while they start.</summary>
    public const int OpenAtOnce = 4;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(150);

    /// <summary>The window last used for each layout row while the app runs, so arranging twice reuses it.</summary>
    private static readonly Dictionary<Guid, IntPtr> Remembered = new();

    public static void Remember(Guid id, IntPtr handle) { lock (Remembered) Remembered[id] = handle; }

    public static Outcome RunOne(LayoutWindow window) => Run(new[] { window }).Single();

    private sealed class Job
    {
        public required LayoutWindow Window { get; init; }
        public required string Target { get; init; }
        public string? Expected { get; init; }
        public string? Folder { get; init; }
        public bool Web { get; init; }
        public IntPtr Handle { get; set; }
        public bool Reused { get; set; }
        public DateTime LaunchedAt { get; set; } = DateTime.MinValue;
        public string? Failure { get; set; }
        public WindowPlacer.Bounds Bounds => new(Window.X, Window.Y, Window.Width, Window.Height, Window.Maximized);
    }

    public static List<Outcome> Run(IReadOnlyList<LayoutWindow> windows, Action<string>? progress = null)
    {
        var jobs = windows.Select(Prepare).ToList();
        var used = new HashSet<IntPtr>();
        var open = WindowSwitcher.List();
        var folders = jobs.Any(j => j.Folder is not null) ? WindowPlacer.ExplorerFolders() : new Dictionary<IntPtr, string>();

        // 1. Windows already open: found from one look at the screen and placed straight away.
        foreach (var job in jobs.Where(j => j.Failure is null))
        {
            job.Handle = FindExisting(job, open, folders, used);
            if (job.Handle == IntPtr.Zero) continue;
            job.Reused = true;
            Take(job, job.Handle, used);
        }
        var waiting = jobs.Where(j => j.Failure is null && j.Handle == IntPtr.Zero).ToList();
        progress?.Invoke(waiting.Count == 0 ? "画面を並べています…" : $"画面を並べています… {waiting.Count} 個の窓を開いています");

        // 2. The rest: opened a few at a time; each new window goes to the row it belongs to.
        var known = open.Select(w => w.Handle).ToHashSet();
        var queue = new Queue<Job>(waiting);
        var active = new List<Job>();
        while (queue.Count > 0 || active.Count > 0)
        {
            while (active.Count < OpenAtOnce && queue.Count > 0)
            {
                var job = queue.Dequeue();
                try { Launch(job); job.LaunchedAt = DateTime.UtcNow; active.Add(job); }
                catch (Exception ex) { job.Failure = "開けません: " + ex.Message; }
            }
            if (active.Count == 0) break;
            Thread.Sleep(Poll);
            var now = WindowSwitcher.List();
            var fresh = now.Where(w => !known.Contains(w.Handle) && !used.Contains(w.Handle)).ToList();
            var tabs = active.Any(j => j.Folder is not null) ? WindowPlacer.ExplorerFolders() : null;
            foreach (var job in active.ToList())
            {
                var handle = MatchNew(job, fresh, tabs, used);
                if (handle != IntPtr.Zero)
                {
                    Take(job, handle, used);
                    fresh.RemoveAll(w => w.Handle == handle);
                    active.Remove(job);
                }
                else if (DateTime.UtcNow - job.LaunchedAt > WaitForWindow)
                {
                    job.Failure = job.Web && job.Window.OpenMode == LayoutModes.Normal
                        ? "ブラウザーのタブで開いたため並べられません（開き方を「ブラウザーの新しい窓」に）"
                        : "窓が見つかりませんでした（開くのに時間がかかっている可能性があります）";
                    active.Remove(job);
                }
            }
        }

        // 3. One check for everything: programs that moved themselves back right after opening are placed again.
        var placed = jobs.Where(j => j.Failure is null && j.Handle != IntPtr.Zero && j.Window.HasPosition).ToList();
        if (placed.Count > 0)
        {
            Thread.Sleep(700);
            var moved = placed.Where(j => !WindowPlacer.IsAt(j.Handle, j.Bounds)).ToList();
            foreach (var job in moved) WindowPlacer.Place(job.Handle, job.Bounds);
            if (moved.Count > 0) Thread.Sleep(300);
            foreach (var job in moved.Where(j => !WindowPlacer.IsAt(j.Handle, j.Bounds)))
                job.Failure = "アプリが位置を戻したため、思った場所に置けませんでした";
        }
        return jobs.Select(j => j.Failure is { } failure
            ? new Outcome(j.Window, false, failure)
            : !j.Window.HasPosition ? new Outcome(j.Window, true, "開きました（位置はまだ覚えていません）")
            : new Outcome(j.Window, true, j.Reused ? "開いている窓を並べました" : "開いて並べました")).ToList();
    }

    /// <summary>
    /// "位置を記憶": where each row's window is right now, for the rows whose window can be found open
    /// (the one used last time, the folder's Explorer window, the program, or the file by its title).
    /// </summary>
    public static Dictionary<Guid, WindowPlacer.Bounds> Locate(IReadOnlyList<LayoutWindow> windows)
    {
        var jobs = windows.Select(Prepare).Where(j => j.Failure is null).ToList();
        var open = WindowSwitcher.List();
        var folders = jobs.Any(j => j.Folder is not null) ? WindowPlacer.ExplorerFolders() : new Dictionary<IntPtr, string>();
        var used = new HashSet<IntPtr>();
        var found = new Dictionary<Guid, WindowPlacer.Bounds>();
        foreach (var job in jobs)
        {
            var handle = FindExisting(job, open, folders, used);
            if (handle == IntPtr.Zero || WindowPlacer.Read(handle) is not { } bounds) continue;
            used.Add(handle);
            Remember(job.Window.Id, handle);
            found[job.Window.Id] = bounds;
        }
        return found;
    }

    private static Job Prepare(LayoutWindow window)
    {
        var target = Environment.ExpandEnvironmentVariables(window.Target.Trim().Trim('"'));
        var job = new Job
        {
            Window = window, Target = target, Expected = target.Length == 0 ? null : ExpectedProgram(window),
            Web = IsWeb(target), Folder = !IsWeb(target) && target.Length > 0 && SafeDirectory(target) ? target : null
        };
        if (target.Length == 0)
            job.Failure = window.OpenMode == LayoutModes.BrowserWindow ? "URLが入っていません" : "起動先が入っていません";
        return job;
    }

    private static bool SafeDirectory(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception) { return false; }
    }

    private static void Take(Job job, IntPtr handle, HashSet<IntPtr> used)
    {
        job.Handle = handle;
        used.Add(handle);
        Remember(job.Window.Id, handle);
        if (!job.Window.HasPosition) return; // Only opened: its place is chosen by hand, then remembered.
        if (!WindowPlacer.Place(handle, job.Bounds))
            job.Failure = "動かせませんでした（管理者として動いている窓は動かせません）";
    }

    internal static bool IsWeb(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>The program whose window is expected, to tell it apart from other windows that open meanwhile.</summary>
    internal static string? ExpectedProgram(LayoutWindow window)
    {
        var target = Environment.ExpandEnvironmentVariables(window.Target.Trim().Trim('"'));
        try
        {
            if (IsWeb(target)) return WindowPlacer.DefaultBrowser();
            if (Directory.Exists(target)) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(target);
            if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return ShortcutInfo.Read(target) is { Target: { Length: > 0 } linked } && linked.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? linked : null;
            return WindowPlacer.AssociatedProgram(target);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameProgram(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsProgramTarget(string target) =>
        target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>A window already showing this row: the one used last time, the folder's Explorer window, the program, or the file by its title.</summary>
    private static IntPtr FindExisting(Job job, List<WindowSwitcher.OpenWindow> open, Dictionary<IntPtr, string> folders, HashSet<IntPtr> used)
    {
        var free = open.Where(w => !used.Contains(w.Handle)).ToList();
        lock (Remembered)
            if (Remembered.TryGetValue(job.Window.Id, out var last) && free.Any(w => w.Handle == last)) return last;
        if (job.Web) return IntPtr.Zero; // A browser window cannot be told apart by its page.
        if (job.Folder is { } folder)
            return folders.FirstOrDefault(f => !used.Contains(f.Key) && SameFolder(f.Value, folder)).Key;
        if (IsProgramTarget(job.Target))
            return free.FirstOrDefault(w => SameProgram(w.ProgramPath, job.Expected))?.Handle ?? IntPtr.Zero;
        var name = Path.GetFileNameWithoutExtension(job.Target);
        return name.Length == 0 ? IntPtr.Zero
            : free.FirstOrDefault(w => w.Title.Contains(name, StringComparison.OrdinalIgnoreCase) &&
                                       (job.Expected is null || SameProgram(w.ProgramPath, job.Expected)))?.Handle ?? IntPtr.Zero;
    }

    private static void Launch(Job job)
    {
        if (job.Window.OpenMode == LayoutModes.BrowserWindow && job.Web && WindowPlacer.DefaultBrowser() is { } browser && File.Exists(browser))
        {
            Process.Start(new ProcessStartInfo(browser, WindowPlacer.NewWindowArguments(browser, job.Target)) { UseShellExecute = false });
            return;
        }
        Services.LauncherService.Open(job.Target);
    }

    /// <summary>
    /// Which of the windows that appeared belongs to this row. Several rows may be opening at once, so the
    /// strongest sign wins: the folder shown, a file name in the title, then the program. A row whose program is
    /// unknown takes a new window once it has settled; with a known program, any new window only after a while
    /// (it may start through a helper whose window belongs to another process).
    /// </summary>
    private static IntPtr MatchNew(Job job, List<WindowSwitcher.OpenWindow> fresh, Dictionary<IntPtr, string>? tabs, HashSet<IntPtr> used)
    {
        if (job.Folder is { } folder && tabs is not null &&
            tabs.FirstOrDefault(f => !used.Contains(f.Key) && SameFolder(f.Value, folder)).Key is var tab && tab != IntPtr.Zero)
            return tab;
        if (job.Folder is not null) return IntPtr.Zero;
        var elapsed = DateTime.UtcNow - job.LaunchedAt;
        var name = job.Web || IsProgramTarget(job.Target) ? "" : Path.GetFileNameWithoutExtension(job.Target);
        if (name.Length > 0 && fresh.FirstOrDefault(w => w.Title.Contains(name, StringComparison.OrdinalIgnoreCase)) is { } titled)
            return titled.Handle;
        if (name.Length == 0 && fresh.FirstOrDefault(w => SameProgram(w.ProgramPath, job.Expected)) is { } program)
            return program.Handle;
        // A file whose title has not shown its name yet: its program's new window, after a moment.
        if (name.Length > 0 && elapsed > TimeSpan.FromSeconds(2) && fresh.FirstOrDefault(w => SameProgram(w.ProgramPath, job.Expected)) is { } same)
            return same.Handle;
        if (fresh.Count > 0 && elapsed > (job.Expected is null ? TimeSpan.FromMilliseconds(600) : TimeSpan.FromSeconds(6)))
            return fresh[0].Handle;
        return IntPtr.Zero;
    }
}
