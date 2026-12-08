using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>A hub tab that can reload itself (the Windows launcher's ISharingHubTab).</summary>
public interface ISharingHubTab
{
    Task RefreshAsync();

    /// <summary>The page was shown again; the default is a normal refresh.</summary>
    Task ReopenAsync() => RefreshAsync();
}

/// <summary>Small builders and helpers the Sharing, Storage and Teams pages share, so each page
/// stays about what it shows.</summary>
internal static class SharingUi
{
    public static TextBlock Text(string text, string? cls = null, bool wrap = false, bool trim = false)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (cls is not null) t.Classes.Add(cls);
        if (wrap) t.TextWrapping = TextWrapping.Wrap;
        if (trim) t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    public static Button Btn(string text, string? cls, Action click, string? tip = null)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (cls is not null) b.Classes.Add(cls);
        b.Click += (_, _) => click();
        if (tip is not null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>A button with a pixel icon and a label.</summary>
    public static Button IconLabel(string glyph, string text, string? cls, Action click, string? tip = null)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 12 };
        icon.Classes.Add("icon");
        var b = new Button
        {
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { icon, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } }
            }
        };
        if (cls is not null) b.Classes.Add(cls);
        b.Click += (_, _) => click();
        if (tip is not null) ToolTip.SetTip(b, tip);
        return b;
    }

    public static Button IconBtn(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, VerticalAlignment = VerticalAlignment.Center };
        b.Classes.Add("icon");
        b.Click += (_, _) => click();
        ToolTip.SetTip(b, tip);
        return b;
    }

    public static Border Pill(string text, string? cls = null, string? tip = null)
    {
        var p = new Border { Child = new TextBlock { Text = text } };
        p.Classes.Add("pill");
        if (cls is not null) p.Classes.Add(cls);
        if (tip is not null) ToolTip.SetTip(p, tip);
        return p;
    }

    public static Border Card(Control child, Thickness? padding = null)
    {
        var c = new Border { Child = child };
        c.Classes.Add("card");
        if (padding is { } p) c.Padding = p;
        return c;
    }

    public static Rectangle Divider()
    {
        var r = new Rectangle();
        r.Classes.Add("divider");
        return r;
    }

    /// <summary>A text-and-glyph line used as a section title with a right-aligned count.</summary>
    public static Control SectionTitle(string title, out TextBlock count)
    {
        count = Text("", "caption");
        var t = Text(title, "h3");
        var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        dock.Children.Add(t);
        return dock;
    }

    public static ComboBox Combo(params string[] items)
    {
        var box = new ComboBox { MinWidth = 160 };
        foreach (var i in items) box.Items.Add(new ComboBoxItem { Content = i });
        box.SelectedIndex = 0;
        return box;
    }

    public static TextBox Search(string watermark, double width = 240)
    {
        var box = new TextBox { Watermark = watermark, Width = width, VerticalContentAlignment = VerticalAlignment.Center };
        var icon = new TextBlock { Text = "", FontSize = 12, Margin = new Thickness(10, 0, 2, 0) };
        icon.Classes.Add("icon");
        icon.Bind(TextBlock.ForegroundProperty, icon.GetResourceObservable("TextTertiaryBrush"));
        box.InnerLeftContent = icon;
        return box;
    }

    public static string Plural(int n, string one, string? many = null) =>
        $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>Copies text; false when there is no clipboard.</summary>
    public static async Task<bool> CopyAsync(Visual from, string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(from)?.Clipboard is not { } clip) return false;
            await clip.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.clipboard", ex);
            return false;
        }
    }

    public static string OfflineTip(string? reason) =>
        "The server is not answering" + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")")
        + ", and sharing changes have to reach it.";

    /// <summary>Opens a menu under a button.</summary>
    public static void OpenMenu(Control anchor, IEnumerable<Control> items)
    {
        var menu = new ContextMenu();
        foreach (var i in items) menu.Items.Add(i);
        menu.Open(anchor);
    }

    public static MenuItem MenuRow(string text, Action click, string? glyph = null, bool enabled = true, string? tip = null)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        if (glyph is not null)
        {
            var g = new TextBlock { Text = glyph, FontSize = 12 };
            g.Classes.Add("icon");
            item.Icon = g;
        }
        if (tip is not null) ToolTip.SetTip(item, tip);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A plain, wrapped, muted line a menu cannot click.</summary>
    public static MenuItem DisabledRow(string text) => new()
    {
        Header = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 },
        IsEnabled = false
    };

    /// <summary>The name of a face chip's initials: first letters of the first two words.</summary>
    public static Border Face(AccessEntry a)
    {
        var chip = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 0, -6, 0),
            BorderThickness = new Thickness(1),
            Child = a.IsTeam
                ? Glyph("", 11)
                : new TextBlock
                {
                    Text = a.Initials,
                    FontSize = 9,
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
        };
        chip.Bind(Border.BackgroundProperty, chip.GetResourceObservable("AccentSoftBrush"));
        chip.Bind(Border.BorderBrushProperty, chip.GetResourceObservable("Surface2Brush"));
        ToolTip.SetTip(chip, a.Tip);
        return chip;
    }

    public static TextBlock Glyph(string glyph, double size = 14)
    {
        var g = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        g.Classes.Add("icon");
        return g;
    }

    /// <summary>Runs on the UI thread, whichever thread asks.</summary>
    public static void OnUi(Action work)
    {
        if (Dispatcher.UIThread.CheckAccess()) work();
        else Dispatcher.UIThread.Post(work);
    }

    /// <summary>A coloured swatch from a hex string.</summary>
    public static IBrush Swatch(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>A bar of coloured bands whose widths are proportional to their values.</summary>
    public static Control Bands(double height, params (double Value, IBrush Brush, string Tip, double Opacity)[] bands)
    {
        var grid = new Grid { Height = height };
        var drawn = bands.Where(b => b.Value > 0).ToList();
        for (var i = 0; i < drawn.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(drawn[i].Value, GridUnitType.Star));
            var first = i == 0;
            var last = i == drawn.Count - 1;
            var r = Math.Min(7, height / 2);
            var block = new Border
            {
                Background = drawn[i].Brush,
                Opacity = drawn[i].Opacity,
                CornerRadius = new CornerRadius(first ? r : 0, last ? r : 0, last ? r : 0, first ? r : 0),
                Margin = new Thickness(0, 0, last ? 0 : 1, 0)
            };
            ToolTip.SetTip(block, drawn[i].Tip);
            Grid.SetColumn(block, i);
            grid.Children.Add(block);
        }
        return grid;
    }

    /// <summary>A track with a unique band, a shared band and a rest, as in the Windows owner rows.</summary>
    public static Control OwnerBar(long unique, long shared, long rest, IBrush brush)
    {
        var grid = new Grid { Height = 6, Margin = new Thickness(0, 5, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(0, unique), GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(0, shared), GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(0, rest), GridUnitType.Star));
        grid.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(3) });
        var sh = new Border { Background = brush, Opacity = 0.4, CornerRadius = new CornerRadius(3) };
        Grid.SetColumn(sh, 1);
        grid.Children.Add(sh);
        return grid;
    }
}

/// <summary>
/// What every panel on these pages is: a body, the state overlay over it (loading, empty, error,
/// offline) and a status line with a busy bar under it. The Windows launcher's PageState, in short.
/// </summary>
internal sealed class PanelFrame : Grid
{
    private readonly ModStatePanel _overlay = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Width = 140, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Control _body;
    private readonly Button _stop = new() { Content = "Stop", IsVisible = false, VerticalAlignment = VerticalAlignment.Center };

    public PanelFrame(Control body)
    {
        _body = body;
        RowDefinitions = new RowDefinitions("*,Auto");
        _status.Classes.Add("caption");
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_stop, Dock.Right);
        DockPanel.SetDock(_bar, Dock.Right);
        bottom.Children.Add(_stop);
        bottom.Children.Add(_bar);
        bottom.Children.Add(_status);
        Grid.SetRow(bottom, 1);
        var top = new Grid { Children = { body, _overlay } };
        Children.Add(top);
        Children.Add(bottom);
        _stop.Click += (_, _) => StopRequested?.Invoke();
        _overlay.RetryRequested += () => RetryRequested?.Invoke();
    }

    public event Action? RetryRequested;
    public event Action? StopRequested;

    /// <summary>Nothing is on screen and a load runs.</summary>
    public void Loading(string line, bool stoppable = false)
    {
        _body.IsVisible = false;
        _overlay.Loading(line);
        _bar.IsVisible = false;
        _stop.IsVisible = stoppable;
        _status.Text = "";
    }

    /// <summary>The body shows, a refresh runs under it.</summary>
    public void Busy(string? line = null, bool stoppable = false)
    {
        _bar.IsVisible = true;
        _stop.IsVisible = stoppable;
        if (line is not null) _status.Text = line;
    }

    public void Ready(string? status = null)
    {
        _body.IsVisible = true;
        _overlay.Hide();
        _bar.IsVisible = false;
        _stop.IsVisible = false;
        _status.Text = status ?? "";
    }

    public void Empty(string title, string body, string glyph = "")
    {
        _body.IsVisible = false;
        _overlay.Empty(title, body, glyph);
        _bar.IsVisible = false;
        _stop.IsVisible = false;
    }

    public void Error(string title, string body)
    {
        _body.IsVisible = false;
        _overlay.Error(title, body);
        _bar.IsVisible = false;
        _stop.IsVisible = false;
    }

    public void Offline(string title, string body)
    {
        _body.IsVisible = false;
        _overlay.Offline(title, body);
        _bar.IsVisible = false;
        _stop.IsVisible = false;
    }

    public void Note(string text) => _status.Text = text;
}
