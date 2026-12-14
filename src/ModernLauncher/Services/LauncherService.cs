using System.IO;
using System.Diagnostics;

namespace ModernLauncher.Services;

internal static class LauncherService
{
    public static void Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("起動先が設定されていません。");

        var value = target.Trim().Trim('"');
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme != Uri.UriSchemeFile &&
            uri.Scheme != Uri.UriSchemeHttp &&
            uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("対応していないURLスキームです。");

        Process.Start(new ProcessStartInfo(value)
        {
            UseShellExecute = true
        });
    }

    /// <summary>Opens a link with its own options: another program, arguments, start folder, window size, administrator.</summary>
    public static void Open(Models.LauncherItem item) => Process.Start(StartInfo(item));

    internal static bool HasOptions(Models.LauncherItem item) =>
        !string.IsNullOrWhiteSpace(item.OpenWith) || !string.IsNullOrWhiteSpace(item.Arguments) ||
        !string.IsNullOrWhiteSpace(item.WorkingFolder) || item.WindowStyle is "Maximized" or "Minimized" || item.RunAsAdmin;

    internal static ProcessStartInfo StartInfo(Models.LauncherItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Target))
            throw new InvalidOperationException("起動先が設定されていません。");
        var target = item.Target.Trim().Trim('"');
        var isWeb = Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile;
        if (isWeb && uri!.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("対応していないURLスキームです。");
        if (!isWeb) target = NormalizePath(target);

        ProcessStartInfo info;
        string started;
        if (!string.IsNullOrWhiteSpace(item.OpenWith))
        {
            started = Environment.ExpandEnvironmentVariables(item.OpenWith.Trim().Trim('"'));
            if (!File.Exists(started)) throw new FileNotFoundException("開くプログラムが見つかりません: " + started);
            var text = string.IsNullOrWhiteSpace(item.Arguments) ? "\"%1\"" : item.Arguments;
            if (!text.Contains("%1")) text += " \"%1\"";
            info = new ProcessStartInfo(started, text.Replace("%1", target)) { UseShellExecute = true };
        }
        else
        {
            started = target;
            info = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(item.Arguments)) info.Arguments = item.Arguments;
        }
        // A program starts in its own folder unless told otherwise, not in the launcher's folder.
        if (!string.IsNullOrWhiteSpace(item.WorkingFolder))
            info.WorkingDirectory = Environment.ExpandEnvironmentVariables(item.WorkingFolder.Trim().Trim('"'));
        else if (!isWeb && File.Exists(started) && ParentFolder(started) is { } folder)
            info.WorkingDirectory = folder;
        info.WindowStyle = item.WindowStyle switch
        {
            "Maximized" => ProcessWindowStyle.Maximized,
            "Minimized" => ProcessWindowStyle.Minimized,
            _ => ProcessWindowStyle.Normal
        };
        if (item.RunAsAdmin) info.Verb = "runas";
        return info;
    }

    /// <summary>
    /// The program a plain link starts, when an open window of it may stand in for starting it again.
    /// Links with arguments, another program or administrator rights open something specific, so they always start.
    /// </summary>
    internal static string? SwitchableProgram(Models.LauncherItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.OpenWith) || !string.IsNullOrWhiteSpace(item.Arguments) || item.RunAsAdmin) return null;
        try
        {
            var path = NormalizePath(item.Target);
            if (!Path.IsPathFullyQualified(path)) return null;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                if (Windows.ShortcutInfo.Read(path) is not { Arguments.Length: 0 } shortcut) return null;
                path = shortcut.Target;
            }
            return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Opens a folder in the user's file manager. "%1" in the arguments is replaced by the folder.</summary>
    public static void OpenWithFiler(string filer, string arguments, string folder)
    {
        var program = Environment.ExpandEnvironmentVariables(filer.Trim().Trim('"'));
        if (!File.Exists(program)) throw new FileNotFoundException("ファイラーが見つかりません: " + program);
        var path = NormalizePath(folder);
        var text = string.IsNullOrWhiteSpace(arguments) ? "\"%1\"" : arguments;
        if (!text.Contains("%1")) text += " \"%1\"";
        Process.Start(new ProcessStartInfo(program, text.Replace("%1", path)) { UseShellExecute = false });
    }

    public static string SuggestedName(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return uri.Host;

        var name = Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/'));
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }

    /// <summary>
    /// A cheap guess, with no disk access, that a target is a local folder: a full path without an extension.
    /// Used to decide whether to offer "show contents"; the folder is checked when it is actually opened.
    /// </summary>
    public static bool LooksLikeFolder(string target)
    {
        try
        {
            var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                if (!uri.IsFile) return false;
                path = uri.LocalPath;
            }
            if (!Path.IsPathFullyQualified(path)) return false;
            var trimmed = path.TrimEnd('\\', '/');
            return trimmed.Length <= 2 || !Path.HasExtension(trimmed);
        }
        catch (ArgumentException) { return false; }
    }

    public static string NormalizePath(string target)
    {
        var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) path = uri.LocalPath;
        return path;
    }

    public static string? ParentFolder(string target)
    {
        try
        {
            var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                if (!uri.IsFile) return null;
                path = uri.LocalPath;
            }
            if (!Path.IsPathFullyQualified(path)) return null;
            return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (PathTooLongException) { return null; }
    }

    /// <summary>Like Explorer's "ファイルの場所を開く": opens the parent folder with the item selected.</summary>
    public static void ShowInFolder(string target)
    {
        var parent = ParentFolder(target) ?? throw new InvalidOperationException("場所を特定できません。");
        var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) path = uri.LocalPath;
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (File.Exists(path) || Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else Open(parent);
    }
}
