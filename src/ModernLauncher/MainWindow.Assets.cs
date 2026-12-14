using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ModernLauncher;

public partial class MainWindow
{
    private ManagedAssetStore Assets => new(_store.FilePath);

    private void AddImportMenu(ContextMenu menu, Guid pageId, Guid deskId)
    {
        var imports = new MenuItem { Header = "取り込み" };
        var clipboard = new MenuItem { Header = "クリップボードから追加", InputGestureText = "Ctrl+V" };
        clipboard.Click += (_, _) => ImportClipboard(pageId, deskId);
        var script = new MenuItem { Header = "スクリプトを保管庫へ取り込む…" };
        script.Click += (_, _) => ImportScript(pageId, deskId);
        imports.Items.Add(clipboard);
        imports.Items.Add(script);
        menu.Items.Add(imports);
    }

    private void OpenLibrary(bool trash = false)
    {
        try
        {
            Assets.EnsureRoot();
            if (trash && !Directory.Exists(Assets.TrashPath))
            {
                SetStatus("保管庫のごみ箱は空です。");
                return;
            }
            LauncherService.Open(trash ? Assets.TrashPath : Assets.RootPath);
        }
        catch (Exception ex) { SetStatus("保管庫を開けません: " + ex.Message, persistent: true); }
    }

    private void ImportScript(Guid pageId, Guid deskId)
    {
        _dialogOpen = true;
        try
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "保管庫へコピーするスクリプトを選択",
                Filter = "スクリプト (*.bat;*.cmd;*.vbs)|*.bat;*.cmd;*.vbs",
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            var asset = Assets.ImportScript(picker.FileName);
            RegisterAsset(pageId, deskId, LauncherService.SuggestedName(picker.FileName), asset);
        }
        catch (Exception ex) { SetStatus("取り込めません: " + ex.Message, persistent: true); }
        finally { _dialogOpen = false; }
    }

    private void ImportClipboard(Guid pageId, Guid deskId)
    {
        try { ImportClipboardData(System.Windows.Clipboard.GetDataObject(), pageId, deskId); }
        catch (Exception ex) { SetStatus("クリップボードを読み取れません: " + ex.Message, persistent: true); }
    }

    internal void ImportClipboardData(System.Windows.IDataObject? data, Guid pageId, Guid deskId)
    {
        try
        {
            // The caller takes a single snapshot; tests supply data without touching the system clipboard.
            if (data is null) { SetStatus("クリップボードは空です。"); return; }
            if (data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
                data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                Mutate(s => FindGroup(s, pageId, deskId).Items.AddRange(files.Select(path =>
                    new LauncherItem { Name = LauncherService.SuggestedName(path), Target = path })), "ファイルへのリンクを追加しました");
                return;
            }
            if (data.GetDataPresent(System.Windows.DataFormats.Bitmap) &&
                data.GetData(System.Windows.DataFormats.Bitmap) is BitmapSource image)
            {
                var name = "画像 " + DateTime.Now.ToString("yyyy-MM-dd HHmmss");
                var asset = Assets.Create("images", "image.png", stream =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    encoder.Save(stream);
                });
                RegisterAsset(pageId, deskId, name, asset);
                return;
            }
            if (data.GetData(System.Windows.DataFormats.UnicodeText) is string raw &&
                !raw.Trim().Contains('\n') && !raw.Trim().Contains('\r') &&
                Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var asset = Assets.Create("shortcuts", "link.url", stream =>
                {
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
                    writer.Write("[InternetShortcut]\r\nURL=" + uri.AbsoluteUri + "\r\n");
                });
                RegisterAsset(pageId, deskId, uri.Host, asset);
                return;
            }
            // A copied path (e.g. from the Explorer address bar) is registered like a dropped file.
            if (data.GetData(System.Windows.DataFormats.UnicodeText) is string text &&
                text.Trim().Trim('"') is { Length: > 0 } path && !path.Contains('\n') &&
                (File.Exists(path) || Directory.Exists(path)))
            {
                Mutate(s => FindGroup(s, pageId, deskId).Items.Add(
                    new LauncherItem { Name = LauncherService.SuggestedName(path), Target = path }), "リンクを追加しました");
                return;
            }
            SetStatus("クリップボードにコピーしたURL・画像・ファイル・フォルダから追加できます。");
        }
        catch (Exception ex) { SetStatus("クリップボードから追加できません: " + ex.Message, persistent: true); }
    }

    private void RegisterAsset(Guid pageId, Guid deskId, string name, ManagedAssetStore.Asset asset)
    {
        if (!Mutate(s => FindGroup(s, pageId, deskId).Items.Add(new LauncherItem
            { Name = name, Target = asset.FullPath, ManagedAssetPath = asset.RelativePath }), "保管庫に保存してリンクを追加しました"))
            SetStatus("リンクを保存できませんでした。取り込んだファイルは保管庫に残っています。", persistent: true);
    }

    private string? ManagedPath(LauncherItem item)
    {
        var path = item.ManagedAssetPath is { } relative ? Assets.Resolve(relative) : null;
        return path is not null && string.Equals(path, item.Target, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private void RetireManagedAsset(Guid id)
    {
        var item = FindItem(_state, id);
        if (item is null || ManagedPath(item) is not { } path) return;
        var others = _state.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).Where(i => i.Id != id);
        if (others.Any(i => string.Equals(LauncherService.ParentFolder(i.Target), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(i.Target.Trim().Trim('"'), path, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(i.Target.Trim().Trim('"').TrimEnd('\\', '/'), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus("同じ保管フォルダを参照するリンクがあります。リンクだけ削除するか、参照を整理してください。", persistent: true);
            return;
        }
        if (!Confirm("このリンクを削除し、保管ファイルを保管庫のごみ箱へ移します。取り込み元のファイルは変更しません。")) return;
        ManagedAssetStore.TrashMove? moved = null;
        try
        {
            moved = Assets.MoveToTrash(item.ManagedAssetPath!);
            if (!Mutate(s =>
                {
                    foreach (var group in s.Pages.SelectMany(p => p.Groups)) group.Items.RemoveAll(i => i.Id == id);
                }, "保管庫のごみ箱へ移しました"))
                Assets.Restore(moved);
            else
            {
                _undo.Clear(); // Earlier states point at the file that is now in the vault's trash.
                UndoButton.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            SetStatus("保管ファイルをごみ箱へ移せません: " + ex.Message +
                      (moved is not null ? "。保管庫のごみ箱も確認してください。" : ""), persistent: true);
        }
    }
}
