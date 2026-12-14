using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Models;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ModernLauncher.Ui;

internal static class StickyDialog
{
    internal static string FirstLine(string? body)
    {
        var text = (body ?? "").AsSpan().TrimStart();
        var end = text.IndexOfAny('\r', '\n');
        return (end < 0 ? text : text[..end]).TrimEnd().ToString();
    }

    public static bool Show(Window owner, LauncherItem note, bool adding, Func<string, string, string, bool> save,
        Action<Window>? onShown)
    {
        var dialog = new Window
        {
            Owner = owner, Title = adding ? "付箋を追加" : "付箋を編集", ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 450, Height = 390, MinWidth = 400, MinHeight = 340
        };
        DialogTheme.Apply(dialog, owner);
        var root = new DockPanel { Margin = new Thickness(18) };
        void Add(FrameworkElement element, Dock dock = Dock.Top)
        {
            DockPanel.SetDock(element, dock);
            root.Children.Add(element);
        }
        Add(new TextBlock { Text = "見出し（省略時は本文の先頭行）", Margin = new Thickness(0, 0, 0, 5) });
        var title = new TextBox { Text = note.Name == FirstLine(note.Memo) ? "" : note.Name, Tag = "StickyTitle" };
        Add(title);
        var palette = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 9) };
        Add(palette);
        var color = note.StickyColor!;
        foreach (var (name, value) in MainWindow.TabColors)
        {
            var option = new RadioButton { Template = (ControlTemplate)owner.FindResource("StickySwatch"),
                Background = MainWindow.BrushFor(value), ToolTip = name, GroupName = "StickyColor",
                MinWidth = 0, Width = 42, Height = 33, Cursor = System.Windows.Input.Cursors.Hand,
                IsChecked = value.Equals(color, StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(option, name);
            option.Checked += (_, _) => color = value;
            palette.Children.Add(option);
        }
        Add(new TextBlock { Text = "本文", Margin = new Thickness(0, 0, 0, 5) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        Add(actions, Dock.Bottom);
        var body = new TextBox { Text = note.Memo ?? "", Tag = "StickyBody", AcceptsReturn = true,
            VerticalContentAlignment = VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(9), FontSize = 14 };
        root.Children.Add(body);
        var ok = new Wpf.Ui.Controls.Button { Content = "保存", Tag = "StickySave", Width = 90,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, ToolTip = "保存（Ctrl+Enter）" };
        actions.Children.Add(new Button { Content = "キャンセル", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        actions.Children.Add(ok);
        void Update() => ok.IsEnabled = !string.IsNullOrWhiteSpace(body.Text);
        body.TextChanged += (_, _) => Update();
        Update();
        void Commit()
        {
            if (!ok.IsEnabled) return;
            var name = title.Text.Trim();
            if (name.Length == 0) name = FirstLine(body.Text);
            if (save(name, body.Text, color)) dialog.DialogResult = true;
        }
        ok.Click += (_, _) => Commit();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Commit();
        };
        dialog.Content = root;
        dialog.Loaded += (_, _) => { body.Focus(); onShown?.Invoke(dialog); };
        return dialog.ShowDialog() == true;
    }
}
