using System.Windows;
using ModernLauncher.Services;
using ModernLauncher.Windows;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ModernLauncher;

/// <summary>Opening a workspace or virtual folder from a <c>modernlauncher:</c> link.</summary>
public partial class MainWindow
{
    private string? _pendingLink;

    /// <summary>Checks answer the "画面を並べますか？" question here.</summary>
    internal Func<bool>? ConfirmArrangeForTest { get; set; }

    /// <summary>
    /// Shows the launcher and navigates to the linked workspace/folder. Only navigation happens here;
    /// nothing is launched, so a link from an untrusted page cannot run anything.
    /// </summary>
    internal void OpenFromLink(string link)
    {
        if (!_ready) { _pendingLink = link; return; }
        ShowLauncher();
        if (!DeskLink.TryParse(link, out var request))
        {
            SetStatus("リンクの形式が正しくありません。");
            return;
        }
        if (DeskLink.Resolve(_state, request) is not { } target)
        {
            SetStatus("リンク先のワークスペースが見つかりません。削除された可能性があります。");
            return;
        }
        if (_dialogOpen)
        {
            SetStatus("開いている画面を閉じてから、もう一度リンクを開いてください。");
            return;
        }
        if (target.Page.Id != _state.ActivePageId &&
            !Mutate(s => { s.ActivePageId = target.Page.Id; s.Pages.First(p => p.Id == target.Page.Id).Archived = false; }, target.Page.Name + " を開きました"))
            return;
        _openDeskId = null;
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
        OpenDesk(target.Folder?.Id);
        if (target.FolderMissing)
            SetStatus("リンク先のフォルダが見つからないため、ワークスペースを開きました。");
        // A link can come from any page, so arranging (which starts programs) always asks first.
        if (request.Arrange && target.Folder is null)
        {
            var count = target.Page.Layout.Count(w => w.Enabled);
            if (count == 0) { SetStatus("このワークスペースには画面配置がありません。"); return; }
            var pageId = target.Page.Id;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ConfirmArrangeForTest?.Invoke() ?? Confirm($"「{target.Page.Name}」の画面を並べますか？\n{count} 個の窓を開いて、保存した位置に並べます。"))
                    ArrangeLayout(pageId);
            }));
        }
    }

    private void AddLinkMenu(ContextMenu menu, Guid pageId, Guid? folderId, string header = "リンク", bool arrange = false)
    {
        var links = new MenuItem { Header = header };
        var what = folderId.HasValue ? "このフォルダ" : "このタブ";
        var copy = new MenuItem { Header = what + "を開くリンクをコピー",
            ToolTip = "ほかのアプリのメモなどに貼ると、そこからこの" + (folderId.HasValue ? "フォルダ" : "タブ") + "を開けます" };
        copy.Click += (_, _) => CopyDeskLink(pageId, folderId, false);
        var file = new MenuItem { Header = what + "を開くショートカットを作る",
            ToolTip = "リンクを貼れないアプリ向け。ショートカット（.url）を作り、その場所をコピーします" };
        file.Click += (_, _) => CopyDeskLink(pageId, folderId, true);
        links.Items.Add(copy);
        links.Items.Add(file);
        if (arrange)
        {
            // Opens the workspace and, after asking, arranges its screen layout.
            links.Items.Add(new System.Windows.Controls.Separator());
            var arrangeCopy = new MenuItem { Header = "画面を並べるリンクをコピー",
                ToolTip = "開くと、確認のうえ、このタブの画面配置どおりに窓を並べます" };
            arrangeCopy.Click += (_, _) => CopyDeskLink(pageId, null, false, arrange: true);
            var arrangeFile = new MenuItem { Header = "画面を並べるショートカットを作る",
                ToolTip = "リンクを貼れないアプリ向け。ショートカット（.url）を作り、その場所をコピーします" };
            arrangeFile.Click += (_, _) => CopyDeskLink(pageId, null, true, arrange: true);
            links.Items.Add(arrangeCopy);
            links.Items.Add(arrangeFile);
        }
        menu.Items.Add(links);
    }

    private void CopyDeskLink(Guid pageId, Guid? folderId, bool asFile, bool arrange = false)
    {
        try
        {
            var page = _state.Pages.First(p => p.Id == pageId);
            var folder = folderId.HasValue ? page.Groups.First(g => g.Id == folderId) : null;
            var url = DeskLink.Build(page, folder, arrange);
            // Register the scheme only once someone actually uses links (HKCU, no admin rights).
            if (!_preview && Environment.ProcessPath is { } executable)
                UrlProtocolRegistration.Register(executable);
            var copied = url;
            if (asFile)
            {
                var label = (folder is null ? page.Name : page.Name + " - " + folder.Name) + (arrange ? "（画面を並べる）" : "");
                copied = Assets.WriteDeskLink(folder?.Id ?? page.Id, label, url).FullPath;
            }
            System.Windows.Clipboard.SetText(copied);
            SetStatus(asFile
                ? "ショートカットを作り、その場所をコピーしました。メモなどにファイルとして貼ると、そこから開けます。"
                : "リンクをコピーしました。メモなどに貼ると、そこから開けます。");
        }
        catch (Exception ex)
        {
            SetStatus("リンクを作成できません: " + ex.Message, persistent: true);
        }
    }
}
