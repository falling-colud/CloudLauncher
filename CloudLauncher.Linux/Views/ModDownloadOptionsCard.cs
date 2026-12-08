using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// The "download with options" card (the Windows launcher's ModDownloadOptionsDialog). The user picks
/// priority, content size, category, note, side and flags, then Download; <see cref="ApplyTo"/> writes
/// them onto the mod's metadata once it is downloaded.
/// </summary>
public sealed class ModDownloadOptionsCard : UserControl
{
    private readonly TaskCompletionSource<bool> _tcs = new();

    /// <summary>The pack's category names, in the order the Categories page lists them. Index 0 of the
    /// category box is the "no category" entry, so this is offset by one.</summary>
    private readonly List<string> _categories = new();

    private readonly ComboBox _priority = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 4, 0, 14) };
    private readonly ComboBox _size = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 4, 0, 14) };
    private readonly ComboBox _category = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 4, 0, 14) };
    private readonly TextBox _note = new() { MaxLength = 200, Margin = new(0, 4, 0, 14) };
    private readonly RadioButton _sideBoth = new() { Content = "Client + Server", GroupName = "side", IsChecked = true, Margin = new(0, 3) };
    private readonly RadioButton _sideClient = new() { Content = "Client only", GroupName = "side", Margin = new(0, 3) };
    private readonly RadioButton _sideServer = new() { Content = "Server only", GroupName = "side", Margin = new(0, 3) };
    private readonly CheckBox _library = new() { Content = "Library", Margin = new(0, 3) };
    private readonly CheckBox _testing = new() { Content = "Testing", Margin = new(0, 3) };
    private readonly CheckBox _extra = new() { Content = "Extra (optional)", Margin = new(0, 3) };

    /// <param name="packId">The pack being downloaded into, so the Category box can offer that pack's own
    /// categories. Null leaves the box out entirely.</param>
    public ModDownloadOptionsCard(string modName, Guid? packId = null)
    {
        Focusable = true;

        foreach (var p in new[] { "Normal (0)", "P1", "P2", "P3", "P4", "P5" })
            _priority.Items.Add(new ComboBoxItem { Content = p });
        _priority.SelectedIndex = 0;

        for (var s = 0; s <= ModContentSize.Max; s++)
        {
            var item = new ComboBoxItem { Content = s == 0 ? "Unset" : ModContentSize.Label(s) };
            ToolTip.SetTip(item, ModContentSize.Describe(s));
            _size.Items.Add(item);
        }
        _size.SelectedIndex = 0;
        ToolTip.SetTip(_size, "How much this mod adds to the pack - independent of priority, which is how much you care about it.");

        if (packId is { } id)
        {
            _categories.AddRange(App.State.ModMetadata.Categories(id).Select(c => c.Name));
            _category.Items.Add(new ComboBoxItem { Content = "No category" });
            foreach (var name in _categories) _category.Items.Add(new ComboBoxItem { Content = name });
            _category.SelectedIndex = 0;
        }
        ToolTip.SetTip(_category, "File the mod straight into one of this pack's categories.");
        ToolTip.SetTip(_note, "Why you are adding it, what to test - shown on the mod's card.");

        var heading = new TextBlock { Text = modName, TextTrimming = TextTrimming.CharacterEllipsis };
        heading.Classes.Add("h2");
        var sub = new TextBlock { Text = "Set the options to apply to this mod, then download.", Margin = new(0, 2, 0, 16) };
        sub.Classes.Add("muted");

        var body = new StackPanel
        {
            Margin = new(0, 0, 14, 0),
            Children =
            {
                Caption("Priority"), _priority,
                Caption("Content size"), _size
            }
        };
        if (_categories.Count > 0)
        {
            body.Children.Add(Caption("Category"));
            body.Children.Add(_category);
        }
        body.Children.Add(Caption("Note"));
        body.Children.Add(_note);
        body.Children.Add(Caption("Side"));
        body.Children.Add(new StackPanel { Margin = new(0, 6, 0, 14), Children = { _sideBoth, _sideClient, _sideServer } });
        body.Children.Add(Caption("Flags"));
        body.Children.Add(new StackPanel { Margin = new(0, 6, 0, 18), Children = { _library, _testing, _extra } });

        // Capped and scrollable, so the card fits a small window.
        var scroll = new ScrollViewer
        {
            MaxHeight = 430, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body
        };

        var cancel = new Button { Content = "Cancel", HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) => _tcs.TrySetResult(false);
        var download = new Button { Content = "Download", HorizontalContentAlignment = HorizontalAlignment.Center };
        download.Classes.Add("primary");
        download.Click += (_, _) => _tcs.TrySetResult(true);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new(0, 4, 0, 0), Children = { cancel, download }
        };

        var card = new Border { Width = 400, Child = new StackPanel { Children = { heading, sub, scroll, buttons } } };
        card.Classes.Add("dialog");
        Content = card;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { _tcs.TrySetResult(false); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Focus(), Avalonia.Threading.DispatcherPriority.Background);
    }

    private static TextBlock Caption(string text)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add("caption");
        return t;
    }

    public Task<bool> Result => _tcs.Task;
    public void Cancel() => _tcs.TrySetResult(false);

    /// <summary>Shows the card over the page. Returns the card if Download was clicked, else null.</summary>
    public static async Task<ModDownloadOptionsCard?> ShowAsync(MainWindow host, string modName, Guid? packId = null)
    {
        var card = new ModDownloadOptionsCard(modName, packId);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result ? card : null;
    }

    /// <summary>Applies every chosen option onto the mod's saved flags.</summary>
    /// <remarks>The category is appended, not assigned: a mod can be in several, and an earlier download
    /// of the same project may already have filed it.</remarks>
    public void ApplyTo(ModMeta meta)
    {
        meta.Priority = _priority.SelectedIndex < 0 ? 0 : _priority.SelectedIndex; // 0=Normal, 1..5=P1..P5
        meta.ContentSize = ModContentSize.Clamp(Math.Max(0, _size.SelectedIndex));
        meta.Side = _sideClient.IsChecked == true ? ModSide.Client
                  : _sideServer.IsChecked == true ? ModSide.Server
                  : ModSide.Both;
        meta.IsLibrary = _library.IsChecked == true;
        meta.IsTesting = _testing.IsChecked == true;
        meta.IsExtra = _extra.IsChecked == true;

        var categoryIndex = _category.SelectedIndex - 1;   // index 0 is "No category"
        if (categoryIndex >= 0 && categoryIndex < _categories.Count)
        {
            var name = _categories[categoryIndex];
            if (!meta.Categories.Contains(name, StringComparer.OrdinalIgnoreCase)) meta.Categories.Add(name);
        }

        var note = _note.Text?.Trim();
        if (!string.IsNullOrEmpty(note)) meta.Note = note;
    }
}
