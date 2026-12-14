using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Models;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace ModernLauncher.Ui;

/// <summary>What the layout editor needs from the launcher, so it can be checked without real windows.</summary>
internal sealed record LayoutEditActions(
    IReadOnlyList<LauncherItem> Links,
    Func<IReadOnlyList<LayoutCandidate>> OpenWindows,
    Action<LayoutWindow, Action<string>> TryPlace);

/// <summary>
/// "画面配置を編集": one row per window — what to open, how, where and how big. Rows can be filled from an open
/// window or from this workspace's links, and tried on the spot. Nothing is saved until "保存".
/// </summary>
internal static class LayoutEditDialog
{
    private sealed record Row(Guid Id, CheckBox Enabled, TextBox Name, TextBox Target, ComboBox Mode, TextBox X, TextBox Y, TextBox Width,
        TextBox Height, CheckBox Maximized, TextBlock Status, FrameworkElement Card);

    private static readonly (string Text, string Value)[] Modes =
        { ("通常", LayoutModes.Normal), ("ブラウザーの新しい窓", LayoutModes.BrowserWindow) };

    public static List<LayoutWindow>? Show(Window owner, string workspace, IReadOnlyList<LayoutWindow> current, LayoutEditActions actions,
        Action<Window>? onShown = null)
    {
        List<LayoutWindow>? result = null;
        var dialog = new Window
        {
            Owner = owner, Title = "画面配置を編集", Width = 760, Height = 640, MinHeight = 360, MinWidth = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.CanResize, ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var list = new StackPanel { Margin = new Thickness(22, 0, 22, 8) };
        var empty = new TextBlock
        {
            Text = "まだ窓がありません。「行を追加」か、タブの右クリック「今の画面を取り込む…」で追加できます。",
            TextWrapping = TextWrapping.Wrap, Foreground = DialogTheme.Muted(dialog), Margin = new Thickness(0, 4, 0, 4)
        };
        list.Children.Add(empty);
        var rows = new List<Row>();
        // Rows moved in from a link have no position yet; typing a number or taking one from a window gives them one.
        var positioned = current.ToDictionary(w => w.Id, w => w.HasPosition);

        TextBox Number(string tag, int value, double width = 64)
        {
            var box = new TextBox { Text = value.ToString(), Width = width, Tag = tag, Margin = new Thickness(4, 0, 10, 0),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Right };
            System.Windows.Automation.AutomationProperties.SetName(box, tag);
            return box;
        }
        TextBlock Caption(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Foreground = DialogTheme.Muted(dialog) };

        void Fill(Row row, LayoutCandidate window)
        {
            row.X.Text = window.Bounds.X.ToString();
            row.Y.Text = window.Bounds.Y.ToString();
            row.Width.Text = window.Bounds.Width.ToString();
            row.Height.Text = window.Bounds.Height.ToString();
            row.Maximized.IsChecked = window.Bounds.Maximized;
            positioned[row.Id] = true;
            if (row.Target.Text.Trim().Length == 0)
            {
                row.Target.Text = window.Target;
                row.Mode.SelectedIndex = window.OpenMode == LayoutModes.BrowserWindow ? 1 : 0;
            }
            if (row.Name.Text.Trim().Length == 0) row.Name.Text = MainWindow.CapturedName(window);
            row.Status.Text = "「" + window.Title + "」の位置を取り込みました";
        }

        void AddRow(LayoutWindow window)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1), BorderBrush = DialogTheme.Line(dialog), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 8), Margin = new Thickness(0, 0, 0, 8), Tag = "LayoutRow"
            };
            var stack = new StackPanel();
            var top = new DockPanel();
            var enabled = new CheckBox { Content = "使う", IsChecked = window.Enabled, Foreground = dialog.Foreground,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Tag = "Enabled" };
            DockPanel.SetDock(enabled, Dock.Left);
            top.Children.Add(enabled);
            var mode = new ComboBox { Width = 180, Margin = new Thickness(8, 0, 0, 0), Tag = "OpenMode" };
            foreach (var (text, value) in Modes) mode.Items.Add(new ComboBoxItem { Content = text, Tag = value });
            mode.SelectedIndex = window.OpenMode == LayoutModes.BrowserWindow ? 1 : 0;
            DockPanel.SetDock(mode, Dock.Right);
            top.Children.Add(mode);
            var pick = new Button { Content = "参照…", Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), Tag = "PickTarget" };
            DockPanel.SetDock(pick, Dock.Right);
            top.Children.Add(pick);
            var name = new TextBox { Text = window.Name ?? "", Width = 130, Margin = new Thickness(0, 0, 6, 0), Tag = "Name",
                ToolTip = "帯に出す名前。空欄なら起動先から付けます" };
            System.Windows.Automation.AutomationProperties.SetName(name, "名前");
            DockPanel.SetDock(name, Dock.Left);
            top.Children.Add(name);
            var target = new TextBox { Text = window.Target, Tag = "Target", ToolTip = "開くファイル・フォルダ・アプリのパス、またはURL" };
            System.Windows.Automation.AutomationProperties.SetName(target, "起動先（パスまたはURL）");
            top.Children.Add(target);
            pick.Click += (_, _) =>
            {
                var file = new Microsoft.Win32.OpenFileDialog { Title = "開くファイル・アプリを選ぶ", Filter = "すべてのファイル (*.*)|*.*" };
                if (file.ShowDialog(dialog) != true) return;
                target.Text = file.FileName;
                mode.SelectedIndex = 0;
                if (name.Text.Trim().Length == 0) name.Text = System.IO.Path.GetFileName(file.FileName);
            };
            stack.Children.Add(top);

            var place = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var x = Number("X", window.X);
            var y = Number("Y", window.Y);
            var width = Number("Width", window.Width);
            var height = Number("Height", window.Height);
            place.Children.Add(Caption("左"));
            place.Children.Add(x);
            place.Children.Add(Caption("上"));
            place.Children.Add(y);
            place.Children.Add(Caption("幅"));
            place.Children.Add(width);
            place.Children.Add(Caption("高さ"));
            place.Children.Add(height);
            var maximized = new CheckBox { Content = "最大化", IsChecked = window.Maximized, Foreground = dialog.Foreground,
                VerticalAlignment = VerticalAlignment.Center, Tag = "Maximized" };
            place.Children.Add(maximized);
            stack.Children.Add(place);

            var tools = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var status = new TextBlock { FontSize = 11, Foreground = DialogTheme.Muted(dialog), VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Tag = "Status" };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Button Tool(string text, string tag)
            {
                var button = new Button { Content = text, Height = 28, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0), Tag = tag };
                buttons.Children.Add(button);
                return button;
            }
            var capture = Tool("今の窓から…", "CaptureRow");
            var tryIt = Tool("試しに並べる", "TryRow");
            var remove = Tool("削除", "RemoveRow");
            DockPanel.SetDock(buttons, Dock.Right);
            tools.Children.Add(buttons);
            tools.Children.Add(status);
            stack.Children.Add(tools);
            card.Child = stack;

            positioned.TryAdd(window.Id, window.HasPosition);
            foreach (var box in new[] { x, y, width, height }) box.TextChanged += (_, _) => { if (box.IsKeyboardFocused) positioned[window.Id] = true; };
            maximized.Click += (_, _) => positioned[window.Id] = true;
            var row = new Row(window.Id, enabled, name, target, mode, x, y, width, height, maximized, status, card);
            capture.Click += (_, _) =>
            {
                var menu = DialogTheme.Menu(dialog);
                var open = actions.OpenWindows();
                if (open.Count == 0) menu.Items.Add(new MenuItem { Header = "開いている窓がありません", IsEnabled = false });
                foreach (var candidate in open)
                {
                    var choice = new MenuItem { Header = candidate.Title + "  （" + candidate.Program + "）" };
                    choice.Click += (_, _) => Fill(row, candidate);
                    menu.Items.Add(choice);
                }
                menu.PlacementTarget = capture;
                menu.IsOpen = true;
            };
            tryIt.Click += (_, _) =>
            {
                if (Read(row, out var error) is not { } trial) { status.Text = error; return; }
                status.Text = "並べています…";
                actions.TryPlace(trial, message => status.Text = message);
            };
            remove.Click += (_, _) =>
            {
                rows.Remove(row);
                list.Children.Remove(card);
                empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            rows.Add(row);
            list.Children.Add(card);
            empty.Visibility = Visibility.Collapsed;
        }
        foreach (var window in current) AddRow(window);

        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.IndianRed, Margin = new Thickness(22, 0, 22, 0), TextWrapping = TextWrapping.Wrap };
        var footer = new DockPanel { Margin = new Thickness(22, 10, 22, 16) };
        var add = new Button { Content = "行を追加 ▾", MinWidth = 110, Height = 32, Tag = "AddRow" };
        add.Click += (_, _) =>
        {
            var menu = DialogTheme.Menu(dialog);
            var blank = new MenuItem { Header = "空の行（手入力）" };
            blank.Click += (_, _) => AddRow(new LayoutWindow());
            menu.Items.Add(blank);
            if (actions.Links.Count > 0)
            {
                var fromLinks = new MenuItem { Header = "このタブのリンクから" };
                foreach (var link in actions.Links)
                {
                    var choice = new MenuItem { Header = link.Name };
                    choice.Click += (_, _) => AddRow(new LayoutWindow
                    {
                        Target = link.Target, Name = link.Name,
                        OpenMode = Windows.LayoutRunner.IsWeb(link.Target) ? LayoutModes.BrowserWindow : LayoutModes.Normal
                    });
                    fromLinks.Items.Add(choice);
                }
                menu.Items.Add(fromLinks);
            }
            menu.PlacementTarget = add;
            menu.IsOpen = true;
        };
        DockPanel.SetDock(add, Dock.Left);
        footer.Children.Add(add);
        var buttonsRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var cancel = new Button { Content = "キャンセル", MinWidth = 96, Height = 32, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        var ok = new Wpf.Ui.Controls.Button { Content = "保存", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) =>
        {
            var saved = new List<LayoutWindow>();
            foreach (var row in rows)
            {
                if (Read(row, out var problem) is not { } window)
                {
                    error.Text = problem;
                    row.Target.Focus();
                    return;
                }
                window.HasPosition = positioned.GetValueOrDefault(row.Id, true);
                saved.Add(window);
            }
            result = saved;
            dialog.Close();
        };
        buttonsRight.Children.Add(cancel);
        buttonsRight.Children.Add(ok);
        footer.Children.Add(buttonsRight);

        var bottom = new StackPanel();
        bottom.Children.Add(error);
        bottom.Children.Add(footer);
        var body = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = DialogTheme.TaskFrame(dialog, body,
            "「" + workspace + "」の画面配置。位置は画面のピクセル（左上が 0,0。複数モニターではマイナスもあります）");
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.OriginalSource is not ComboBox { IsDropDownOpen: true }) { dialog.Close(); e.Handled = true; }
        };
        dialog.Loaded += (_, _) => onShown?.Invoke(dialog);
        dialog.ShowDialog();
        return result;
    }

    /// <summary>The row as a layout window, or why it cannot be saved yet.</summary>
    private static LayoutWindow? Read(Row row, out string problem)
    {
        problem = "";
        static bool Int(TextBox box, out int value) => int.TryParse(box.Text.Trim(), out value);
        if (!Int(row.X, out var x) || !Int(row.Y, out var y) || !Int(row.Width, out var width) || !Int(row.Height, out var height))
        {
            problem = "左・上・幅・高さは整数で入力してください。";
            return null;
        }
        if (width < 100 || height < 60)
        {
            problem = "幅は100以上、高さは60以上にしてください。";
            return null;
        }
        return new LayoutWindow
        {
            Id = row.Id, Target = row.Target.Text.Trim(), Name = row.Name.Text.Trim().Length == 0 ? null : row.Name.Text.Trim(), OpenMode = (string)((ComboBoxItem)row.Mode.SelectedItem).Tag,
            X = x, Y = y, Width = width, Height = height, Maximized = row.Maximized.IsChecked == true, Enabled = row.Enabled.IsChecked == true
        };
    }
}
