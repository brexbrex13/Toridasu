using System.ComponentModel;
using ModernLauncher.Windows;

namespace ModernLauncher;

/// <summary>How the launcher is called from anywhere: a shortcut and/or a mouse button held while turning the wheel.</summary>
public partial class MainWindow
{
    internal static string MouseCallText(string mode) => mode switch
    {
        "Right" => "右ボタン＋ホイール",
        "Middle" => "中ボタン＋ホイール",
        "None" => "",
        _ => "右／中ボタン＋ホイール"
    };

    internal string CallHint()
    {
        var ways = new List<string>();
        if (!string.IsNullOrEmpty(_state.Hotkey)) ways.Add(_state.Hotkey);
        if (_state.MouseCall != "None") ways.Add(MouseCallText(_state.MouseCall));
        return ways.Count == 0 ? "トレイのアイコンから呼び出せます" : string.Join("、", ways) + " で呼び出し";
    }

    /// <summary>(Re)registers the shortcut and the mouse hook from the settings. Returns a problem to show, or null.</summary>
    private string? ApplyCallSettings()
    {
        StopCallInputs();
        var problems = new List<string>();
        if (_state.MouseCall != "None")
        {
            try
            {
                _probe = new MouseGestureProbe();
                _probe.GestureDetected += OnGlobalGesture;
            }
            catch (Win32Exception ex) { problems.Add("マウスでの呼び出しを登録できません: " + ex.Message); }
        }
        if (!string.IsNullOrEmpty(_state.Hotkey))
        {
            _hotkeys = new GlobalHotkeys(this, _state.Hotkey);
            _hotkeys.WorkspaceRequested += () => ShowLauncher();
            if (!_hotkeys.WorkspaceEnabled)
                problems.Add(_state.Hotkey + " は他のアプリが使っています。設定で別のキーを選んでください。");
        }
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    private void StopCallInputs()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        if (_probe is not null)
        {
            _probe.GestureDetected -= OnGlobalGesture;
            _probe.Dispose();
            _probe = null;
        }
    }
}
