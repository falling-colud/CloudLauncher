using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>Small builders the hosted mod, resource pack and bundle pages (and their upload cards)
/// share.</summary>
internal static class HostedUi
{
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
    };

    /// <summary>Trims and de-duplicates typed Minecraft versions into the CSV the server stores.</summary>
    public static string? NormalizeCsv(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    public static bool CsvContains(string? csv, string expected) =>
        !string.IsNullOrWhiteSpace(csv)
        && csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(v => string.Equals(v, expected, StringComparison.OrdinalIgnoreCase));

    /// <summary>A label above a control.</summary>
    public static StackPanel Field(string label, Control control, string? tip = null, Thickness? margin = null)
    {
        var caption = Text(label, "caption");
        caption.Margin = new Thickness(0, 0, 0, 4);
        if (tip is not null) ToolTip.SetTip(control, tip);
        return new StackPanel { Margin = margin ?? new Thickness(0, 0, 0, 12), Children = { caption, control } };
    }

    public static TextBox Box(int maxLength, bool multiline = false, double minHeight = 0, double maxHeight = double.PositiveInfinity)
    {
        var box = new TextBox { MaxLength = maxLength };
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = minHeight;
            box.MaxHeight = maxHeight;
        }
        return box;
    }

    public static ComboBox VisibilityBox()
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var v in new[] { "Private", "Team", "Public" }) box.Items.Add(new ComboBoxItem { Content = v });
        box.SelectedIndex = 0;
        return box;
    }

    public static ComboBox ChannelBox()
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var v in new[] { "release", "beta", "alpha" }) box.Items.Add(new ComboBoxItem { Content = v });
        box.SelectedIndex = 0;
        ToolTip.SetTip(box, "Beta and alpha builds are only picked up by instances set to that update channel");
        return box;
    }

    public static void SelectChannel(ComboBox box, string channel)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Content as string, channel, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
    }

    public static string ChannelOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Content as string ?? "release";

    public static PackVisibility VisibilityOf(ComboBox box) =>
        Enum.TryParse<PackVisibility>((box.SelectedItem as ComboBoxItem)?.Content as string, out var v) ? v : PackVisibility.Private;

    /// <summary>The status line under a card or page: danger red or plain.</summary>
    public static void SetLine(TextBlock line, string? text, bool error)
    {
        line.Text = text ?? "";
        ContentLibraryUi.Res(line, TextBlock.ForegroundProperty, error ? "DangerBrush" : "TextSecondaryBrush");
    }

    public static async Task<string?> PickFileAsync(Visual from, string title, string typeName, string pattern)
    {
        var top = TopLevel.GetTopLevel(from);
        if (top is null) return null;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [pattern] }, FilePickerFileTypes.All]
        });
        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }

    public static async Task<string?> PickImageAsync(Visual from, string title)
    {
        var top = TopLevel.GetTopLevel(from);
        if (top is null) return null;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }, FilePickerFileTypes.All
            ]
        });
        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }

    public static async Task<string?> PickSaveAsync(Visual from, string title, string suggested, string typeName, string pattern)
    {
        var top = TopLevel.GetTopLevel(from);
        if (top is null) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggested,
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [pattern] }]
        });
        return file?.TryGetLocalPath();
    }

    public static string? ImageDropped(DragEventArgs e)
    {
        if (!InstanceTabsUi.CarriesFiles(e)) return null;
        var files = InstanceTabsUi.DroppedPaths(e);
        if (files.Count != 1 || !File.Exists(files[0])) return null;
        var ext = Path.GetExtension(files[0]);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? files[0]
            : null;
    }

    public static string? FileDropped(DragEventArgs e, string extension)
    {
        if (!InstanceTabsUi.CarriesFiles(e)) return null;
        var files = InstanceTabsUi.DroppedPaths(e);
        return files.Count == 1 && File.Exists(files[0]) && files[0].EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? files[0]
            : null;
    }

    /// <summary>The visibility pill the heroes show.</summary>
    public static Border VisibilityPill(string text) => Pill(text.ToUpperInvariant());

    /// <summary>One line about what a person may do with somebody else's item.</summary>
    public static string AccessNote(string noun, string owner, bool download, bool upload, bool manage, string downloadWord)
    {
        var can = new List<string>();
        if (download) can.Add(downloadWord);
        if (upload) can.Add("publish versions");
        if (manage) can.Add("choose who has it");
        var what = can.Count switch
        {
            0 => "see it",
            1 => can[0],
            _ => string.Join(", ", can.Take(can.Count - 1)) + " and " + can[^1]
        };
        return $"Owned by {owner}. You can {what}; only the owner can change these details.";
    }

    public static Button Tiny(string text, string? cls, Action click, string? tip = null)
    {
        var b = Btn(text, cls, click, tip);
        b.Padding = new Thickness(10, 4);
        b.MinWidth = 0;
        b.FontSize = 11;
        return b;
    }
}

/// <summary>The four loader tick boxes a hosted mod and its versions carry.</summary>
internal sealed class LoaderBoxes
{
    private static readonly string[] Names = ["fabric", "forge", "neoforge", "quilt"];
    private readonly CheckBox[] _boxes;
    private bool _quiet;

    public LoaderBoxes()
    {
        _boxes = Names.Select(n => new CheckBox { Content = n, Margin = new Thickness(0, 0, 12, 0) }).ToArray();
        foreach (var b in _boxes)
            b.IsCheckedChanged += (_, _) => { if (!_quiet) Changed?.Invoke(); };
        Row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in _boxes) Row.Children.Add(b);
    }

    public event Action? Changed;
    public StackPanel Row { get; }

    public bool IsEnabled
    {
        get => _boxes[0].IsEnabled;
        set { foreach (var b in _boxes) b.IsEnabled = value; }
    }

    public void Set(string? csv)
    {
        var set = (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant()).ToHashSet();
        _quiet = true;
        try { for (var i = 0; i < _boxes.Length; i++) _boxes[i].IsChecked = set.Contains(Names[i]); }
        finally { _quiet = false; }
    }

    /// <summary>The ticked loaders as the server's CSV, or null when none are ticked.</summary>
    public string? Csv()
    {
        var picked = Names.Where((_, i) => _boxes[i].IsChecked == true).ToList();
        return picked.Count == 0 ? null : string.Join(',', picked);
    }
}

/// <summary>The changelog of one version, as a card.</summary>
internal static class HostedChangelogCard
{
    public static async Task ShowAsync(string title, string version, string? changelog)
    {
        var done = new TaskCompletionSource<bool>();
        var close = new Button { Content = "Close", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Classes.Add("primary");
        close.Click += (_, _) => done.TrySetResult(true);
        var heading = Text($"{title} {version}", "h2", wrap: true);
        var body = Text(string.IsNullOrWhiteSpace(changelog) ? "(no changelog for this version)" : changelog.Trim(), null, wrap: true);
        var scroll = new ScrollViewer
        {
            MaxHeight = 380,
            Margin = new Thickness(0, 12, 0, 0),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = body
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { close }
        };
        var card = new Border { Width = 520, Child = new StackPanel { Children = { heading, scroll, row } } };
        card.Classes.Add("dialog");
        await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(true));
    }
}
