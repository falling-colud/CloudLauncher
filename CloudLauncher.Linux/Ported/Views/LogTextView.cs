// Ported from CloudLauncher/Views/LogTextView.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using Binding = Avalonia.Data.Binding;
using Brushes = CloudLauncher.Wpf.WpfBrushes;
using DataTemplate = Avalonia.Markup.Xaml.Templates.DataTemplate;
using DynamicResourceExtension = Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension;
using FontFamily = Avalonia.Media.FontFamily;
using FrameworkElement = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Key = Avalonia.Input.Key;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using ListBox = Avalonia.Controls.ListBox;
using ListBoxItem = Avalonia.Controls.ListBoxItem;
using MenuItem = Avalonia.Controls.MenuItem;
using ModifierKeys = Avalonia.Input.KeyModifiers;
using ScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility;
using ScrollViewer = Avalonia.Controls.ScrollViewer;
using Separator = Avalonia.Controls.Separator;
using Setter = Avalonia.Styling.Setter;
using Style = Avalonia.Styling.ControlTheme;
using TextBlock = System.Windows.Controls.TextBlock;
using TextWrapping = Avalonia.Media.TextWrapping;
using Thickness = Avalonia.Thickness;
using VirtualizingStackPanel = Avalonia.Controls.VirtualizingStackPanel;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>How much of a log the view is showing: everything, or only the lines that matter.</summary>
/// <remarks>Not a minimum <see cref="ThemeService.LogLevel"/>: that enum is ordered <c>Normal,
/// Muted, Warning, Error</c>, so "&gt;= level" would not mean anything useful.</remarks>
public enum LogFilterMode
{
    /// <summary>Every line.</summary>
    All,

    /// <summary>Warnings and errors only.</summary>
    Problems,

    /// <summary>Errors, stack traces and "Caused by:" only.</summary>
    Errors
}

/// <summary>A read-only log view that colours each line by what it is (error, warning, debug noise,
/// ordinary output) using the user's log colours, and can filter down to the lines being looked
/// for.</summary>
/// <remarks>A virtualising <see cref="ListBox"/>, so only the visible lines exist as elements and a
/// huge log costs about the same as a screenful. Search filters instead of jumping between matches,
/// and <see cref="FilterText"/> combines with <see cref="FilterMode"/>, so "errors only" plus a mod
/// id works.</remarks>
public sealed class LogTextView : ListBox
{
    protected override Type StyleKeyOverride => typeof(System.Windows.Controls.PlainListBox);

    /// <summary>Lines kept. Minecraft streams its whole session through here; past this the oldest
    /// go, as in <see cref="AppLog"/>'s own buffer.</summary>
    private const int MaxLines = 20_000;

    private readonly ObservableCollection<LogLine> _lines = new();
    private readonly ICollectionView _view;

    private string _filterText = "";
    private LogFilterMode _filterMode = LogFilterMode.All;

    public LogTextView()
    {
        _view = CollectionViewSource.GetDefaultView(_lines);
        _view.Filter = o => Passes((LogLine)o);
        this.WpfItemsSource = _view;
        this.SelectionMode = Avalonia.Controls.SelectionMode.Multiple;
        this.Background = Brushes.Transparent;
        this.BorderThickness = new Thickness(0);
        this.FontFamily = WpfFonts.Make("Cascadia Mono, Consolas, Lucida Console");
        this.FontSize = 11;
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        VirtualizingStackPanel.SetIsVirtualizing(this, true);
        VirtualizingStackPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        this.ItemTemplate = BuildTemplate();
        this.ItemContainerStyle = BuildContainerStyle();
        this.WpfMenu = BuildContextMenu();
    }

    /// <summary>Raised whenever the counts behind <see cref="VisibleLineCount"/>,
    /// <see cref="TotalLineCount"/> or <see cref="TrimmedLineCount"/> change, so a host can keep a
    /// "12 of 8,431 lines" caption current without polling.</summary>
    public event Action? StatsChanged;

    /// <summary>Substring every shown line must contain (case-insensitive). Empty shows
    /// everything.</summary>
    public string FilterText
    {
        get => _filterText;
        set
        {
            var next = value ?? "";
            if (_filterText == next) return;
            _filterText = next;
            ApplyFilter();
        }
    }

    /// <summary>Which levels are shown. Combines with <see cref="FilterText"/>.</summary>
    public LogFilterMode FilterMode
    {
        get => _filterMode;
        set
        {
            if (_filterMode == value) return;
            _filterMode = value;
            ApplyFilter();
        }
    }

    /// <summary>True when either half of the filter is narrowing the view.</summary>
    public bool IsFiltered => _filterText.Length > 0 || _filterMode != LogFilterMode.All;

    /// <summary>Lines currently on screen after filtering.</summary>
    public int VisibleLineCount => IsFiltered ? _lines.Count(Passes) : _lines.Count;

    /// <summary>Lines held in memory, filtered or not.</summary>
    public int TotalLineCount => _lines.Count;

    /// <summary>How many lines have been dropped from the start of the buffer to stay under the
    /// cap. Worth showing: on a long session the start of the log, where the mod list and first
    /// failure usually are, is what goes missing.</summary>
    public int TrimmedLineCount { get; private set; }

    /// <summary>The whole log as text, for copying and for callers that want a string. Always the
    /// full buffer, whatever the filter shows.</summary>
    public string Text
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var line in _lines) sb.AppendLine(line.Text);
            return sb.ToString();
        }
        set => SetText(value);
    }

    /// <summary>The lines the filter lets through, as text. This is what Copy means while a filter
    /// is on.</summary>
    public string VisibleText
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var line in _lines)
                if (Passes(line)) sb.AppendLine(line.Text);
            return sb.ToString();
        }
    }

    public void SetText(string? text)
    {
        _lines.Clear();
        TrimmedLineCount = 0;
        if (!string.IsNullOrEmpty(text))
        {
            foreach (var line in text.Split('\n'))
                Add(line.TrimEnd('\r'));
        }
        ScrollToEnd();
        StatsChanged?.Invoke();
    }

    public void Append(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0 && text.EndsWith('\n')) continue;
            Add(trimmed);
        }
        StatsChanged?.Invoke();
    }

    public void Clear()
    {
        _lines.Clear();
        TrimmedLineCount = 0;
        StatsChanged?.Invoke();
    }

    public void ScrollToEnd()
    {
        var last = LastVisibleLine();
        if (last is not null) this.ScrollIntoView(last);
    }

    private LogLine? LastVisibleLine()
    {
        for (var i = _lines.Count - 1; i >= 0; i--)
            if (Passes(_lines[i])) return _lines[i];
        return null;
    }

    private void Add(string line)
    {
        _lines.Add(new LogLine(line));
        // Trim in chunks: removing one line per append on a hot log is a lot of collection churn.
        if (_lines.Count > MaxLines + 1000)
        {
            for (var i = 0; i < 1000; i++) _lines.RemoveAt(0);
            TrimmedLineCount += 1000;
        }
    }

    private void ApplyFilter()
    {
        _view.Refresh();
        StatsChanged?.Invoke();
    }

    private bool Passes(LogLine line)
    {
        if (_filterMode == LogFilterMode.Errors && line.Level != ThemeService.LogLevel.Error) return false;
        if (_filterMode == LogFilterMode.Problems
            && line.Level is not (ThemeService.LogLevel.Error or ThemeService.LogLevel.Warning)) return false;
        return _filterText.Length == 0
               || line.Text.Contains(_filterText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ctrl+C copies the selected lines (or everything the filter shows, when nothing is
    /// selected), Ctrl+A selects them all.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopySelectionOrVisible();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void CopySelectionOrVisible()
    {
        var text = this.SelectedItems.Count > 0
            ? string.Join(Environment.NewLine, this.SelectedItems.Cast<LogLine>().Select(l => l.Text))
            : VisibleText;
        ClipboardHelper.TrySetText(text);
    }

    /// <summary>Right-click menu with the copy options and Select all.</summary>
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var copySelected = new MenuItem { Header = "Copy selected lines", InputGestureText = "Ctrl+C" };
        copySelected.Click += (_, _) => CopySelectionOrVisible();
        menu.Items.Add(copySelected);

        var copyShown = new MenuItem { Header = "Copy everything shown" };
        copyShown.Click += (_, _) => ClipboardHelper.TrySetText(VisibleText);
        menu.Items.Add(copyShown);

        var copyAll = new MenuItem { Header = "Copy the whole log" };
        copyAll.Click += (_, _) => ClipboardHelper.TrySetText(Text);
        menu.Items.Add(copyAll);

        menu.Items.Add(new Separator());

        var selectAll = new MenuItem { Header = "Select all", InputGestureText = "Ctrl+A" };
        selectAll.Click += (_, _) => this.SelectAll();
        menu.Items.Add(selectAll);

        menu.Opened += (_, _) =>
        {
            copySelected.IsEnabled = this.SelectedItems.Count > 0;
            copyShown.Visibility = IsFiltered ? Visibility.Visible : Visibility.Collapsed;
            copyAll.Header = IsFiltered ? "Copy the whole log" : "Copy all";
        };
        return menu;
    }

    /// <summary>One TextBlock per line, coloured by the line's level through <c>DynamicResource</c>
    /// so changing the log colours in Settings repaints an open log.</summary>
    /// <remarks>The colour lives in a <see cref="Style"/>: a value set directly on the templated
    /// TextBlock would outrank the DataTemplate trigger and make every line the same colour.</remarks>
    private static DataTemplate BuildTemplate()
    {
        var style = new Style(typeof(Avalonia.Controls.TextBlock));
        style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("LogTextBrush")));
        foreach (var (level, key) in new[]
                 {
                     (ThemeService.LogLevel.Error, "LogErrorBrush"),
                     (ThemeService.LogLevel.Warning, "LogWarningBrush"),
                     (ThemeService.LogLevel.Muted, "LogMutedBrush"),
                 })
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(LogLine.Level)), Value = level };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(key)));
            style.Triggers.Add(trigger);
        }

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(LogLine.Text)));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        text.SetValue(FrameworkElement.StyleProperty, style);
        return new DataTemplate { VisualTree = text };
    }

    /// <summary>Tight rows and no selection chrome beyond a subtle highlight: this is a log, not a list
    /// of things to click.</summary>
    private static Style BuildContainerStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 0, 6, 0)));
        style.Setters.Add(new Setter(MinHeightProperty, 0.0));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));

        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("LogSelectionBrush")));
        style.Triggers.Add(selected);
        return style;
    }

    /// <summary>One line and what it reads as. The template turns the level into a colour.</summary>
    private sealed class LogLine(string text)
    {
        public string Text { get; } = text;
        public ThemeService.LogLevel Level { get; } = ThemeService.LevelOf(text);
    }
}
