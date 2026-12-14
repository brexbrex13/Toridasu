using System.Collections;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brushes = System.Windows.Media.Brushes;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace ModernLauncher.Ui;

/// <summary>
/// Applies a palette to the whole app: our own brushes, plus WPF-UI's controls. WPF-UI paints with neutral grays and
/// white/black "ink"; for themes that are not Windows-standard those are repainted to the palette, keeping their
/// light overlays so hover and pressed states still work on any background.
/// </summary>
internal static class ThemeManager
{
    private static readonly List<object> Overrides = new();
    public static Palette Current { get; private set; } = Palette.For(Palette.Windows, true);

    /// <summary>The brush keys our own UI uses; dialogs and menus pick them up from the app.</summary>
    public static readonly string[] Keys =
    {
        "WindowBrush", "WindowBorderBrush", "TextBrush", "MutedBrush", "TabTextBrush", "ControlBrush", "HoverBrush", "PressedBrush",
        "LineBrush", "AccentBrush", "OnAccentBrush", "SelectedTextBrush", "PanelBrush", "CardBrush", "CardBorderBrush",
        "PopupBrush", "PopupBorderBrush", "SelectedBrush", "SelectedRowBrush", "DropTargetBrush", "FolderPreviewBrush", "ButtonFillBrush"
    };

    public static Palette Apply(string theme, bool dark)
    {
        var app = System.Windows.Application.Current;
        if (app is null) return Current;
        EnsureDictionaries(app);
        Color? system = null;
        if (theme == Palette.Windows)
        {
            try { system = ApplicationAccentColorManager.GetColorizationColor(); }
            catch (Exception) { /* Fall back to the standard Windows blue. */ }
        }
        var palette = Palette.For(Palette.IsValid(theme) ? theme : Palette.Windows, dark, system);
        var fluent = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        ApplicationThemeManager.Apply(fluent, Wpf.Ui.Controls.WindowBackdropType.None, false);
        ApplicationAccentColorManager.Apply(palette.Accent, palette.Accent, palette.Accent, palette.Accent);

        foreach (var key in Overrides) app.Resources.Remove(key);
        Overrides.Clear();
        if (palette.RepaintFluent) Repaint(app, palette, dark);
        Set(app, "TextOnAccentFillColorPrimaryBrush", palette.OnAccent);
        Set(app, "TextOnAccentFillColorSecondaryBrush", palette.OnAccent);

        var colors = new[]
        {
            palette.Window, palette.WindowBorder, palette.Text, palette.Muted, palette.TabText, palette.Control, palette.Hover, palette.Pressed,
            palette.Line, palette.Accent, palette.OnAccent, palette.SelectedText, palette.Panel, palette.Card, palette.CardBorder,
            palette.Popup, palette.PopupBorder, palette.Selected, palette.SelectedRow, palette.DropTarget, palette.FolderPreview, palette.ButtonFill
        };
        for (var i = 0; i < Keys.Length; i++) app.Resources[Keys[i]] = Frozen(colors[i]);
        Current = palette;
        return palette;
    }

    /// <summary>Makes WPF-UI's styles and a default palette available before any window is built.</summary>
    public static void Prepare()
    {
        if (System.Windows.Application.Current is { } app && app.Resources[Keys[0]] is null) Apply(Palette.Windows, true);
    }

    public static SolidColorBrush Brush(string key) =>
        System.Windows.Application.Current?.Resources[key] as SolidColorBrush ?? Brushes.Transparent;

    private static void EnsureDictionaries(System.Windows.Application app)
    {
        var merged = app.Resources.MergedDictionaries;
        if (!merged.OfType<ThemesDictionary>().Any() && !merged.Any(d => d.Source?.ToString().Contains("/Theme/", StringComparison.OrdinalIgnoreCase) == true))
            merged.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
        if (!merged.OfType<ControlsDictionary>().Any()) merged.Add(new ControlsDictionary());
        // Menus and tooltips are popups that inherit the font of the element they open from; on the icon buttons that
        // is the icon font, which has no Japanese letters. Give them the text font explicitly.
        var text = new System.Windows.Media.FontFamily("Segoe UI Variable, Segoe UI");
        foreach (var type in new[] { typeof(System.Windows.Controls.ContextMenu), typeof(System.Windows.Controls.ToolTip) })
        {
            // Contains() also sees WPF-UI's own style in the merged dictionaries, so check our own marker instead.
            if (app.Resources[type] is Style { Resources: var marks } && marks.Contains("ModernLauncherFont")) continue;
            var style = new Style(type, app.TryFindResource(type) as Style);
            style.Setters.Add(new Setter(System.Windows.Controls.Control.FontFamilyProperty, text));
            style.Setters.Add(new Setter(System.Windows.Controls.Control.FontSizeProperty, 13.0));
            style.Resources["ModernLauncherFont"] = true;
            app.Resources[type] = style;
        }
        // Menu separators: a clearer line than WPF-UI's faint one, so the groups of a menu stand apart.
        var separatorKey = System.Windows.Controls.MenuItem.SeparatorStyleKey;
        if (app.Resources[separatorKey] is not Style { Resources: var separatorMarks } || !separatorMarks.Contains("ModernLauncherSeparator"))
        {
            var line = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            line.SetValue(FrameworkElement.HeightProperty, 1.0);
            line.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 5, 10, 5));
            line.SetValue(UIElement.OpacityProperty, 0.55);
            line.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "MutedBrush");
            var separator = new Style(typeof(System.Windows.Controls.Separator));
            separator.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty,
                new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Separator)) { VisualTree = line }));
            separator.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            separator.Resources["ModernLauncherSeparator"] = true;
            app.Resources[separatorKey] = separator;
        }
    }

    /// <summary>Moves WPF-UI's grays onto the palette's surfaces and its ink onto the palette's text color.</summary>
    private static void Repaint(System.Windows.Application app, Palette palette, bool dark)
    {
        var theme = app.Resources.MergedDictionaries.LastOrDefault(d =>
            d.Source?.ToString().Contains("/Theme/", StringComparison.OrdinalIgnoreCase) == true);
        if (theme is null) return;
        var baseLevel = dark ? 0x20 : 0xF3;
        var ink = dark ? (byte)0xFF : (byte)0x00;
        Color Map(Color c)
        {
            if (c.R != c.G || c.G != c.B) return c;
            if (c.R == ink) return Color.FromArgb(c.A, palette.Text.R, palette.Text.G, palette.Text.B);
            if (c.A < 0xB3 && c.A != 0) return c; // light overlays work on any background
            var shift = c.R - baseLevel;
            static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);
            return Color.FromArgb(c.A, Clamp(palette.Window.R + shift), Clamp(palette.Window.G + shift), Clamp(palette.Window.B + shift));
        }
        foreach (DictionaryEntry entry in theme)
        {
            switch (entry.Value)
            {
                case Color color when Map(color) is var mapped && mapped != color:
                    app.Resources[entry.Key] = mapped;
                    Overrides.Add(entry.Key);
                    break;
                case SolidColorBrush brush when Map(brush.Color) is var mapped && mapped != brush.Color:
                    app.Resources[entry.Key] = new SolidColorBrush(mapped) { Opacity = brush.Opacity };
                    Overrides.Add(entry.Key);
                    break;
            }
        }
    }

    private static void Set(System.Windows.Application app, string key, Color color)
    {
        app.Resources[key] = Frozen(color);
        Overrides.Add(key);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
