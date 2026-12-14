using System.Windows;
using ModernLauncher.Services;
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

    private void AddLinkMenu(ContextMenu menu, Guid pageId, Guid? folderId, string header = "起動コマンド", bool arrange = false)
    {
        var links = new MenuItem { Header = header };
        var what = folderId.HasValue ? "このフォルダ" : "このタブ";
        var copy = new MenuItem { Header = what + "を開くコマンドをコピー",
            ToolTip = "Windows ショートカットのリンク先に貼り付けて使えます。アプリの移動後は再作成してください。" };
        copy.Click += (_, _) => CopyDeskCommand(pageId, folderId);
        links.Items.Add(copy);
        if (arrange)
        {
            var arrangeCopy = new MenuItem { Header = "画面を並べるコマンドをコピー",
                ToolTip = "実行すると、確認のうえ、このタブの画面配置どおりに窓を並べます。" };
            arrangeCopy.Click += (_, _) => CopyDeskCommand(pageId, null, arrange: true);
            links.Items.Add(arrangeCopy);
        }
        menu.Items.Add(links);
    }

    internal static string DeskCommand(string executable, string link) => $"\"{executable}\" \"{link}\"";

    private void CopyDeskCommand(Guid pageId, Guid? folderId, bool arrange = false)
    {
        try
        {
            var page = _state.Pages.First(p => p.Id == pageId);
            var folder = folderId.HasValue ? page.Groups.First(g => g.Id == folderId) : null;
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルが見つかりません。");
            System.Windows.Clipboard.SetText(DeskCommand(executable, DeskLink.Build(page, folder, arrange)));
            SetStatus("起動コマンドをコピーしました。ショートカットのリンク先に貼り付けてください。");
        }
        catch (Exception ex)
        {
            SetStatus("起動コマンドをコピーできません: " + ex.Message, persistent: true);
        }
    }
}
