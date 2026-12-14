using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Models;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace ModernLauncher.Ui;

/// <summary>A link's name, target and launch options, edited together.</summary>
internal sealed record ItemEditValues(string Name, string Target, string? OpenWith, string? Arguments,
    string? WorkingFolder, string? WindowStyle, bool RunAsAdmin, string? Memo = null, string? RunningMode = null, string? Alias = null)
{
    public static ItemEditValues From(LauncherItem item) => new(item.Name, item.Target, item.OpenWith, item.Arguments,
        item.WorkingFolder, item.WindowStyle, item.RunAsAdmin, item.Memo, item.RunningMode, item.Alias);

    public void ApplyTo(LauncherItem item)
    {
        static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (!string.Equals(item.Target, Target, StringComparison.OrdinalIgnoreCase)) item.ManagedAssetPath = null;
        item.Name = Name.Trim();
        item.Target = Target.Trim();
        item.OpenWith = Clean(OpenWith);
        item.Arguments = Clean(Arguments);
        item.WorkingFolder = Clean(WorkingFolder);
        item.WindowStyle = WindowStyle is "Maximized" or "Minimized" ? WindowStyle : null;
        item.RunAsAdmin = RunAsAdmin;
        item.Memo = Clean(Memo);
        item.Alias = Clean(Alias);
        item.RunningMode = RunningMode is "Switch" or "New" ? RunningMode : null;
    }
}

internal static class ItemEditDialog
{
    public static ItemEditValues? Show(Window owner, ItemEditValues current, Action<Window>? onShown = null)
    {
        ItemEditValues? result = null;
        var dialog = new Window
        {
            Owner = owner, Title = "リンクを編集", Width = 500, Height = 720, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.CanResize, ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var rows = new StackPanel { Margin = new Thickness(22, 0, 22, 8) };

        void Label(string text, string? note = null)
        {
            rows.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 4) });
            if (note is not null)
                rows.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = DialogTheme.Muted(dialog),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -2, 0, 4) });
        }
        TextBox Field(string tag, string? text, Func<string?>? pick = null)
        {
            var box = new TextBox { Text = text ?? "", Tag = tag };
            System.Windows.Automation.AutomationProperties.SetName(box, tag);
            if (pick is null) { rows.Children.Add(box); return box; }
            var row = new DockPanel();
            var browse = new Button { Content = "参照…", Width = 72, Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += (_, _) => { if (pick() is { } chosen) box.Text = chosen; };
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(box);
            rows.Children.Add(row);
            return box;
        }
        string? PickFile(string title)
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = "すべてのファイル (*.*)|*.*" };
            return pick.ShowDialog(dialog) == true ? pick.FileName : null;
        }
        string? PickFolder()
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "作業フォルダを選ぶ" };
            return pick.ShowDialog(dialog) == true ? pick.FolderName : null;
        }

        Label("表示名");
        var name = Field("Name", current.Name);
        Label("起動先", "ファイル・フォルダ・ショートカット・URL");
        var target = Field("Target", current.Target, () => PickFile("起動先を選ぶ"));
        Label("呼び名", "検索で呼び出す短い名前（例: 見積）。一致すると検索結果の先頭に出ます");
        var alias = Field("Alias", current.Alias);
        Label("メモ", "これが何か、どこで手に入れたかなど。マウスを重ねると表示し、検索でも探せます");
        var memo = new TextBox { Text = current.Memo ?? "", Tag = "Memo", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 64, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        System.Windows.Automation.AutomationProperties.SetName(memo, "メモ");
        rows.Children.Add(memo);

        rows.Children.Add(new TextBlock { Text = "起動オプション", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 0) });
        rows.Children.Add(new TextBlock { Text = "空欄ならふだんどおりに開きます。", FontSize = 11, Foreground = DialogTheme.Muted(dialog) });
        Label("このプログラムで開く", "例: テキストをいつものエディターで開く。フォルダの場合は設定の開き方より優先されます");
        var openWith = Field("OpenWith", current.OpenWith, () => PickFile("開くプログラムを選ぶ"));
        Label("引数", "プログラムを指定したとき、%1 が起動先のパスになります（%1 がなければ末尾に付けます）");
        var arguments = Field("Arguments", current.Arguments);
        Label("作業フォルダ", "空欄なら起動先（またはプログラム）のあるフォルダ");
        var working = Field("WorkingFolder", current.WorkingFolder, PickFolder);

        var windowRow = new DockPanel { Margin = new Thickness(0, 12, 0, 4) };
        var window = new ComboBox { Width = 160, Tag = "WindowStyle" };
        foreach (var (text, value) in new[] { ("通常", "Normal"), ("最大化", "Maximized"), ("最小化", "Minimized") })
            window.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        window.SelectedIndex = current.WindowStyle switch { "Maximized" => 1, "Minimized" => 2, _ => 0 };
        DockPanel.SetDock(window, Dock.Right);
        windowRow.Children.Add(window);
        windowRow.Children.Add(new TextBlock { Text = "ウィンドウの大きさ", VerticalAlignment = VerticalAlignment.Center });
        rows.Children.Add(windowRow);
        var runningRow = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
        var running = new ComboBox { Width = 200, Tag = "RunningMode" };
        foreach (var (text, value) in new[] { ("共通設定に従う", ""), ("その画面に切り替える", "Switch"), ("毎回新しく起動する", "New") })
            running.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        running.SelectedIndex = current.RunningMode switch { "Switch" => 1, "New" => 2, _ => 0 };
        DockPanel.SetDock(running, Dock.Right);
        runningRow.Children.Add(running);
        var runningText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        runningText.Children.Add(new TextBlock { Text = "すでに起動しているとき" });
        runningText.Children.Add(new TextBlock { Text = "アプリ（exe）のリンクだけに働きます", FontSize = 11, Foreground = DialogTheme.Muted(dialog) });
        runningRow.Children.Add(runningText);
        rows.Children.Add(runningRow);
        var admin = new CheckBox { Content = "管理者として実行", IsChecked = current.RunAsAdmin, Margin = new Thickness(0, 10, 0, 0),
            Foreground = dialog.Foreground, Tag = "RunAsAdmin" };
        rows.Children.Add(admin);

        // What Windows knows about the file (filled in once read): mostly for downloaded tools — what they are and
        // where they came from. Hidden for web addresses and missing files.
        var info = new StackPanel { Visibility = Visibility.Collapsed, Tag = "FileInfo" };
        info.Children.Add(new TextBlock { Text = "ファイルの情報", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 4) });
        rows.Children.Add(info);
        void Fill(Windows.FileDetails? file)
        {
            if (file is null) return;
            void Row(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var caption = new TextBlock { Text = label, Width = 100, Foreground = DialogTheme.Muted(dialog), FontSize = 12 };
                DockPanel.SetDock(caption, Dock.Left);
                line.Children.Add(caption);
                line.Children.Add(new TextBox { Text = value.Trim(), IsReadOnly = true, BorderThickness = new Thickness(0), FontSize = 12,
                    Background = System.Windows.Media.Brushes.Transparent, Foreground = dialog.Foreground, Padding = new Thickness(0),
                    TextWrapping = TextWrapping.Wrap, Tag = "Info" + label });
                info.Children.Add(line);
            }
            Row("説明", file.Description);
            Row("作者", file.Company);
            Row("バージョン", file.Version);
            Row("リンク先", file.ShortcutTarget);
            Row("コメント", file.Comment);
            Row("ダウンロード元", file.DownloadedFrom);
            if (file.Modified is { } modified) Row("更新日時", modified.ToString("yyyy/MM/dd HH:mm"));
            if (Uri.TryCreate(file.DownloadedFrom, UriKind.Absolute, out var source) && source.Scheme is "http" or "https")
            {
                var open = new Button { Content = "ダウンロード元を開く", Height = 28, Padding = new Thickness(10, 0, 10, 0),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(100, 4, 0, 0) };
                open.Click += (_, _) => { try { Services.LauncherService.Open(source.AbsoluteUri); } catch (Exception) { } };
                info.Children.Add(open);
            }
            info.Visibility = info.Children.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        Windows.FileDetails.GetAsync(current.Target).ContinueWith(task => dialog.Dispatcher.BeginInvoke(new Action(() =>
            Fill(task.IsCompletedSuccessfully ? task.Result : null))), TaskScheduler.Default);

        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.IndianRed, Margin = new Thickness(22, 0, 22, 0), TextWrapping = TextWrapping.Wrap };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(22, 10, 22, 16) };
        var cancel = new Button { Content = "キャンセル", MinWidth = 96, Height = 32, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        var ok = new Wpf.Ui.Controls.Button { Content = "保存", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(target.Text))
            {
                error.Text = "表示名と起動先は空にできません。";
                return;
            }
            result = new ItemEditValues(name.Text, target.Text, openWith.Text, arguments.Text, working.Text,
                (string)((ComboBoxItem)window.SelectedItem).Tag, admin.IsChecked == true, memo.Text,
                (string)((ComboBoxItem)running.SelectedItem).Tag, alias.Text);
            dialog.Close();
        };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);

        var body = new DockPanel();
        var bottom = new StackPanel();
        bottom.Children.Add(error);
        bottom.Children.Add(footer);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = DialogTheme.TaskFrame(dialog, body, "変更は「保存」で反映されます");
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.OriginalSource is not ComboBox { IsDropDownOpen: true }) { dialog.Close(); e.Handled = true; }
        };
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); onShown?.Invoke(dialog); };
        dialog.ShowDialog();
        return result;
    }
}
