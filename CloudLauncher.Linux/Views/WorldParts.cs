using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>Small helpers the Worlds page, the world's own page and the world cards share: sizes, the
/// save's icon, files picked, text copied.</summary>
internal static class WorldUi
{
    public static string FormatSize(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
      : bytes >= 1024L * 1024 ? $"{bytes / (1024.0 * 1024):F1} MB"
      : bytes >= 1024 ? $"{bytes / 1024.0:F0} KB"
      : $"{bytes} B";

    /// <summary>"A", "A and B", "A, B and C", for use in a sentence.</summary>
    public static string JoinNames(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1]
        };
    }

    private static readonly Dictionary<string, (DateTime Stamp, IImage? Image)> IconCache = new();
    private static readonly object IconGate = new();

    /// <summary>The save's own icon.png, or null when it has none. Decoded small and kept by file
    /// stamp, so rows built twice do not decode twice.</summary>
    public static IImage? LoadWorldIcon(string folderPath)
    {
        var iconPath = Path.Combine(folderPath, "icon.png");
        DateTime stamp;
        try
        {
            var info = new FileInfo(iconPath);
            if (!info.Exists) return null;
            stamp = info.LastWriteTimeUtc;
        }
        catch { return null; }

        lock (IconGate)
            if (IconCache.TryGetValue(iconPath, out var hit) && hit.Stamp == stamp) return hit.Image;

        IImage? image = null;
        try
        {
            using var stream = File.OpenRead(iconPath);
            image = Bitmap.DecodeToWidth(stream, 320);
        }
        catch { image = null; }

        lock (IconGate) IconCache[iconPath] = (stamp, image);
        return image;
    }

    /// <summary>Copies text to the clipboard. False when there is no clipboard to ask.</summary>
    public static async Task<bool> CopyTextAsync(Visual? from, string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(from)?.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError("worlds.clipboard", ex);
            return false;
        }
    }

    /// <summary>Asks where to save a .zip. Null when cancelled.</summary>
    public static async Task<string?> PickZipToSaveAsync(Visual from, string title, string suggestedName)
    {
        if (TopLevel.GetTopLevel(from) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("Zip archive") { Patterns = ["*.zip"] }]
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>The icon of a world's tile: its icon.png, or the letter on the name's gradient.</summary>
    public static Control Tile(string displayName, string folderPath, double size, double letterSize)
    {
        var name = (displayName ?? "").TrimStart();
        var letter = new TextBlock
        {
            Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
            FontSize = letterSize,
            Foreground = Brushes.White,
            Opacity = 0.92,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        letter.Classes.Add("h1");
        var panel = new Panel { Background = InstanceArt.CoverBrush(displayName), Children = { letter } };
        if (LoadWorldIcon(folderPath) is { } icon)
            panel.Children.Add(new Image { Source = icon, Stretch = Stretch.UniformToFill });
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(4), ClipToBounds = true,
            BorderThickness = new Thickness(1), Child = panel
        };
        ContentLibraryUi.Res(tile, Border.BorderBrushProperty, "BorderBrush");
        return tile;
    }
}
