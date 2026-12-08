using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The small cards and helpers the Resources, Shaders and Worlds tabs share: one line of text asked
/// for, an instance picked from a list (the Windows launcher's SimpleInputDialog and PackPickerDialog),
/// files picked through the desktop's own dialog, and the paths in a drag and drop.
/// </summary>
internal static class InstanceTabsUi
{
    private static Button Make(string text, string cls)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Classes.Add(cls);
        return b;
    }

    /// <summary>Asks for one line of text. Null when cancelled.</summary>
    public static async Task<string?> PromptAsync(string title, string label, string initial, string ok = "OK")
    {
        var done = new TaskCompletionSource<string?>();
        var heading = new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        heading.Classes.Add("h2");
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 4) };
        caption.Classes.Add("caption");
        var box = new TextBox { Text = initial };
        var okButton = Make(ok, "primary");
        var cancel = Make("Cancel", "ghost");
        okButton.Click += (_, _) => done.TrySetResult(box.Text ?? "");
        cancel.Click += (_, _) => done.TrySetResult(null);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            done.TrySetResult(box.Text ?? "");
            e.Handled = true;
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { cancel, okButton }
        };
        var card = new Border { Width = 460, Child = new StackPanel { Children = { heading, caption, box, row } } };
        card.Classes.Add("dialog");
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    /// <summary>Picks one instance from a list. Null when cancelled.</summary>
    public static async Task<PackSummary?> PickInstanceAsync(IReadOnlyList<PackSummary> packs, string title,
        string subject, string ok)
    {
        var done = new TaskCompletionSource<PackSummary?>();
        var heading = new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        heading.Classes.Add("h2");
        var sub = new TextBlock { Text = subject, Margin = new Thickness(0, 8, 0, 0), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        sub.Classes.Add("muted");
        var list = new ListBox
        {
            ItemsSource = packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new PickRow(p)).ToList(),
            MaxHeight = 280,
            Margin = new Thickness(0, 12, 0, 0)
        };
        list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PickRow>((r, _) =>
            new TextBlock { Text = r?.Pack.Name ?? "", Margin = new Thickness(4, 4) });
        list.SelectedIndex = 0;
        var okButton = Make(ok, "primary");
        var cancel = Make("Cancel", "ghost");
        okButton.Click += (_, _) => done.TrySetResult((list.SelectedItem as PickRow)?.Pack);
        cancel.Click += (_, _) => done.TrySetResult(null);
        list.DoubleTapped += (_, _) => done.TrySetResult((list.SelectedItem as PickRow)?.Pack);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { cancel, okButton }
        };
        var card = new Border { Width = 460, Child = new StackPanel { Children = { heading, sub, list, row } } };
        card.Classes.Add("dialog");
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    private sealed record PickRow(PackSummary Pack);

    /// <summary>The desktop's file dialog for zips (and anything, as the Windows one offers).</summary>
    public static async Task<List<string>> PickZipsAsync(Visual anchor, string title)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } top) return [];
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Zip files") { Patterns = ["*.zip"] },
                FilePickerFileTypes.All
            ]
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    /// <summary>The local paths (files and folders) in a drag payload.</summary>
    public static List<string> DroppedPaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];

    /// <summary>True when the drag carries files or folders.</summary>
    public static bool CarriesFiles(DragEventArgs e) => e.DataTransfer.Contains(DataFormat.File);

    public static async Task CopyTextAsync(Visual anchor, string text)
    {
        if (TopLevel.GetTopLevel(anchor)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    /// <summary>A pack from <see cref="PackDetail"/> in the shape the stores and panels take.</summary>
    public static PackSummary SummaryOf(PackDetail pack) => new(
        pack.Id, pack.Name, pack.Description, pack.OwnerId, pack.OwnerUsername, pack.Visibility,
        pack.IsShared, pack.IsEmpty, pack.MinecraftVersion, pack.Loader, pack.LoaderVersion,
        pack.CreatedAt, pack.UpdatedAt, pack.EffectivePermissions, pack.Summary);

    /// <summary>The store's website for one kind of pack, for the instance's Minecraft version.</summary>
    public static string StoreUrl(string kind, string? minecraftVersion) =>
        $"https://modrinth.com/{kind}" + (string.IsNullOrWhiteSpace(minecraftVersion)
            ? ""
            : "?v=" + Uri.EscapeDataString(minecraftVersion));

    /// <summary>A menu item with a Slate icon.</summary>
    public static MenuItem MenuItem(string header, Action action, string? glyph = null, bool danger = false)
    {
        var item = new MenuItem { Header = header };
        if (glyph is not null)
        {
            var icon = new TextBlock { Text = glyph, FontSize = 12 };
            icon.Classes.Add("icon");
            item.Icon = icon;
        }
        if (danger) item.Classes.Add("danger");
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { AppLog.LogError("instance-tabs", ex); }
        };
        return item;
    }
}
