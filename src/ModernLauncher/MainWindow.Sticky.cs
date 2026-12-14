using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ModernLauncher.Models;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using ToolTip = System.Windows.Controls.ToolTip;
using Brushes = System.Windows.Media.Brushes;

namespace ModernLauncher;

public partial class MainWindow
{
    internal bool AddSticky(Guid pageId, Guid groupId, Action<Window>? onShown = null)
        => ShowSticky(new LauncherItem { StickyColor = "#FBBF24" },
            s => FindGroup(s, pageId, groupId), onShown);

    private bool ShowSticky(LauncherItem item, Func<LauncherState, LauncherGroup>? destination, Action<Window>? onShown)
    {
        if (_dialogOpen) return false;
        _dialogOpen = true;
        try
        {
            return StickyDialog.Show(this, item, destination is not null, (title, body, color) =>
            {
                if (destination is null && title == item.Name && body == item.Memo && color == item.StickyColor) return true;
                return Mutate(s =>
                {
                    var note = destination is null ? FindItem(s, item.Id)! : new LauncherItem();
                    note.Name = title;
                    note.Memo = body;
                    note.StickyColor = color;
                    if (destination is not null) destination(s).Items.Add(note);
                }, destination is null ? "付箋を保存しました" : "付箋を追加しました");
            }, onShown);
        }
        finally { _dialogOpen = false; }
    }

    private static FrameworkElement StickyIcon(string color, double size, Thickness margin)
    {
        var paper = new Canvas { Width = 32, Height = 32 };
        void Shape(string data, System.Windows.Media.Brush fill, double opacity = 1) =>
            paper.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Fill = fill, Opacity = opacity });
        Shape("M5,2 H27 Q30,2 30,5 V21 L21,30 H5 Q2,30 2,27 V5 Q2,2 5,2 Z", BrushFor(color));
        Shape("M21,30 V24 Q21,21 24,21 H30 Z", Brushes.Black, .27);
        Shape("M8,10 H24 V12 H8 Z M8,16 H20 V18 H8 Z", Brushes.Black, .5);
        return new Viewbox { Child = paper, Width = size, Height = size, Margin = margin };
    }

    private static void SetStickyTip(Button button, LauncherItem item)
    {
        var panel = new StackPanel { MaxWidth = 340 };
        if (item.Name != StickyDialog.FirstLine(item.Memo))
            panel.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Text = item.Memo, TextWrapping = TextWrapping.Wrap, FontSize = 13,
            LineHeight = 20, MaxHeight = 160, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 6) });
        panel.Children.Add(new TextBlock { Text = "クリックで全文を表示・編集", Foreground = Pal("MutedBrush"), FontSize = 11 });
        button.ToolTip = new ToolTip { Content = new Border { BorderBrush = BrushFor(item.StickyColor!),
            BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Child = panel } };
        ToolTipService.SetInitialShowDelay(button, 300);
        ToolTipService.SetShowDuration(button, 30000);
        System.Windows.Automation.AutomationProperties.SetName(button, "付箋 " + item.Name);
    }

    private Button BuildSticky(LauncherItem item, DeskMetrics metrics, bool showName)
    {
        var stack = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        stack.Children.Add(StickyIcon(item.StickyColor!, metrics.IconSize, new Thickness(0, 0, 0, 3)));
        if (showName) stack.Children.Add(NameBlock(item.Name, metrics, Pal("TextBrush")));
        var button = new Button { Content = stack, Style = (Style)FindResource("TileButton"),
            Background = Brushes.Transparent, Tag = item.Id };
        SetStickyTip(button, item);
        button.Click += (_, _) => Launch(item);
        var menu = CreateMenu();
        AddMenu(menu, "付箋を編集…", () => EditItem(item.Id));
        var colors = new MenuItem { Header = "色" };
        foreach (var (name, value) in TabColors)
        {
            var choice = new MenuItem { Header = name, Icon = StickyIcon(value, 16, default),
                IsChecked = value.Equals(item.StickyColor, StringComparison.OrdinalIgnoreCase) };
            choice.Click += (_, _) =>
            {
                if (item.StickyColor != value) Mutate(s => FindItem(s, item.Id)!.StickyColor = value, "付箋の色を変更しました");
            };
            colors.Items.Add(choice);
        }
        menu.Items.Add(colors);
        menu.Items.Add(new Separator());
        AddMenu(menu, "削除", () => DeleteItem(item.Id));
        button.ContextMenu = menu;
        return button;
    }
}
