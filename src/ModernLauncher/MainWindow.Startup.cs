using ModernLauncher.Windows;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ModernLauncher;

/// <summary>"Windows の起動時に起動" in the desk menu. The registry entry itself is the setting.</summary>
public partial class MainWindow
{
    private void SetStartup(bool enable)
    {
        // Previews (tests) never touch the real sign-in list.
        if (_preview) return;
        try
        {
            if (enable)
            {
                if (Environment.ProcessPath is not { } executable)
                    throw new InvalidOperationException("実行ファイルの場所を取得できません。");
                StartupRegistration.Enable(executable);
                SetStatus("Windows の起動時に、トレイに常駐した状態で起動します");
            }
            else
            {
                StartupRegistration.Disable();
                SetStatus("Windows の起動時には起動しません");
            }
        }
        catch (Exception ex) { SetStatus("起動時の設定を変更できません: " + ex.Message, persistent: true); }
        RenderGroups(); // Rebuild the menu so its check mark matches the registry.
    }
}
