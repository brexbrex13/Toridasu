using ModernLauncher.Models;

namespace ModernLauncher.Tests;

/// <summary>Sample data for the checks: the first-run state of earlier builds, with two folders on the desk.</summary>
internal static class Fixtures
{
    public static LauncherState Sample()
    {
        var state = LauncherState.CreateDefault();
        state.Pages[0].Groups.Add(new LauncherGroup { Name = "よく使う", Accent = "#60A5FA" });
        state.Pages[0].Groups.Add(new LauncherGroup { Name = "ツール", Accent = "#34D399" });
        return state;
    }
}
