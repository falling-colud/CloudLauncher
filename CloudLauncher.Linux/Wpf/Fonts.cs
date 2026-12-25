// Windows' fonts by the names the launcher asks for, as what the Linux launcher brings along: its own pixel fonts and icons, and for
// Segoe UI, Cascadia Mono and Consolas embedded fonts with the same letter widths and line heights (tools/ui-font), so that text takes
// the same room as on Windows.
using System.Collections.Concurrent;
using Avalonia.Media;

namespace CloudLauncher.Wpf;

public static class WpfFonts
{
    /// <summary>Lets "pack://application:,,,/..." be an address at all, as WPF does.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void KnowPackAddresses()
    {
        if (!UriParser.IsKnownScheme("pack")) UriParser.Register(new GenericUriParser(GenericUriParserOptions.GenericAuthority), "pack", -1);
    }

    private const string Embedded = "avares://cloudlauncher/Assets/Fonts#";
    /// <summary>The font of ordinary text. The screenshot tool puts another in its place to compare with Windows.</summary>
    private static readonly string Text = AppContext.GetData("CloudLauncher.TextFont") as string ?? Embedded + "CloudLauncher Text";
    /// <summary>The system's own, which WPF takes where nothing names a font: the same letters, but its figure one is as wide as the others.</summary>
    private static readonly string Older = AppContext.GetData("CloudLauncher.SystemFont") as string ?? Embedded + "CloudLauncher System";
    /// <summary>The cut for headings, a little narrower.</summary>
    private static readonly string Display = AppContext.GetData("CloudLauncher.DisplayFont") as string ?? Embedded + "CloudLauncher Display";
    private static readonly string MonoNames = (AppContext.GetData("CloudLauncher.MonoFont") as string ?? Embedded + "CloudLauncher Mono") + Fixed;
    private static readonly string Console = (AppContext.GetData("CloudLauncher.ConsoleFont") as string ?? Embedded + "CloudLauncher Console") + Fixed;
    /// <summary>For the characters those two do not have.</summary>
    private const string Fixed = ", DejaVu Sans Mono, Liberation Mono, Noto Sans Mono";

    private static readonly ConcurrentDictionary<string, FontFamily> Made = new();

    /// <summary>The embedded font also where a page names none, not whatever the desktop calls its default.</summary>
    public static Avalonia.AppBuilder WithLauncherFonts(this Avalonia.AppBuilder app) =>
        app.With(new FontManagerOptions { DefaultFamilyName = Older });

    public static string PageName => Text + ", $Default";
    public static FontFamily Page { get; } = new(PageName);
    /// <summary>What a text has that nothing gives a font.</summary>
    public static FontFamily Plain { get; } = new(Older + ", $Default");
    public static FontFamily Mono { get; } = new(MonoNames + ", $Default");

    public static FontFamily Make(string names) => Made.GetOrAdd(names, static all =>
    {
        var list = new List<string>();
        foreach (var part in all.Split(','))
        {
            var name = part.Trim();
            var plain = name.ToLowerInvariant();
            list.Add(name.StartsWith("./#", StringComparison.Ordinal) ? Embedded + name[3..]
                : plain is "segoe mdl2 assets" or "segoe fluent icons" ? Embedded + "Slate Icons"
                : plain == "segoe ui emoji" ? Embedded + "CloudLauncher Signs"
                : plain == "segoe ui variable display" ? Display
                : plain.StartsWith("segoe ui variable", StringComparison.Ordinal) ? Text
                : plain.StartsWith("segoe ui", StringComparison.Ordinal) || plain is "arial" or "tahoma" or "verdana" ? Older
                : plain is "consolas" ? Console
                : plain is "cascadia mono" or "cascadia code" or "lucida console" or "courier new" ? MonoNames
                : name);
        }
        list.Add("$Default");
        return new FontFamily(string.Join(", ", string.Join(", ", list).Split(", ").Distinct()));
    });

    /// <summary>WPF names a folder and then the families in it ("./#Pixeloid Sans, Segoe UI").</summary>
    public static FontFamily Make(Uri folder, string names) => Make(names);
}
