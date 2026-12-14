using System.IO;
using System.Text.RegularExpressions;

namespace ModernLauncher.Services;

internal sealed class ManagedAssetStore
{
    private static readonly HashSet<string> Categories = new(StringComparer.OrdinalIgnoreCase)
        { "scripts", "images", "shortcuts" };
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    private readonly string _root;

    internal sealed record Asset(string RelativePath, string FullPath);
    internal sealed record TrashMove(string OriginalDirectory, string TrashedDirectory);

    public string RootPath => _root;
    public string TrashPath => Path.Combine(_root, "Trash");

    public ManagedAssetStore(string dataFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFilePath);
        var fullPath = Path.GetFullPath(dataFilePath);
        _root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fullPath)!, "Library"));
    }

    public void EnsureRoot() => CreateDirectoryInside(_root);

    public Asset Create(string category, string filename, Action<Stream> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (!Categories.Contains(category)) throw new ArgumentException("未対応のカテゴリです。", nameof(category));
        var safeName = SanitizeFilename(filename);
        EnsureRoot();
        var folder = Path.Combine(_root, category, Guid.NewGuid().ToString("N"));
        CreateDirectoryInside(Path.Combine(_root, category));
        CreateDirectoryInside(folder);
        var destination = Path.Combine(folder, safeName);
        var partial = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            File.Move(partial, destination);
            return new Asset(Path.GetRelativePath(_root, destination), destination);
        }
        catch
        {
            try
            {
                if (File.Exists(partial) && IsInside(_root, Path.GetFullPath(partial)) && !HasReparsePoint(_root, partial))
                    File.Delete(partial);
                if (Directory.Exists(folder) && IsAssetDirectory(folder) && !HasReparsePoint(_root, folder) &&
                    !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch { }
            throw;
        }
    }

    /// <summary>
    /// Writes a <c>.url</c> file pointing at a <c>modernlauncher:</c> link, so apps that only accept
    /// file links can still open a workspace. One file per workspace/folder ID; re-creating overwrites it.
    /// </summary>
    public Asset WriteDeskLink(Guid id, string displayName, string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((displayName ?? "").Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray())
            .Trim().TrimEnd('.', ' ');
        if (cleaned.Length > 60) cleaned = cleaned[..60].TrimEnd('.', ' ');
        if (cleaned.Length == 0 || ReservedNames.Contains(cleaned)) cleaned = "desk";
        var name = SanitizeFilename(cleaned + " (" + id.ToString("N")[..8] + ").url");
        EnsureRoot();
        var folder = Path.Combine(_root, "links");
        CreateDirectoryInside(folder);
        var destination = Path.Combine(folder, name);
        var partial = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(partial, "[InternetShortcut]\r\nURL=" + url + "\r\n", new System.Text.UTF8Encoding(false));
            File.Move(partial, destination, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            throw;
        }
        return new Asset(Path.GetRelativePath(_root, destination), destination);
    }

    public Asset ImportScript(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var fullSource = Path.GetFullPath(source);
        var extension = Path.GetExtension(fullSource);
        if (!new[] { ".bat", ".cmd", ".vbs" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("対応するスクリプト形式ではありません。", nameof(source));
        var name = SanitizeFilename(Path.GetFileName(fullSource));
        return Create("scripts", name, output =>
        {
            using var input = new FileStream(fullSource, FileMode.Open, FileAccess.Read, FileShare.Read);
            input.CopyTo(output);
        });
    }

    public string? Resolve(string relative)
    {
        try
        {
            if (!TryParseAssetPath(relative, out var category, out var id, out var name)) return null;
            var path = Path.GetFullPath(Path.Combine(_root, category, id, name));
            if (!IsInside(_root, path) || HasReparsePoint(_root, path)) return null;
            return File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    public TrashMove MoveToTrash(string relative)
    {
        var file = Resolve(relative) ?? throw new InvalidDataException("保管ファイルを確認できません。");
        var sourceFolder = Path.GetDirectoryName(file)!;
        var categoryFolder = Path.GetDirectoryName(sourceFolder)!;
        var trash = TrashPath;
        CreateDirectoryInside(trash);
        var destination = Path.Combine(trash, Guid.NewGuid().ToString("N"));
        EnsureMoveDirectory(sourceFolder, categoryFolder);
        if (!IsInside(_root, Path.GetFullPath(destination)))
            throw new InvalidDataException("保管庫外への移動は許可されません。");
        Directory.Move(sourceFolder, destination);
        return new TrashMove(sourceFolder, destination);
    }

    public void Restore(TrashMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        var original = Path.GetFullPath(move.OriginalDirectory);
        var trashed = Path.GetFullPath(move.TrashedDirectory);
        if (!IsAssetDirectory(original) || !IsTrashDirectory(trashed) || HasReparsePoint(_root, trashed) ||
            !Directory.Exists(trashed) || Directory.Exists(original) || File.Exists(original))
            throw new InvalidDataException("保管ファイルの復元先または退避元が不正です。");
        CreateDirectoryInside(Path.GetDirectoryName(original)!);
        Directory.Move(trashed, original);
    }

    private static string SanitizeFilename(string filename)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filename);
        if (filename is "." or ".." || Path.IsPathRooted(filename) || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            filename.Contains('/') || filename.Contains('\\') || filename != Path.GetFileName(filename) ||
            filename.EndsWith('.') || filename.EndsWith(' ') ||
            ReservedNames.Contains(Path.GetFileNameWithoutExtension(filename).TrimEnd('.', ' ')))
            throw new ArgumentException("ファイル名が不正です。", nameof(filename));
        return filename;
    }

    private bool TryParseAssetPath(string relative, out string category, out string id, out string name)
    {
        category = id = name = string.Empty;
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return false;
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length != 3 || !Categories.Contains(parts[0]) ||
            !Regex.IsMatch(parts[1], "^[0-9a-fA-F]{32}$", RegexOptions.CultureInvariant) ||
            string.IsNullOrWhiteSpace(parts[2]) || parts[2] is "." or ".." ||
            parts[2].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || parts[2].Contains('/') || parts[2].Contains('\\') ||
            parts[2].EndsWith('.') || parts[2].EndsWith(' ') ||
            ReservedNames.Contains(Path.GetFileNameWithoutExtension(parts[2]).TrimEnd('.', ' '))) return false;
        category = parts[0]; id = parts[1]; name = parts[2];
        return true;
    }

    private bool IsAssetDirectory(string path)
    {
        var parent = Path.GetDirectoryName(path);
        return parent is not null && string.Equals(Path.GetDirectoryName(parent), _root, StringComparison.OrdinalIgnoreCase) &&
            Categories.Contains(Path.GetFileName(parent)) && IsInside(_root, path) &&
            Regex.IsMatch(Path.GetFileName(path), "^[0-9a-fA-F]{32}$") && !HasReparsePoint(_root, path);
    }

    private bool IsTrashDirectory(string path) =>
        string.Equals(Path.GetDirectoryName(path), TrashPath, StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(Path.GetFileName(path), "^[0-9a-fA-F]{32}$");

    private void EnsureMoveDirectory(string path, string expectedParent)
    {
        if (!IsAssetDirectory(path) || !string.Equals(Path.GetDirectoryName(path), expectedParent, StringComparison.OrdinalIgnoreCase) ||
            HasReparsePoint(_root, path)) throw new InvalidDataException("保管フォルダが不正です。");
    }

    private void CreateDirectoryInside(string path)
    {
        var full = Path.GetFullPath(path);
        if (!IsInside(_root, full)) throw new InvalidDataException("保管庫外への操作は許可されません。");
        EnsureExistingAncestorsAreSafe(full);
        Directory.CreateDirectory(full);
        if (HasReparsePoint(_root, full)) throw new InvalidDataException("保管庫内にシンボリックリンクなど（再解析ポイント）があります。");
    }

    private void EnsureExistingAncestorsAreSafe(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(_root);
        if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("保管庫自体がシンボリックリンクなど（再解析ポイント）です。");
        var current = root;
        foreach (var part in Path.GetRelativePath(_root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (!Directory.Exists(current) && !File.Exists(current)) continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("保管庫内にシンボリックリンクなど（再解析ポイント）があります。");
        }
    }

    private static bool IsInside(string root, string path)
    {
        if (string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasReparsePoint(string root, string path)
    {
        var current = Path.TrimEndingDirectorySeparator(root);
        if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".") return (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (!Directory.Exists(current) && !File.Exists(current)) continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }
}
