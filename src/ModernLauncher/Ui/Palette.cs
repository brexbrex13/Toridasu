using System.Windows.Media;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brushes = System.Windows.Media.Brushes;

namespace ModernLauncher.Ui;

/// <summary>
/// Every color the launcher draws, by role. One table per theme and brightness; nothing else in the code names a color
/// (except the user's own tab and group colors).
/// </summary>
internal sealed record Palette(
    Color Window, Color WindowBorder, Color Text, Color Muted, Color TabText,
    Color Control, Color Hover, Color Pressed, Color Line,
    Color Accent, Color OnAccent, Color SelectedText,
    Color Panel, Color Card, Color CardBorder, Color Popup, Color PopupBorder,
    Color Selected, Color SelectedRow, Color DropTarget, Color FolderPreview, Color ButtonFill,
    bool RepaintFluent)
{
    public const string Windows = "Windows";
    public const string Calm = "Calm";
    public const string Classic = "Classic";

    public static readonly (string Label, string Value)[] Choices =
    {
        ("Windows 標準", Windows), ("目にやさしい", Calm), ("クラシック", Classic)
    };

    public static bool IsValid(string? name) => name is Windows or Calm or Classic;

    /// <param name="systemAccent">The Windows accent color; used only by the Windows theme.</param>
    public static Palette For(string theme, bool dark, Color? systemAccent = null) => theme switch
    {
        Classic => dark ? ClassicDark : ClassicLight,
        Calm => dark
            ? Derived(Hex("#1E1C19"), Hex("#3A3631"), Hex("#E6DFD3"), Hex("#A69E92"), Hex("#B8AFA2"),
                Hex("#2A2723"), Hex("#36322D"), Hex("#3E3933"), Hex("#3A3631"), Hex("#D8A657"), Hex("#1E1C19"),
                Hex("#24221E"), Hex("#282521"), Hex("#45403A"), Hex("#FA2A2723"), Hex("#4A453E"), Hex("#34302B"), Hex("#36322D"), true, true)
            : Derived(Hex("#F2EDE3"), Hex("#D6CFC2"), Hex("#3A342C"), Hex("#6A6257"), Hex("#6A6257"),
                Hex("#F8F4EC"), Hex("#E6DFD2"), Hex("#DCD4C5"), Hex("#CFC7B8"), Hex("#9A5B1E"), Hex("#FFFFFF"),
                Hex("#ECE6DA"), Hex("#F6F1E8"), Hex("#D6CFC2"), Hex("#FCF6F1E8"), Hex("#CFC7B8"), Hex("#E8E1D4"), Hex("#E3DCCF"), false, true),
        _ => dark
            ? Derived(Hex("#202020"), Hex("#3A3A3A"), Hex("#FFFFFF"), Hex("#ABABAB"), Hex("#C5C5C5"),
                Hex("#2D2D2D"), Hex("#383838"), Hex("#303030"), Hex("#3D3D3D"), AccentFor(systemAccent, true), Hex("#000000"),
                Hex("#272727"), Hex("#2B2B2B"), Hex("#3D3D3D"), Hex("#FA2C2C2C"), Hex("#454545"), Hex("#353535"), Hex("#373737"), true, false)
            : Derived(Hex("#F3F3F3"), Hex("#D5D5D5"), Hex("#1B1B1B"), Hex("#5C5C5C"), Hex("#5C5C5C"),
                Hex("#FBFBFB"), Hex("#EBEBEB"), Hex("#E3E3E3"), Hex("#C8C8C8"), AccentFor(systemAccent, false), Hex("#FFFFFF"),
                Hex("#EEEEEE"), Hex("#FAFAFA"), Hex("#D9D9D9"), Hex("#FCF9F9F9"), Hex("#D0D0D0"), Hex("#E6E6E6"), Hex("#E9E9E9"), false, false)
    };

    // The look before themes existed, kept value for value.
    private static readonly Palette ClassicDark = new(
        Hex("#151B26"), Hex("#3E5268"), Hex("#EAF2FC"), Hex("#96A3B7"), Hex("#9DAAC0"),
        Hex("#232C3A"), Hex("#33425A"), Hex("#3D4F6A"), Hex("#303A4B"),
        Hex("#77A7F5"), Hex("#0F1A2B"), Hex("#BBD7FF"),
        Hex("#1B2330"), Hex("#202B3A"), Hex("#42617D"), Hex("#FA252F40"), Hex("#445066"),
        Hex("#2C3D58"), Hex("#34577D"), Hex("#354B6B"), Hex("#3B4B65"), Hex("#304257"), true);

    private static readonly Palette ClassicLight = new(
        Hex("#E4E2DC"), Hex("#BEBDB6"), Hex("#213047"), Hex("#585F67"), Hex("#566273"),
        Hex("#EFEEE8"), Hex("#CFD7E0"), Hex("#BFCCDA"), Hex("#AFAEA6"),
        Hex("#3070CF"), Hex("#FFFFFF"), Hex("#215AAB"),
        Hex("#EAE8E2"), Hex("#E6EEF8"), Hex("#42617D"), Hex("#FCECEAE4"), Hex("#C7C7C0"),
        Hex("#E2EBFA"), Hex("#AFCDEC"), Hex("#D8E6FA"), Hex("#DFE8F6"), Hex("#CEDDEB"), true);

    /// <summary>Selection and drop colors are tints of the accent, so they always match it.</summary>
    private static Palette Derived(Color window, Color windowBorder, Color text, Color muted, Color tabText,
        Color control, Color hover, Color pressed, Color line, Color accent, Color onAccent,
        Color panel, Color card, Color cardBorder, Color popup, Color popupBorder, Color folderPreview, Color buttonFill,
        bool dark, bool repaint)
        => new(window, windowBorder, text, muted, tabText, control, hover, pressed, line,
            accent, onAccent, dark ? Mix(accent, Hex("#FFFFFF"), 0.25) : Mix(accent, Hex("#000000"), 0.3),
            panel, card, cardBorder, popup, popupBorder,
            Mix(window, accent, dark ? 0.18 : 0.14), Mix(window, accent, dark ? 0.36 : 0.28), Mix(window, accent, dark ? 0.28 : 0.22),
            folderPreview, buttonFill, repaint);

    /// <summary>
    /// Windows' accent, adjusted the way Windows itself does: lighter in dark mode (dark text on it), darker in light mode
    /// (white text on it), until the text on it is comfortably readable.
    /// </summary>
    internal static Color AccentFor(Color? system, bool dark)
    {
        var accent = system is { A: > 0 } c ? Color.FromRgb(c.R, c.G, c.B) : Hex("#0067C0");
        var target = dark ? Hex("#FFFFFF") : Hex("#000000");
        var onAccent = dark ? Hex("#000000") : Hex("#FFFFFF");
        if (dark) accent = Mix(accent, target, 0.35);
        for (var i = 0; i < 20 && Contrast(accent, onAccent) < 4.6; i++) accent = Mix(accent, target, 0.08);
        return accent;
    }

    public static Color Hex(string value) => (Color)ColorConverter.ConvertFromString(value);

    public static Color Mix(Color from, Color to, double amount) => Color.FromArgb(from.A,
        (byte)Math.Round(from.R + (to.R - from.R) * amount), (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    public static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}
