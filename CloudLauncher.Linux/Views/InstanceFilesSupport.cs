using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// Small helpers the instance page's Overview, Screenshots, Files and Logs views share: a menu item, the
/// clipboard, a one-line question as a card, sizes and file names. The Windows page writes its status
/// into the page's own status label; these views use the shell's status line.
/// </summary>
internal static class InstanceTabHelp
{
    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F1} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B"
    };

    /// <summary>A whole instance's size, with two decimals past a gigabyte (the Files summary's wording).</summary>
    public static string FormatInstanceSize(long bytes) => bytes switch
    {
        < 1024L * 1024 => FormatSize(bytes),
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.##} GB"
    };

    public static void Say(string text, bool error = false) => MainWindow.Current.Toast(text, error);

    /// <summary>Strips what a file name cannot hold.</summary>
    public static string SafeFileName(string value, string fallback = "instance")
    {
        var bad = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    /// <summary>Puts text on the clipboard. False when there is no clipboard to reach.</summary>
    public static async Task<bool> CopyTextAsync(Visual from, string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(from)?.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.clipboard", ex);
            return false;
        }
    }

    /// <summary>Puts a picture itself on the clipboard as a PNG (Discord, an issue form and image editors
    /// paste it). Throws when the file is not an image or the clipboard refuses.</summary>
    public static async Task CopyImageFileAsync(Visual from, string path)
    {
        if (TopLevel.GetTopLevel(from)?.Clipboard is not { } clipboard)
            throw new InvalidOperationException("There is no clipboard to reach.");
        var png = await Task.Run(() =>
        {
            if (string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                return File.ReadAllBytes(path);
            using var bitmap = new Bitmap(path);
            using var ms = new MemoryStream();
            bitmap.Save(ms);
            return ms.ToArray();
        });
#pragma warning disable CS0618
        var data = new DataObject();
        data.Set("image/png", png);
        await clipboard.SetDataObjectAsync(data);
#pragma warning restore CS0618
    }

    /// <summary>A menu entry with an optional icon and red text for a delete.</summary>
    public static MenuItem Item(string header, Action action, string? icon = null, bool danger = false,
        bool enabled = true, string? tip = null, string? gesture = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (icon is not null)
        {
            var glyph = new TextBlock { Text = icon, FontSize = 12 };
            glyph.Classes.Add("icon");
            if (danger) glyph.Foreground = Brush("DangerBrush");
            item.Icon = glyph;
        }
        if (danger) item.Foreground = Brush("DangerBrush");
        if (tip is not null) ToolTip.SetTip(item, tip);
        if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex)
            {
                AppLog.LogError("instance.menu", ex);
                Say("That did not work: " + ex.Message, error: true);
            }
        };
        return item;
    }

    private static IBrush? Brush(string key) =>
        Application.Current?.TryFindResource(key, Application.Current.ActualThemeVariant, out var v) == true ? v as IBrush : null;

    /// <summary>A card with one text box: the Windows launcher's SimpleInputDialog. Null when cancelled.</summary>
    public static async Task<string?> AskTextAsync(string title, string label, string initial, string ok = "OK")
    {
        var done = new TaskCompletionSource<string?>();
        var heading = new TextBlock { Text = title };
        heading.Classes.Add("h2");
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 14, 0, 6) };
        caption.Classes.Add("muted");
        var box = new TextBox { Text = initial };
        var okButton = new Button { Content = ok, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        okButton.Classes.Add("primary");
        var cancelButton = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        okButton.Click += (_, _) => done.TrySetResult(box.Text ?? "");
        cancelButton.Click += (_, _) => done.TrySetResult(null);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            done.TrySetResult(box.Text ?? "");
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
            Children = { cancelButton, okButton }
        };
        var card = new Border { Width = 460, Child = new StackPanel { Children = { heading, caption, box, row } } };
        card.Classes.Add("dialog");
        card.AttachedToVisualTree += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                var name = Path.GetFileNameWithoutExtension(initial);
                box.SelectionStart = 0;
                box.SelectionEnd = name.Length > 0 ? name.Length : (box.Text ?? "").Length;
            }, Avalonia.Threading.DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    /// <summary>A page-sized placeholder line (loading, nothing here).</summary>
    public static TextBlock Caption(string text)
    {
        var t = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 420
        };
        t.Classes.Add("muted");
        return t;
    }

    /// <summary>The instance page this view sits in, when it does.</summary>
    public static InstancePage? PageOf(Visual view) =>
        Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<InstancePage>(view);
}
