using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher.Ui;

/// <summary>
/// A themed replacement for MessageBox: same results, but it follows the launcher's light/dark
/// colours and lets each button say what it does ("アプリも開く" rather than "はい").
/// </summary>
internal static class ConfirmDialog
{
    internal sealed record Choice(string Label, MessageBoxResult Result, bool Primary = false);

    public static MessageBoxResult Show(Window owner, string title, string message, params Choice[] choices)
    {
        // Closing or Esc means the most cautious answer: Cancel if offered, otherwise No.
        var cancel = choices.FirstOrDefault(c => c.Result == MessageBoxResult.Cancel)?.Result
            ?? choices.FirstOrDefault(c => c.Result == MessageBoxResult.No)?.Result
            ?? choices.Last().Result;
        var result = cancel;
        var dialog = new Window
        {
            Owner = owner, Title = title, Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, AllowsTransparency = false
        };
        DialogTheme.Apply(dialog, owner);
        var body = new StackPanel { Margin = new Thickness(22, 0, 22, 18) };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20 });
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        Button? focus = null;
        foreach (var choice in choices)
        {
            var button = new Wpf.Ui.Controls.Button
            {
                Content = choice.Label, MinWidth = 96, Height = 32, Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(8, 0, 0, 0), IsDefault = choice.Primary, IsCancel = choice.Result == cancel,
                Tag = choice.Result
            };
            if (choice.Primary)
            {
                button.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
                focus = button;
            }
            button.Click += (_, _) => { result = choice.Result; dialog.Close(); };
            row.Children.Add(button);
        }
        body.Children.Add(row);
        dialog.Content = DialogTheme.TaskFrame(dialog, body, "");
        dialog.Loaded += (_, _) => (focus ?? row.Children.OfType<Button>().Last()).Focus();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { result = cancel; dialog.Close(); e.Handled = true; }
        };
        dialog.ShowDialog();
        return result;
    }

    public static bool YesNo(Window owner, string title, string message, string yes = "はい", string no = "いいえ")
        => Show(owner, title, message, new Choice(no, MessageBoxResult.No),
            new Choice(yes, MessageBoxResult.Yes, Primary: true)) == MessageBoxResult.Yes;

    public static void Notify(Window owner, string title, string message)
        => Show(owner, title, message, new Choice("OK", MessageBoxResult.OK, Primary: true));
}
