using System.Windows;
using System.Windows.Controls;
using ModernLauncher.Models;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher.Ui;

/// <summary>
/// What each click does (target × single / double / middle). Every cell is chosen on its own; the same
/// action may appear in several cells (e.g. open on single and on middle click).
/// </summary>
internal sealed record ClickActions(
    string LinkSingle, string LinkDouble, string LinkMiddle,
    string FolderSingle, string FolderDouble, string FolderMiddle,
    string TabDouble, string TabMiddle,
    string EmptyDouble, string EmptyMiddle)
{
    public static readonly (string Text, string Value)[] LinkChoices =
        { ("何もしない", "None"), ("開く", "Open"), ("もう1つ起動", "OpenNew"), ("ファイルの場所を開く", "ShowInFolder"), ("編集…", "Edit") };
    public static readonly (string Text, string Value)[] FolderChoices =
        { ("何もしない", "None"), ("開く", "Open"), ("まとめて開く", "OpenAll"), ("名前を変更…", "Rename") };
    public static readonly (string Text, string Value)[] TabChoices =
        { ("何もしない", "None"), ("名前を変更…", "Rename"), ("まとめて開く", "OpenAll") };
    public static readonly (string Text, string Value)[] EmptyChoices =
        { ("何もしない", "None"), ("リンクを追加…", "AddLink"), ("仮想フォルダを追加…", "AddFolder"), ("貼り付け（Ctrl+V）", "Paste") };

    public static ClickActions From(LauncherState s) => new(
        s.LinkSingle, s.LinkDouble, s.LinkMiddle, s.FolderSingle, s.FolderDouble, s.FolderMiddle,
        s.TabDoubleClickAction, s.TabMiddleClickAction, s.EmptyDoubleClickAction, s.EmptyMiddleClickAction);

    public void ApplyTo(LauncherState s)
    {
        s.LinkSingleAction = LinkSingle; s.LinkDoubleAction = LinkDouble; s.LinkMiddleAction = LinkMiddle;
        s.FolderSingleAction = FolderSingle; s.FolderDoubleAction = FolderDouble; s.FolderMiddleAction = FolderMiddle;
        s.TabDoubleClickAction = TabDouble; s.TabMiddleClickAction = TabMiddle;
        s.EmptyDoubleClickAction = EmptyDouble; s.EmptyMiddleClickAction = EmptyMiddle;
        // Older builds only know "open with a double click"; keep that close to the new choice.
        s.DoubleClickItems = LinkSingle != "Open" && LinkDouble == "Open";
        s.DoubleClickFolders = FolderSingle != "Open" && FolderDouble == "Open";
    }

    public static string Summary(ClickActions a)
    {
        static string Text((string Text, string Value)[] choices, string value) =>
            choices.FirstOrDefault(c => c.Value == value).Text?.TrimEnd('…') ?? "何もしない";
        static string Part(string target, (string, string)[] choices, params (string Kind, string Value)[] cells)
        {
            var set = cells.Where(c => c.Value != "None").Select(c => c.Kind + "で" + Text(choices, c.Value)).ToList();
            return target + ": " + (set.Count == 0 ? "なし" : string.Join("、", set));
        }
        return string.Join(" · ", new[]
        {
            Part("リンク", LinkChoices, ("シングル", a.LinkSingle), ("ダブル", a.LinkDouble), ("中", a.LinkMiddle)),
            Part("仮想フォルダ", FolderChoices, ("シングル", a.FolderSingle), ("ダブル", a.FolderDouble), ("中", a.FolderMiddle)),
            Part("タブ", TabChoices, ("ダブル", a.TabDouble), ("中", a.TabMiddle)),
            Part("空白", EmptyChoices, ("ダブル", a.EmptyDouble), ("中", a.EmptyMiddle))
        });
    }
}

internal static class ClickSettingsDialog
{
    public static ClickActions? Show(Window owner, ClickActions current)
    {
        ClickActions? result = null;
        var dialog = new Window
        {
            Owner = owner, Title = "クリック操作", Width = 680, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);

        var grid = new Grid { Margin = new Thickness(22, 4, 22, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Put(UIElement element, int row, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        TextBlock Text(string text, bool header = false, bool muted = false) => new()
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 6, 4, 6),
            FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = muted ? DialogTheme.Muted(dialog) : dialog.Foreground
        };
        ComboBox Choice((string Text, string Value)[] options, string selected, string name, int row, int column)
        {
            var box = new ComboBox { Margin = new Thickness(4), Tag = name };
            foreach (var (text, value) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
            box.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Value == selected));
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            Put(box, row, column);
            return box;
        }
        static string Value(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

        Put(Text("対象", true), 0, 0);
        Put(Text("シングルクリック", true), 0, 1);
        Put(Text("ダブルクリック", true), 0, 2);
        Put(Text("中クリック", true), 0, 3);

        Put(Text("リンク"), 1, 0);
        var linkSingle = Choice(ClickActions.LinkChoices, current.LinkSingle, "リンクのシングルクリック", 1, 1);
        var linkDouble = Choice(ClickActions.LinkChoices, current.LinkDouble, "リンクのダブルクリック", 1, 2);
        var linkMiddle = Choice(ClickActions.LinkChoices, current.LinkMiddle, "リンクの中クリック", 1, 3);

        Put(Text("仮想フォルダ"), 2, 0);
        var folderSingle = Choice(ClickActions.FolderChoices, current.FolderSingle, "仮想フォルダのシングルクリック", 2, 1);
        var folderDouble = Choice(ClickActions.FolderChoices, current.FolderDouble, "仮想フォルダのダブルクリック", 2, 2);
        var folderMiddle = Choice(ClickActions.FolderChoices, current.FolderMiddle, "仮想フォルダの中クリック", 2, 3);

        Put(Text("タブ"), 3, 0);
        Put(Text("切り替え（固定）", muted: true), 3, 1);
        var tabDouble = Choice(ClickActions.TabChoices, current.TabDouble, "タブのダブルクリック", 3, 2);
        var tabMiddle = Choice(ClickActions.TabChoices, current.TabMiddle, "タブの中クリック", 3, 3);

        Put(Text("デスクの空白"), 4, 0);
        Put(Text("選択を解除（固定）", muted: true), 4, 1);
        var emptyDouble = Choice(ClickActions.EmptyChoices, current.EmptyDouble, "空白のダブルクリック", 4, 2);
        var emptyMiddle = Choice(ClickActions.EmptyChoices, current.EmptyMiddle, "空白の中クリック", 4, 3);

        var note = new TextBlock
        {
            Margin = new Thickness(26, 4, 22, 0), FontSize = 11, Foreground = DialogTheme.Muted(dialog), TextWrapping = TextWrapping.Wrap,
            Text = "同じ動作を複数のマスに設定できます。シングルとダブルが同じ動作のときは、ダブルクリックでも1回だけ実行します。" +
                   "「まとめて開く」は開く前に確認します。中ボタンを押したままホイールを回した場合（呼び出し操作）は、中クリックとして扱いません。"
        };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(22, 14, 22, 16) };
        var cancel = new Button { Content = "キャンセル", MinWidth = 96, Height = 32, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        var ok = new Wpf.Ui.Controls.Button { Content = "確定", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) =>
        {
            result = new ClickActions(Value(linkSingle), Value(linkDouble), Value(linkMiddle),
                Value(folderSingle), Value(folderDouble), Value(folderMiddle),
                Value(tabDouble), Value(tabMiddle), Value(emptyDouble), Value(emptyMiddle));
            dialog.Close();
        };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);

        var body = new StackPanel();
        body.Children.Add(grid);
        body.Children.Add(note);
        body.Children.Add(footer);
        dialog.Content = DialogTheme.TaskFrame(dialog, body, "対象ごとに、クリックの種類で何をするかを選びます");
        dialog.ShowDialog();
        return result;
    }
}
