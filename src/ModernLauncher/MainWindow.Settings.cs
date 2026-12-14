using System.IO;
using System.Windows;
using ModernLauncher.Services;
using ModernLauncher.Ui;
using ModernLauncher.Windows;

namespace ModernLauncher;

/// <summary>The settings window: preferences live here, while "…" keeps one-off actions.</summary>
public partial class MainWindow
{
    private bool StartupEnabled()
    {
        if (_preview) return false;
        try { return StartupRegistration.IsEnabled(); }
        catch (Exception) { return false; }
    }

    internal SettingsValues CurrentSettings() => SettingsValues.From(_state, StartupEnabled());

    private void OpenSettings()
    {
        if (_dialogOpen) return;
        var current = CurrentSettings();
        SettingsValues? chosen;
        _dialogOpen = true;
        try
        {
            chosen = SettingsDialog.Show(this, current, new DataFolderActions(
                Path.GetDirectoryName(_store.FilePath)!, OpenDataFolder), PreviewTheme);
        }
        finally { _dialogOpen = false; }
        if (chosen is not null) ApplySettings(chosen);
    }

    internal bool ApplySettings(SettingsValues values)
    {
        var startupChanged = values.StartWithWindows != StartupEnabled();
        var callChanged = values.Hotkey != _state.Hotkey || values.MouseCall != _state.MouseCall;
        var saved = Mutate(s => values.ApplyTo(s), "設定を保存しました");
        if (saved && startupChanged) SetStartup(values.StartWithWindows);
        if (saved && callChanged && !_preview && ApplyCallSettings() is { } problem) SetStatus(problem, persistent: true);
        return saved;
    }

    /// <summary>Shows a color choice before it is saved; the settings dialog calls it again with the saved one on cancel.</summary>
    internal void PreviewTheme(string theme, bool dark)
    {
        var wanted = theme + "/" + dark;
        if (wanted == _appliedTheme) return;
        ThemeManager.Apply(theme, dark);
        _appliedTheme = wanted;
        Render();
    }

    private void OpenDataFolder()
    {
        try { LauncherService.Open(Path.GetDirectoryName(_store.FilePath)!); }
        catch (Exception ex) { SetStatus("データフォルダを開けません: " + ex.Message, persistent: true); }
    }
}
