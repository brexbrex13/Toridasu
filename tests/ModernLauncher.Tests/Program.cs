using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModernLauncher;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Windows;
using ModernLauncher.Ui;

internal static class Program
{
    private static int _checks;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        _checks++;
        Console.WriteLine("PASS " + name);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var output = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/tests");
        Directory.CreateDirectory(output);
        var folder = Path.Combine(output, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // Opens and moves real Explorer windows, so it runs only when asked for (not in CI).
            if (Environment.GetEnvironmentVariable("MODERNLAUNCHER_REAL_LAYOUT") == "1") { MeasureRealLayout(folder); return 0; }
            VerifySingleInstance();
            VerifyDeskLinks();
            var path = Path.Combine(folder, "launcher.json");
            var store = new StateStore(path);
            ModernLauncher.Tests.AssetStoreChecks.Run(folder, Check);
            var firstRun = LauncherState.CreateDefault();
            Check(firstRun.Pages.Single().Groups.Count == 0, "first run starts with an empty desk, without placeholder folders");
            var legacy = ModernLauncher.Tests.Fixtures.Sample();
            legacy.Tasks.Add(new TaskItem { Title = "通知を維持", Memo = "メモ", ReminderAt = DateTime.Today.AddHours(18) });
            var link = new LauncherItem { Name = "既存資料", Target = "https://example.com" };
            legacy.Pages[0].Groups[0].Items.Add(link);
            var original = JsonSerializer.Serialize(legacy).Replace("\"SchemaVersion\":2,", "");
            File.WriteAllText(path, original);
            var migrated = store.Load();
            DeskLayout.EnsureRoots(migrated);
            DeskLayout.Validate(migrated);
            store.Save(migrated);
            Check(File.ReadAllText(path + ".v2.bak") == original, "v2 original backup bytes");
            var loaded = store.Load();
            Check(loaded.Tasks[0].Title == legacy.Tasks[0].Title && loaded.Tasks[0].Memo == "メモ" &&
                loaded.Tasks[0].ReminderAt == legacy.Tasks[0].ReminderAt &&
                loaded.Pages[0].Groups[0].Items[0].Id == link.Id, "v2 task and link roundtrip");
            Check(loaded.EmptyDoubleClickAction == "None" &&
                !loaded.DoubleClickFolders && !loaded.DoubleClickItems,
                "existing data keeps single-click activation and no empty-space action");
            Check(loaded.TabDoubleClickAction == "Rename" && loaded.TabMiddleClickAction == "OpenAll",
                "older data gets tab double-click rename and middle-click open-all");
            var tabStore = new StateStore(Path.Combine(folder, "tab-actions.json"));
            var tabActions = StateStore.Clone(loaded);
            tabActions.TabDoubleClickAction = "Unknown";
            tabActions.TabMiddleClickAction = "None";
            tabStore.Save(tabActions);
            var tabReloaded = tabStore.Load();
            Check(tabReloaded.TabDoubleClickAction == "Rename" && tabReloaded.TabMiddleClickAction == "None",
                "unknown tab action falls back to default and None is kept");
            var clickStore = new StateStore(Path.Combine(folder, "click-settings.json"));
            var clickPreferences = StateStore.Clone(loaded);
            clickPreferences.EmptyDoubleClickAction = "AddFolder";
            clickPreferences.DoubleClickFolders = true;
            clickPreferences.DoubleClickItems = true;
            clickStore.Save(clickPreferences);
            var restoredPreferences = clickStore.Load();
            Check(restoredPreferences.EmptyDoubleClickAction == "AddFolder" &&
                restoredPreferences.DoubleClickFolders && restoredPreferences.DoubleClickItems,
                "click preferences persist independently of existing links and tasks");
            clickPreferences.EmptyDoubleClickAction = "UnsupportedAction";
            clickStore.Save(clickPreferences);
            try { clickStore.Load(); throw new Exception("invalid click preference was accepted"); }
            catch (InvalidDataException) { Check(true, "invalid click preference is rejected without overwriting data"); }
            var rootCount = loaded.Pages[0].Groups.Count;
            DeskLayout.EnsureRoots(loaded);
            Check(loaded.Pages[0].Groups.Count == rootCount, "root initialization idempotent");
            var oldX = loaded.Pages[0].Groups[0].Items[0].X;
            var oldOrder = loaded.Pages[0].Groups[0].Items[0].DeskOrder;
            loaded.Pages[0].Groups.Add(new LauncherGroup { Name = "後から追加", ParentId = loaded.Pages[0].Groups[0].Id });
            DeskLayout.EnsureRoots(loaded);
            Check(loaded.Pages[0].Groups[0].Items[0].X == oldX &&
                loaded.Pages[0].Groups[0].Items[0].DeskOrder == oldOrder, "adding folder preserves existing placement and order");
            var root = loaded.Pages[0].Groups.First(g => g.IsDeskRoot);
            var child = new LauncherGroup { Name = "入れ子", ParentId = loaded.Pages[0].Groups[0].Id };
            loaded.Pages[0].Groups.Add(child);
            child.Items.Add(new LauncherItem { Name = "Nested document", Target = folder, X = 0.2, Y = 0.3 });
            File.WriteAllText(Path.Combine(folder, "needle.txt"), "content");
            DeskLayout.EnsureRoots(loaded);
            DeskLayout.Validate(loaded);
            Check(WorkspaceSearch.FindRegistered(loaded, "Nested").Count == 1, "nested registered search");
            var hits = WorkspaceSearch.FindInFoldersAsync(loaded, "needle", CancellationToken.None).GetAwaiter().GetResult();
            Check(hits.Hits.Count == 1 && hits.Hits[0].Detail == "needle.txt", "nested real folder search");
            var duplicateRoot = new LauncherItem
            {
                Name = "同一フォルダの別表記",
                Target = Path.Combine(folder, ".", "sub", "..") + Path.DirectorySeparatorChar
            };
            child.Items.Add(duplicateRoot);
            var deduplicated = WorkspaceSearch.FindInFoldersAsync(loaded, "needle", CancellationToken.None)
                .GetAwaiter().GetResult();
            Check(deduplicated.ExaminedFiles == hits.ExaminedFiles &&
                deduplicated.Hits.Count == hits.Hits.Count,
                "equivalent real folder roots are scanned only once");
            child.Items.Remove(duplicateRoot);
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                try { WorkspaceSearch.FindInFoldersAsync(loaded, "needle", cancel.Token).GetAwaiter().GetResult();
                    throw new Exception("cancellation was ignored"); }
                catch (OperationCanceledException) { Check(true, "search cancellation"); }
            }
            child.ParentId = child.Id;
            try { DeskLayout.Validate(loaded); throw new Exception("cycle was accepted"); }
            catch (InvalidDataException) { Check(true, "folder cycle rejected"); }
            child.ParentId = loaded.Pages[0].Groups[0].Id;
            var x = child.Items[0].X;
            child.ViewMode = "List"; store.Save(loaded);
            child.ViewMode = "Grid"; store.Save(loaded);
            child.ViewMode = "Free"; store.Save(loaded);
            Check(store.Load().Pages[0].Groups.First(g => g.Id == child.Id).Items[0].X == x, "view modes retain coordinates");
            var before = File.ReadAllText(path + ".v2.bak");
            ModernLauncher.Tests.GridChecks.Run(folder, Check);
            File.WriteAllText(path, "{broken");
            try { store.Load(); throw new Exception("corrupt state was accepted"); }
            catch (JsonException) { Check(File.ReadAllText(path) == "{broken", "corrupt state left untouched"); }
            Check(File.ReadAllText(path + ".v2.bak") == before, "migration backup retained");
            File.WriteAllText(path, JsonSerializer.Serialize(new LauncherState { SchemaVersion = 99 }));
            try { store.Load(); throw new Exception("future schema was accepted"); }
            catch (InvalidDataException) { Check(File.ReadAllText(path).Contains("99"), "future schema preserved and refused"); }
            child.Items[0].X = 1.1;
            try { DeskLayout.Validate(loaded); throw new Exception("invalid coordinate accepted"); }
            catch (InvalidDataException) { Check(true, "invalid coordinate refused"); }
            child.Items[0].X = x;
            store.Save(loaded);
            Check(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "atomic save leaves no temporary file");
            VerifyMovesAndIcons(loaded, folder);
            RenderUi(store, loaded, output);
            Console.WriteLine($"{_checks} checks passed");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void VerifyDeskLinks()
    {
        var state = ModernLauncher.Tests.Fixtures.Sample();
        DeskLayout.EnsureRoots(state);
        var page = state.Pages[0];
        var other = new LauncherPage { Name = "制作/2026: 見積" };
        state.Pages.Add(other);
        DeskLayout.EnsureRoots(state);
        var nestedParent = new LauncherGroup { Name = "資料", ParentId = page.Groups.First(g => g.IsDeskRoot).Id };
        page.Groups.Add(nestedParent);
        var nested = new LauncherGroup { Name = "2026年度", ParentId = nestedParent.Id };
        page.Groups.Add(nested);

        var workspaceLink = DeskLink.Build(other);
        Check(DeskLink.TryParse(workspaceLink, out var request) && request.Workspace == other.Id && request.Folder is null &&
            DeskLink.Resolve(state, request) is { Folder: null } found && found.Page == other,
            "workspace link round-trips by ID");
        other.Name = "名前を変更";
        Check(DeskLink.TryParse(workspaceLink, out request) && DeskLink.Resolve(state, request)?.Page == other,
            "workspace link survives renaming");

        var folderLink = DeskLink.Build(page, nested);
        Check(DeskLink.TryParse(folderLink, out request) && DeskLink.Resolve(state, request) is { } nestedTarget &&
            nestedTarget.Folder == nested && nestedTarget.Page == page, "nested folder link resolves");
        page.Groups.Remove(nested);
        other.Groups.Add(nested);
        nested.ParentId = other.Groups.First(g => g.IsDeskRoot).Id;
        Check(DeskLink.Resolve(state, request) is { } moved && moved.Page == other && moved.Folder == nested,
            "folder link follows a folder moved to another workspace");
        other.Groups.Remove(nested);
        Check(DeskLink.Resolve(state, request) is { FolderMissing: true } fallback && fallback.Page == page,
            "deleted folder falls back to its workspace");

        Check(!DeskLink.TryParse("https://example.com/?workspace=" + page.Id, out _) &&
            !DeskLink.TryParse("modernlauncher://run?workspace=" + page.Id, out _) &&
            !DeskLink.TryParse("modernlauncher://open?workspace=not-a-guid", out _) &&
            !DeskLink.TryParse("modernlauncher://open?name=only", out _) &&
            !DeskLink.TryParse("modernlauncher://open?workspace=" + page.Id + "&pad=" + new string('a', 3000), out _),
            "only well-formed open links are accepted");
        Check(DeskLink.FindInArguments(new[] { "--flag", "MODERNLAUNCHER://open?workspace=" + page.Id }) is not null &&
            DeskLink.FindInArguments(new[] { "--verify-package" }) is null, "link argument is found in the command line");

        const string executable = @"D:\持ち運び アプリ\Toridasu.exe";
        Check(MainWindow.DeskCommand(executable, folderLink) == "\"" + executable + "\" \"" + folderLink + "\"",
            "portable shortcut quotes the executable and passes the entire link as one argument");
    }

    private static void VerifySingleInstance()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        using var signaled = new ManualResetEventSlim(false);
        string? received = null;
        using var linked = new ManualResetEventSlim(false);
        using (var first = SingleInstanceCoordinator.TryAcquire(name, message =>
               {
                   if (message is null) signaled.Set();
                   else { received = message; linked.Set(); }
               }))
        {
            Check(first is not null, "first instance obtains exclusive startup");
            using var second = SingleInstanceCoordinator.TryAcquire(name, _ => { });
            Check(second is null && signaled.Wait(TimeSpan.FromSeconds(3)),
                "second instance signals the existing process without starting");
            const string link = "modernlauncher://open?workspace=00000000-0000-0000-0000-000000000001&name=%E8%A9%A6%E9%A8%93";
            using var third = SingleInstanceCoordinator.TryAcquire(name, _ => { }, link);
            Check(third is null && linked.Wait(TimeSpan.FromSeconds(5)) && received == link,
                "second launch hands its link to the running instance");
        }
        using var restarted = SingleInstanceCoordinator.TryAcquire(name, _ => { });
        Check(restarted is not null, "normal restart releases single-instance ownership");
    }

    private static void VerifyMovesAndIcons(LauncherState state, string folder)
    {
        var copy = StateStore.Clone(state);
        var source = copy.Pages[0];
        var moving = source.Groups[0];
        var child = source.Groups.First(g => g.ParentId == moving.Id);
        var serialized = JsonSerializer.Serialize(copy);
        try { WorkspaceMoves.Move(copy, moving.Id, true, source.Id, child.Id); throw new Exception("cycle accepted"); }
        catch (InvalidOperationException) { Check(JsonSerializer.Serialize(copy) == serialized, "cyclic folder move rejected before changing data"); }
        var destination = new LauncherPage { Name = "別の作業" };
        copy.Pages.Add(destination); DeskLayout.EnsureRoots(copy);
        var root = destination.Groups.First(g => g.IsDeskRoot);
        var linkCount = copy.Pages.SelectMany(p => p.Groups).Sum(g => g.Items.Count);
        WorkspaceMoves.Move(copy, moving.Id, true, destination.Id, root.Id);
        DeskLayout.EnsureRoots(copy); DeskLayout.Validate(copy);
        Check(destination.Groups.Any(g => g.Id == moving.Id) && destination.Groups.Any(g => g.Id == child.Id) &&
            !source.Groups.Any(g => g.Id == moving.Id), "folder subtree moves across workspaces with stable IDs");
        Check(copy.Pages.SelectMany(p => p.Groups).Sum(g => g.Items.Count) == linkCount, "cross-workspace folder move preserves all links");
        var item = moving.Items[0];
        var sourceRoot = source.Groups.First(g => g.IsDeskRoot);
        WorkspaceMoves.Move(copy, item.Id, false, source.Id, sourceRoot.Id);
        Check(sourceRoot.Items.Any(i => i.Id == item.Id) && !moving.Items.Any(i => i.Id == item.Id), "link can move back across workspaces");
        foreach (var anchor in new[] { new Rect(15, 85, 40, 40), new Rect(550, 450, 40, 40) })
        {
            var rect = FolderPopupLayout.Place(anchor, new System.Windows.Size(650, 550), new System.Windows.Size(430, 320));
            Check(rect.Left >= 14 && rect.Top >= 14 && rect.Right <= 636 && rect.Bottom <= 536, "anchored folder stays inside window " + anchor.X);
        }
        var left = FolderPopupLayout.Place(new Rect(15, 85, 40, 40), new System.Windows.Size(650, 550), new System.Windows.Size(430, 320));
        var right = FolderPopupLayout.Place(new Rect(550, 85, 40, 40), new System.Windows.Size(650, 550), new System.Windows.Size(430, 320));
        Check(right.X > left.X, "folder position follows clicked icon instead of fixed window center");
        var autoSize = FolderPopupLayout.RequestedSize(moving, 5);
        Check(autoSize.Width >= 430 && autoSize.Height >= 320, "legacy folder keeps automatic popup sizing");
        moving.PopupWidth = 560; moving.PopupHeight = 380;
        var popupStore = new StateStore(Path.Combine(folder, "popup-settings.json"));
        popupStore.Save(copy);
        var restored = popupStore.Load().Pages[1].Groups.First(g => g.Id == moving.Id);
        var customSize = FolderPopupLayout.RequestedSize(restored, 5);
        Check(customSize.Width == 560 && customSize.Height == 380, "folder size survives save, load and cross-workspace move");
        var fitted = FolderPopupLayout.Place(new Rect(600, 450, 40, 40),
            new System.Windows.Size(650, 550), customSize);
        Check(fitted.Right <= 636 && fitted.Bottom <= 536 && fitted.Left >= 14 && fitted.Top >= 14,
            "saved oversized folder fits the window without modifying its preference");
        Check(restored.PopupWidth == 560 && restored.PopupHeight == 380,
            "temporary window clipping does not alter saved folder dimensions");
        DeskLayout.Validate(popupStore.Load());
        var invalid = popupStore.Load();
        invalid.Pages[1].Groups.First(g => g.Id == moving.Id).PopupHeight = null;
        try { DeskLayout.Validate(invalid); throw new Exception("partial popup size accepted"); }
        catch (InvalidDataException) { Check(true, "partial popup dimensions rejected"); }
        invalid.Pages[1].Groups.First(g => g.Id == moving.Id).PopupHeight = double.NaN;
        try { DeskLayout.Validate(invalid); throw new Exception("invalid popup size accepted"); }
        catch (InvalidDataException) { Check(true, "non-finite popup dimensions rejected"); }
        var nativeFolder = ItemIconProvider.GetAsync(folder).GetAwaiter().GetResult();
        var nativeFile = ItemIconProvider.GetAsync(Path.Combine(folder, "needle.txt")).GetAwaiter().GetResult();
        var nativeExe = ItemIconProvider.GetAsync(Environment.ProcessPath!).GetAwaiter().GetResult();
        Check(nativeFolder is not null && nativeFolder.IsFrozen, "real folder shell icon acquired and frozen");
        Check(nativeFile is not null && nativeExe is not null, "document and executable shell icons acquired");
        Check(nativeFolder is BitmapSource bitmap && bitmap.PixelWidth >= 38, "shell icon resolution is sufficient for desktop display");
        var shortcutPath = Path.Combine(folder, "test-shortcut.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = Environment.ProcessPath!;
        shortcut.Save();
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        Check(ItemIconProvider.GetAsync(shortcutPath).GetAwaiter().GetResult() is not null, "shortcut shell icon acquired");
        Check(ItemIconProvider.GetAsync("https://example.com").GetAwaiter().GetResult() is not null, "URL associated browser icon acquired without network");
        var picturePath = Path.Combine(folder, "picture.png");
        var red = new byte[200 * 100 * 4];
        for (var i = 0; i < red.Length; i += 4) { red[i + 2] = 255; red[i + 3] = 255; }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgra32, null, red, 800)));
        using (var file = File.Create(picturePath)) encoder.Save(file);
        var thumbnail = ItemIconProvider.GetAsync(picturePath).GetAwaiter().GetResult() as BitmapSource;
        Check(thumbnail is not null && thumbnail.IsFrozen && thumbnail.PixelWidth > thumbnail.PixelHeight,
            "image file shows its own thumbnail with the original aspect ratio");
        var center = new byte[4];
        new FormatConvertedBitmap(thumbnail!, PixelFormats.Bgra32, null, 0)
            .CopyPixels(new Int32Rect(thumbnail!.PixelWidth / 2, thumbnail.PixelHeight / 2, 1, 1), center, 4, 0);
        Check(center[2] > 200 && center[1] < 60 && center[3] > 200, "thumbnail keeps the picture's colors");
    }

    private static void RenderUi(StateStore store, LauncherState state, string output)
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = state.Pages[0].Groups.First(g => g.IsDeskRoot);
        var second = new LauncherPage { Name = "制作" };
        state.Pages.Add(second);
        state.Tasks.Add(new TaskItem { Title = "見積比較を確認する", PageId = state.Pages[0].Id, Memo = "資料を確認して、次の作業を決める", ReminderAt = DateTime.Now.AddHours(2) });
        state.Tasks.Add(new TaskItem { Title = "制作のラフを用意する", PageId = second.Id });
        state.Tasks.Add(new TaskItem { Title = "思いついたことをメモする" });
        state.Tasks.Add(new TaskItem { Title = "資料を集める", Completed = true, PageId = state.Pages[0].Id });
        var inside = new LauncherItem { Name = "フォルダ内の配置テスト.txt", Target = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "needle.txt") };
        state.Pages[0].Groups[0].Items.Add(inside);
        for (var i = 0; i < 30; i++)
            root.Items.Add(new LauncherItem { Name = i switch { 0 => "案件A_2026年度_見積比較資料.txt", 1 => "進行中プロジェクト", 2 => "コマンドプロンプト", 3 => "アプリへのショートカット", 4 => "操作仕様と画面設計.pdf", _ => "資料 " + (i + 1) }, Target = (i % 6) switch
            {
                0 => Path.Combine(Path.GetDirectoryName(store.FilePath)!, "needle.txt"),
                1 => Path.GetDirectoryName(store.FilePath)!,
                2 => Environment.GetEnvironmentVariable("ComSpec") ?? Environment.ProcessPath!,
                3 => Path.Combine(Path.GetDirectoryName(store.FilePath)!, "test-shortcut.lnk"),
                4 => Path.Combine(Path.GetDirectoryName(store.FilePath)!, "report.pdf"),
                _ => "https://example.com/" + i
            } });
        DeskLayout.EnsureRoots(state);
        state.Pinned = true;
        state.HintsSeen = true; // The usage tour is checked on its own below.
        store.Save(state);
        var window = new MainWindow(store, true);
        window.Show();
        // On a cold start (right after a build) the first layout can still be settling: the desk is drawn again once the
        // final size is known. Let every pending redraw run before counting tiles.
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        Capture(window, output, "desktop-dark");
        var rootEntries = DeskGrid.Entries(state.Pages[0], root).Count;
        var pagers = Descendants(window).OfType<Button>().Count(b => b.ToolTip?.ToString() is "前のページ" or "次のページ");
        var firstTiles = Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First().Children.OfType<Button>().Count();
        if (pagers > 0 || firstTiles != rootEntries)
            Console.WriteLine($"INFO first desk: pagers {pagers}, tiles {firstTiles}/{rootEntries}, viewport {((FrameworkElement)window.FindName("Viewport")).ActualWidth:F0}x{((FrameworkElement)window.FindName("Viewport")).ActualHeight:F0}, window {window.ActualWidth:F0}x{window.ActualHeight:F0}");
        Check(pagers == 0 && firstTiles == rootEntries, "desk shows every entry without page switching");
        VerifySticky(window, store, output);
        window.Width = 440; window.Height = 380;
        Capture(window, output, "desktop-compact");
        Check(Descendants(window).OfType<Canvas>().First().Children.OfType<Button>().All(b => b.ActualHeight >= 70),
            "compact tiles keep readable physical size");
        var compactCanvas = Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        Check(compactCanvas.LayoutTransform is ScaleTransform { ScaleX: >= DeskGrid.MinimumScale and < 1 } shrink &&
            compactCanvas.Children.OfType<Button>().Count() == rootEntries &&
            (shrink.ScaleX >= DeskGrid.NameScale ||
             !Descendants(compactCanvas).OfType<TextBlock>().Any(t => t.Text == "進行中プロジェクト")),
            "small window scales the whole desk, keeps every entry and hides names below the threshold");
        window.Width = 650; window.Height = 550;
        window.UpdateLayout();
        VerifyGridDesk(window, store, output, root);
        VerifyReviewFeatures(window, store, output);
        VerifyCustomization(window, store, output);
        var tabHostForAdd = (StackPanel)window.FindName("TabHost");
        Check(window.FindName("AddButton") is null &&
              tabHostForAdd.Children.OfType<Button>().Last().Tag as string == "AddWorkspace",
            "the header + is gone and the last item of the tab strip adds a workspace");
        var walkFolder = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "案件B");
        Directory.CreateDirectory(walkFolder);
        window.WorkspacePromptForTest = () => ("案件B", walkFolder);
        tabHostForAdd.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.WorkspacePromptForTest = null;
        var fromFolder = store.Load().Pages.Last();
        Check(fromFolder.Name == "案件B" && fromFolder.Groups.Count == 1 && fromFolder.Groups[0].IsDeskRoot &&
              fromFolder.Groups[0].Items.Single().Target == walkFolder,
            "an empty folder makes a workspace that links the folder, with no placeholder folder");
        var fullFolder = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "案件C");
        Directory.CreateDirectory(Path.Combine(fullFolder, "図面"));
        File.WriteAllText(Path.Combine(fullFolder, "見積.xlsx"), "x");
        File.WriteAllText(Path.Combine(fullFolder, "メモ.txt"), "x");
        window.WorkspacePromptForTest = () => ("案件C", fullFolder);
        tabHostForAdd.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.WorkspacePromptForTest = null;
        var fromFull = store.Load().Pages.Last();
        Check(fromFull.Name == "案件C" && fromFull.Groups[0].Items.Select(i => Path.GetFileName(i.Target)).Order()
                .SequenceEqual(new[] { "メモ.txt", "図面", "見積.xlsx" }.Order()),
            "a workspace made from a folder lays out the files and folders inside it");
        window.Undo();
        var pastedFile = Path.Combine(walkFolder, "貼り付け.txt");
        File.WriteAllText(pastedFile, "x");
        var pasteData = new DataObject(DataFormats.UnicodeText, "\"" + pastedFile + "\"");
        window.ImportClipboardData(pasteData, fromFolder.Id, fromFolder.Groups[0].Id);
        Check(store.Load().Pages.Last().Groups[0].Items.Any(i => i.Target == pastedFile), "a copied file path is pasted as a link");
        window.Undo(); window.Undo();
        var tourItem = ((Button)window.FindName("DeskOptionsButton")).ContextMenu.Items.OfType<MenuItem>()
            .First(m => m.Header?.ToString() == "使い方ツアー");
        tourItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var tourHost = (Grid)window.FindName("TourHost");
        Button TourButton(string tag) => Descendants(tourHost).OfType<Button>().First(b => b.Tag as string == tag);
        Check(window.IsTourOpen && window.TourStep == 0 && tourHost.Visibility == Visibility.Visible &&
            Descendants(tourHost).OfType<System.Windows.Shapes.Path>().Any(p => p.Tag as string == "TourShade"),
            "the usage tour can be replayed from the desk menu and dims the window");
        Check(!Descendants(tourHost).OfType<Button>().Any(b => b.Tag as string == "TourBack"), "the first tour step has no 戻る");
        Capture(window, output, "tour-1-desk");
        TourButton("TourNext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TourButton("TourNext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.TourStep == 2, "次へ steps through the tour");
        Capture(window, output, "tour-3-tabs");
        TourButton("TourBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.TourStep == 1, "戻る steps back");
        while (window.TourStep < window.TourLength - 1) TourButton("TourNext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(TourButton("TourNext").Content as string == "はじめる", "the last step closes with はじめる");
        Capture(window, output, "tour-5-hotkey");
        TourButton("TourNext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.IsTourOpen && tourHost.Visibility == Visibility.Collapsed, "はじめる ends the tour");
        window.StartTour();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        TourButton("TourSkip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.IsTourOpen, "the tour can be skipped at any step");
        window.ApplySettings(window.CurrentSettings() with { DarkTheme = false });
        Check(!store.Load().DarkTheme, "theme is chosen in the settings window");
        VerifyConfirmDialog(window, output);
        Capture(window, output, "desktop-light");
        var grabCanvas = Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        Check(window.CanGrabWindow(grabCanvas) && !window.CanGrabWindow(grabCanvas.Children.OfType<Button>().First()) &&
            !window.CanGrabWindow((TextBox)window.FindName("SearchBox")), "blank desk can grab window without stealing item or search input");
        Check(!MainWindow.ExceedsWindowGrabThreshold(new System.Windows.Point(10, 10),
                  new System.Windows.Point(12, 13), 4, 4) &&
              MainWindow.ExceedsWindowGrabThreshold(new System.Windows.Point(10, 10),
                  new System.Windows.Point(14, 10), 4, 4) &&
              MainWindow.ExceedsWindowGrabThreshold(new System.Windows.Point(10, 10),
                  new System.Windows.Point(10, 6), 4, 4),
              "blank grab ignores clicks and activates only beyond horizontal or vertical drag threshold");
        Check(!MainWindow.RunsOnDoubleClick("Open", "Open") && MainWindow.RunsOnDoubleClick("None", "Open") &&
            MainWindow.RunsOnDoubleClick("Open", "Edit") && !MainWindow.RunsOnDoubleClick("Open", "None"),
            "a double click never repeats the single-click action, but runs a different one");
        // Preferences moved from the "…" menu into the settings window; "…" keeps actions only.
        var optionsMenu = ((Button)window.FindName("DeskOptionsButton")).ContextMenu;
        Check(!optionsMenu.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() is "クリック操作" or "最近の更新を表示") &&
            optionsMenu.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() == "設定…"),
            "the desk menu holds actions and opens settings; preferences are not mixed in");
        var defaultClicks = window.CurrentSettings().Clicks;
        Check(defaultClicks is { LinkSingle: "Open", LinkDouble: "None", LinkMiddle: "None", FolderSingle: "Open", FolderDouble: "None",
                EmptyDouble: "None", EmptyMiddle: "None" }, "existing data keeps opening with a single click");
        window.ApplySettings(window.CurrentSettings() with { Clicks = defaultClicks with { FolderSingle = "None", FolderDouble = "Open" } });
        Check(store.Load().FolderSingle == "None" && store.Load().FolderDouble == "Open" && store.Load().DoubleClickFolders,
            "folder double-click preference can be set in settings (older builds see the same choice)");
        window.ApplySettings(window.CurrentSettings() with { Clicks = defaultClicks with { LinkMiddle = "Open", LinkSingle = "Open", EmptyMiddle = "Paste" } });
        var bothOpen = store.Load();
        Check(bothOpen.LinkSingle == "Open" && bothOpen.LinkMiddle == "Open" && bothOpen.EmptyMiddleClickAction == "Paste" &&
              bothOpen.FolderSingle == "Open" && !bothOpen.DoubleClickItems,
            "the same action can be set on several clicks, each cell independently");
        window.ApplySettings(window.CurrentSettings() with { Clicks = defaultClicks with { EmptyDouble = "AddLink" } });
        Check(store.Load().EmptyDoubleClickAction == "AddLink", "blank double-click action can be changed without triggering an import");
        window.ApplySettings(window.CurrentSettings() with { Clicks = defaultClicks });
        Check(ModernLauncher.Ui.ClickActions.From(store.Load()) == defaultClicks, "all click preferences can return to the original default");
        var folder = Descendants(window).OfType<Button>().First(b => b.ToolTip?.ToString()?.Contains("仮想フォルダ") == true);
        folder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Capture(window, output, "subdesk");
        var modals = (Grid)window.FindName("ModalHost");
        Check(modals.Visibility == Visibility.Visible && Descendants(modals).OfType<Border>().Any(b => b.Tag?.ToString() == "FolderModal"),
            "folder opens as modal overlay above retained workspace");
        var folderResize = Descendants(modals).OfType<System.Windows.Controls.Primitives.Thumb>()
            .FirstOrDefault(t => t.ToolTip?.ToString()?.Contains("表示サイズ") == true);
        Check(folderResize is not null && !window.CanGrabWindow(folderResize),
            "folder grip is available without triggering window dragging");
        var originalCard = Descendants(modals).OfType<Border>().First(b => b.Tag?.ToString() == "FolderModal");
        var oldWidth = originalCard.Width;
        var oldHeight = originalCard.Height;
        var resizeThumb = folderResize!;
        resizeThumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(48, 32)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        var resizedCanvas = Descendants(originalCard).OfType<Canvas>().First();
        Check(Math.Abs(resizedCanvas.Width - (originalCard.Width - 42)) < 1 &&
            Math.Abs(resizedCanvas.Height - (originalCard.Height - 74)) < 1,
            "folder canvas follows the resized border before drag is completed");
        Check(Descendants(originalCard).OfType<System.Windows.Controls.Primitives.Thumb>()
                .Any(t => ReferenceEquals(t, resizeThumb)),
            "live reflow retains the original drag handle and mouse capture target");
        resizeThumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(48, 32, false)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
        var savedFolderSize = store.Load().Pages[0].Groups.First(g => g.Id == (Guid)folder.Tag);
        Check(savedFolderSize.PopupWidth > oldWidth && savedFolderSize.PopupHeight > oldHeight,
            "folder grip resizes and persists width and height");
        var refreshedCard = Descendants(modals).OfType<Border>().Last(b => b.Tag?.ToString() == "FolderModal");
        Check(Math.Abs(refreshedCard.Width - savedFolderSize.PopupWidth!.Value) < 1 &&
            Math.Abs(refreshedCard.Height - savedFolderSize.PopupHeight!.Value) < 1,
            "folder reopen layout uses the newly persisted dimensions");
        var folderTileAfterResize = Descendants((Grid)window.FindName("GroupHost")).OfType<Button>()
            .First(b => b.Tag is Guid id && id == savedFolderSize.Id);
        var resetMenu = folderTileAfterResize.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(m => m.Header?.ToString() == "表示サイズを自動に戻す");
        Check(resetMenu is not null, "a manually sized folder exposes an auto-size reset action");
        resetMenu!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        var resetFolder = store.Load().Pages[0].Groups.First(g => g.Id == savedFolderSize.Id);
        var autoCard = Descendants(modals).OfType<Border>().Last(b => b.Tag?.ToString() == "FolderModal");
        Check(resetFolder.PopupWidth is null && resetFolder.PopupHeight is null &&
            autoCard.Width < refreshedCard.Width && autoCard.Height < refreshedCard.Height,
            "reset clears size preferences and restores automatic folder dimensions");
        Check(Descendants(window).OfType<Canvas>().Count() >= 2 && !Descendants(window).OfType<Button>().Any(b => b.ToolTip?.ToString()?.Contains("親デスク") == true),
            "parent desk stays behind modal with no back button");
        var nestedFolder = Descendants(modals).OfType<Button>().First(b => b.Tag is Guid id && id == state.Pages[0].Groups.First(g => g.Name == "入れ子").Id);
        nestedFolder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Capture(window, output, "nested-modal");
        Check(modals.Children.Count == 2, "nested folder layers preserve parent modal");
        Check(!Descendants(modals.Children.OfType<Grid>().First()).OfType<Canvas>().Any() &&
            Descendants(modals.Children.OfType<Grid>().Last()).OfType<Canvas>().Any(),
            "parent card hides its contents while a sub-folder is open");
        var folderPath = Descendants(modals.Children.OfType<Grid>().Last()).OfType<StackPanel>().First(p => p.Tag as string == "FolderPath");
        Check(folderPath.Children.OfType<Button>().Select(b => b.ToolTip?.ToString()).SequenceEqual(new[]
                { state.Pages[0].Name + " のデスクへ戻る", state.Pages[0].Groups[0].Name + " へ戻る" }) &&
            folderPath.Children.OfType<TextBlock>().Last().Text == "入れ子",
            "sub-folder shows the path workspace › folder › sub-folder with links back");
        Check(!Descendants(modals.Children.OfType<Grid>().Last()).OfType<Canvas>().First().ContextMenu.Items.OfType<MenuItem>()
                .Any(m => m.Header?.ToString() == "仮想フォルダを追加…"),
            "a second-level folder offers no third-level folder");
        var close = Descendants(modals.Children.OfType<Grid>().Last()).OfType<Button>()
            .First(b => b.ToolTip?.ToString()?.StartsWith("フォルダを閉じる") == true);
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(modals.Children.Count == 1, "close dismisses only top modal");
        window.UpdateLayout();
        var modalCanvas = Descendants(modals.Children.OfType<Grid>().Last()).OfType<Canvas>().First();
        window.BeginWorkspaceDrag();
        var windowPoint = modalCanvas.TranslatePoint(new System.Windows.Point(145, 110), window);
        var hit = window.InputHitTest(windowPoint) as DependencyObject;
        while (hit is not null && hit != modalCanvas) hit = VisualTreeHelper.GetParent(hit);
        Check(hit == modalCanvas, "modal canvas remains hit-testable during drag");
        var inFolderDrop = DragArgs(inside.Id, modalCanvas, new System.Windows.Point(145, 110), System.Windows.DragDrop.DropEvent);
        modalCanvas.RaiseEvent(inFolderDrop);
        window.EndWorkspaceDrag(state.Pages[0].Id, state.Pages[0].Groups[0].Id, true);
        Check(inFolderDrop.Effects == DragDropEffects.Move && store.Load().Pages[0].Groups[0].Items.Any(i => i.Id == inside.Id),
            "moving inside modal never transfers item to desktop behind it");
        var beforePreview = File.ReadAllText(store.FilePath);
        window.BeginWorkspaceDrag();
        window.PreviewWorkspace(second.Id);
        Check(File.ReadAllText(store.FilePath) == beforePreview, "tab hover does not save or move items");
        window.EndWorkspaceDrag(state.Pages[0].Id, state.Pages[0].Groups[0].Id, false);
        Check(modals.Visibility == Visibility.Visible && File.ReadAllText(store.FilePath) == beforePreview,
            "cancelled tab drag restores source folder without data changes");
        var nestedLink = Descendants(window).OfType<Button>().First(b => b.Tag is Guid id && id == state.Pages[0].Groups[0].Items[0].Id);
        Check(!nestedLink.ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() == "移動先"),
            "moving is done by dragging, not from the right-click menu");
        Check(window.MoveEntries(new() { (state.Pages[0].Groups[0].Items[0].Id, false) }, state.Pages[0].Id,
                store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Id, null, null, 1, "移動しました") &&
            store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.Any(i => i.Name == "既存資料"),
            "nested link can move back to workspace root");
        var search = (TextBox)window.FindName("SearchBox");
        var backdrop = modals.Children.OfType<Grid>().Last();
        var outside = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
            System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent };
        backdrop.RaiseEvent(outside);
        Check(outside.Handled && modals.Visibility == Visibility.Collapsed, "outside click closes modal and is consumed");
        var reopen = Descendants((Grid)window.FindName("GroupHost")).OfType<Button>()
            .First(b => b.Tag is Guid id && id == state.Pages[0].Groups[0].Id);
        reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(window), 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(escape);
        Check(escape.Handled && modals.Visibility == Visibility.Collapsed, "Escape dismisses modal regardless of focused control");
        Check(Descendants(window).OfType<System.Windows.Controls.Primitives.ResizeGrip>().Count() == 1,
            "exactly one resize grip");
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(window);
        Check(chrome is not null && chrome.CaptionHeight == 0 && chrome.GlassFrameThickness == new Thickness(0),
            "native caption and glass strip disabled");
        Check(!Descendants((Grid)window.FindName("GroupHost")).OfType<TextBlock>().Any(t => t.Text == state.Pages[0].Name),
            "workspace has no duplicated tab title");
        var canvas = Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        Check(!canvas.ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() == "項目を前面へ"), "niche stacking menu removed");
        var placementMenu = canvas.ContextMenu.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "配置・表示");
        Check(placementMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString())
                .SequenceEqual(new[] { "デスク表示", "リスト表示", "アイコンサイズ", "詰めて並べ直す" }),
            "placement offers desk/list views, density and a one-time compact action");
        Check(!Descendants(window).OfType<Button>().Any(b => b.ToolTip?.ToString() == "タブを追加"), "tab plus button removed");
        Check(((Border)window.FindName("TabStrip")).ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() == "ワークスペースを追加…"), "tab context menu can add workspace");
        Check(Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().Where(b => b.Tag is Guid).All(b => b.AllowDrop), "tabs accept drag and drop");
        Check(canvas.Children.OfType<Button>().All(b => b.Background is SolidColorBrush brush && brush.Color.A == 0), "desktop tiles have no permanent frames");
        var textColor = (SolidColorBrush)search.Foreground;
        Check(textColor.Color.R < 100 && ((SolidColorBrush)search.Background).Color.R > 200, "light search uses light background and dark text");
        canvas.ContextMenu.PlacementTarget = canvas;
        canvas.ContextMenu.IsOpen = true;
        CaptureElement(canvas.ContextMenu, output, "context-light");
        canvas.ContextMenu.IsOpen = false;
        var deskMenu = ((Button)window.FindName("DeskOptionsButton")).ContextMenu;
        deskMenu.PlacementTarget = (Button)window.FindName("DeskOptionsButton");
        deskMenu.IsOpen = true;
        CaptureElement(deskMenu, output, "options-menu");
        Check(deskMenu.FontFamily.Source.StartsWith("Segoe UI") && deskMenu.Items.OfType<MenuItem>().All(m => m.FontFamily.Source.StartsWith("Segoe UI")),
            "menus opened from icon buttons use the text font, not the icon font");
        var tip = new ToolTip { Content = "メモ", PlacementTarget = (Button)window.FindName("NotesButton") };
        tip.IsOpen = true;
        Check(tip.FontFamily.Source.StartsWith("Segoe UI"), "tooltips on icon buttons use the text font");
        tip.IsOpen = false;
        deskMenu.IsOpen = false;
        placementMenu.IsSubmenuOpen = true;
        canvas.ContextMenu.UpdateLayout();
        if (placementMenu.Template.FindName("PART_Popup", placementMenu) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement sub })
            CaptureElement(sub, output, "submenu-light");
        canvas.ContextMenu.IsOpen = false;
        reopen = Descendants((Grid)window.FindName("GroupHost")).OfType<Button>()
            .First(b => b.Tag is Guid id && id == state.Pages[0].Groups[0].Id);
        reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var destinationTab = Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().First(b => b.Tag is Guid id && id == second.Id);
        backdrop = modals.Children.OfType<Grid>().Last();
        var topCard = backdrop.Children.OfType<Border>().First();
        var originalMargin = topCard.Margin;
        topCard.Margin = new Thickness(14, 14, 0, 0);
        window.UpdateLayout();
        var coveredTabPoint = destinationTab.TranslatePoint(new System.Windows.Point(40, 13), backdrop);
        var beforeCoveredDrop = File.ReadAllText(store.FilePath);
        var coveredDrop = DragArgs(inside.Id, backdrop, coveredTabPoint, System.Windows.DragDrop.PreviewDropEvent);
        backdrop.RaiseEvent(coveredDrop);
        Check(!coveredDrop.Handled && File.ReadAllText(store.FilePath) == beforeCoveredDrop,
            "folder card covering tab strip prevents forwarding to hidden tabs");
        topCard.Margin = originalMargin;
        window.UpdateLayout();
        var tabPoint = destinationTab.TranslatePoint(new System.Windows.Point(40, 13), backdrop);
        window.BeginWorkspaceDrag();
        var tabDrop = DragArgs(inside.Id, backdrop, tabPoint, System.Windows.DragDrop.PreviewDropEvent);
        backdrop.RaiseEvent(tabDrop);
        window.EndWorkspaceDrag(state.Pages[0].Id, state.Pages[0].Groups[0].Id, true);
        Check(tabDrop.Handled && tabDrop.Effects == DragDropEffects.Move &&
            store.Load().Pages.First(p => p.Id == second.Id).Groups.First(g => g.IsDeskRoot).Items.Any(i => i.Id == inside.Id),
            "modal backdrop forwards only tab drop and commits workspace move");
        var firstTab = Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().First(b => b.Tag is Guid id && id == state.Pages[0].Id);
        firstTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        search.Text = "資料";
        Capture(window, output, "search");
        var contentHost = (FrameworkElement)search.Template.FindName("PART_ContentHost", search);
        Console.WriteLine($"INFO search content host {contentHost.GetType().Name} {contentHost.ActualHeight:F1} / box {search.ActualHeight:F1} pad {search.Padding}");
        Check(contentHost.ActualHeight >= search.FontSize * 1.3, "search input has enough content height for unclipped text");
        Check(search.IsVisible && Descendants(window).OfType<TextBlock>().Any(t => t.Text.Contains("登録リンク")), "permanent search renders results");
        Check(Descendants(window).OfType<Button>().Any(b => b.ToolTip?.ToString() == "検索を閉じる（Esc）") &&
            Descendants(window).OfType<Button>().Where(b => b.ToolTip?.ToString()?.Contains("needle.txt") == true)
                .All(b => b.ContextMenu?.Items.OfType<MenuItem>().Any(m => m.Header?.ToString() == "ファイルの場所を開く") == true),
            "search offers visible exit and local parent-folder action");
        Descendants(window).OfType<Button>().First(b => b.ToolTip?.ToString() == "検索を閉じる（Esc）").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(search.Text.Length == 0 && Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(), "search exit restores desktop");
        var paste = new System.Windows.DataObject();
        paste.SetData(System.Windows.DataFormats.UnicodeText, "https://example.com/pasted");
        window.ImportClipboardData(paste, state.Pages[0].Id, root.Id);
        var pasted = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.Last();
        Check(pasted.ManagedAssetPath?.StartsWith("shortcuts") == true && File.ReadAllText(pasted.Target).Contains("URL=https://example.com/pasted"),
            "clipboard URL creates managed shortcut and persists its link");
        paste = new System.Windows.DataObject();
        var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
        paste.SetData(System.Windows.DataFormats.Bitmap, image);
        window.ImportClipboardData(paste, state.Pages[0].Id, root.Id);
        pasted = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.Last();
        Check(pasted.ManagedAssetPath?.StartsWith("images") == true && File.ReadAllBytes(pasted.Target).Take(8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}),
            "clipboard bitmap creates a real PNG with managed ownership");
        window.OpenFromLink(DeskLink.Build(second));
        Check(store.Load().ActivePageId == second.Id, "link switches to the linked workspace");
        var linkedFolder = store.Load().Pages.SelectMany(p => p.Groups).First(g => !g.IsDeskRoot);
        var linkedPage = store.Load().Pages.First(p => p.Groups.Any(g => g.Id == linkedFolder.Id));
        window.OpenFromLink(DeskLink.Build(linkedPage, linkedFolder));
        Check(store.Load().ActivePageId == linkedPage.Id &&
            ((Grid)window.FindName("ModalHost")).Visibility == Visibility.Visible,
            "folder link opens the folder in its workspace");
        var beforeBadLink = File.ReadAllText(store.FilePath);
        window.OpenFromLink("modernlauncher://open?workspace=" + Guid.NewGuid());
        Check(File.ReadAllText(store.FilePath) == beforeBadLink, "unknown link changes nothing");
        window.Close();
        app.Shutdown();
    }

    private static void VerifySticky(MainWindow window, StateStore store, string output)
    {
        const string title = "見積の確認点";
        const string body = "納入条件を確認\r\n単価は別紙を参照";
        var page = store.Load().Pages[0];
        var desk = page.Groups.Single(g => g.IsDeskRoot);
        var links = OpenAll.Targets(page, desk).Select(i => i.Id).ToHashSet();
        void Save(Window dialog, string text)
        {
            TextBox Box(string tag) => Descendants(dialog).OfType<TextBox>().Single(b => Equals(b.Tag, tag));
            Box("StickyTitle").Text = title;
            Box("StickyBody").Text = text;
            if (text == body)
            {
                var palette = Descendants(dialog).OfType<System.Windows.Controls.RadioButton>().Where(r => r.GroupName == "StickyColor").ToList();
                Check(palette.Count == 6 && palette.All(r => r.TranslatePoint(new Point(r.ActualWidth, 0), dialog).X <= dialog.ActualWidth),
                    "all six sticky colors fit in the editor");
                palette.Single(r => Equals(r.ToolTip, "緑")).IsChecked = true;
                Capture(dialog, output, "sticky-editor");
            }
            Descendants(dialog).OfType<Button>().Single(b => Equals(b.Tag, "StickySave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Check(window.AddSticky(page.Id, desk.Id, d => Save(d, body)), "a sticky can be added from the editor");
        var loaded = store.Load();
        page = loaded.Pages[0];
        desk = page.Groups.Single(g => g.IsDeskRoot);
        var sticky = desk.Items.Single(i => i.IsSticky);
        Check(sticky.Name == title && sticky.Memo == body && sticky.Target == "" && sticky.StickyColor == "#34D399",
            "sticky title, multiline text and color survive reload without a launch target");
        Check(WorkspaceSearch.FindRegistered(loaded, "単価").Single().Item?.Id == sticky.Id &&
            WorkspaceSearch.FindRegistered(loaded, title).Single().Item?.Id == sticky.Id, "sticky search finds body and title");
        Check(links.SetEquals(OpenAll.Targets(page, desk).Select(i => i.Id)), "open all skips stickies and keeps every link");
        var tile = Descendants(window).OfType<Button>().Single(b => Equals(b.Tag, sticky.Id));
        Check(tile.ToolTip is not null && tile.ContextMenu?.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "ファイルの場所を開く")) == false,
            "a sticky offers a preview without file actions");
        Capture(window, output, "sticky-desk");
        var tip = (ToolTip)tile.ToolTip!;
        tip.PlacementTarget = tile;
        tip.IsOpen = true;
        CaptureElement((FrameworkElement)tip.Content, output, "sticky-preview");
        Check(Descendants(tip).OfType<TextBlock>().Any(t => t.Text == body), "hover preview contains the multiline body");
        tip.IsOpen = false;
        var colors = tile.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "色"));
        colors.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "青")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        LauncherItem? Reload() => store.Load().Pages[0].Groups.Single(g => g.IsDeskRoot).Items.SingleOrDefault(i => i.Id == sticky.Id);
        Check(Reload()?.StickyColor == "#60A5FA", "sticky recolor persists");
        window.Undo();
        Check(Reload()?.StickyColor == sticky.StickyColor, "undo restores sticky color");
        Check(window.EditItem(sticky.Id, d => Save(d, "確認済み")) && Reload()?.Memo == "確認済み", "sticky edits persist");
        window.Undo();
        Check(Reload()?.Memo == body, "undo restores sticky text");
        window.Undo();
        Check(Reload() is null, "undo removes the newly added sticky");
        Check(ModernLauncher.Ui.StickyDialog.FirstLine("\r\n  手順書  \r\n補足") == "手順書",
            "an omitted heading uses the first nonblank line");
    }

    private static void VerifyGridDesk(MainWindow window, StateStore store, string output, LauncherGroup root)
    {
        Canvas Desk() => Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        MenuItem Placement() => Desk().ContextMenu.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "配置・表示");
        void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        var canvas = Desk();
        var saved = store.Load();
        var page = saved.Pages[0];
        var desk = page.Groups.First(g => g.IsDeskRoot);
        var moving = desk.Items[0].Id;
        var occupied = DeskGrid.Entries(page, desk).Where(e => e.Id != moving).Select(e => e.Cell).OfType<Cell>().ToHashSet();
        var expected = DeskGrid.NearestFree(occupied, new Cell(0, 0), DeskGrid.FitCount(canvas.Width, 91));
        var over = DragArgs(moving, canvas, new System.Windows.Point(10, 10), System.Windows.DragDrop.DragOverEvent);
        canvas.RaiseEvent(over);
        var marker = canvas.Children.OfType<Border>().First(b => b.Tag as string == "DropCell");
        Check(marker.Visibility == Visibility.Visible && Canvas.GetLeft(marker) == expected.Column * 91 + 2 &&
            Canvas.GetTop(marker) == expected.Row * 78 + 2, "dragging shows the nearest free cell as the snap target");
        Capture(window, output, "desktop-drop-target");
        var drop = DragArgs(moving, canvas, new System.Windows.Point(10, 10), System.Windows.DragDrop.DropEvent);
        canvas.RaiseEvent(drop);
        var placed = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.First(i => i.Id == moving);
        Check(drop.Effects == DragDropEffects.Move && placed.Column == expected.Column && placed.Row == expected.Row,
            "dropping on a taken cell saves the nearest free cell without swapping");
        var after = store.Load();
        var cells = DeskGrid.Entries(after.Pages[0], after.Pages[0].Groups.First(g => g.IsDeskRoot)).Select(e => e.Cell).ToList();
        Check(cells.Distinct().Count() == cells.Count, "entries never overlap after a drop");

        foreach (var (text, value, width) in new[] { ("小", "Small", 66d), ("中", "Medium", 72d), ("大", "Large", 83d) })
        {
            Click(Placement().Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "アイコンサイズ")
                .Items.OfType<MenuItem>().First(m => m.Header?.ToString() == text));
            var current = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot);
            Check(current.Density == value && Desk().Children.OfType<Button>().All(b => b.Width == width) &&
                current.Items.First(i => i.Id == moving).Column == expected.Column,
                "density " + value + " changes tile size but keeps cell addresses");
            if (value != "Large") Capture(window, output, "desktop-density-" + value.ToLowerInvariant());
        }
        MenuItem SpanOption(string text) => Desk().Children.OfType<Button>().First(b => b.Tag is Guid g && g == moving)
            .ContextMenu.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "このアイコンの大きさ")
            .Items.OfType<MenuItem>().First(m => m.Header?.ToString() == text);
        Click(SpanOption("4倍（2×2マス）"));
        var spanDesk = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot);
        var spanEntries = DeskGrid.Entries(store.Load().Pages[0], spanDesk);
        var bigTile = Desk().Children.OfType<Button>().First(b => b.Tag is Guid g && g == moving);
        Check(spanDesk.Items.First(i => i.Id == moving).Span == 2 && bigTile.Width == 91 * 2 - 8 && bigTile.Height == 78 * 2 - 8 &&
            DeskGrid.Occupied(spanEntries).Count == spanEntries.Sum(e => e.Span * e.Span),
            "a link can be enlarged to 2x2 cells without overlapping others");
        Capture(window, output, "desktop-span");
        Click(SpanOption("標準（1マス）"));
        Check(store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.First(i => i.Id == moving).Span is null,
            "an enlarged link can be set back to one cell");
        window.Undo();
        window.Undo();
        var unspanned = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).Items.First(i => i.Id == moving);
        Check(unspanned.Span is null && unspanned.Column == expected.Column && unspanned.Row == expected.Row,
            "undo puts an enlarged link back in its original cell");
        Click(Placement().Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "リスト表示"));
        Capture(window, output, "desktop-list");
        var listed = store.Load().Pages[0].Groups.First(g => g.IsDeskRoot);
        Check(listed.ViewMode == "List" && listed.Items.First(i => i.Id == moving).Column == expected.Column &&
            Desk().Children.OfType<Button>().Count() == DeskGrid.Entries(store.Load().Pages[0], listed).Count,
            "list view shows every entry and keeps cell addresses");
        Click(Placement().Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "デスク表示"));
        Check(store.Load().Pages[0].Groups.First(g => g.IsDeskRoot).ViewMode == "Free", "desk view can be restored");
    }

    private static void VerifyReviewFeatures(MainWindow window, StateStore store, string output)
    {
        void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        void Pump(Func<bool> done)
        {
            var until = DateTime.Now.AddSeconds(10);
            while (!done() && DateTime.Now < until)
            {
                var frame = new DispatcherFrame();
                var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                tick.Tick += (_, _) => { tick.Stop(); frame.Continue = false; };
                tick.Start(); Dispatcher.PushFrame(frame);
            }
        }
        Canvas Desk() => Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        string Pages() => JsonSerializer.Serialize(store.Load().Pages);

        // Tab colors.
        var tabHost = (System.Windows.Controls.Panel)window.FindName("TabHost");
        var colors = ((Button)tabHost.Children[0]).ContextMenu.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "色");
        Click(colors.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "緑"));
        window.UpdateLayout();
        Check(store.Load().Pages[0].Color == "#34D399" &&
            ((Button)tabHost.Children[0]).Background is SolidColorBrush { Color: { R: 0x34, G: 0xD3, B: 0x99 } } &&
            !Descendants(tabHost.Children[0]).OfType<DockPanel>().Any(d => d.Tag as string == "TabColor"),
            "a tab color is saved and tints the whole tab");
        Capture(window, output, "tab-color");

        // Undo: the color change is undone; view-only changes are not undo steps.
        var undoSteps = window.UndoCount;
        Check(undoSteps > 0 && ((Button)window.FindName("UndoButton")).Visibility == Visibility.Visible,
            "a saved change offers undo in the toast");
        window.Undo();
        Check(store.Load().Pages[0].Color is null && window.UndoCount == undoSteps - 1, "undo restores the previous saved state");
        var placement = Desk().ContextMenu.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "配置・表示");
        var beforeDensity = Pages();
        Click(placement.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "アイコンサイズ")
            .Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "小"));
        window.Undo();
        Check(Pages() == beforeDensity, "undo brings back density and every cell address");
        var pagesBeforeHelp = window.UndoCount;
        window.MeasureRender();
        Check(window.UndoCount == pagesBeforeHelp, "redrawing without changes adds no undo step");

        // Search by a short name.
        var aliasState = ModernLauncher.Tests.Fixtures.Sample();
        aliasState.Pages[0].Groups[0].Items.Add(new LauncherItem { Name = "見積比較_最新版.xlsx", Target = @"C:\docs\a.xlsx" });
        aliasState.Pages[0].Groups[0].Items.Add(new LauncherItem { Name = "資料A", Target = @"C:\docs\b.xlsx", Alias = "見積" });
        var aliasHits = WorkspaceSearch.FindRegistered(aliasState, "見積");
        Check(aliasHits.Count == 2 && aliasHits[0].Name == "資料A" && aliasHits[0].Detail.Contains("呼び名"),
            "a link found by its short name is listed first");
        Check(WorkspaceSearch.FindRegistered(aliasState, "zzz").Count == 0, "short names do not match unrelated queries");

        // Real folder window: read-only, hidden files left out, folders first.
        var real = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "実フォルダ");
        Directory.CreateDirectory(Path.Combine(real, "下書き"));
        File.WriteAllText(Path.Combine(real, "下書き", "メモ.txt"), "x");
        File.WriteAllText(Path.Combine(real, "見積.txt"), "x");
        File.WriteAllText(Path.Combine(real, "議事録.docx"), "x");
        var hidden = Path.Combine(real, "隠し.txt");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Check(LauncherService.LooksLikeFolder(real) && LauncherService.LooksLikeFolder(@"D:\") &&
            !LauncherService.LooksLikeFolder(@"C:\a.txt") && !LauncherService.LooksLikeFolder("https://example.com/x"),
            "folder links are recognised without touching the disk");
        Check(FolderListing.Read(Path.Combine(real, "ない")).Error is not null, "a missing folder says so instead of looking empty");
        var beforeBrowse = File.ReadAllText(store.FilePath);
        window.BrowseFolder(real);
        Pump(() => window.IsBrowseLoaded);
        List<string> Rows() { window.UpdateLayout(); return Descendants((Grid)window.FindName("ModalHost")).OfType<DockPanel>()
            .First(d => d.Tag as string == "BrowseCard").Children.OfType<ScrollViewer>().SelectMany(s => Descendants(s))
            .OfType<Button>().Select(b => b.ToolTip?.ToString() ?? "").ToList(); }
        var listed = Rows().Select(Path.GetFileName).ToList();
        Console.WriteLine("INFO folder window rows: " + string.Join(", ", listed));
        Check(listed.Count == 3 && listed[0] == "下書き" && listed.Skip(1).Order().SequenceEqual(new[] { "見積.txt", "議事録.docx" }.Order()),
            "folder window lists folders first and skips hidden files");
        Capture(window, output, "browse-folder");
        var filter = Descendants((Grid)window.FindName("ModalHost")).OfType<TextBox>().First(t => t.Tag as string == "BrowseFilter");
        filter.Text = "議事";
        Check(Rows().Count == 1, "folder window filters by name");
        filter.Text = "";
        Descendants((Grid)window.FindName("ModalHost")).OfType<Button>().First(b => b.ToolTip?.ToString()?.EndsWith("下書き") == true)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => window.IsBrowseLoaded);
        Check(Rows().Select(Path.GetFileName).SequenceEqual(new[] { "メモ.txt" }) &&
            Descendants((Grid)window.FindName("ModalHost")).OfType<StackPanel>().First(s => s.Tag as string == "BrowsePath")
                .Children.OfType<Button>().Count() == 1,
            "opening a sub-folder stays in the window and shows the way back");
        window.CloseBrowse();
        Check(!window.IsBrowsing && File.ReadAllText(store.FilePath) == beforeBrowse, "browsing a folder saves nothing");

        // Pictures: thumbnails only, the built-in viewer, and photos turned the way the camera recorded them.
        var pictures = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "写真");
        Directory.CreateDirectory(pictures);
        static void SavePicture(string path, int width, int height, System.Windows.Media.Color color, ushort? orientation = null)
        {
            var pixels = Enumerable.Range(0, width * height).SelectMany(_ => new[] { color.B, color.G, color.R, (byte)255 }).ToArray();
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            BitmapEncoder encoder;
            if (orientation is { } turn)
            {
                var metadata = new BitmapMetadata("jpg");
                metadata.SetQuery("/app1/ifd/{ushort=274}", turn);
                encoder = new JpegBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
            }
            else
            {
                encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
            }
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        SavePicture(Path.Combine(pictures, "a_海.png"), 320, 200, Colors.SteelBlue);
        SavePicture(Path.Combine(pictures, "b_縦.jpg"), 300, 200, Colors.IndianRed, orientation: 6);
        SavePicture(Path.Combine(pictures, "c_森.png"), 200, 200, Colors.SeaGreen);
        File.WriteAllText(Path.Combine(pictures, "説明.txt"), "x");
        File.WriteAllText(Path.Combine(pictures, "壊れた.png"), "not a picture");
        Check(ImageLoader.IsImage("x.JPG") && ImageLoader.IsImage("x.webp") && !ImageLoader.IsImage("x.txt"), "picture files are told apart by extension");
        var turned = ImageLoader.Load(Path.Combine(pictures, "b_縦.jpg"), 4000) as BitmapSource;
        Check(turned is { PixelWidth: 200, PixelHeight: 300 }, "a photo marked as turned is shown upright");
        Check(ImageLoader.Load(Path.Combine(pictures, "壊れた.png"), 4000) is null, "a broken picture is reported instead of failing");
        var shrunk = ImageLoader.Load(Path.Combine(pictures, "a_海.png"), 160) as BitmapSource;
        Check(shrunk?.PixelWidth == 160, "large pictures are decoded at screen size");

        window.BrowseFolder(pictures);
        Pump(() => window.IsBrowseLoaded);
        Button BrowseButton(Func<Button, bool> match) { window.UpdateLayout(); return Descendants((Grid)window.FindName("ModalHost")).OfType<Button>().First(match); }
        BrowseButton(b => b.Tag as string == "BrowseImagesToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        var grid = Descendants((Grid)window.FindName("ModalHost")).OfType<WrapPanel>().First(p => p.Tag as string == "BrowseImageGrid");
        Check(grid.Children.Count == 4, "the picture view shows only pictures as thumbnails");
        var thumbnailsShown = DateTime.Now.AddSeconds(3);
        Pump(() => DateTime.Now > thumbnailsShown || Descendants(grid).OfType<System.Windows.Controls.Image>().Count(i => i.Source is not null) >= 3);
        Capture(window, output, "browse-images");
        ((Button)grid.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => window.IsViewerImageShown);
        Check(window.IsViewing && Path.GetFileName(window.ViewedFile) == "b_縦.jpg" && window.IsViewerImageShown,
            "clicking a thumbnail opens it in the viewer");
        Capture(window, output, "image-viewer");
        window.StepViewer(1);
        Check(Path.GetFileName(window.ViewedFile) == "c_森.png", "→ goes to the next picture");
        window.StepViewer(1);
        window.StepViewer(1);
        Check(Path.GetFileName(window.ViewedFile) == "a_海.png", "the viewer wraps around at the end");
        window.StepViewer(-1);
        Pump(() => Descendants((Grid)window.FindName("ModalHost")).OfType<TextBlock>().Any(t => t.Text.Contains("表示できません")));
        Check(Descendants((Grid)window.FindName("ModalHost")).OfType<TextBlock>().Any(t => t.Text.Contains("表示できません")),
            "a picture that cannot be shown says so and offers the usual app");
        window.CloseViewer();
        Check(!window.IsViewing && window.IsBrowsing, "closing the viewer goes back to the folder");
        BrowseButton(b => b.Tag as string == "BrowseImagesToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.CloseBrowse();
        Check(File.ReadAllText(store.FilePath) == beforeBrowse, "looking at pictures saves nothing");

        // A folder dropped on an empty desk can lay out its contents.
        var emptyPage = store.Load().Pages.First(p => p.Name == "制作");
        var emptyRoot = emptyPage.Groups.First(g => g.IsDeskRoot);
        if (DeskGrid.Entries(emptyPage, emptyRoot).Count == 0)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = System.Windows.Application.Current.Windows.OfType<Window>().Last(w => w.Title == "フォルダを登録");
                Capture(dialog, output, "folder-drop-dialog");
                Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "中身を並べる")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            window.OfferFolderContents(emptyPage.Id, emptyRoot.Id, real, null, 6);
            var laid = store.Load().Pages.First(p => p.Id == emptyPage.Id).Groups.First(g => g.IsDeskRoot).Items;
            Check(laid.Select(i => Path.GetFileName(i.Target)).Order().SequenceEqual(new[] { "下書き", "見積.txt", "議事録.docx" }.Order()) &&
                File.Exists(Path.Combine(real, "見積.txt")), "contents of a dropped folder become links; files stay where they are");
            window.Undo();
            Check(store.Load().Pages.First(p => p.Id == emptyPage.Id).Groups.First(g => g.IsDeskRoot).Items.Count == 0,
                "registering a folder's contents can be undone in one step");
        }
        else throw new InvalidOperationException("the second workspace was expected to be empty for the folder drop check");

        // Screen changes: resizing only scales the view; saved addresses never move.
        var beforeResize = Pages();
        foreach (var (w, h) in new[] { (440d, 380d), (1400d, 1000d), (900d, 420d), (650d, 550d) })
        {
            window.Width = w; window.Height = h;
            window.UpdateLayout();
        }
        var settle = DateTime.Now.AddMilliseconds(600);
        Pump(() => DateTime.Now > settle);
        Check(Pages() == beforeResize, "window size changes keep every saved cell address");

        var render = Enumerable.Range(0, 5).Select(_ => window.MeasureRender()).OrderBy(x => x).ToList();
        Console.WriteLine($"INFO full render of a {DeskGrid.Entries(store.Load().Pages[0], store.Load().Pages[0].Groups.First(g => g.IsDeskRoot)).Count}-entry desk: median {render[2]:F0} ms (min {render[0]:F0}, max {render[4]:F0})");
        Check(render[2] < 1000, "redrawing the desk stays well under a second");
    }

    private static void VerifyCustomization(MainWindow window, StateStore store, string output)
    {
        var tabHost = (StackPanel)window.FindName("TabHost");
        var tabStrip = (Border)window.FindName("TabStrip");
        List<Guid> TabIds() { window.UpdateLayout(); return tabHost.Children.OfType<Button>().Where(b => b.Tag is Guid).Select(b => (Guid)b.Tag).ToList(); }

        // Settings window: shown themed, and cancel changes nothing.
        var beforeDialog = File.ReadAllText(store.FilePath);
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = System.Windows.Application.Current.Windows.OfType<Window>().Last(w => w.Title == "設定");
            Capture(dialog, output, "settings-dialog");
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "キャンセル").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        var cancelled = ModernLauncher.Ui.SettingsDialog.Show(window, window.CurrentSettings(),
            new ModernLauncher.Ui.DataFolderActions(Path.GetDirectoryName(store.FilePath)!, () => { }));
        Check(cancelled is null && File.ReadAllText(store.FilePath) == beforeDialog, "cancelling settings changes nothing");

        // Click table: picking "open" on double click turns single click off, and the result carries every cell.
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = System.Windows.Application.Current.Windows.OfType<Window>().Last(w => w.Title == "クリック操作");
            ComboBox Box(string name) => Descendants(dialog).OfType<ComboBox>().First(b => (string?)b.Tag == name);
            Box("リンクのダブルクリック").SelectedIndex = 1; // 開く
            Box("リンクの中クリック").SelectedIndex = 1; // 開く
            Box("タブの中クリック").SelectedIndex = 0; // 何もしない
            Capture(dialog, output, "click-settings");
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "確定").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        var clickResult = ModernLauncher.Ui.ClickSettingsDialog.Show(window,
            new ModernLauncher.Ui.ClickActions("Open", "None", "None", "Open", "None", "None", "Rename", "OpenAll", "None", "None"));
        Check(clickResult is { LinkSingle: "Open", LinkDouble: "Open", LinkMiddle: "Open", FolderSingle: "Open",
                TabMiddle: "None", TabDouble: "Rename", EmptyDouble: "None" },
            "every cell of the click table is chosen on its own, duplicates allowed");

        // Call settings: shortcut text is checked, saved and reflected in the hint.
        Check(HotkeyText.TryParse("Ctrl+Alt+Space", out var mods, out var vk) && mods == (HotkeyText.ModControl | HotkeyText.ModAlt) && vk == 0x20 &&
            HotkeyText.TryParse("F9", out _, out _) && HotkeyText.TryParse("Win+Shift+L", out _, out _) &&
            !HotkeyText.TryParse("A", out _, out _) && !HotkeyText.TryParse("Shift+A", out _, out _) && !HotkeyText.TryParse("Ctrl+Alt", out _, out _) &&
            HotkeyText.Format(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.K) == "Ctrl+Shift+K",
            "shortcut text is read and written, and keys that would fire while typing are refused");
        window.ApplySettings(window.CurrentSettings() with { Hotkey = "Ctrl+Shift+K", MouseCall = "Right" });
        Check(store.Load().Hotkey == "Ctrl+Shift+K" && store.Load().MouseCall == "Right" && window.CallHint() == "Ctrl+Shift+K、右ボタン＋ホイール で呼び出し",
            "the call shortcut and mouse call are saved and shown in the hint");
        window.ApplySettings(window.CurrentSettings() with { Hotkey = "", MouseCall = "None" });
        Check(window.CallHint() == "トレイのアイコンから呼び出せます", "both ways of calling can be turned off");
        window.ApplySettings(window.CurrentSettings() with { Hotkey = "Ctrl+Alt+Space", MouseCall = "Both" });

        // Color themes: readable in every combination, saved, applied to the app, and drawn.
        var accents = new[] { "#0078D4", "#FFB900", "#E81123", "#00CC6A", "#744DA9", "#767676" }.Select(Palette.Hex).ToList();
        foreach (var theme in new[] { Palette.Windows, Palette.Calm, Palette.Classic })
            foreach (var dark in new[] { true, false })
                foreach (var accent in theme == Palette.Windows ? accents : accents.Take(1).ToList())
                {
                    var p = Palette.For(theme, dark, accent);
                    var name = $"{theme}/{(dark ? "dark" : "light")}/{accent}";
                    Check(Palette.Contrast(p.Text, p.Window) >= 7 && Palette.Contrast(p.Muted, p.Window) >= 4.5 &&
                        Palette.Contrast(p.OnAccent, p.Accent) >= 4.5 && Palette.Contrast(p.TabText, p.Window) >= 4.5 &&
                        Palette.Contrast(p.SelectedText, p.Selected) >= 4.5 && Palette.Contrast(p.Text, p.SelectedRow) >= 4.5,
                        "theme " + name + " keeps text, labels and buttons readable");
                }
        Check(Palette.Calm is var calm && Palette.Contrast(Palette.For(calm, true).Text, Palette.For(calm, true).Window) <
            Palette.Contrast(Palette.For(Palette.Windows, true).Text, Palette.For(Palette.Windows, true).Window),
            "the calm theme uses softer contrast than the standard one");
        foreach (var (theme, dark) in new[] { (Palette.Calm, true), (Palette.Calm, false), (Palette.Classic, true), (Palette.Classic, false), (Palette.Windows, false) })
        {
            window.ApplySettings(window.CurrentSettings() with { Theme = theme, DarkTheme = dark });
            window.UpdateLayout();
            var applied = ThemeManager.Current;
            Check(store.Load().Theme == theme && applied.Window == Palette.For(theme, dark).Window &&
                ((SolidColorBrush)window.FindResource("WindowBrush")).Color == applied.Window &&
                ((SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush")).Color is var ink &&
                (theme == Palette.Windows || (ink.R, ink.G, ink.B) == (applied.Text.R, applied.Text.G, applied.Text.B)),
                $"theme {theme} ({(dark ? "dark" : "light")}) is saved and repaints the controls");
            Capture(window, output, $"theme-{theme.ToLowerInvariant()}-{(dark ? "dark" : "light")}");
        }
        window.ApplySettings(window.CurrentSettings() with { Theme = Palette.Windows, DarkTheme = true });

        // Link edit dialog with launch options.
        var editId = store.Load().Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).First().Id;
        var edited = window.EditItem(editId, dialog =>
        {
            Capture(dialog, output, "item-edit-dialog");
            TextBox Box(string tag) => Descendants(dialog).OfType<TextBox>().First(b => (string?)b.Tag == tag);
            Box("Arguments").Text = "--new-window";
            Box("WorkingFolder").Text = @"C:\Work";
            Descendants(dialog).OfType<ComboBox>().First(b => (string?)b.Tag == "WindowStyle").SelectedIndex = 1;
            Descendants(dialog).OfType<CheckBox>().First(b => (string?)b.Tag == "RunAsAdmin").IsChecked = true;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        var saved = store.Load().Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).First(i => i.Id == editId);
        Check(edited && saved.Arguments == "--new-window" && saved.WorkingFolder == @"C:\Work" && saved.WindowStyle == "Maximized" &&
            saved.RunAsAdmin && saved.OpenWith is null, "launch options are saved from the edit dialog");
        var info = LauncherService.StartInfo(saved);
        Check(info.Arguments == "--new-window" && info.WorkingDirectory == @"C:\Work" &&
            info.WindowStyle == System.Diagnostics.ProcessWindowStyle.Maximized && info.Verb == "runas", "launch options reach the started program");
        var exe = Environment.ProcessPath!;
        var withProgram = LauncherService.StartInfo(new LauncherItem { Target = @"C:\Docs\メモ.txt", OpenWith = exe, Arguments = "-r %1" });
        Check(withProgram.FileName == exe && withProgram.Arguments == @"-r C:\Docs\メモ.txt" &&
            withProgram.WorkingDirectory == Path.GetDirectoryName(exe), "a link can open with another program, %1 being the target");
        var plain = LauncherService.StartInfo(new LauncherItem { Target = exe });
        Check(plain.WorkingDirectory == Path.GetDirectoryName(exe) && plain.Arguments == "" && plain.Verb == "",
            "a program starts in its own folder by default");
        try { LauncherService.StartInfo(new LauncherItem { Target = "x", OpenWith = @"C:\missing\nothing.exe" }); throw new Exception("missing program accepted"); }
        catch (FileNotFoundException) { Check(true, "a missing program is reported instead of starting something else"); }
        window.EditItem(editId, dialog =>
        {
            foreach (var tag in new[] { "Arguments", "WorkingFolder" })
                Descendants(dialog).OfType<TextBox>().First(b => (string?)b.Tag == tag).Text = "";
            Descendants(dialog).OfType<ComboBox>().First(b => (string?)b.Tag == "WindowStyle").SelectedIndex = 0;
            Descendants(dialog).OfType<CheckBox>().First(b => (string?)b.Tag == "RunAsAdmin").IsChecked = false;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        saved = store.Load().Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).First(i => i.Id == editId);
        Check(!LauncherService.HasOptions(saved) && saved.WindowStyle is null, "clearing the options returns the link to a plain open");

        // Memo: saved from the edit dialog, searched, and shown on hover.
        window.EditItem(editId, dialog =>
        {
            Descendants(dialog).OfType<TextBox>().First(b => (string?)b.Tag == "Memo").Text = "  色を拾うツール\n友人に教わった  ";
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        saved = store.Load().Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).First(i => i.Id == editId);
        Check(saved.Memo == "色を拾うツール\n友人に教わった", "the memo is saved from the edit dialog");
        var memoHits = WorkspaceSearch.FindRegistered(store.Load(), "教わった");
        Check(memoHits.Count == 1 && memoHits[0].Item?.Id == editId && memoHits[0].Detail == "メモ「…を拾うツール 友人に教わった」",
            "a link is found by its memo, with the matching words shown");
        Check(WorkspaceSearch.MemoExcerpt(new string('あ', 40) + "見積" + new string('い', 40), "見積").StartsWith('…'),
            "a long memo is shortened around the match");
        Check(FileDetails.ParseZone("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/tools\r\nHostUrl=https://cdn.example.com/a.zip\r\n") == "https://example.com/tools" &&
            FileDetails.ParseZone("[ZoneTransfer]\nZoneId=3\nHostUrl=https://cdn.example.com/a.zip") == "https://cdn.example.com/a.zip" &&
            FileDetails.ParseZone("[ZoneTransfer]\nZoneId=3\nHostUrl=about:internet") == "インターネット（取得元の記録なし）" &&
            FileDetails.ParseZone("[ZoneTransfer]\nZoneId=1") is null, "the download source prefers the page, then the file address");
        var downloaded = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "tool.exe");
        File.Copy(exe, downloaded, overwrite: true);
        File.WriteAllText(downloaded + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/dl\r\n");
        var details = FileDetails.Read(downloaded);
        Check(details?.DownloadedFrom == "https://example.com/dl" && details.Modified is not null && details.Description is not null,
            "hovering a downloaded program shows where it came from and what it is");

        // Switching to a running program instead of starting it again.
        Check(LauncherService.SwitchableProgram(new LauncherItem { Target = exe }) == exe &&
            LauncherService.SwitchableProgram(new LauncherItem { Target = exe, Arguments = "-x" }) is null &&
            LauncherService.SwitchableProgram(new LauncherItem { Target = exe, RunAsAdmin = true }) is null &&
            LauncherService.SwitchableProgram(new LauncherItem { Target = @"C:\Docs\メモ.txt" }) is null &&
            LauncherService.SwitchableProgram(new LauncherItem { Target = "https://example.com" }) is null,
            "only plain program links switch to an open window");
        var self = WindowSwitcher.List();
        Check(self.All(w => w.Title.Length > 0) && !self.Any(w => w.Handle == new System.Windows.Interop.WindowInteropHelper(window).Handle),
            "the window list leaves out the launcher's own windows");
        Check(window.CurrentSettings().SwitchToRunning && window.ApplySettings(window.CurrentSettings() with { SwitchToRunning = false }) &&
            !store.Load().SwitchToRunning, "switching can be turned off in the settings");
        window.ApplySettings(window.CurrentSettings() with { SwitchToRunning = true });

        // Windows' own history: parsing, then the list view and its place in the ordinary search.
        Check(WindowsHistory.Rot13("P:\\Gbbyf\\pbybecvpx.rkr") == "C:\\Tools\\colorpick.exe", "UserAssist names are ROT13");
        var counters = new byte[72];
        BitConverter.GetBytes(5).CopyTo(counters, 4);
        var started = new DateTime(2026, 11, 1, 9, 30, 0, DateTimeKind.Local);
        BitConverter.GetBytes(started.ToFileTime()).CopyTo(counters, 60);
        var program = WindowsHistory.ParseUserAssist(WindowsHistory.Rot13(@"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Tool\tool.exe"), counters,
            id => id == "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E" ? @"C:\Program Files (x86)" : null);
        Check(program is { Name: "tool.exe", Path: @"C:\Program Files (x86)\Tool\tool.exe", Note: "5回起動" } && program.When == started,
            "a started program's place, count and time are read, with known folders expanded");
        Check(WindowsHistory.ParseUserAssist(WindowsHistory.Rot13("Microsoft.Windows.Explorer"), counters, _ => null) is null &&
            WindowsHistory.ParseUserAssist(WindowsHistory.Rot13(@"C:\a.exe"), new byte[16], _ => null) is null,
            "store-app IDs and short records are skipped");
        Check(WindowsHistory.SiteOf("https://www.example.com/tools/a.zip") == "www.example.com", "a download shows its site");

        var now = DateTime.Now;
        window.HistoryForTest = kind => kind switch
        {
            MainWindow.HistoryPrograms => new() { new("colorpick.exe", @"C:\Tools\ColorPick\colorpick.exe", now.AddDays(-2), "3回起動") },
            MainWindow.HistoryDownloads => new() { new("ColorPick", @"C:\Users\me\Downloads\ColorPick", now.AddDays(-3), "example.com") },
            _ => new() { new("見積書_改訂.xlsx", @"C:\Work\見積書_改訂.xlsx", now.AddHours(-1), ""),
                         new("議事録.docx", @"C:\Work\議事録.docx", now.AddDays(-1), "") }
        };
        string HostText() { window.UpdateLayout(); return HostTextNow(); }
        string HostTextNow() => string.Join("|", Descendants((Grid)window.FindName("GroupHost")).OfType<TextBlock>().Select(t => t.Text + string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text))));
        window.ToggleHistory();
        window.UpdateLayout();
        Capture(window, output, "history-recent");
        Check(window.HistoryKind == MainWindow.HistoryRecent && HostText().Contains("見積書_改訂.xlsx") && HostText().Contains("議事録.docx") &&
            HostText().Contains("1時間前"), "the history button lists recently opened files, newest first");
        var historySearch = (TextBox)window.FindName("SearchBox");
        historySearch.Text = "議事";
        Check(HostText().Contains("議事録.docx") && !HostText().Contains("見積書_改訂.xlsx"), "typing filters the history list");
        historySearch.Text = "";
        Descendants((Grid)window.FindName("GroupHost")).OfType<Button>().First(b => (string?)b.Tag == "History" + MainWindow.HistoryPrograms)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.HistoryKind == MainWindow.HistoryPrograms && HostText().Contains("colorpick.exe") && HostText().Contains("3回起動") &&
            HostText().Contains(@"C:\Tools\ColorPick"), "started programs show where they are");
        Capture(window, output, "history-programs");
        window.ShowHistory(MainWindow.HistoryDownloads);
        Check(HostText().Contains("ColorPick") && HostText().Contains("example.com"), "downloads show the site they came from");
        window.ToggleHistory();
        Check(window.HistoryKind is null && Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(), "closing the history returns to the desk");
        historySearch.Text = "colorpick";
        Check(HostText().Contains("最近使ったもの") && HostText().Contains("最近起動した"), "the ordinary search also finds recently used things by name");

        // Filter buttons over the results, and the matching letters drawn in the accent colour.
        Button HostButton(string tag) { window.UpdateLayout(); return Descendants((Grid)window.FindName("GroupHost")).OfType<Button>().First(b => b.Tag as string == tag); }
        HostButton("SearchFilter" + WorkspaceSearch.KindHistory).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.SearchFilter == WorkspaceSearch.KindHistory && HostText().Contains("colorpick.exe"), "a filter button shows only that kind of result");
        Capture(window, output, "search-filters");
        Check(Descendants((Grid)window.FindName("GroupHost")).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Run>())
                .Any(r => r.Text.Equals("colorpick", StringComparison.OrdinalIgnoreCase) && r.FontWeight == FontWeights.SemiBold),
            "the matching letters are highlighted");
        HostButton("SearchFilter" + MainWindow.FilterAll).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.SearchFilter == MainWindow.FilterAll, "すべて brings every result back");
        HostButton("SearchFilter" + WorkspaceSearch.KindHistory).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        historySearch.Text = "colorp";
        Check(window.SearchFilter == WorkspaceSearch.KindHistory, "the filter stays while the words change");
        historySearch.Text = "";
        Check(window.SearchFilter == MainWindow.FilterAll, "emptying the search box puts the filter back to すべて");
        historySearch.Text = "colorpick";
        HostButton("SearchFilter" + WorkspaceSearch.KindHistory).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var clear = (Button)window.FindName("SearchClearButton");
        window.UpdateLayout();
        Check(clear.Visibility == Visibility.Visible, "the search box shows a clear button while there is text");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Check(window.SearchFilter == MainWindow.FilterAll && historySearch.Text.Length == 0 && clear.Visibility == Visibility.Collapsed,
            "the clear button empties the search and resets the filter");
        historySearch.Text = "x";
        Descendants((Grid)window.FindName("GroupHost")).OfType<Button>().First(b => b.ToolTip?.ToString() == "検索を閉じる（Esc）").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.SearchFilter == MainWindow.FilterAll && historySearch.Text.Length == 0, "closing the search resets the filter");

        // Reordering tabs: only while "並べ替え" is on, by dragging; "完了" ends it.
        var orderTabs = (StackPanel)window.FindName("TabHost");
        var firstTabMenu = ((Button)orderTabs.Children[0]).ContextMenu!;
        Check(firstTabMenu.Items.OfType<MenuItem>().Any(m => m.Header as string == "並べ替え…") &&
            !firstTabMenu.Items.OfType<MenuItem>().Any(m => m.Header as string == "並べ替え" && m.Items.Count > 0),
            "tabs are reordered from one menu item, not left/right steps");
        var visibleBefore = store.Load().Pages.Where(p => !p.Archived).Select(p => p.Id).ToList();
        var activeBefore = store.Load().ActivePageId;
        window.StartTabReorder();
        window.UpdateLayout();
        Check(window.IsReorderingTabs && orderTabs.Children.OfType<FrameworkElement>().Any(b => b.Tag as string == "EndReorder") &&
            !orderTabs.Children.OfType<Button>().Any(b => b.Tag as string == "AddWorkspace"), "reorder mode shows 完了 in place of +");
        orderTabs.Children.OfType<Button>().First(b => b.Tag is Guid id && id == visibleBefore[^1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(store.Load().ActivePageId == activeBefore, "clicking a tab while reordering does not switch to it");
        Check(window.PreviewReorderGap(visibleBefore[0], visibleBefore.Count) && !window.PreviewReorderGap(visibleBefore[0], 1),
            "while dragging, a line marks where the tab will land, but not right beside itself");
        window.PreviewReorderGap(visibleBefore[0], Math.Min(2, visibleBefore.Count));
        Capture(window, output, "tab-reorder-marker");
        window.CancelReorderPreview();
        Check(!window.MovePageToGap(visibleBefore[0], 0) && !window.MovePageToGap(visibleBefore[0], 1),
            "dropping a tab right beside itself changes nothing");
        window.MovePageToGap(visibleBefore[0], visibleBefore.Count);
        var visibleAfter = store.Load().Pages.Where(p => !p.Archived).Select(p => p.Id).ToList();
        Check(visibleAfter[^1] == visibleBefore[0] && visibleAfter.Take(visibleAfter.Count - 1).SequenceEqual(visibleBefore.Skip(1)),
            "a tab dropped after the last one moves to the end");
        window.MovePageToGap(visibleBefore[0], 0);
        Check(store.Load().Pages.Where(p => !p.Archived).Select(p => p.Id).SequenceEqual(visibleBefore), "and back to the front");
        Capture(window, output, "tab-reorder");
        orderTabs.Children.OfType<FrameworkElement>().OfType<System.Windows.Controls.Primitives.ButtonBase>()
            .First(b => b.Tag as string == "EndReorder").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(!window.IsReorderingTabs && orderTabs.Children.OfType<Button>().Any(b => b.Tag as string == "AddWorkspace"), "完了 ends reordering");
        Check(System.Windows.Application.Current.Resources[MenuItem.SeparatorStyleKey] is Style { Resources: var marks } && marks.Contains("ModernLauncherSeparator"),
            "menu separators use the clearer line");
        Check(window.FindName("SettingsButton") is null, "settings open from the … menu; the gear button is gone");

        // A tab's color as a dot instead of a tinted tab.
        var colorTabs = (StackPanel)window.FindName("TabHost");
        var firstColorTab = (Button)colorTabs.Children[0];
        firstColorTab.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header?.ToString() == "色").Items.OfType<MenuItem>()
            .First(m => m.Header?.ToString() == "緑").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        window.ApplySettings(window.CurrentSettings() with { TabColorStyle = "Dot" });
        window.UpdateLayout();
        Check(store.Load().TabColorStyle == "Dot" &&
            Descendants((Button)colorTabs.Children[0]).OfType<DockPanel>().Any(d => d.Tag as string == "TabColor"),
            "the settings can show a tab's color as a dot instead");
        Capture(window, output, "tab-color-dot");
        window.ApplySettings(window.CurrentSettings() with { TabColorStyle = "Fill" });

        // Trying a color before saving: shown at once, put back when the dialog is closed without saving.
        var before = (store.Load().Theme, store.Load().DarkTheme);
        window.PreviewTheme(Palette.Calm, false);
        Check(ThemeManager.Current.Window == Palette.For(Palette.Calm, false).Window && store.Load().Theme == before.Theme,
            "a color can be tried without saving it");
        window.PreviewTheme(before.Theme, before.DarkTheme);
        Check(ThemeManager.Current.Window == Palette.For(before.Theme, before.DarkTheme).Window, "closing without saving puts the old colors back");

        // Link menu: grouped, with no two lines in a row.
        window.UpdateLayout();
        var tile = Descendants((Grid)window.FindName("GroupHost")).OfType<Button>()
            .First(b => b.Tag is Guid && b.ContextMenu?.Items.OfType<MenuItem>().Any(m => m.Header as string == "編集…") == true);
        var linkMenu = tile.ContextMenu!;
        MainWindow.TidySeparators(linkMenu);
        var shown = linkMenu.Items.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible).ToList();
        Check(shown.First() is not Separator && shown.Last() is MenuItem { Header: "削除" } &&
            !shown.Zip(shown.Skip(1)).Any(p => p.First is Separator && p.Second is Separator),
            "the link menu is grouped without doubled or loose separators");
        var byPlace = WorkspaceSearch.FindRegistered(new LauncherState { Pages = { new LauncherPage { Groups = { new LauncherGroup { Items =
            { new LauncherItem { Name = "見積", Target = @"C:\案件A\見積.xlsx" } } } } } } }, "案件A");
        Check(byPlace.Single().Detail == @"場所「C:\案件A\見積.xlsx」", "a link found by its location says so");

        // Dragging a file in while a list is shown goes back to the desk, so it can be dropped there.
        historySearch.Text = "資料";
        window.LeaveListsForDrop();
        Check(historySearch.Text.Length == 0 && Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(), "a drag leaves the search results for the desk");
        window.ShowHistory(MainWindow.HistoryRecent);
        Check(((TextBlock)window.FindName("SearchHint")).Text == "最近使ったものを絞り込み", "the search box says it filters the history");
        window.LeaveListsForDrop();
        Check(window.HistoryKind is null && ((TextBlock)window.FindName("SearchHint")).Text.StartsWith("検索"), "a drag leaves the history list for the desk");

        // Per-link choice for a program that is already open, and starting another copy on purpose.
        window.EditItem(editId, dialog =>
        {
            Descendants(dialog).OfType<ComboBox>().First(b => (string?)b.Tag == "RunningMode").SelectedIndex = 2;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        saved = store.Load().Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).First(i => i.Id == editId);
        Check(saved.RunningMode == "New" && !window.SwitchesToRunning(saved) &&
            window.SwitchesToRunning(new LauncherItem { RunningMode = "Switch" }) && window.SwitchesToRunning(new LauncherItem()),
            "a link can always start anew or always switch, otherwise it follows the common setting");
        Check(ClickActions.LinkChoices.Any(c => c.Value == "OpenNew"), "もう1つ起動 can be put on a click");

        // What Windows knows about the file is at the bottom of the edit dialog (the right-click "情報" is gone).
        var originalTarget = saved.Target;
        window.EditItem(editId, dialog =>
        {
            Descendants(dialog).OfType<TextBox>().First(b => (string?)b.Tag == "Target").Text = downloaded;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        string? downloadSource = null;
        window.EditItem(editId, dialog =>
        {
            var until = DateTime.Now.AddSeconds(5);
            while (DateTime.Now < until && !Descendants(dialog).OfType<TextBox>().Any(b => (string?)b.Tag == "Infoダウンロード元"))
                dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            dialog.UpdateLayout();
            Capture(dialog, output, "item-edit-file-info");
            downloadSource = Descendants(dialog).OfType<TextBox>().FirstOrDefault(b => (string?)b.Tag == "Infoダウンロード元")?.Text;
            dialog.Close();
        });
        Check(downloadSource == "https://example.com/dl", "the edit dialog shows where a downloaded program came from");
        window.EditItem(editId, dialog =>
        {
            Descendants(dialog).OfType<TextBox>().First(b => (string?)b.Tag == "Target").Text = originalTarget;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        historySearch.Text = "";

        // Screen layouts: reading and placing real windows, then capture, mark, edit and arrange through the UI.
        Check(WindowPlacer.ProgramOf("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --single-argument %1") ==
                @"C:\Program Files\Google\Chrome\Application\chrome.exe" &&
            WindowPlacer.NewWindowArguments(@"C:\x\firefox.exe", "https://a.example/?q=1") == "-new-window \"https://a.example/?q=1\"" &&
            WindowPlacer.NewWindowArguments(@"C:\x\msedge.exe", "https://a.example") == "--new-window \"https://a.example\"",
            "the browser is asked for a new window, not a tab");
        var lost = WindowPlacer.OnScreen(new WindowPlacer.Bounds(-90000, -90000, 800, 600, false));
        Check(lost.X > -90000 && lost.Width <= 800, "a window saved on a monitor that is gone comes back on the main screen");
        // A plain top-level window (not a styled WPF Window), like another program's.
        var probe = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("layout probe")
        {
            Width = 300, Height = 200, PositionX = 50, PositionY = 50, WindowStyle = unchecked((int)(0x00CF0000 | 0x10000000))
        });
        var probeHandle = probe.Handle;
        var spot = new WindowPlacer.Bounds(140, 160, 520, 380, false);
        Check(WindowPlacer.Place(probeHandle, spot) && WindowPlacer.IsAt(probeHandle, spot) &&
            WindowPlacer.Read(probeHandle) is { X: 140, Y: 160, Width: 520, Height: 380, Maximized: false },
            "a window is moved and sized to the saved place");
        Check(WindowPlacer.Place(probeHandle, spot with { Maximized = true }) && WindowPlacer.Read(probeHandle) is { Maximized: true },
            "a window saved maximized is maximized again");
        probe.Dispose();

        var docs = new[] { new LauncherItem { Name = "見積", Target = @"C:\案件A\見積書.xlsx" }, new LauncherItem { Name = "資料", Target = @"C:\案件A" } };
        string? NoFile(string _) => null;
        var NoneOpened = Array.Empty<string>();
        Check(MainWindow.GuessTarget("x", @"C:\Windows\explorer.exe", @"C:\案件A", false, null, NoneOpened, docs, NoFile) == (@"C:\案件A", LayoutModes.Normal, true) &&
            MainWindow.GuessTarget("見積書.xlsx - Excel", @"C:\Office\EXCEL.EXE", null, false, null, NoneOpened, docs, NoFile) == (@"C:\案件A\見積書.xlsx", LayoutModes.Normal, true) &&
            MainWindow.GuessTarget("ニュース - Brave", @"C:\brave.exe", null, true, "https://news.example/today", NoneOpened, docs, NoFile) == ("https://news.example/today", LayoutModes.BrowserWindow, false) &&
            MainWindow.GuessTarget("ニュース - Brave", @"C:\brave.exe", null, true, null, NoneOpened, docs, NoFile) == ("", LayoutModes.BrowserWindow, false) &&
            MainWindow.GuessTarget("無題 - メモ帳", @"C:\Windows\notepad.exe", null, false, null, NoneOpened, docs, NoFile) == (@"C:\Windows\notepad.exe", LayoutModes.Normal, false),
            "a captured window is matched to a folder, a file of the workspace, a web page or its program");
        Check(MainWindow.GuessTarget("● 議事録.md - Visual Studio Code", @"C:\code.exe", null, false, null, NoneOpened, docs,
                name => name == "議事録.md" ? @"D:\会議\議事録.md" : null) == (@"D:\会議\議事録.md", LayoutModes.Normal, false),
            "a file named in the title is looked up on disk when it is not a link");
        Check(MainWindow.GuessTarget("memo.txt - メモ帳", @"C:\notepad.exe", null, false, null, new[] { @"E:\どこか\memo.txt" }, docs, NoFile) ==
                (@"E:\どこか\memo.txt", LayoutModes.Normal, false) &&
            ProcessFiles.MatchTitle("報告 - ペイント", new[] { @"C:\a\報告.png" }) == @"C:\a\報告.png" &&
            ProcessFiles.Arguments("\"C:\\Program Files\\x.exe\" /p \"C:\\a b\\c.txt\"").SequenceEqual(new[] { @"C:\Program Files\x.exe", "/p", @"C:\a b\c.txt" }),
            "the file a program was started with gives the exact place");
        var startedFile = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "起動時のファイル.txt");
        File.WriteAllText(startedFile, "x");
        using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c pause \"{startedFile}\"")
               { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!)
        {
            Thread.Sleep(300);
            var opened = ProcessFiles.Opened((uint)child.Id);
            child.Kill();
            Check(opened.SequenceEqual(new[] { startedFile }), "another program's start-up file is read without administrator rights");
        }
        Check(WindowContent.FileNamesInTitle("● 議事録.md - Visual Studio Code").SequenceEqual(new[] { "議事録.md" }) &&
            WindowContent.FileNamesInTitle("見積書.xlsx - Excel").SequenceEqual(new[] { "見積書.xlsx" }) &&
            WindowContent.FileNamesInTitle("Claude").Count == 0, "file names are picked out of window titles");
        Check(WindowContent.NormalizeAddress("example.com/news?id=1") == "https://example.com/news?id=1" &&
            WindowContent.NormalizeAddress("brave://settings") == "brave://settings" &&
            WindowContent.NormalizeAddress("天気 東京") is null && WindowContent.NormalizeAddress("") is null,
            "an address bar's text becomes a full address; a search being typed does not");
        var findRoot = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "探す");
        Directory.CreateDirectory(Path.Combine(findRoot, "古い"));
        Directory.CreateDirectory(Path.Combine(findRoot, "新しい"));
        File.WriteAllText(Path.Combine(findRoot, "古い", "報告.docx"), "x");
        File.SetLastWriteTime(Path.Combine(findRoot, "古い", "報告.docx"), DateTime.Now.AddDays(-3));
        File.WriteAllText(Path.Combine(findRoot, "新しい", "報告.docx"), "x");
        Check(WindowContent.FindFile("報告.docx", new[] { Path.Combine(findRoot, "ない"), findRoot }) == Path.Combine(findRoot, "新しい", "報告.docx") &&
            WindowContent.FindFile("無い.docx", new[] { findRoot }) is null, "the newest file of that name is found under the folders");

        var layoutPage = store.Load().ActivePageId;
        var candidates = new List<LayoutCandidate>
        {
            new(new IntPtr(11), "案件A", "エクスプローラー", @"C:\案件A", LayoutModes.Normal, new WindowPlacer.Bounds(0, 0, 900, 700, false), true),
            new(new IntPtr(12), "ニュース - Google Chrome", "Google Chrome", "", LayoutModes.BrowserWindow, new WindowPlacer.Bounds(900, 0, 1000, 1040, false), false),
            new(new IntPtr(13), "無題 - メモ帳", "メモ帳", @"C:\Windows\notepad.exe", LayoutModes.Normal, new WindowPlacer.Bounds(10, 10, 500, 400, false), false)
        };
        window.LayoutCandidatesForTest = () => candidates;
        window.LayoutCaptureForTest = dialog =>
        {
            Capture(dialog, output, "layout-capture");
            var boxes = Descendants(dialog).OfType<CheckBox>().Where(b => b.Tag as string == "Capture").ToList();
            Check(boxes.Count == 3 && boxes[0].IsChecked == true && boxes[1].IsChecked == false, "windows of this workspace are ticked already");
            boxes[1].IsChecked = true;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "取り込む").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        window.CaptureLayout(layoutPage);
        var layout = store.Load().Pages.First(p => p.Id == layoutPage).Layout;
        Check(layout.Count == 2 && layout[0] is { Target: @"C:\案件A", Width: 900 } && layout[1] is { Target: "", OpenMode: LayoutModes.BrowserWindow, X: 900 },
            "capturing keeps the ticked windows with their places");
        window.UpdateLayout();
        var layoutTab = Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().First(b => b.Tag is Guid id && id == layoutPage);
        Check(Descendants(layoutTab).OfType<TextBlock>().Any(t => t.Tag as string == "TabLayoutMark") &&
            layoutTab.ToolTip?.ToString()?.Contains("画面配置あり（窓 2 個）") == true &&
            layoutTab.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header as string).Contains("今の画面配置を記憶する…") &&
            layoutTab.ContextMenu.Items.OfType<MenuItem>().First(m => m.Header as string == "便利な機能").Items.OfType<MenuItem>()
                .Any(m => m.Header as string == "画面を並べるコマンドをコピー") &&
            !layoutTab.ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header as string is "ワークスペースを追加…" or "画面を並べる"),
            "a tab with a screen layout is marked; its menu remembers the screen and offers a command that arranges it");

        // The arranging link opens the workspace and asks before starting anything.
        var arrangeLink = DeskLink.Build(store.Load().Pages.First(p => p.Id == layoutPage), null, arrange: true);
        Check(DeskLink.TryParse(arrangeLink, out var arrangeRequest) && arrangeRequest.Arrange &&
            DeskLink.TryParse(DeskLink.Build(store.Load().Pages.First(p => p.Id == layoutPage)), out var plainRequest) && !plainRequest.Arrange,
            "a link can ask to arrange the screen; ordinary links only open");
        var asked = 0;
        window.ConfirmArrangeForTest = () => { asked++; return false; };
        window.LayoutRunForTest = windows => windows.Select(w => new LayoutRunner.Outcome(w, true, "開いて並べました")).ToList();
        window.OpenFromLink(arrangeLink);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Check(asked == 1 && !window.StatusMessage.Contains("個の窓を並べました"), "declining the question arranges nothing");
        window.ConfirmArrangeForTest = () => true;
        window.OpenFromLink(arrangeLink);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Check(window.StatusMessage.Contains("2 個の窓を並べました"), "after a yes, the link arranges the workspace's windows");
        window.ConfirmArrangeForTest = null;
        window.LayoutRunForTest = null;
        Check(Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().Where(b => b.Tag is Guid id && id != layoutPage)
            .All(b => !Descendants(b).OfType<TextBlock>().Any(t => t.Tag as string == "TabLayoutMark")), "other tabs carry no mark");
        var band = Descendants((Grid)window.FindName("GroupHost")).OfType<Border>().FirstOrDefault(b => b.Tag as string == "LayoutBand");
        Check(band is not null && Descendants(band).OfType<Button>().Count(b => b.Tag is Guid) == 2 &&
            Descendants(band).OfType<Button>().Any(b => b.Tag as string == "LayoutArrange") &&
            Descendants(band).OfType<Button>().Any(b => b.Tag as string == "LayoutCapture") &&
            Descendants(band).OfType<TextBlock>().Any(t => t.Text == "案件A") &&
            Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(),
            "the arranged windows have their own band above the desk, apart from the links");
        Capture(window, output, "layout-tab-mark");
        candidates[0] = candidates[0] with { Bounds = new WindowPlacer.Bounds(20, 30, 800, 600, true) };
        window.LayoutCaptureForTest = dialog => Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "取り込む").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.CaptureLayout(layoutPage);
        layout = store.Load().Pages.First(p => p.Id == layoutPage).Layout;
        Check(layout.Count == 2 && layout[0] is { X: 20, Y: 30, Maximized: true }, "capturing the same folder again only updates its place");

        window.LayoutRunForTest = windows => windows.Select(w => new LayoutRunner.Outcome(w, w.Target.Length > 0,
            w.Target.Length > 0 ? "開いて並べました" : "URLが入っていません")).ToList();
        string? tried = null;
        window.LayoutEditForTest = dialog =>
        {
            Capture(dialog, output, "layout-edit");
            var cards = Descendants(dialog).OfType<Border>().Where(b => b.Tag as string == "LayoutRow").ToList();
            TextBox Field(Border card, string tag) => Descendants(card).OfType<TextBox>().First(t => t.Tag as string == tag);
            void Press(DependencyObject scope, string tag) => Descendants(scope).OfType<Button>().First(b => b.Tag as string == tag).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field(cards[1], "Target").Text = "https://example.com/news";
            Field(cards[1], "Width").Text = "abc";
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.IsVisible && Descendants(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("整数")), "a wrong number is pointed out instead of saved");
            Field(cards[1], "Width").Text = "1200";
            Press(cards[1], "TryRow");
            tried = Descendants(cards[1]).OfType<TextBlock>().First(t => t.Tag as string == "Status").Text;
            Descendants(cards[0]).OfType<CheckBox>().First(c => c.Tag as string == "Enabled").IsChecked = false;
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        window.EditLayout(layoutPage);
        layout = store.Load().Pages.First(p => p.Id == layoutPage).Layout;
        Check(tried == "開いて並べました", "a row can be tried from the editor");
        Check(layout.Count == 2 && !layout[0].Enabled && layout[1] is { Target: "https://example.com/news", Width: 1200, OpenMode: LayoutModes.BrowserWindow },
            "the editor saves each window's address, size and whether it is used");
        window.ArrangeLayout(layoutPage);
        Check(window.StatusMessage.Contains("1 個の窓を並べました"), "arranging reports how many windows were placed");
        window.UpdateLayout();
        var bandHost = Descendants((Grid)window.FindName("GroupHost")).OfType<Border>().First(b => b.Tag as string == "LayoutBand");
        var bandTile = Descendants(bandHost).OfType<Button>().First(t => t.Tag is Guid id && id == layout[0].Id);
        Check(bandTile.Opacity < 1, "a window that is not used is shown faded on the band");
        bandTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.StatusMessage.Contains("1 個の窓を並べました"), "clicking a window on the band arranges just that one, even when it is not used");

        // A new workspace from the windows open now: made, then the capture list opens for it.
        window.WorkspacePromptForTest = () => ("作業画面", TextPromptDialog.FromScreen);
        window.LayoutCaptureForTest = dialog => Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "取り込む").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var pagesBefore = store.Load().Pages.Count;
        Descendants((StackPanel)window.FindName("TabHost")).OfType<Button>().First(b => b.Tag as string == "AddWorkspace").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var screenPage = store.Load().Pages.Last();
        Check(store.Load().Pages.Count == pagesBefore + 1 && screenPage.Name == "作業画面" && screenPage.Layout.Count == 1 &&
            screenPage.Groups.Single().Items.Count == 0, "a workspace can be made from the windows open now");
        window.WorkspacePromptForTest = null;
        window.Undo();
        window.Undo();
        Check(store.Load().Pages.Count == pagesBefore && store.Load().ActivePageId == layoutPage, "making a workspace from the screen can be undone");

        // A desk link moved into the layout: opened by "並べる", placed once its position is remembered.
        var moving = store.Load().Pages.First(p => p.Id == layoutPage).Groups.First(g => g.IsDeskRoot).Items.First();
        window.UpdateLayout();
        var movingTile = Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First().Children.OfType<Button>().First(b => b.Tag is Guid id && id == moving.Id);
        movingTile.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "画面配置へ移動").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var movedPage = store.Load().Pages.First(p => p.Id == layoutPage);
        var movedRow = movedPage.Layout.Last();
        Check(!movedPage.Groups.SelectMany(g => g.Items).Any(i => i.Id == moving.Id) && movedRow.Target == moving.Target &&
            movedRow.Name == moving.Name && !movedRow.HasPosition, "a link can be moved from the desk into the screen layout");
        window.UpdateLayout();
        Check(Descendants((Grid)window.FindName("GroupHost")).OfType<TextBlock>().Any(t => t.Tag as string == "NoPosition"),
            "a window without a remembered place says so on the band");
        window.LayoutLocateForTest = windows => windows.Where(w => w.Id == movedRow.Id)
            .ToDictionary(w => w.Id, _ => new WindowPlacer.Bounds(300, 200, 640, 480, false));
        window.UpdateLayout();
        Descendants((Grid)window.FindName("GroupHost")).OfType<Button>().First(b => b.Tag as string == "LayoutRemember").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        movedRow = store.Load().Pages.First(p => p.Id == layoutPage).Layout.First(w => w.Id == movedRow.Id);
        Check(movedRow is { HasPosition: true, X: 300, Y: 200, Width: 640, Height: 480 } && window.StatusMessage.Contains("1 個の窓の位置を記憶しました"),
            "位置を記憶 keeps where the open windows are now");
        window.LayoutLocateForTest = null;
        window.UpdateLayout();
        var band2 = Descendants((Grid)window.FindName("GroupHost")).OfType<Border>().First(b => b.Tag as string == "LayoutBand");
        Descendants(band2).OfType<Button>().First(t => t.Tag is Guid id && id == movedRow.Id)
            .ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "デスクへ戻す").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var backPage = store.Load().Pages.First(p => p.Id == layoutPage);
        Check(backPage.Layout.All(w => w.Id != movedRow.Id) && backPage.Groups.First(g => g.IsDeskRoot).Items.Any(i => i.Target == moving.Target),
            "a layout window can go back to the desk as a link");
        window.LayoutEditForTest = dialog =>
        {
            foreach (var remove in Descendants(dialog).OfType<Button>().Where(b => b.Tag as string == "RemoveRow").ToList())
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        window.EditLayout(layoutPage);
        window.UpdateLayout();
        Check(store.Load().Pages.First(p => p.Id == layoutPage).Layout.Count == 0 &&
            !Descendants((StackPanel)window.FindName("TabHost")).OfType<TextBlock>().Any(t => t.Tag as string == "TabLayoutMark"),
            "emptying the layout removes the tab's mark");
        window.LayoutCandidatesForTest = null; window.LayoutCaptureForTest = null; window.LayoutEditForTest = null; window.LayoutRunForTest = null;

        var real =(Recent: WindowsHistory.RecentItems().Count, Programs: WindowsHistory.StartedPrograms().Count, Downloads: WindowsHistory.Downloads().Count);
        Console.WriteLine($"INFO this PC's history: recent {real.Recent}, programs {real.Programs}, downloads {real.Downloads}");
        Console.WriteLine($"INFO this PC's windows: explorer folders {WindowPlacer.ExplorerFolders().Count}, default browser {Path.GetFileName(WindowPlacer.DefaultBrowser() ?? "(none)")}");
        var browsers = WindowSwitcher.List().Where(w => WindowPlacer.IsBrowser(w.ProgramPath)).ToList();
        Console.WriteLine($"INFO browser windows {browsers.Count}, addresses read {browsers.Count(w => WindowContent.BrowserAddress(w.Handle) is not null)}, " +
            $"program paths known {browsers.Count(w => w.ProgramPath is not null)}");

        // Tab placement.
        foreach (var (placement, dock, orientation) in new[] { ("Left", Dock.Left, Orientation.Vertical),
                     ("Bottom", Dock.Bottom, Orientation.Horizontal), ("Right", Dock.Right, Orientation.Vertical) })
        {
            window.ApplySettings(window.CurrentSettings() with { TabPlacement = placement });
            window.UpdateLayout();
            Check(store.Load().TabPlacement == placement && DockPanel.GetDock(tabStrip) == dock && tabHost.Orientation == orientation &&
                Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(),
                "tabs can be placed " + placement.ToLowerInvariant() + " and the desk still shows");
            Capture(window, output, "tabs-" + placement.ToLowerInvariant());
        }
        window.ApplySettings(window.CurrentSettings() with { TabPlacement = "Top" });

        // Wheel at the last tab: wraps by default, stops when wrapping is off.
        void Wheel(int delta)
        {
            var args = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, delta)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            ((Border)window.FindName("Viewport")).RaiseEvent(args);
        }
        var tabs = TabIds();
        ((Button)tabHost.Children[^2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wheel(-120);
        Check(store.Load().ActivePageId == tabs[0], "the wheel goes from the last tab back to the first by default");
        window.ApplySettings(window.CurrentSettings() with { WrapTabs = false });
        ((Button)tabHost.Children[^2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wheel(-120);
        Check(store.Load().ActivePageId == tabs[^1], "with wrapping off the wheel stops at the last tab");
        window.ApplySettings(window.CurrentSettings() with { WrapTabs = true });
        ((Button)tabHost.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // Archive hides a workspace without touching what is inside, and it can come back.
        var archivedId = tabs[^1];
        var insideBefore = JsonSerializer.Serialize(store.Load().Pages.First(p => p.Id == archivedId).Groups);
        window.ArchivePage(archivedId);
        Check(store.Load().Pages.First(p => p.Id == archivedId).Archived && !TabIds().Contains(archivedId) &&
            JsonSerializer.Serialize(store.Load().Pages.First(p => p.Id == archivedId).Groups) == insideBefore,
            "archiving hides the tab and keeps its desk unchanged");
        var archiveMenu = ((Button)window.FindName("DeskOptionsButton")).ContextMenu.Items.OfType<MenuItem>()
            .First(m => m.Tag as string == "ArchiveMenu");
        Check(archiveMenu.IsEnabled && archiveMenu.Items.Count == 1, "archived workspaces are listed in the desk menu");
        var onlyVisible = TabIds().Single();
        window.ArchivePage(onlyVisible);
        Check(!store.Load().Pages.First(p => p.Id == onlyVisible).Archived, "the last visible tab cannot be archived");
        window.RestorePage(archivedId);
        Check(!store.Load().Pages.First(p => p.Id == archivedId).Archived && store.Load().ActivePageId == archivedId,
            "an archived workspace can be restored and opens");
        ((Button)tabHost.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // Notes.
        window.ToggleNotes();
        var pageId = store.Load().ActivePageId;
        window.AddNote(pageId, "見積の差分を確認する");
        window.AddNote(pageId, "議事録を共有する");
        window.UpdateLayout();
        var panel = Descendants((Grid)window.FindName("GroupHost")).OfType<Border>().FirstOrDefault(b => b.Tag as string == "NotesPanel");
        Check(store.Load().NotesOpen && store.Load().Pages.First(p => p.Id == pageId).Notes.Count == 2 && panel is not null &&
            Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().Any(),
            "notes open beside the desk and keep what was written");
        Descendants(panel!).OfType<Button>().First(b => b.ToolTip?.ToString() == "完了にする").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(store.Load().Pages.First(p => p.Id == pageId).Notes.Count(n => n.Done) == 1, "a note can be checked off");
        Capture(window, output, "notes");
        window.Undo();
        Check(store.Load().Pages.First(p => p.Id == pageId).Notes.All(n => !n.Done), "checking a note can be undone");
        window.ToggleNotes();
        Check(!store.Load().NotesOpen && store.Load().Pages.First(p => p.Id == pageId).Notes.Count == 2, "closing notes keeps them");

        // Folder links: older data that chose "show in place" keeps that choice; a broken filer path is reported.
        var legacy = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "legacy-browse.json");
        var legacyState = ModernLauncher.Tests.Fixtures.Sample();
        legacyState.SchemaVersion = DeskLayout.CurrentSchema;
        DeskLayout.EnsureRoots(legacyState);
        File.WriteAllText(legacy, "{\"BrowseFolders\":true," + JsonSerializer.Serialize(legacyState)[1..]);
        var migrated = new StateStore(legacy).Load();
        Check(migrated.FolderOpenMode == ModernLauncher.Models.FolderModes.Browse && migrated.TabPlacement == "Top" && migrated.WrapTabs,
            "older settings keep their folder choice and get defaults for new ones");
        try
        {
            LauncherService.OpenWithFiler(Path.Combine(Path.GetDirectoryName(store.FilePath)!, "no-filer.exe"), "\"%1\"", @"C:\");
            throw new Exception("a missing filer was started");
        }
        catch (FileNotFoundException) { Check(true, "a missing filer is reported instead of failing silently"); }

        // Several entries: pick, drop together keeping their arrangement, move to another tab, undo.
        string Pages() => JsonSerializer.Serialize(store.Load().Pages);
        Canvas Desk() => Descendants((Grid)window.FindName("GroupHost")).OfType<Canvas>().First();
        var root = store.Load().Pages.First(p => p.Id == store.Load().ActivePageId).Groups.First(g => g.IsDeskRoot);
        var picked = root.Items.OrderBy(i => i.Row).ThenBy(i => i.Column).Take(2).ToList();
        window.ToggleSelection(picked[0].Id);
        window.ToggleSelection(picked[1].Id);
        window.UpdateLayout();
        Check(window.Selection.Count == 2 && Desk().Children.OfType<Button>().Count(b =>
                System.Windows.Automation.AutomationProperties.GetItemStatus(b) == "選択中") == 2,
            "picked tiles are marked as selected");
        Capture(window, output, "selection");
        var beforeMove = Pages();
        var offset = (picked[1].Column!.Value - picked[0].Column!.Value, picked[1].Row!.Value - picked[0].Row!.Value);
        var data = new System.Windows.DataObject("ModernLauncher.InternalItemId", picked[0].Id.ToString());
        data.SetData("ModernLauncher.MultipleIds", $"i:{picked[0].Id},i:{picked[1].Id}");
        var farCell = new System.Windows.Point(91 * 2 + 10, 78 * 5 + 10);
        Desk().RaiseEvent(DragArgs(data, Desk(), farCell, System.Windows.DragDrop.DropEvent));
        var afterDrop = store.Load().Pages.First(p => p.Id == store.Load().ActivePageId).Groups.First(g => g.IsDeskRoot);
        var a = afterDrop.Items.First(i => i.Id == picked[0].Id);
        var b = afterDrop.Items.First(i => i.Id == picked[1].Id);
        var cellsAfter = DeskGrid.Entries(store.Load().Pages.First(p => p.Id == store.Load().ActivePageId), afterDrop).Select(e => e.Cell).ToList();
        Check(a.Column == 2 && a.Row == 5 && (b.Column - a.Column, b.Row - a.Row) == offset &&
            cellsAfter.Distinct().Count() == cellsAfter.Count && window.Selection.Count == 0,
            "dropping a selection moves all of it, keeps the arrangement and never overlaps");
        window.Undo();
        Check(Pages() == beforeMove, "moving several entries is undone in one step");
        var otherTab = (Button)tabHost.Children[1];
        var toTab = new System.Windows.DataObject("ModernLauncher.InternalItemId", picked[0].Id.ToString());
        toTab.SetData("ModernLauncher.MultipleIds", $"i:{picked[0].Id},i:{picked[1].Id}");
        otherTab.RaiseEvent(DragArgs(toTab, otherTab, new System.Windows.Point(5, 5), System.Windows.DragDrop.DropEvent));
        var otherRoot = store.Load().Pages.First(p => p.Id == (Guid)otherTab.Tag).Groups.First(g => g.IsDeskRoot);
        Check(otherRoot.Items.Count(i => i.Id == picked[0].Id || i.Id == picked[1].Id) == 2, "a selection dropped on a tab moves there");
        window.Undo();
        ((Button)tabHost.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Pages() == beforeMove, "moving a selection to another tab can be undone");
        window.SelectAll();
        Check(window.Selection.Count == DeskGrid.Entries(store.Load().Pages[0], store.Load().Pages[0].Groups.First(g => g.IsDeskRoot)).Count,
            "Ctrl+A picks everything on the desk");
        Check(window.ClearSelection() && window.Selection.Count == 0, "the selection can be cleared");

        VerifyPortableData(Path.GetDirectoryName(store.FilePath)!);
    }

    private static void VerifyPortableData(string folder)
    {
        Check(StateStore.DefaultFilePath() == Path.Combine(StateStore.DataFolder, "launcher.json") &&
            Path.GetDirectoryName(StateStore.DataFolder) == Path.GetDirectoryName(Environment.ProcessPath),
            "data is always kept in the data folder next to the exe");
        static StateStore StoreAt(string root) => new(Path.Combine(root, "data", "launcher.json"));
        var oldRoot = Path.Combine(folder, "original");
        var currentRoot = Path.Combine(folder, "作業 1");
        var nextRoot = Path.Combine(folder, "作業 2");
        var original = StoreAt(oldRoot);
        original.PrepareDataFolder();
        Check(Directory.Exists(Path.Combine(oldRoot, "data")) && !File.Exists(original.FilePath),
            "a new data folder starts empty");

        // Write a v0.5.0 file directly, before the portable writer has ever touched it.
        var asset = new ManagedAssetStore(original.FilePath).Create("images", "sample.png", s => s.WriteByte(42));
        var state = LauncherState.CreateDefault();
        DeskLayout.EnsureRoots(state);
        var desk = state.Pages.Single().Groups.Single(g => g.IsDeskRoot);
        desk.Items.Add(new LauncherItem { Name = "画像", Target = asset.FullPath, ManagedAssetPath = asset.RelativePath });
        File.WriteAllText(original.FilePath, JsonSerializer.Serialize(state));
        Directory.Move(oldRoot, currentRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(asset.FullPath)!);
        File.WriteAllText(asset.FullPath, "original");
        var relocated = Path.Combine(currentRoot, "data", "Library", asset.RelativePath);
        File.Move(relocated, relocated + ".hold");
        var missing = StoreAt(currentRoot).Load().Pages.Single().Groups.Single(g => g.IsDeskRoot).Items.Single();
        Check(missing.Target == relocated && !File.Exists(missing.Target), "a missing asset never opens the old copy");
        File.Move(relocated + ".hold", relocated);
        var current = StoreAt(currentRoot);
        current.PrepareDataFolder();
        var loaded = current.Load();
        var items = loaded.Pages.Single().Groups.Single(g => g.IsDeskRoot).Items;
        var managed = items.Single();
        Check(managed.Target == Path.Combine(currentRoot, "data", "Library", asset.RelativePath) &&
            File.ReadAllBytes(managed.Target).Single() == 42, "legacy vault links follow the moved data folder");

        var work = Directory.CreateDirectory(Path.Combine(currentRoot, "資料")).FullName;
        var document = Path.Combine(work, "一覧.txt");
        var tool = Path.Combine(currentRoot, "tool.exe");
        var external = Path.Combine(currentRoot + "-outside", "一覧.txt");
        File.WriteAllText(document, "test");
        File.WriteAllText(tool, "");
        loaded.FilerPath = tool;
        loaded.Pages.Single().Layout.Add(new LayoutWindow { Target = document });
        items.Add(new LauncherItem { Name = "一覧", Target = document, OpenWith = tool, WorkingFolder = work });
        items.Add(new LauncherItem { Name = "外部", Target = external });
        items.Add(new LauncherItem { Name = "Web", Target = "https://example.com/" });
        current.Save(loaded);
        Check(items[1].Target == document && loaded.FilerPath == tool, "saving keeps runtime paths usable");
        Directory.Move(currentRoot, nextRoot);
        var moved = StoreAt(nextRoot).Load();
        var page = moved.Pages.Single();
        var links = page.Groups.Single(g => g.IsDeskRoot).Items;
        var local = links.Single(i => i.Name == "一覧");
        Check(local.Target == Path.Combine(nextRoot, "資料", "一覧.txt") && page.Layout.Single().Target == local.Target &&
            local.OpenWith == Path.Combine(nextRoot, "tool.exe") && moved.FilerPath == local.OpenWith &&
            local.WorkingFolder == Path.Combine(nextRoot, "資料"), "local files, layout and program options move with the launcher");
        Check(links.Single(i => i.Name == "外部").Target == external && links.Single(i => i.Name == "Web").Target == "https://example.com/",
            "a sibling sharing the folder-name prefix and a web link stay unchanged");
        Check(links.Single(i => i.Name == "画像").Target == Path.Combine(nextRoot, "data", "Library", asset.RelativePath),
            "vault links survive a second move after saving");
    }

    private static void VerifyConfirmDialog(MainWindow window, string output)
    {
        // The dialog is modal: act on it from inside its own message loop.
        MessageBoxResult Answer(Action<Window> act)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = System.Windows.Application.Current.Windows.OfType<Window>().Last(w => w.Title == "まとめて開く");
                act(dialog);
            }));
            return ConfirmDialog.Show(window, "まとめて開く",
                "「メイン」の 3 件を開きます。\nアプリ・スクリプトが 1 件含まれています。\n\n・ツール.exe\n\nアプリも開きますか？",
                new ConfirmDialog.Choice("キャンセル", MessageBoxResult.Cancel),
                new ConfirmDialog.Choice("アプリも開く", MessageBoxResult.Yes),
                new ConfirmDialog.Choice("アプリ以外だけ開く", MessageBoxResult.No, Primary: true));
        }
        var chosen = Answer(dialog =>
        {
            Capture(dialog, output, "confirm-dialog-light");
            Descendants(dialog).OfType<Button>().First(b => b.Content?.ToString() == "アプリ以外だけ開く")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(chosen == MessageBoxResult.No, "themed confirm dialog returns the chosen button");
        var closed = Answer(dialog => dialog.Close());
        Check(closed == MessageBoxResult.Cancel, "closing the confirm dialog cancels");
        var labels = new List<string>();
        Answer(dialog =>
        {
            labels.AddRange(Descendants(dialog).OfType<Button>().Select(b => b.Content?.ToString() ?? ""));
            dialog.Close();
        });
        Check(labels.Contains("アプリも開く") && labels.Contains("アプリ以外だけ開く") && !labels.Contains("はい"),
            "confirm buttons say what they do");
    }

    // WPF's synthetic DragEventArgs constructor is internal; native OLE input is tested separately on a real device.
    private static DragEventArgs DragArgs(System.Windows.DataObject data, DependencyObject target, System.Windows.Point point, RoutedEvent route)
    {
        var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            new object[] { data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, point }, null)!;
        args.RoutedEvent = route;
        return args;
    }

    private static DragEventArgs DragArgs(Guid id, DependencyObject target, System.Windows.Point point, RoutedEvent route)
    {
        var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            new object[] { new System.Windows.DataObject("ModernLauncher.InternalItemId", id.ToString()),
                DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, point }, null)!;
        args.RoutedEvent = route;
        return args;
    }

    /// <summary>Local timing of a real arrangement: three Explorer windows opened and placed, then moved and placed again.</summary>
    private static void MeasureRealLayout(string folder)
    {
        var rows = Enumerable.Range(1, 3).Select(i =>
        {
            var path = Directory.CreateDirectory(Path.Combine(folder, "配置" + i)).FullName;
            return new LayoutWindow { Target = path, X = 80 + (i - 1) * 560, Y = 120, Width = 540, Height = 420 };
        }).ToList();
        void Report(string label, List<LayoutRunner.Outcome> outcomes, System.Diagnostics.Stopwatch watch) =>
            Console.WriteLine($"INFO {label}: {watch.Elapsed.TotalSeconds:F1}s, placed {outcomes.Count(o => o.Placed)}/{outcomes.Count}" +
                string.Concat(outcomes.Where(o => !o.Placed).Select(o => " | " + o.Message)));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Report("open and place 3 Explorer windows", LayoutRunner.Run(rows), watch);
        var handles = WindowPlacer.ExplorerFolders().Where(f => rows.Any(r => string.Equals(r.Target, f.Value, StringComparison.OrdinalIgnoreCase))).Select(f => f.Key).ToList();
        foreach (var handle in handles) WindowPlacer.Place(handle, new WindowPlacer.Bounds(300, 300, 400, 300, false));
        watch.Restart();
        Report("place 3 open windows again", LayoutRunner.Run(rows), watch);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic window in shell.Windows())
        {
            try { if (rows.Any(r => string.Equals(r.Target, (string)window.Document.Folder.Self.Path, StringComparison.OrdinalIgnoreCase))) window.Quit(); }
            catch (Exception) { }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject obj)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            var child = VisualTreeHelper.GetChild(obj, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Capture(Window window, string output, string name)
        => CaptureElement(window, output, name);

    private static void CaptureElement(FrameworkElement window, string output, string name)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        settle.Tick += (_, _) => { settle.Stop(); frame.Continue = false; };
        settle.Start(); Dispatcher.PushFrame(frame);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(file);
    }
}
