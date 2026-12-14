using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;

namespace ModernLauncher;

/// <summary>
/// A plain picture viewer over the launcher: one image at a time, ← → (or the wheel) for the others in
/// the same list, Esc to close. Nothing is edited; "標準アプリで開く" hands the file to the usual app.
/// </summary>
public partial class MainWindow
{
    internal const string ImageModeViewer = "Viewer";
    internal const string ImageModeApp = "App";

    private List<string>? _viewerFiles;
    private int _viewerIndex;
    private Image? _viewerImage;
    private TextBlock? _viewerTitle;
    private TextBlock? _viewerNote;
    private long _viewerGeneration;

    internal bool IsViewing => _viewerFiles is not null;
    internal string? ViewedFile => _viewerFiles?[_viewerIndex];
    internal bool IsViewerImageShown => _viewerImage?.Source is not null;

    internal void ViewImages(IReadOnlyList<string> files, int index)
    {
        if (files.Count == 0) return;
        _viewerFiles = files.ToList();
        _viewerIndex = Math.Clamp(index, 0, files.Count - 1);
        RenderGroups();
    }

    /// <summary>A picture from a desk link: its neighbours in the same folder come along for ← →.</summary>
    private void ViewImageWithNeighbours(string target)
    {
        var path = LauncherService.NormalizePath(target);
        var files = new List<string> { path };
        try
        {
            if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
                files = Directory.EnumerateFiles(folder).Where(ImageLoader.IsImage)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).Take(2000).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var at = files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (at < 0) { files.Insert(0, path); at = 0; }
        ViewImages(files, at);
    }

    internal void CloseViewer()
    {
        if (_viewerFiles is null) return;
        _viewerFiles = null;
        _viewerImage = null;
        _viewerGeneration++;
        RenderGroups();
    }

    internal void StepViewer(int step)
    {
        if (_viewerFiles is not { Count: > 1 } files) return;
        _viewerIndex = (_viewerIndex + step + files.Count) % files.Count;
        ShowViewerImage();
    }

    /// <summary>Opening an image the chosen way: here, or with the usual app.</summary>
    private void OpenImage(IReadOnlyList<string> files, int index)
    {
        if (_state.ImageOpenMode == ImageModeApp) OpenAndMaybeHide(files[index], "開けません: ");
        else ViewImages(files, index);
    }

    private void RenderViewerIfOpen()
    {
        if (_viewerFiles is null) return;
        var shade = new Grid { Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 12, 12, 14)), Tag = "ImageViewer", Focusable = true };
        shade.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shade.RowDefinitions.Add(new RowDefinition());
        var light = System.Windows.Media.Brushes.WhiteSmoke;

        var bar = new DockPanel { Margin = new Thickness(14, 10, 10, 6) };
        Button Tool(string glyph, string tip, Action action)
        {
            var button = IconButton(glyph, tip);
            button.Background = System.Windows.Media.Brushes.Transparent;
            button.Foreground = light;
            button.Margin = new Thickness(4, 0, 0, 0);
            button.Click += (_, _) => action();
            DockPanel.SetDock(button, Dock.Right);
            bar.Children.Add(button);
            return button;
        }
        Tool("", "閉じる（Esc）", CloseViewer);
        Tool("", "標準アプリで開く", () => { if (ViewedFile is { } file) OpenAndMaybeHide(file, "開けません: "); });
        Tool("", "ファイルの場所を開く", () =>
        {
            try { if (ViewedFile is { } file) LauncherService.ShowInFolder(file); }
            catch (Exception ex) { SetStatus("ファイルの場所を開けません: " + ex.Message, persistent: true); }
        });
        Tool("", "次の画像（→）", () => StepViewer(1));
        Tool("", "前の画像（←）", () => StepViewer(-1));
        _viewerTitle = new TextBlock { Foreground = light, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Tag = "ViewerTitle" };
        bar.Children.Add(_viewerTitle);
        shade.Children.Add(bar);

        var stage = new Grid { Margin = new Thickness(12, 0, 12, 12) };
        Grid.SetRow(stage, 1);
        _viewerImage = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Tag = "ViewerImage" };
        RenderOptions.SetBitmapScalingMode(_viewerImage, BitmapScalingMode.HighQuality);
        _viewerNote = new TextBlock { Foreground = light, FontSize = 13, HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        stage.Children.Add(_viewerImage);
        stage.Children.Add(_viewerNote);
        shade.Children.Add(stage);

        // Clicking the dark area beside the picture closes, like the folder cards; the wheel turns pages.
        stage.Background = System.Windows.Media.Brushes.Transparent;
        stage.MouseLeftButtonUp += (_, e) => { if (!ReferenceEquals(e.OriginalSource, _viewerImage)) { e.Handled = true; CloseViewer(); } };
        shade.PreviewMouseWheel += (_, e) => { e.Handled = true; StepViewer(e.Delta < 0 ? 1 : -1); };
        shade.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Right or Key.Down or Key.PageDown or Key.Space) { StepViewer(1); e.Handled = true; }
            else if (e.Key is Key.Left or Key.Up or Key.PageUp or Key.Back) { StepViewer(-1); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseViewer(); e.Handled = true; }
        };

        ModalHost.Children.Add(shade);
        ModalHost.Visibility = Visibility.Visible;
        ShowViewerImage();
        Dispatcher.BeginInvoke(new Action(() => { if (shade.IsLoaded) shade.Focus(); }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ShowViewerImage()
    {
        if (_viewerFiles is not { } files || _viewerImage is not { } image) return;
        var file = files[_viewerIndex];
        var generation = ++_viewerGeneration;
        if (_viewerTitle is not null)
            _viewerTitle.Text = files.Count > 1 ? $"{Path.GetFileName(file)}   {_viewerIndex + 1} / {files.Count}" : Path.GetFileName(file);
        if (_viewerNote is not null) _viewerNote.Text = "";
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = (int)Math.Max(800, Math.Max(ActualWidth, SystemParameters.PrimaryScreenWidth) * scale);
        image.Source = null;
        // Decoded on a worker thread; the result is put on screen by the UI thread.
        ImageLoader.LoadAsync(file, width).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation != _viewerGeneration || !ReferenceEquals(image, _viewerImage)) return;
            var picture = task.IsCompletedSuccessfully ? task.Result : null;
            image.Source = picture;
            if (picture is null && _viewerNote is not null)
                _viewerNote.Text = "この画像は表示できません。\n右上の「標準アプリで開く」から開けます。";
        })), TaskScheduler.Default);
    }
}
