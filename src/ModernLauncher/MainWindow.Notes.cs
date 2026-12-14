using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ModernLauncher.Models;
using ModernLauncher.Services;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using TextBox = System.Windows.Controls.TextBox;

namespace ModernLauncher;

/// <summary>
/// A short to-do list per workspace, in a panel beside the desk. Checking or adding is saved quietly;
/// deleting shows the undo toast.
/// </summary>
public partial class MainWindow
{
    private bool _focusNotesInput;

    private static bool IsWithinTag(DependencyObject? source, string tag)
    {
        for (; source is not null; source = source is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
            if (source is FrameworkElement { Tag: string value } && value == tag) return true;
        return false;
    }

    private double DeskViewportWidth() => Viewport.ActualWidth - (_state.NotesOpen ? LayoutPolicy.NotesWidth : 0);

    internal void ToggleNotes()
        => Mutate(s => s.NotesOpen = !s.NotesOpen, null);

    private void UpdateNotesButton()
    {
        var open = CurrentPage.Notes.Count(n => !n.Done);
        NotesButton.ToolTip = open > 0 ? $"チェックリスト（未完了 {open} 件）" : "チェックリスト";
        NotesButton.Background = _state.NotesOpen ? Pal("HoverBrush") : System.Windows.Media.Brushes.Transparent;
    }

    private Border BuildNotesPanel()
    {
        var page = CurrentPage;
        var pageId = page.Id;
        var layout = new DockPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var close = MakeButton("", 26, 26);
        close.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        close.Background = System.Windows.Media.Brushes.Transparent;
        close.Padding = new Thickness(4);
        close.ToolTip = "チェックリストを閉じる";
        System.Windows.Automation.AutomationProperties.SetName(close, "チェックリストを閉じる");
        close.Click += (_, _) => ToggleNotes();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var open = page.Notes.Count(n => !n.Done);
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.Inlines.Add(new System.Windows.Documents.Run("チェックリスト"));
        if (open > 0)
            title.Inlines.Add(new System.Windows.Documents.Run($"  未完了 {open}")
                { FontSize = 11, FontWeight = FontWeights.Normal, Foreground = Pal("MutedBrush") });
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var inputHost = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var input = new TextBox { Height = 32, Padding = new Thickness(10, 6, 10, 5), Tag = "NoteInput" };
        System.Windows.Automation.AutomationProperties.SetName(input, "やることを追加");
        var placeholder = new TextBlock { Text = "やることを追加（Enter）", FontSize = 12, IsHitTestVisible = false,
            Foreground = Pal("MutedBrush"), Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center };
        input.TextChanged += (_, _) => placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(input.Text)) return;
            e.Handled = true;
            AddNote(pageId, input.Text.Trim());
        };
        inputHost.Children.Add(input);
        inputHost.Children.Add(placeholder);
        DockPanel.SetDock(inputHost, Dock.Top);
        layout.Children.Add(inputHost);

        var done = page.Notes.Count(n => n.Done);
        if (done > 0)
        {
            var clear = MakeButton($"完了したものを消す（{done}）", 0, 28);
            clear.Background = System.Windows.Media.Brushes.Transparent;
            clear.Foreground = Pal("MutedBrush");
            clear.FontSize = 12;
            clear.Margin = new Thickness(0, 6, 0, 0);
            clear.Click += (_, _) => Mutate(s => s.Pages.First(p => p.Id == pageId).Notes.RemoveAll(n => n.Done),
                $"完了した {done} 件を消しました");
            DockPanel.SetDock(clear, Dock.Bottom);
            layout.Children.Add(clear);
        }

        var rows = new StackPanel();
        // Open items first, in the order they were written; finished ones sink to the bottom.
        foreach (var note in page.Notes.Where(n => !n.Done).Concat(page.Notes.Where(n => n.Done)))
            rows.Children.Add(BuildNoteRow(pageId, note));
        if (page.Notes.Count == 0)
            rows.Children.Add(new TextBlock { Text = "このワークスペースで次にやること、途中経過などを書いておけます。",
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(2, 4, 2, 0),
                Foreground = Pal("MutedBrush") });
        layout.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        if (_focusNotesInput)
        {
            _focusNotesInput = false;
            Dispatcher.BeginInvoke(new Action(() => input.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }
        return new Border
        {
            Width = LayoutPolicy.NotesWidth - 8, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 10, 8, 10),
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            BorderBrush = Pal("LineBrush"),
            Background = Pal("PanelBrush"),
            Child = layout, Tag = "NotesPanel"
        };
    }

    private FrameworkElement BuildNoteRow(Guid pageId, NoteItem note)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2), Tag = note.Id, Background = System.Windows.Media.Brushes.Transparent };
        var check = MakeButton(note.Done ? "" : "", 26, 26);
        check.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        check.Background = System.Windows.Media.Brushes.Transparent;
        check.Padding = new Thickness(3);
        check.VerticalAlignment = VerticalAlignment.Top;
        check.Foreground = note.Done ? Pal("AccentBrush") : Pal("MutedBrush");
        check.ToolTip = note.Done ? "未完了に戻す" : "完了にする";
        System.Windows.Automation.AutomationProperties.SetName(check, (note.Done ? "未完了に戻す: " : "完了にする: ") + note.Text);
        check.Click += (_, _) => Mutate(s =>
        {
            var target = s.Pages.First(p => p.Id == pageId).Notes.First(n => n.Id == note.Id);
            target.Done = !target.Done;
        }, null);
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);
        var text = new TextBlock
        {
            Text = note.Text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(4, 4, 2, 4),
            Foreground = note.Done ? Pal("MutedBrush") : Foreground,
            TextDecorations = note.Done ? TextDecorations.Strikethrough : null,
            ToolTip = "ダブルクリックで編集"
        };
        text.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            e.Handled = true;
            EditNote(pageId, note.Id);
        };
        row.Children.Add(text);
        var menu = CreateMenu();
        AddMenu(menu, "編集…", () => EditNote(pageId, note.Id));
        AddMenu(menu, "上へ", () => MoveNote(pageId, note.Id, -1));
        AddMenu(menu, "下へ", () => MoveNote(pageId, note.Id, 1));
        AddMenu(menu, "削除", () => Mutate(s => s.Pages.First(p => p.Id == pageId).Notes.RemoveAll(n => n.Id == note.Id), "やることを削除しました"));
        row.ContextMenu = menu;
        return row;
    }

    internal void AddNote(Guid pageId, string text)
    {
        _focusNotesInput = true;
        Mutate(s => s.Pages.First(p => p.Id == pageId).Notes.Add(new NoteItem { Text = text }), null);
    }

    private void EditNote(Guid pageId, Guid id)
    {
        var current = _state.Pages.First(p => p.Id == pageId).Notes.FirstOrDefault(n => n.Id == id);
        if (current is null) return;
        var text = Ask("やることを編集", "内容", current.Text);
        if (text is null) return;
        Mutate(s => s.Pages.First(p => p.Id == pageId).Notes.First(n => n.Id == id).Text = text, null);
    }

    private void MoveNote(Guid pageId, Guid id, int direction)
        => Mutate(s =>
        {
            var notes = s.Pages.First(p => p.Id == pageId).Notes;
            var at = notes.FindIndex(n => n.Id == id);
            // Move past neighbours in the same state, matching the on-screen order.
            var other = at + direction;
            while (other >= 0 && other < notes.Count && notes[other].Done != notes[at].Done) other += direction;
            if (at < 0 || other < 0 || other >= notes.Count) return;
            (notes[at], notes[other]) = (notes[other], notes[at]);
        }, null);
}
