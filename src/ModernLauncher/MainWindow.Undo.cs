using System.Text.Json;
using System.Windows;
using ModernLauncher.Models;
using ModernLauncher.Services;

namespace ModernLauncher;

public partial class MainWindow
{
    private const int UndoLimit = 30;
    private readonly List<LauncherState> _undo = new();

    /// <summary>The saved content without view-only values, so switching tabs or resizing is not an undo step.</summary>
    internal static string ContentKey(LauncherState state)
    {
        var copy = StateStore.Clone(state);
        copy.ActivePageId = Guid.Empty;
        copy.Width = copy.Height = 0;
        copy.Pinned = false;
        copy.HintsSeen = false;
        copy.NotesOpen = false;
        return JsonSerializer.Serialize(copy);
    }

    private bool RememberForUndo(LauncherState before, LauncherState after)
    {
        if (ContentKey(before) == ContentKey(after)) return false;
        _undo.Add(StateStore.Clone(before));
        if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
        return true;
    }

    internal int UndoCount => _undo.Count;

    internal void Undo()
    {
        if (!_ready || _dialogOpen || _dragging) return;
        if (_undo.Count == 0)
        {
            SetStatus("元に戻せる変更はありません。");
            return;
        }
        var previous = _undo[^1];
        try
        {
            var restored = StateStore.Clone(previous);
            restored.Width = ActualWidth > 0 ? ActualWidth : _state.Width;
            restored.Height = ActualHeight > 0 ? ActualHeight : _state.Height;
            restored.Pinned = _state.Pinned;
            restored.HintsSeen = _state.HintsSeen;
            restored.NotesOpen = _state.NotesOpen;
            _store.Save(restored);
            _undo.RemoveAt(_undo.Count - 1);
            _state = restored;
            ApplyTheme();
            Render();
            SetStatus("元に戻しました");
        }
        catch (Exception ex)
        {
            SetStatus("元に戻せません: " + ex.Message, persistent: true);
        }
    }

    private void OnUndo(object sender, RoutedEventArgs e) => Undo();
}
