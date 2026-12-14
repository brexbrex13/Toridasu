using ModernLauncher.Services;
using System.IO;

namespace ModernLauncher.Tests;

internal static class AssetStoreChecks
{
    public static void Run(string folder, Action<bool, string> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        var root = Path.Combine(Path.GetFullPath(folder), "asset-store-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source.bat");
        var sourceBytes = new byte[] { 0x40, 0x65, 0x63, 0x68, 0x6f, 0x20, 0x6f, 0x66, 0x66 };
        File.WriteAllBytes(source, sourceBytes);
        var store = new ManagedAssetStore(Path.Combine(root, "data", "state.json"));

        try
        {
            store.EnsureRoot();
            check(Directory.Exists(store.RootPath), "EnsureRoot creates the configured library root");

            var asset = store.Create("images", "sample.bin", stream => stream.Write(new byte[] { 1, 2, 3 }));
            check(File.ReadAllBytes(asset.FullPath).SequenceEqual(new byte[] { 1, 2, 3 }) &&
                  store.Resolve(asset.RelativePath) == asset.FullPath, "Create writes bytes and Resolve finds the asset");

            var sameName = store.Create("images", "sample.bin", stream => stream.WriteByte(4));
            check(sameName.FullPath != asset.FullPath && File.ReadAllBytes(asset.FullPath).SequenceEqual(new byte[] { 1, 2, 3 }),
                "same filenames get separate asset directories without overwriting");

            var imported = store.ImportScript(source);
            check(File.ReadAllBytes(source).SequenceEqual(sourceBytes) && File.ReadAllBytes(imported.FullPath).SequenceEqual(sourceBytes),
                "ImportScript copies source bytes unchanged without running the script");

            check(store.Resolve("../outside.txt") is null && store.Resolve(Path.GetFullPath(source)) is null &&
                  store.Resolve("images/not-a-guid/sample.bin") is null, "Resolve rejects traversal, absolute and malformed paths");

            var failedFolder = string.Empty;
            try
            {
                store.Create("images", "failed.bin", stream =>
                {
                    failedFolder = Path.GetDirectoryName(stream is FileStream fs ? fs.Name : string.Empty) ?? string.Empty;
                    stream.WriteByte(9);
                    throw new InvalidOperationException("expected writer failure");
                });
            }
            catch (InvalidOperationException) { }
            check(store.Resolve(asset.RelativePath) == asset.FullPath &&
                  (string.IsNullOrEmpty(failedFolder) || !Directory.Exists(failedFolder)),
                "writer failure preserves existing assets and cleans its empty folder");

            var move = store.MoveToTrash(asset.RelativePath);
            var trashedFile = Path.Combine(move.TrashedDirectory, "sample.bin");
            var trashed = File.Exists(trashedFile) && File.ReadAllBytes(trashedFile).SequenceEqual(new byte[] { 1, 2, 3 });
            store.Restore(move);
            check(trashed && store.Resolve(asset.RelativePath) == asset.FullPath &&
                  File.ReadAllBytes(asset.FullPath).SequenceEqual(new byte[] { 1, 2, 3 }), "trash and restore preserve the asset contents");

            var external = Path.Combine(root, "outside");
            Directory.CreateDirectory(external);
            var externalMoveRejected = Throws<InvalidDataException>(() =>
                store.Restore(new ManagedAssetStore.TrashMove(external, move.TrashedDirectory)));
            check(externalMoveRejected && Directory.Exists(external), "Restore rejects an external destination without moving it");

            var reservedRejected = Throws<ArgumentException>(() => store.Create("scripts", "CON.txt", _ => { }));
            check(reservedRejected && store.Resolve(imported.RelativePath) == imported.FullPath,
                "Create rejects Windows device names while preserving imported assets");

            check(LauncherService.ParentFolder("https://example.com/folder/item") is null,
                "ParentFolder excludes HTTP URLs");

            var realFile = Path.Combine(root, "real.txt");
            File.WriteAllText(realFile, "x");
            check(LauncherService.ParentFolder(new Uri(realFile).AbsoluteUri) == root &&
                  LauncherService.ParentFolder(realFile) == root &&
                  LauncherService.ParentFolder(root) == Path.GetDirectoryName(root),
                "ParentFolder handles file URIs, real files and directory roots");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return true; }
        return false;
    }
}
