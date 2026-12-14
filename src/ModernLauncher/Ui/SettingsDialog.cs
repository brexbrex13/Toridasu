using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Models;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace ModernLauncher.Ui;

/// <summary>Everything the user can set, edited as one copy and applied together with OK.</summary>
internal sealed record SettingsValues(
    bool DarkTheme, string Theme, string TabPlacement, bool WrapTabs,
    ClickActions Clicks,
    string FolderOpenMode, string? FilerPath, string FilerArguments,
    bool StartWithWindows, string Hotkey, string MouseCall, bool SwitchToRunning, string ImageOpenMode,
    string TabColorStyle = "Fill")
{
    public static SettingsValues From(LauncherState state, bool startWithWindows) => new(
        state.DarkTheme, state.Theme, state.TabPlacement, state.WrapTabs,
        ClickActions.From(state),
        state.FolderOpenMode, state.FilerPath, state.FilerArguments,
        startWithWindows, state.Hotkey, state.MouseCall, state.SwitchToRunning, state.ImageOpenMode, state.TabColorStyle);

    public void ApplyTo(LauncherState state)
    {
        state.DarkTheme = DarkTheme;
        state.Theme = Theme;
        state.TabPlacement = TabPlacement;
        state.WrapTabs = WrapTabs;
        Clicks.ApplyTo(state);
        state.FolderOpenMode = FolderOpenMode;
        state.FilerPath = string.IsNullOrWhiteSpace(FilerPath) ? null : FilerPath.Trim();
        state.FilerArguments = string.IsNullOrWhiteSpace(FilerArguments) ? "\"%1\"" : FilerArguments.Trim();
        state.Hotkey = Hotkey;
        state.MouseCall = MouseCall;
        state.SwitchToRunning = SwitchToRunning;
        state.TabColorStyle = TabColorStyle == "Dot" ? "Dot" : "Fill";
        state.ImageOpenMode = ImageOpenMode == "App" ? "App" : "Viewer";
    }
}

internal sealed record DataFolderActions(string Location, Action Open);

internal static class SettingsDialog
{
    internal static readonly (string, string)[] TabActionChoices =
        { ("何もしない", "None"), ("名前を変更", "Rename"), ("まとめて開く", "OpenAll") };

    internal static readonly (string Label, string Value)[] FolderModeChoices =
    {
        ("エクスプローラーで開く", FolderModes.Explorer), ("中身をここで見る", FolderModes.Browse), ("ファイラーで開く", FolderModes.Filer)
    };

    public static SettingsValues? Show(Window owner, SettingsValues current, DataFolderActions data,
        Action<string, bool>? preview = null)
    {
        SettingsValues? result = null;
        var dialog = new Window
        {
            Owner = owner, Title = "設定", Width = 640, Height = 620, MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var rows = new StackPanel { Margin = new Thickness(22, 0, 22, 8) };

        var sections = new List<TextBlock>();
        void Section(string title)
        {
            var header = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 18, 0, 6) };
            sections.Add(header);
            rows.Children.Add(header);
        }

        ComboBox Choice<T>(string label, (string Text, T Value)[] options, T selected, string? note = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var box = new ComboBox { Width = 210, Tag = label };
            foreach (var (optionText, value) in options)
                box.Items.Add(new ComboBoxItem { Content = optionText, Tag = value });
            box.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, selected)));
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            if (note is not null)
                text.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = DialogTheme.Muted(dialog), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(text);
            rows.Children.Add(row);
            return box;
        }
        static T Value<T>(ComboBox box) => (T)((ComboBoxItem)box.SelectedItem).Tag;

        Section("外観");
        var colors = Choice("配色", Palette.Choices, current.Theme,
            "目にやさしい: 暖色でまぶしさを抑えた配色。クラシック: 以前の紺・ベージュ");
        var theme = Choice("明るさ", new[] { ("ダーク", true), ("ライト", false) }, current.DarkTheme,
            "選ぶとすぐに画面に反映されます。保存しなければ元に戻ります");
        // Try a look before keeping it: each choice repaints at once, and closing without saving puts the old one back.
        void Preview() => preview?.Invoke(Value<string>(colors), Value<bool>(theme));
        colors.SelectionChanged += (_, _) => Preview();
        theme.SelectionChanged += (_, _) => Preview();
        dialog.Closed += (_, _) => { if (result is null) preview?.Invoke(current.Theme, current.DarkTheme); };
        var placement = Choice("タブの位置", new[] { ("上", "Top"), ("下", "Bottom"), ("左", "Left"), ("右", "Right") }, current.TabPlacement);
        var tabColor = Choice("タブの色の付け方", new[] { ("タブ全体に色を付ける", "Fill"), ("名前の横に点を付ける", "Dot") }, current.TabColorStyle,
            "タブの右クリック「色」で選んだ色の見せ方");

        Section("呼び出し");
        var hotkeyRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var hotkeyBox = new TextBox { Width = 210, Text = current.Hotkey.Length == 0 ? "なし" : current.Hotkey,
            IsReadOnly = true, IsReadOnlyCaretVisible = false, Tag = "Hotkey", VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(hotkeyBox, "呼び出しキー");
        var hotkey = current.Hotkey;
        hotkeyBox.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Tab or Key.Escape) return;
            e.Handled = true;
            if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                hotkey = "";
                hotkeyBox.Text = "なし";
                return;
            }
            if (Services.HotkeyText.Format(Keyboard.Modifiers, key) is not { } text) return;
            if (Services.HotkeyText.TryParse(text, out uint _, out uint _)) { hotkey = text; hotkeyBox.Text = text; }
            else hotkeyBox.Text = text + "（Ctrl・Alt・Win と組み合わせてください）";
        };
        hotkeyBox.LostKeyboardFocus += (_, _) => hotkeyBox.Text = hotkey.Length == 0 ? "なし" : hotkey;
        DockPanel.SetDock(hotkeyBox, Dock.Right);
        hotkeyRow.Children.Add(hotkeyBox);
        var hotkeyText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        hotkeyText.Children.Add(new TextBlock { Text = "呼び出しキー" });
        hotkeyText.Children.Add(new TextBlock { Text = "欄を選んでキーを押します。Backspace で「なし」", FontSize = 11,
            Foreground = DialogTheme.Muted(dialog), TextWrapping = TextWrapping.Wrap });
        hotkeyRow.Children.Add(hotkeyText);
        rows.Children.Add(hotkeyRow);
        var mouse = Choice("マウスでの呼び出し", new[]
        {
            ("右／中ボタン＋ホイール", "Both"), ("右ボタン＋ホイール", "Right"), ("中ボタン＋ホイール", "Middle"), ("使わない", "None")
        }, current.MouseCall, "ボタンを押したままホイールを回します");

        Section("操作");
        var wrap = Choice("ホイールでタブの端まで来たら", new[] { ("最初に戻る", true), ("止まる", false) }, current.WrapTabs);
        var running = Choice("起動中のアプリのリンク", new[] { ("その画面に切り替える", true), ("毎回新しく起動する", false) },
            current.SwitchToRunning, "切り替えるときも、Shift+クリックで新しく起動できます");
        // Every click setting lives in one table ("クリック操作…"), so this list stays short.
        var clicks = current.Clicks;
        var clickRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var clickButton = new Button { Content = "クリック操作…", Width = 210, Height = 32, Tag = "ClickSettings" };
        DockPanel.SetDock(clickButton, Dock.Right);
        clickRow.Children.Add(clickButton);
        var clickText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        clickText.Children.Add(new TextBlock { Text = "クリック操作", TextWrapping = TextWrapping.Wrap });
        var clickSummary = new TextBlock { Text = ClickActions.Summary(clicks), FontSize = 11, Foreground = DialogTheme.Muted(dialog),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        clickText.Children.Add(clickSummary);
        clickRow.Children.Add(clickText);
        rows.Children.Add(clickRow);
        clickButton.Click += (_, _) =>
        {
            if (ClickSettingsDialog.Show(dialog, clicks) is not { } chosen) return;
            clicks = chosen;
            clickSummary.Text = ClickActions.Summary(clicks);
        };

        Section("フォルダ");
        var mode = Choice("実フォルダのリンクの開き方", FolderModeChoices, current.FolderOpenMode,
            "リンクごとの設定（右クリック → 開き方）が優先されます");
        var images = Choice("画像をクリックしたとき", new[] { ("ここで見る", "Viewer"), ("標準アプリで開く", "App") }, current.ImageOpenMode,
            "「中身をここで見る」の画像。右クリックからはどちらでも開けます");
        rows.Children.Add(new TextBlock { Text = "ファイラー（実行ファイル）", Margin = new Thickness(0, 8, 0, 4) });
        var filerRow = new DockPanel();
        var browse = new Button { Content = "参照…", Width = 72, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        filerRow.Children.Add(browse);
        var filer = new TextBox { Text = current.FilerPath ?? "", Tag = "FilerPath" };
        System.Windows.Automation.AutomationProperties.SetName(filer, "ファイラーのパス");
        filerRow.Children.Add(filer);
        rows.Children.Add(filerRow);
        browse.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Filter = "プログラム (*.exe)|*.exe|すべてのファイル (*.*)|*.*", Title = "ファイラーを選ぶ" };
            if (pick.ShowDialog(dialog) == true) filer.Text = pick.FileName;
        };
        rows.Children.Add(new TextBlock { Text = "引数（%1 がフォルダのパスになります）", Margin = new Thickness(0, 8, 0, 4) });
        var arguments = new TextBox { Text = current.FilerArguments, Tag = "FilerArguments" };
        System.Windows.Automation.AutomationProperties.SetName(arguments, "ファイラーの引数");
        rows.Children.Add(arguments);

        Section("起動");
        var startup = Choice("Windows の起動時に起動", new[] { ("する（トレイに常駐）", true), ("しない", false) }, current.StartWithWindows);

        Section("データ");
        var location = new TextBlock { Text = data.Location, FontSize = 11, Foreground = DialogTheme.Muted(dialog),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Tag = "DataLocation" };
        rows.Children.Add(new TextBlock { Text = "設定と保管庫は exe の隣の data フォルダに保存しています。" +
            "exe と data フォルダをまとめてコピーすれば、別の場所やPCへ移せます。", TextWrapping = TextWrapping.Wrap });
        rows.Children.Add(location);
        var dataButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var openData = new Button { Content = "データフォルダを開く", Height = 30, Padding = new Thickness(12, 2, 12, 2) };
        openData.Click += (_, _) => data.Open();
        dataButtons.Children.Add(openData);
        rows.Children.Add(dataButtons);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(22, 10, 22, 16) };
        var cancel = new Button { Content = "キャンセル", MinWidth = 96, Height = 32, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        var ok = new Wpf.Ui.Controls.Button { Content = "保存", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) =>
        {
            result = new SettingsValues(Value<bool>(theme), Value<string>(colors), Value<string>(placement), Value<bool>(wrap),
                clicks,
                Value<string>(mode), filer.Text, arguments.Text, Value<bool>(startup),
                hotkey, Value<string>(mouse), Value<bool>(running), Value<string>(images), Value<string>(tabColor));
            dialog.Close();
        };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);

        var body = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // Side list of the section headings: jump without scrolling through every setting.
        var nav = new StackPanel { Width = 104, Margin = new Thickness(14, 0, 0, 8), Tag = "SettingsNav" };
        foreach (var header in sections)
        {
            var jump = new Button { Content = header.Text, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                Height = 30, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(10, 0, 10, 0),
                Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
            jump.Click += (_, _) => scroll.ScrollToVerticalOffset(
                scroll.VerticalOffset + header.TranslatePoint(new System.Windows.Point(0, 0), scroll).Y);
            nav.Children.Add(jump);
        }
        DockPanel.SetDock(nav, Dock.Left);
        body.Children.Add(nav);
        body.Children.Add(scroll);
        dialog.Content = DialogTheme.TaskFrame(dialog, body, "変更は「保存」で反映されます");
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.OriginalSource is not ComboBox { IsDropDownOpen: true }) { dialog.Close(); e.Handled = true; }
        };
        dialog.ShowDialog();
        return result;
    }
}
