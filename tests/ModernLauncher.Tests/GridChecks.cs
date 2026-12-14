using System.IO;
using System.Text.Json;
using ModernLauncher.Models;
using ModernLauncher.Services;

namespace ModernLauncher.Tests;

/// <summary>Snap-to-cell placement, density, scaling and the v3 → v4 migration.</summary>
internal static class GridChecks
{
    public static void Run(string folder, Action<bool, string> check)
    {
        var occupied = new HashSet<Cell> { new(0, 0), new(1, 0), new(0, 1) };
        check(DeskGrid.NearestFree(occupied, new Cell(3, 3), 6) == new Cell(3, 3), "a free cell is used as is");
        check(DeskGrid.NearestFree(occupied, new Cell(0, 0), 6) == new Cell(1, 1), "a taken cell goes to the nearest free cell");
        check(DeskGrid.NearestFree(new HashSet<Cell> { new(5, 0) }, new Cell(5, 0), 6) == new Cell(4, 0),
            "nearest free cell stays inside the shown columns");
        check(DeskGrid.FirstFree(occupied, 2) == new Cell(1, 1), "automatic placement uses reading order");
        check(DeskGrid.Covered(new Cell(2, 1), 2).SequenceEqual(new[] { new Cell(2, 1), new Cell(3, 1), new Cell(2, 2), new Cell(3, 2) }),
            "an enlarged tile covers span x span cells");
        check(DeskGrid.NearestFree(occupied, new Cell(0, 0), 6, 2) == new Cell(1, 1) ||
              DeskGrid.NearestFree(occupied, new Cell(0, 0), 6, 2) == new Cell(2, 0),
            "an enlarged tile goes to the nearest place where all its cells are free");
        check(DeskGrid.NearestFree(new HashSet<Cell>(), new Cell(5, 0), 6, 2) == new Cell(4, 0),
            "an enlarged tile stays inside the shown columns");
        check(DeskGrid.FirstFree(new HashSet<Cell> { new(1, 0) }, 4, 2) == new Cell(2, 0), "automatic placement keeps room for an enlarged tile");
        check(DeskGrid.ClampSpan(null) == 1 && DeskGrid.ClampSpan(2) == 2 && DeskGrid.ClampSpan(3) == 3 &&
              DeskGrid.ClampSpan(4) == 1 && DeskGrid.ClampSpan(0) == 1, "only 2 and 3 enlarge a tile");
        var spanState = ModernLauncher.Tests.Fixtures.Sample();
        DeskLayout.EnsureRoots(spanState);
        var spanPage = spanState.Pages[0];
        var spanRoot = spanPage.Groups.First(g => g.IsDeskRoot);
        spanRoot.Items.Clear();
        spanPage.Groups.RemoveAll(g => !g.IsDeskRoot);
        var big = new LauncherItem { Name = "big", Target = "https://example.com/big", Span = 2, Column = 0, Row = 0 };
        var under = new LauncherItem { Name = "under", Target = "https://example.com/under", Column = 1, Row = 1 };
        spanRoot.Items.Add(big);
        spanRoot.Items.Add(under);
        DeskGrid.AssignCells(spanPage, spanRoot, 4);
        check(big.Column == 0 && big.Row == 0 && !(under.Column == 1 && under.Row == 1) &&
              DeskGrid.Occupied(DeskGrid.Entries(spanPage, spanRoot)).Count == 5,
            "a tile under an enlarged one is moved to a free cell");
        check(DeskGrid.Extent(DeskGrid.Entries(spanPage, spanRoot)).Columns >= 2 &&
              DeskGrid.Extent(new[] { new DeskEntry { Item = big } }) == (2, 2), "the used area includes enlarged tiles");
        for (var i = 0; i < 3; i++) spanRoot.Items.Add(new LauncherItem { Name = "s" + i, Target = "https://example.com/s" + i });
        DeskGrid.Compact(spanPage, spanRoot, 3);
        var spanEntries = DeskGrid.Entries(spanPage, spanRoot);
        check(big.Column == 0 && big.Row == 0 &&
              DeskGrid.Occupied(spanEntries).Count == spanEntries.Sum(e => e.Span * e.Span),
            "compact keeps enlarged tiles without overlaps");

        var state = ModernLauncher.Tests.Fixtures.Sample();
        DeskLayout.EnsureRoots(state);
        var page = state.Pages[0];
        var root = page.Groups.First(g => g.IsDeskRoot);
        for (var i = 0; i < 5; i++) root.Items.Add(new LauncherItem { Name = "item" + i, Target = "https://example.com/" + i });
        DeskLayout.EnsureRoots(state);
        var cells = DeskGrid.Entries(page, root).Select(e => e.Cell).ToList();
        check(cells.All(c => c.HasValue) && cells.Distinct().Count() == cells.Count, "every entry has its own cell");
        root.Items[0].Column = 4; root.Items[0].Row = 3;
        root.Items[1].Column = 4; root.Items[1].Row = 3;
        DeskLayout.EnsureRoots(state);
        cells = DeskGrid.Entries(page, root).Select(e => e.Cell).ToList();
        check(cells.Distinct().Count() == cells.Count && root.Items.Count(i => i.Column == 4 && i.Row == 3) == 1,
            "duplicate cells in saved data are separated");
        DeskGrid.Compact(page, root, 3);
        var compacted = DeskGrid.Entries(page, root).Select(e => e.Cell!.Value)
            .OrderBy(c => c.Row).ThenBy(c => c.Column).ToList();
        check(compacted.Select((c, i) => c == new Cell(i % 3, i / 3)).All(x => x), "compact fills from the upper left without gaps");
        root.Items[0].Column = 9; root.Items[0].Row = 0;
        var large = DeskGrid.Metrics("Large");
        check(large.CellWidth == 91 && large.CellHeight == 78 && large.TileWidth == 83 && large.TileHeight == 70,
            "Large density keeps the current tile size");
        check(DeskGrid.Metrics("Small").CellWidth < DeskGrid.Metrics("Medium").CellWidth &&
              DeskGrid.Metrics("Medium").CellWidth < large.CellWidth && DeskGrid.Metrics("Small").Lines == 1,
            "Medium and Small place more cells, Small shows one line");
        check(Math.Abs(DeskGrid.Scale(large, (10, 2), 455, 400) - 0.5) < 1e-9 && DeskGrid.Scale(large, (3, 2), 455, 400) == 1,
            "desk scales down only when the used cells do not fit");
        check(LayoutPolicy.CanFitAll(state, 650, 550) && !LayoutPolicy.CanFitAll(state, 440, 380),
            "window cannot shrink below the minimum desk scale");
        var minimum = LayoutPolicy.MinimumWindow(state);
        check(LayoutPolicy.CanFitAll(state, minimum.Width, minimum.Height), "minimum window shows every desk");
        var savedCell = root.Items[0].Column;
        root.Density = "Small";
        check(root.Items[0].Column == savedCell, "changing density keeps the cell address");
        root.Density = "Tiny";
        try { DeskLayout.Validate(state); throw new Exception("unknown density accepted"); }
        catch (InvalidDataException) { check(true, "unknown density rejected"); }
        root.Density = "Large";
        root.Items[0].Row = null;
        try { DeskLayout.Validate(state); throw new Exception("partial cell accepted"); }
        catch (InvalidDataException) { check(true, "partial cell address rejected"); }

        VerifyMigration(folder, check);
        VerifyOpenAll(check);
        VerifyFolderDepth(check);
        VerifyAges(check);
        VerifyStartup(check);
    }

    private static void VerifyStartup(Action<bool, string> check)
    {
        // A throwaway key under the test's own branch: the real sign-in list is never touched.
        const string testRoot = @"Software\ModernLauncherTests";
        var key = testRoot + @"\Run-" + Guid.NewGuid().ToString("N");
        const string first = @"C:\apps\ModernLauncher.exe";
        const string moved = @"D:\moved\ModernLauncher.exe";
        try
        {
            check(!ModernLauncher.Windows.StartupRegistration.IsEnabled(key), "startup is off until chosen");
            ModernLauncher.Windows.StartupRegistration.RefreshIfEnabled(first, key);
            check(!ModernLauncher.Windows.StartupRegistration.IsEnabled(key), "refresh never turns startup on");
            ModernLauncher.Windows.StartupRegistration.Enable(first, key);
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                check(run?.GetValue("ModernLauncher") as string == "\"" + first + "\" --startup",
                    "startup entry runs the exe hidden in the tray");
            ModernLauncher.Windows.StartupRegistration.RefreshIfEnabled(moved, key);
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                check(run?.GetValue("ModernLauncher") as string == "\"" + moved + "\" --startup", "startup entry follows a moved exe");
            ModernLauncher.Windows.StartupRegistration.Disable(key);
            check(!ModernLauncher.Windows.StartupRegistration.IsEnabled(key), "startup can be turned off");
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false); }
    }

    private static void VerifyAges(Action<bool, string> check)
    {
        var now = DateTime.Now;
        check(TimeText.Age(now.AddHours(-3), now) == "3時間前" && TimeText.Age(now.AddDays(-2), now) == "2日前",
            "ages read naturally");
    }

    private static void VerifyFolderDepth(Action<bool, string> check)
    {
        var state = ModernLauncher.Tests.Fixtures.Sample();
        DeskLayout.EnsureRoots(state);
        var page = state.Pages[0];
        var root = page.Groups.First(g => g.IsDeskRoot);
        var top = page.Groups.First(g => !g.IsDeskRoot);
        var second = new LauncherGroup { Name = "2段目", ParentId = top.Id };
        var third = new LauncherGroup { Name = "3段目", ParentId = second.Id };
        var fourth = new LauncherGroup { Name = "4段目", ParentId = third.Id };
        third.Items.Add(new LauncherItem { Name = "中身", Target = "https://example.com" });
        page.Groups.AddRange(new[] { second, third, fourth });
        check(DeskLayout.Depth(page, root) == 0 && DeskLayout.Depth(page, top) == 1 && DeskLayout.Depth(page, second) == 2 &&
              DeskLayout.Depth(page, third) == 3, "folder depth counts from the desk");
        check(DeskLayout.Height(page, second) == 3 && !DeskLayout.CanHold(page, root, second),
            "a folder tree that would exceed two levels cannot be placed");
        var thirdId = third.Id;
        DeskLayout.EnsureRoots(state);
        DeskLayout.Validate(state);
        check(page.Groups.Where(g => !g.IsDeskRoot).All(g => DeskLayout.Depth(page, g) <= DeskLayout.MaxFolderDepth),
            "folders deeper than two levels are moved up on load");
        check(third.ParentId == top.Id && fourth.ParentId == top.Id && third.Id == thirdId && third.Items.Count == 1,
            "moved folders sit in their top-level folder and keep their ID and links");
        check(DeskLayout.CanHold(page, top, new LauncherGroup()) && !DeskLayout.CanHold(page, second, new LauncherGroup()),
            "a new folder can go in a first-level folder but not in a second-level one");
    }

    private static void VerifyOpenAll(Action<bool, string> check)
    {
        check(OpenAll.IsProgram(@"C:\Tools\app.exe") && OpenAll.IsProgram(@"C:\x\run.BAT") &&
              OpenAll.IsProgram(@"C:\x\job.ps1"), "programs and scripts are detected");
        check(!OpenAll.IsProgram(@"C:\docs\report.pdf") && !OpenAll.IsProgram(@"C:\docs") &&
              !OpenAll.IsProgram("https://example.com/run.exe"), "documents, folders and web pages are not programs");
        check(OpenAll.IsProgram(@"C:\x\app.lnk", _ => @"C:\Program Files\App\app.exe") &&
              !OpenAll.IsProgram(@"C:\x\docs.lnk", _ => @"C:\docs") &&
              OpenAll.IsProgram(@"C:\x\store.lnk", _ => ""), "shortcuts are judged by their target");

        var state = ModernLauncher.Tests.Fixtures.Sample();
        DeskLayout.EnsureRoots(state);
        var page = state.Pages[0];
        var root = page.Groups.First(g => g.IsDeskRoot);
        var later = new LauncherItem { Name = "later", Target = "https://example.com/2", Column = 0, Row = 1 };
        var first = new LauncherItem { Name = "first", Target = "https://example.com/1", Column = 3, Row = 0 };
        root.Items.AddRange(new[] { later, first });
        var nested = page.Groups.First(g => !g.IsDeskRoot);
        nested.Items.Add(new LauncherItem { Name = "inside", Target = "https://example.com/3" });
        DeskLayout.EnsureRoots(state);
        var targets = OpenAll.Targets(page, root);
        check(targets.Select(t => t.Name).SequenceEqual(new[] { "first", "later" }),
            "open all takes only the desk's own links, in on-screen order");
    }

    private static void VerifyMigration(string folder, Action<bool, string> check)
    {
        var path = Path.Combine(folder, "v3-migration.json");
        var v3 = ModernLauncher.Tests.Fixtures.Sample();
        v3.SchemaVersion = 3;
        v3.Width = 650; v3.Height = 550;
        var page = v3.Pages[0];
        var root = new LauncherGroup { Name = page.Name, IsDeskRoot = true };
        page.Groups.Add(root);
        var front = new LauncherItem { Name = "front", Target = "https://example.com/a", X = 0.5, Y = 0.5, ZIndex = 5, DeskOrder = 0 };
        var back = new LauncherItem { Name = "back", Target = "https://example.com/b", X = 0.5, Y = 0.5, ZIndex = 1, DeskOrder = 1 };
        var automatic = new LauncherItem { Name = "auto", Target = "https://example.com/c", X = 0.6, Y = 0.6,
            AutoPosition = true, DeskOrder = 2 };
        var edge = new LauncherItem { Name = "edge", Target = "https://example.com/d", X = 1, Y = 0, DeskOrder = 3 };
        root.Items.AddRange(new[] { back, front, automatic, edge });
        var original = JsonSerializer.Serialize(v3);
        File.WriteAllText(path, original);

        var store = new StateStore(path);
        var loaded = store.Load();
        var migrated = loaded.Pages[0].Groups.First(g => g.IsDeskRoot).Items;
        var f = migrated.First(i => i.Id == front.Id);
        var b = migrated.First(i => i.Id == back.Id);
        var a = migrated.First(i => i.Id == automatic.Id);
        // 650x550 window → 628x466 desk = 6 x 5 Large cells. X 0.5 → column 2.5 → 3, Y 0.5 → row 2.
        check(loaded.SchemaVersion == 4 && store.MigratedFrom == 3, "v3 data is migrated to v4 on load");
        check(f.Column == 3 && f.Row == 2, "old coordinates map to the Large cell under them");
        check(b.Column == 3 && b.Row == 1 && store.MigrationMoved == 1,
            "an overlapped entry moves to the nearest free cell and is counted");
        check(a.Column == 0 && a.Row == 0, "automatically placed entries take free cells in order");
        var e = migrated.First(i => i.Id == edge.Id);
        check(e.Column == 5 && e.Row == 0, "an entry at the right edge stays in the last column that fits");
        check(f.X == 0.5 && f.Y == 0.5 && b.X == 0.5 && a.X == 0.6, "old coordinates are kept for older builds");
        check(File.ReadAllText(path) == original && !File.Exists(path + ".v3.bak"), "loading alone writes nothing");
        store.Save(loaded);
        check(File.ReadAllText(path + ".v3.bak") == original, "first save keeps the original v3 bytes");
        var reloaded = new StateStore(path);
        var again = reloaded.Load();
        check(again.SchemaVersion == 4 && reloaded.MigratedFrom is null &&
              again.Pages[0].Groups.First(g => g.IsDeskRoot).Items.First(i => i.Id == back.Id).Row == 1,
            "v4 data reloads without a second migration");
        loaded.Pages[0].Groups.First(g => g.IsDeskRoot).Items[0].Name = "changed";
        store.Save(loaded);
        check(File.ReadAllText(path + ".v3.bak") == original, "later saves never overwrite the v3 backup");

        var grid = ModernLauncher.Tests.Fixtures.Sample();
        grid.SchemaVersion = 3;
        grid.Pages[0].Groups.Add(new LauncherGroup { Name = "root", IsDeskRoot = true, ViewMode = "Grid" });
        File.WriteAllText(path, JsonSerializer.Serialize(grid));
        check(new StateStore(path).Load().Pages[0].Groups.All(g => g.ViewMode != "Grid"),
            "the old aligned view becomes the desk view");
    }
}
