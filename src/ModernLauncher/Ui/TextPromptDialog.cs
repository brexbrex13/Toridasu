using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Brushes = System.Windows.Media.Brushes;
using Orientation = System.Windows.Controls.Orientation;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Color = System.Windows.Media.Color;

namespace ModernLauncher.Ui;

internal static class TextPromptDialog
{
    public static string? Ask(Window owner, string title, string caption, string initial = "", bool allowEmpty = false)
    {
        var dialog = new Window
        {
            Owner = owner,
            Title = title,
            Width = 390,
            Height = 196,
            MinWidth = 340,
            MinHeight = 196,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(29, 36, 48)),
            Foreground = Brushes.White,
            ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = caption,
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });
        var input = new TextBox { Text = initial };
        root.Children.Add(input);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 15, 0, 0)
        };
        var cancel = new Button { Content = "キャンセル", Width = 100, Height = 31, IsCancel = true };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        var ok = new Wpf.Ui.Controls.Button { Content = "確定", Width = 90, Height = 31, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) => { if (allowEmpty || !string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        root.Children.Add(row);
        dialog.Content = root;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    /// <summary>
    /// "ワークスペースを追加": a name, or a folder picked with the button, which also fills in the name.
    /// Returns null when cancelled.
    /// </summary>
    /// <summary>Returned as the folder when the user chose to build the workspace from the windows now open.</summary>
    public const string FromScreen = "::screen::";

    public static (string Name, string? Folder)? AskWorkspace(Window owner)
    {
        var dialog = new Window
        {
            Owner = owner, Title = "ワークスペースを追加", Width = 560, SizeToContent = SizeToContent.Height, MinWidth = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(29, 36, 48)), Foreground = Brushes.White, ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "ワークスペースの名前", Margin = new Thickness(0, 0, 0, 10) });
        var input = new TextBox { Tag = "WorkspaceName" };
        root.Children.Add(input);
        string? folder = null;
        var folderNote = new TextBlock { Margin = new Thickness(0, 8, 0, 0), FontSize = 12, Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap, Text = "案件のフォルダを選ぶと、フォルダ名を名前にして、中のファイル・フォルダ（24件まで）を並べます。" };
        root.Children.Add(folderNote);
        var row = new DockPanel { Margin = new Thickness(0, 15, 0, 0), LastChildFill = false };
        var browse = new Button { Content = "フォルダから作る…", Height = 31, Padding = new Thickness(12, 0, 12, 0), Tag = "FromFolder" };
        browse.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "ワークスペースの基準にするフォルダを選ぶ" };
            if (pick.ShowDialog(dialog) != true) return;
            folder = pick.FolderName;
            var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder));
            input.Text = string.IsNullOrWhiteSpace(name) ? folder : name;
            folderNote.Text = "基準フォルダ: " + folder;
            input.Focus();
            input.SelectAll();
        };
        DockPanel.SetDock(browse, Dock.Left);
        row.Children.Add(browse);
        var screen = new Button { Content = "今の画面から作る…", Height = 31, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0),
            Tag = "FromScreen", ToolTip = "作ったあと、今開いている窓から画面配置に入れるものを選びます" };
        screen.Click += (_, _) =>
        {
            folder = FromScreen;
            folderNote.Text = "作ったあと、今開いている窓から画面配置に入れるものを選びます。";
            if (string.IsNullOrWhiteSpace(input.Text)) input.Text = "作業画面";
            input.Focus();
            input.SelectAll();
        };
        DockPanel.SetDock(screen, Dock.Left);
        row.Children.Add(screen);
        var ok = new Wpf.Ui.Controls.Button { Content = "確定", Width = 90, Height = 31, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        var cancel = new Button { Content = "キャンセル", Width = 100, Height = 31, IsCancel = true };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        DockPanel.SetDock(ok, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        row.Children.Add(ok);
        row.Children.Add(cancel);
        root.Children.Add(row);
        dialog.Content = root;
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? (input.Text.Trim(), folder) : null;
    }
}
