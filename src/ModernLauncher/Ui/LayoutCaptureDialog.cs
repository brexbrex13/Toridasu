using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernLauncher.Windows;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher.Ui;

/// <summary>An open window, with what it most likely shows (a folder, a file of this workspace, a program, a web page).</summary>
internal sealed record LayoutCandidate(IntPtr Handle, string Title, string Program, string Target, string OpenMode,
    WindowPlacer.Bounds Bounds, bool Suggested);

/// <summary>"今の画面を取り込む": tick the open windows that belong to this workspace's screen layout.</summary>
internal static class LayoutCaptureDialog
{
    public static List<LayoutCandidate>? Show(Window owner, string workspace, IReadOnlyList<LayoutCandidate> candidates,
        Action<Window>? onShown = null)
    {
        List<LayoutCandidate>? result = null;
        var dialog = new Window
        {
            Owner = owner, Title = "今の画面を取り込む", Width = 560, Height = 560, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.CanResize, ShowInTaskbar = false
        };
        DialogTheme.Apply(dialog, owner);
        var rows = new StackPanel { Margin = new Thickness(22, 0, 22, 8) };
        rows.Children.Add(new TextBlock
        {
            Text = "「" + workspace + "」の画面配置に入れる窓を選んでください。今の位置と大きさを覚えます。" +
                   "すでに入っている窓は、位置だけ更新します。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        var boxes = new List<(CheckBox Box, LayoutCandidate Candidate)>();
        if (candidates.Count == 0)
            rows.Children.Add(new TextBlock { Text = "取り込める窓がありません。", Foreground = DialogTheme.Muted(dialog) });
        foreach (var candidate in candidates)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = candidate.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold });
            var target = candidate.Target.Length > 0 ? candidate.Target
                : candidate.OpenMode == Models.LayoutModes.BrowserWindow ? "ブラウザー（URLは編集で入力）" : "";
            text.Children.Add(new TextBlock
            {
                Text = candidate.Program + (target.Length > 0 ? " · " + target : "") +
                       $" · {candidate.Bounds.Width}×{candidate.Bounds.Height}" + (candidate.Bounds.Maximized ? "（最大化）" : ""),
                FontSize = 11, Foreground = DialogTheme.Muted(dialog), TextTrimming = TextTrimming.CharacterEllipsis
            });
            var box = new CheckBox { Content = text, IsChecked = candidate.Suggested, Margin = new Thickness(0, 4, 0, 4),
                Foreground = dialog.Foreground, Tag = "Capture" };
            boxes.Add((box, candidate));
            rows.Children.Add(box);
        }

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(22, 10, 22, 16) };
        var cancel = new Button { Content = "キャンセル", MinWidth = 96, Height = 32, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        var ok = new Wpf.Ui.Controls.Button { Content = "取り込む", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        ok.Click += (_, _) =>
        {
            result = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Candidate).ToList();
            dialog.Close();
        };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);
        var body = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = DialogTheme.TaskFrame(dialog, body, "ランチャーの窓は一覧に出ません");
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { dialog.Close(); e.Handled = true; } };
        dialog.Loaded += (_, _) => { ok.Focus(); onShown?.Invoke(dialog); };
        dialog.ShowDialog();
        return result;
    }
}
