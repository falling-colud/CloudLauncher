using Avalonia;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher;

/// <summary>
/// The user's look (Settings > Appearance, the same <see cref="LookSettings"/> as on Windows) put over the
/// Slate styles in Themes/Slate.axaml: the accent and the shades made from it, the pixel font and the
/// heading sizes that go with it, the corner radius and the hard shadows. It rewrites application
/// resources the styles read with DynamicResource, so a change shows at once and nothing is rebuilt.
/// </summary>
/// <remarks>The colour math is the Windows ThemeService's (<c>ApplySlateAccent</c>, <c>Readable</c>,
/// <c>SelectionColour</c>), so one accent gives the same shades on both launchers. Left to Windows: the
/// Classic style (a second set of colours and shapes), the Vanilla skin (stone textures and bevelled
/// buttons drawn by a control the Linux launcher does not have), pixel icons (Linux has only the Slate
/// icon font), page transitions, motion and click sounds (the Linux launcher has none).</remarks>
public static class LinuxLook
{
    /// <summary>The named accents of the Windows Settings page, in its order.</summary>
    public static readonly (string Name, string Hex)[] SlateAccents =
    [
        ("Rust",       "#601B00"),
        ("Terracotta", "#D9805E"),
        ("Ember",      "#E06C4B"),
        ("Amber",      "#E0A458"),
        ("Moss",       "#7BB36A"),
        ("Mint",       "#5CC8A8"),
        ("Sky",        "#5BA8E0"),
        ("Cobalt",     "#5C7CFA"),
        ("Lavender",   "#9B86E0"),
        ("Orchid",     "#D076C9"),
        ("Rose",       "#E5698A"),
        ("Slate",      "#9AA5B4"),
        ("Bone",       "#D8D2C4"),
    ];

    /// <summary>A pixel font and the heading sizes that put its pixels on whole screen pixels.</summary>
    public sealed record PixelFontSpec(string Family, double H1, double H2, double Brand);

    /// <summary>The pixel fonts on offer, in the order Settings lists them. Pixeloid Sans and Monocraft are
    /// drawn on a 9-pixel em, so 18 and 27 are exact; Pixelify Sans is not on a strict grid.</summary>
    public static readonly IReadOnlyList<PixelFontSpec> PixelFonts =
    [
        new(LookSettings.PixeloidFont, 27, 18, 18),
        new(LookSettings.MonocraftFont, 27, 18, 18),
        new(LookSettings.PixelifyFont, 27.5, 22, 16.5),
    ];

    public static PixelFontSpec PixelFontFor(string? name) =>
        PixelFonts.FirstOrDefault(f => string.Equals(f.Family, name, StringComparison.OrdinalIgnoreCase)) ?? PixelFonts[0];

    /// <summary>The embedded font of <paramref name="spec"/> (Assets/Fonts in the launcher).</summary>
    public static FontFamily PixelFamily(PixelFontSpec spec) =>
        new("avares://cloudlauncher/Assets/Fonts#" + spec.Family);

    /// <summary>Raised after the look was applied.</summary>
    public static event Action? Changed;

    /// <summary>The Slate Dark background the shades are worked out against.</summary>
    private static readonly Color Background = Color.Parse("#161615");

    /// <summary>Applies <paramref name="settings"/>'s look. Safe to call again on every change.</summary>
    public static void Apply(AppSettings settings)
    {
        try { ApplyCore(settings); }
        catch (Exception ex) { AppLog.LogError("theme", ex); }
        Changed?.Invoke();
    }

    private static void ApplyCore(AppSettings settings)
    {
        if (Application.Current is not { } app) return;
        var look = settings.Look ?? new LookSettings();
        ApplyAccent(app, ParseHex(look.Accent) ?? Color.Parse(LookSettings.DefaultAccent));
        ApplyTypography(app, look);
        ApplyShapes(app, look);
    }

    // ── accent ────────────────────────────────────────────────────────────────

    /// <summary>The accent and everything derived from it, the way the Windows launcher derives them: hover
    /// a little brighter, pressed a little darker, and text on an accent fill dark or light, whichever has
    /// more contrast.</summary>
    private static void ApplyAccent(Application app, Color accent)
    {
        var dark = Color.Parse("#141413");
        var light = Color.Parse("#F5F4EF");
        var onAccent = ContrastRatio(accent, dark) >= ContrastRatio(accent, light) ? dark : light;
        var text = Readable(accent, Background);

        Brush(app, "TextOnAccentBrush", onAccent);
        Brush(app, "AccentBrush", accent);
        Brush(app, "AccentHoverBrush", Lighten(accent, 0.12));
        Brush(app, "AccentPressedBrush", Darken(accent, 0.12));
        Brush(app, "AccentSoftBrush", Color.FromArgb(0x2E, accent.R, accent.G, accent.B));
        Brush(app, "AccentTextBrush", text);

        // The Fluent controls (slider, check box, focus ring, selection) take their accent from these.
        app.Resources["SystemAccentColor"] = text;
        app.Resources["SystemAccentColorDark1"] = Mix(text, Colors.Black, 0.2);
        app.Resources["SystemAccentColorLight1"] = Mix(text, Colors.White, 0.15);
        app.Resources["SystemAccentColorLight2"] = Mix(text, Colors.White, 0.3);
        Brush(app, "TextControlBorderBrushFocused", text);
        app.Resources["TextControlSelectionHighlightColor"] = SelectionColour(accent, Background);
    }

    // ── fonts ─────────────────────────────────────────────────────────────────

    /// <summary>The pixel font for headings (and all text when asked), with the heading sizes of the
    /// font; without pixel headings the headings use the ordinary font at the sizes the Windows launcher
    /// gives it. <c>PixelFont</c> is the key every heading style reads, so it is the heading font.</summary>
    private static void ApplyTypography(Application app, LookSettings look)
    {
        var pixel = PixelFontFor(look.PixelFont);
        var family = PixelFamily(pixel);
        var headings = look.PixelHeadings;

        app.Resources["PixelFont"] = headings ? family : FontFamily.Default;
        app.Resources["H1FontSize"] = headings ? pixel.H1 : 28.0;
        app.Resources["H2FontSize"] = headings ? pixel.H2 : 20.0;
        app.Resources["BrandFontSize"] = headings ? pixel.Brand : 14.0;
        app.Resources["HeadingWeight"] = headings ? FontWeight.Normal : FontWeight.SemiBold;

        // All text: the Fluent theme's default text font (the window's and every control's) is replaced.
        if (look.PixelText)
        {
            app.Resources["ContentControlThemeFontFamily"] = family;
        }
        else
        {
            // Not set at all rather than set to the default font: the controls then take it from the theme.
            app.Resources.Remove("ContentControlThemeFontFamily");
        }
    }

    // ── shapes ────────────────────────────────────────────────────────────────

    /// <summary>The corner radius in pixel steps (0 to 4; 3 is the launcher's own look: 3 px on buttons and
    /// inputs, 4 px on cards) and the hard shadow under dialogs.</summary>
    private static void ApplyShapes(Application app, LookSettings look)
    {
        var steps = Math.Clamp(look.Radius, 0, LookSettings.MaxRadius);
        var control = new CornerRadius(steps);
        var card = new CornerRadius(steps == 0 ? 0 : steps + 1);
        app.Resources["ControlRadius"] = control;
        app.Resources["CardRadius"] = card;
        app.Resources["ControlCornerRadius"] = control;
        app.Resources["OverlayCornerRadius"] = card;
        app.Resources["DialogShadow"] = look.Shadows ? BoxShadows.Parse("4 4 0 0 #66000000") : default;
    }

    // ── colours (the Windows ThemeService's math) ─────────────────────────────

    private static void Brush(Application app, string key, Color color) =>
        app.Resources[key] = new SolidColorBrush(color).ToImmutable();

    /// <summary>Parses <c>#RGB</c>, <c>#RRGGBB</c> or <c>#AARRGGBB</c>; null for anything else.</summary>
    public static Color? ParseHex(string? hex) =>
        !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var c) ? c : null;

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Mix(Color a, Color b, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(255,
            (byte)Math.Round(a.R + (b.R - a.R) * amount),
            (byte)Math.Round(a.G + (b.G - a.G) * amount),
            (byte)Math.Round(a.B + (b.B - a.B) * amount));
    }

    public static Color Lighten(Color c, double amount) => Mix(c, Colors.White, amount);
    public static Color Darken(Color c, double amount) => Mix(c, Colors.Black, amount);

    /// <summary>Perceived brightness, 0 to 1. Only decides which way to step.</summary>
    private static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

    /// <summary>The nearest version of <paramref name="colour"/> that can be read on
    /// <paramref name="background"/>: an accent dark enough to sit behind white text is not necessarily
    /// light enough to be text itself.</summary>
    public static Color Readable(Color colour, Color background)
    {
        var target = Luminance(background) < 0.5 ? Colors.White : Colors.Black;
        var walked = colour;
        for (var i = 0; i < 8 && Math.Abs(Luminance(walked) - Luminance(background)) < 0.34; i++)
            walked = Mix(walked, target, 0.16);
        return walked;
    }

    /// <summary>The highlight behind selected text: the accent walked away from the background until it
    /// stands out, a little further than <see cref="Readable"/> goes for text.</summary>
    private static Color SelectionColour(Color accent, Color background)
    {
        var target = Luminance(background) < 0.5 ? Colors.White : Colors.Black;
        var colour = accent;
        for (var i = 0; i < 10 && Math.Abs(Luminance(colour) - Luminance(background)) < 0.45; i++)
            colour = Mix(colour, target, 0.16);
        return colour;
    }

    /// <summary>The WCAG contrast ratio of two colours, from 1 (the same) to 21 (black on white).</summary>
    private static double ContrastRatio(Color a, Color b)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Relative(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        var la = Relative(a);
        var lb = Relative(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
