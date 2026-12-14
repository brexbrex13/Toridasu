using System.Windows.Input;

namespace ModernLauncher.Services;

/// <summary>Reads and writes shortcuts as text such as "Ctrl+Alt+Space".</summary>
internal static class HotkeyText
{
    public const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModWin = 0x0008;

    public static bool TryParse(string? text, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        Key? key = null;
        foreach (var raw in text.Split('+'))
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= ModControl; continue;
                case "alt": modifiers |= ModAlt; continue;
                case "shift": modifiers |= ModShift; continue;
                case "win": modifiers |= ModWin; continue;
            }
            if (key is not null || !Enum.TryParse<Key>(part, true, out var parsed)) return false;
            key = parsed;
        }
        if (key is not { } k || IsModifier(k)) return false;
        // A plain letter would fire while typing anywhere: require a modifier, except for F keys.
        if (modifiers == 0 && k is not (>= Key.F1 and <= Key.F24)) return false;
        if (modifiers == ModShift && k is not (>= Key.F1 and <= Key.F24)) return false;
        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(k);
        return virtualKey != 0;
    }

    /// <summary>Text for a key press in the shortcut box, or null while only modifiers are held.</summary>
    public static string? Format(ModifierKeys modifiers, Key key)
    {
        if (IsModifier(key)) return null;
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;
}
