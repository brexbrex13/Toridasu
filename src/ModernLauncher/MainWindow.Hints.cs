using System.Windows;
using System.Windows.Controls;
using ModernLauncher.Models;
using ModernLauncher.Services;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace ModernLauncher;

/// <summary>
/// Visible entry points for operations that otherwise have no on-screen hint.
/// The first-run tour dims the window and lights one part at a time with a short note; it can be skipped and replayed from "…".
/// </summary>
public partial class MainWindow
{
    private int? _tourStep;

    internal bool IsTourOpen => _tourStep.HasValue;
    internal int? TourStep => _tourStep;
    internal int TourLength => TourStops().Length;

    private sealed record TourStop(Func<FrameworkElement?> Target, string Title, string Text);

    private TourStop[] TourStops() =>
    [
        new(() => GroupHost, "ここがデスクです",
            "ファイル・フォルダ・URL をここへドロップするか、コピーしてから Ctrl⁠+⁠V で登録します。アイコンはドラッグして好きなマスに置けます。"),
        new(() => GroupHost, "右クリックでメニュー",
            "デスクやアイコンを右クリックすると、リンクや付箋の追加・編集・仮想フォルダ・「まとめて開く」などが選べます。"),
        new(() => TabStrip, "ワークスペース（タブ）",
            "用途ごとにデスクを分けられます。右端の「＋」で追加、右クリックで名前・色・並べ替え。アイコンをタブへドラッグすると移動できます。"),
        new(() => SearchBox, "検索",
            "登録したリンクと、登録したフォルダの中を探せます。「!」で始めるとコマンドになります。"),
        new(() => null, "いつでも呼び出せます",
            (string.IsNullOrWhiteSpace(_state.Hotkey) ? "" : _state.Hotkey.Replace("+", "⁠+⁠") + "、または") +
            "右／中ボタンを押しながらホイールで、この画面を呼び出せます（設定で変更できます）。このツアーは「…」からもう一度見られます。")
    ];

    /// <summary>Starts the tour at its first step. Shown once on first use, and again from "…" → 使い方ツアー.</summary>
    internal void StartTour()
    {
        _tourStep = 0;
        // Wait for the layout so the lit parts have their real size.
        Dispatcher.BeginInvoke(RenderTour, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal void StepTour(int delta)
    {
        if (_tourStep is not { } step) return;
        var next = step + delta;
        if (next >= TourStops().Length) { EndTour(); return; }
        _tourStep = Math.Max(0, next);
        RenderTour();
    }

    internal void EndTour()
    {
        if (!_tourStep.HasValue) return;
        _tourStep = null;
        TourHost.Children.Clear();
        TourHost.Visibility = Visibility.Collapsed;
        if (!_state.HintsSeen) Mutate(s => s.HintsSeen = true, "使い方ツアーは「…」からいつでも見られます");
    }

    private void OnTourHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_tourStep.HasValue) RenderTour();
    }

    private void RenderTour()
    {
        TourHost.Children.Clear();
        if (_tourStep is not { } step) { TourHost.Visibility = Visibility.Collapsed; return; }
        TourHost.Visibility = Visibility.Visible;
        TourHost.UpdateLayout();
        var stops = TourStops();
        var stop = stops[step];
        double width = TourHost.ActualWidth, height = TourHost.ActualHeight;
        if (width <= 0 || height <= 0) return;

        Rect? hole = null;
        if (stop.Target() is { IsVisible: true, ActualWidth: > 0 } target)
        {
            var origin = target.TranslatePoint(new System.Windows.Point(), TourHost);
            var r = new Rect(origin, new System.Windows.Size(target.ActualWidth, target.ActualHeight));
            r.Inflate(4, 4);
            r.Intersect(new Rect(2, 2, width - 4, height - 4));
            if (!r.IsEmpty) hole = r;
        }

        var whole = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, height), 15, 15);
        System.Windows.Media.Geometry shadeShape = hole is { } h
            ? new System.Windows.Media.CombinedGeometry(System.Windows.Media.GeometryCombineMode.Exclude, whole,
                new System.Windows.Media.RectangleGeometry(h, 10, 10))
            : whole;
        TourHost.Children.Add(new System.Windows.Shapes.Path
        {
            Data = shadeShape, Tag = "TourShade",
            Fill = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(_state.DarkTheme ? (byte)170 : (byte)140, 0, 0, 0))
        });
        var canvas = new Canvas();
        TourHost.Children.Add(canvas);
        if (hole is { } lit)
        {
            var ring = new Border
            {
                Width = lit.Width, Height = lit.Height, CornerRadius = new CornerRadius(10),
                BorderBrush = Pal("AccentBrush"), BorderThickness = new Thickness(2), IsHitTestVisible = false
            };
            Canvas.SetLeft(ring, lit.Left); Canvas.SetTop(ring, lit.Top);
            canvas.Children.Add(ring);
            // Clicks on the lit part are held back too, so the tour cannot be left half way by accident.
            var guard = new Border { Width = lit.Width, Height = lit.Height, Background = System.Windows.Media.Brushes.Transparent };
            Canvas.SetLeft(guard, lit.Left); Canvas.SetTop(guard, lit.Top);
            canvas.Children.Add(guard);
        }

        var (card, next) = BuildTourCard(stop, step, stops.Length);
        var cardWidth = Math.Min(360, width - 32);
        card.Width = cardWidth;
        card.Measure(new System.Windows.Size(cardWidth, double.PositiveInfinity));
        var cardHeight = card.DesiredSize.Height;
        double left, top;
        if (hole is { } spot)
        {
            const double gap = 12;
            var below = spot.Bottom + gap;
            var above = spot.Top - gap - cardHeight;
            // A part too tall to leave room beside it (the desk) gets the card inside its lower part.
            top = below + cardHeight <= height - 12 ? below
                : above >= 12 ? above
                : Math.Max(12, spot.Bottom - cardHeight - 24);
            left = spot.Width > width * 0.6
                ? (width - cardWidth) / 2
                : Math.Clamp(spot.Left + 16, 16, Math.Max(16, width - cardWidth - 16));
        }
        else
        {
            left = (width - cardWidth) / 2;
            top = Math.Max(12, (height - cardHeight) / 2);
        }
        Canvas.SetLeft(card, left); Canvas.SetTop(card, top);
        canvas.Children.Add(card);
        next.Loaded += (_, _) => next.Focus();
    }

    private (Border Card, Button Next) BuildTourCard(TourStop stop, int step, int count)
    {
        var rows = new StackPanel();
        rows.Children.Add(new TextBlock { Text = $"{step + 1} / {count}", FontSize = 11, Foreground = Pal("MutedBrush"),
            Margin = new Thickness(0, 0, 0, 2) });
        rows.Children.Add(new TextBlock { Text = stop.Title, FontSize = 16, FontWeight = FontWeights.SemiBold,
            Foreground = Pal("TextBrush"), Margin = new Thickness(0, 0, 0, 6) });
        rows.Children.Add(new TextBlock { Text = stop.Text, TextWrapping = TextWrapping.Wrap, Foreground = Pal("TextBrush"),
            FontSize = 13, LineHeight = 20 });

        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        var skip = MakeButton("スキップ", 0, 30);
        skip.Padding = new Thickness(10, 3, 10, 3);
        skip.Background = System.Windows.Media.Brushes.Transparent;
        skip.Foreground = Pal("MutedBrush");
        skip.Tag = "TourSkip";
        skip.Click += (_, _) => EndTour();
        DockPanel.SetDock(skip, Dock.Left);
        buttons.Children.Add(skip);

        var last = step == count - 1;
        var next = MakeButton(last ? "はじめる" : "次へ", 0, 30);
        next.Padding = new Thickness(16, 3, 16, 3);
        next.Background = Pal("AccentBrush");
        next.Foreground = Pal("OnAccentBrush");
        next.Tag = "TourNext";
        next.Click += (_, _) => StepTour(1);
        DockPanel.SetDock(next, Dock.Right);
        buttons.Children.Add(next);
        if (step > 0)
        {
            var back = MakeButton("戻る", 0, 30);
            back.Padding = new Thickness(12, 3, 12, 3);
            back.Margin = new Thickness(0, 0, 6, 0);
            back.Tag = "TourBack";
            back.Click += (_, _) => StepTour(-1);
            DockPanel.SetDock(back, Dock.Right);
            buttons.Children.Add(back);
        }
        rows.Children.Add(buttons);

        var card = new Border
        {
            Child = rows, Padding = new Thickness(18, 14, 18, 14), CornerRadius = new CornerRadius(14),
            Background = Pal("ControlBrush"), BorderBrush = Pal("LineBrush"), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6,
                Opacity = _state.DarkTheme ? 0.35 : 0.2, Color = System.Windows.Media.Colors.Black },
            Tag = "TourCard"
        };
        return (card, next);
    }

    /// <summary>An empty desk says what to do and offers the ways to add something.</summary>
    private StackPanel BuildEmptyDeskGuide(Guid pageId, LauncherGroup desk, Guid? folderId)
    {
        var guide = new StackPanel { Margin = new Thickness(20), Tag = "EmptyDeskGuide" };
        guide.Children.Add(new TextBlock { Text = "ファイル・フォルダ・URL をここへドロップすると登録できます。",
            Foreground = Foreground, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        guide.Children.Add(new TextBlock { Text = "右クリックでもメニューを開けます。", FontSize = 12,
            Foreground = Pal("MutedBrush"), Margin = new Thickness(0, 4, 0, 12) });
        var buttons = new WrapPanel();
        var link = MakeButton("リンクを追加", 0, 32);
        link.Padding = new Thickness(12, 4, 12, 4);
        link.Click += (_, _) => AddManualItem(pageId, desk.Id);
        buttons.Children.Add(link);
        if (DeskLayout.Depth(CurrentPage, desk) < DeskLayout.MaxFolderDepth)
        {
            var folder = MakeButton("仮想フォルダを追加", 0, 32);
            folder.Padding = new Thickness(12, 4, 12, 4);
            folder.Click += (_, _) => AddDeskFolder(folderId);
            buttons.Children.Add(folder);
        }
        var sticky = MakeButton("付箋を追加", 0, 32);
        sticky.Padding = new Thickness(12, 4, 12, 4);
        sticky.Click += (_, _) => AddSticky(pageId, desk.Id);
        buttons.Children.Add(sticky);
        foreach (FrameworkElement action in buttons.Children) action.Margin = new Thickness(0, 0, 8, 6);
        guide.Children.Add(buttons);
        return guide;
    }
}
