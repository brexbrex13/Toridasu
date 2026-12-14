using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ModernLauncher.Ui;

internal static class DialogTheme
{
    public static void Apply(Window dialog, Window owner)
    {
        // Colors and control styles come from the app (palette + WPF-UI); only the icon-button style is the window's own.
        dialog.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "WindowBrush");
        dialog.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextBrush");
        if (owner.TryFindResource("ChromeButton") is Style chrome) dialog.Resources["ChromeButton"] = chrome;
        dialog.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable, Segoe UI");
    }

    public static Brush Muted(Window dialog) => dialog.TryFindResource("MutedBrush") as Brush ?? dialog.Foreground;
    public static Brush Surface(Window dialog) => dialog.TryFindResource("ControlBrush") as Brush ?? dialog.Background;

    /// <summary>Text color for buttons filled with AccentBrush.</summary>
    public static Brush OnAccent(Window dialog) => dialog.TryFindResource("OnAccentBrush") as Brush ?? Brushes.White;

    public static Brush Line(Window dialog) => dialog.TryFindResource("LineBrush") as Brush ?? Muted(dialog);

    public static System.Windows.Controls.ContextMenu Menu(Window dialog) => new() { FontFamily = dialog.FontFamily, FontSize = 13 };

    public static FrameworkElement TaskFrame(Window dialog, FrameworkElement body, string subtitle)
    {
        dialog.WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(dialog, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(dialog.ResizeMode == ResizeMode.NoResize ? 0 : 6),
            UseAeroCaptionButtons = false
        });
        var layout = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(22, 18, 16, 18), Background = Brushes.Transparent };
        var close = new Button { Content = "\uE8BB", Width = 30, Height = 30, Padding = new Thickness(4),
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            ToolTip = "閉じる", VerticalAlignment = VerticalAlignment.Top, Style = dialog.TryFindResource("ChromeButton") as Style };
        System.Windows.Automation.AutomationProperties.SetName(close, "閉じる");
        close.Click += (_, _) => dialog.Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = dialog.Title, FontSize = 20, FontWeight = FontWeights.SemiBold });
        heading.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Muted(dialog),
            Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(heading);
        header.MouseLeftButtonDown += (_, e) =>
        {
            for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
                if (source is System.Windows.Controls.Primitives.ButtonBase) return;
            if (e.LeftButton == MouseButtonState.Pressed) { e.Handled = true; dialog.DragMove(); }
        };
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
                if (source is System.Windows.Controls.ComboBox { IsDropDownOpen: true } or
                    DatePicker { IsDropDownOpen: true }) return;
            e.Handled = true;
            dialog.Close();
        };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(body);
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Child = layout };
        frame.SetResourceReference(Border.BackgroundProperty, "WindowBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "WindowBorderBrush");
        return frame;
    }
}
