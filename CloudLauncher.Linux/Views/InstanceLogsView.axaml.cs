using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>What a row of the Logs list stands for.</summary>
public enum InstanceLogKind { GameLog, CrashReport, Game, Launcher }

/// <summary>A row of the Logs list: this session's output, the launcher's log, or a log file of the game's.</summary>
public sealed record InstanceLogRow(string Key, string Name, string Meta, string Glyph, string? Path,
    InstanceLogKind Kind, string Tip)
{
    public bool HasFile => !string.IsNullOrEmpty(Path);
}

/// <summary>
/// The instance page's Logs tab (the Windows launcher's Logs tab): this session's output and the launcher's
/// log first, then the game's own logs and crash reports, newest first. The log on show is coloured by
/// what each line is, can be narrowed by text and by level, copied and saved. The two live logs follow
/// what is written while the tab is open.
/// </summary>
public partial class InstanceLogsView : UserControl
{
    /// <summary>Lines kept in view; past this the oldest go (as on Windows, 20,000).</summary>
    private const int MaxLines = 20_000;

    private enum Level { Normal, Muted, Warning, Error }
    private enum Mode { All, Problems, Errors }

    private sealed class Line(string text)
    {
        public string Text { get; } = text;
        public Level Level { get; } = LevelOf(text);
    }

    private readonly PackDetail _pack;
    private readonly Guid _packId;
    private readonly List<Line> _all = new();
    private ObservableCollection<Line> _shown = new();
    private readonly List<string> _pending = new();
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private InstanceLogRow? _current;
    private int _read;
    private int _trimmed;
    private string _filter = "";
    private Mode _mode = Mode.All;
    private bool _attached;

    /// <summary>For the XAML previewer only.</summary>
    public InstanceLogsView() : this(null!) { }

    public InstanceLogsView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        _packId = pack?.Id ?? Guid.Empty;

        LogList.ItemTemplate = new FuncDataTemplate<InstanceLogRow>((row, _) => row is null ? null : RowTemplate(row));
        LineList.ItemTemplate = new FuncDataTemplate<Line>((line, _) => line is null ? null : LineTemplate(line));
        LineList.ItemsSource = _shown;
        LogList.ContextMenu = new ContextMenu();
        LogList.ContextMenu.Opening += (_, _) => FillRowMenu();
        LineList.ContextMenu = BuildLineMenu();
        LogList.SelectionChanged += OnRowSelected;
        FilterBox.TextChanged += (_, _) =>
        {
            _filter = (FilterBox.Text ?? "").Trim();
            Refilter();
        };
        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            FilterBox.Text = "";
            e.Handled = true;
        };
        LevelBox.SelectionChanged += (_, _) =>
        {
            _mode = LevelBox.SelectedIndex switch { 1 => Mode.Problems, 2 => Mode.Errors, _ => Mode.All };
            Refilter();
        };
        LineList.AddHandler(KeyDownEvent, OnLineKeyDown, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => { if (e.WidthChanged) LayoutHeader(); };
        _flush.Tick += (_, _) => Flush();
        AttachedToVisualTree += (_, _) => Attach();
        DetachedFromVisualTree += (_, _) => Detach();

        if (pack is not null) RefreshList();
    }

    // ── events ───────────────────────────────────────────────────────────────

    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        InstanceLog.Appended += OnInstanceAppended;
        InstanceLog.Cleared += OnInstanceCleared;
        if (_current?.Kind == InstanceLogKind.Launcher) AppLog.MessageAppended += OnLauncherLine;
        _flush.Start();
        LayoutHeader();
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        InstanceLog.Appended -= OnInstanceAppended;
        InstanceLog.Cleared -= OnInstanceCleared;
        AppLog.MessageAppended -= OnLauncherLine;
        _flush.Stop();
    }

    private void OnInstanceAppended(Guid packId, string text)
    {
        if (packId == _packId && _current?.Kind == InstanceLogKind.Game) _pending.Add(text);
    }

    private void OnInstanceCleared(Guid packId)
    {
        if (packId != _packId || _current?.Kind != InstanceLogKind.Game) return;
        _pending.Clear();
        SetLines("");
    }

    /// <summary>Launcher log lines arrive from any thread.</summary>
    private void OnLauncherLine(string line) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_current?.Kind == InstanceLogKind.Launcher) _pending.Add(line);
        });

    /// <summary>Adds what arrived since the last tick, at most four times a second: a modded game prints
    /// hundreds of lines a second while it starts.</summary>
    private void Flush()
    {
        if (_pending.Count == 0) return;
        var text = string.Join("\n", _pending);
        _pending.Clear();
        var atEnd = AtEnd();
        foreach (var raw in text.Split('\n'))
            Add(raw.TrimEnd('\r'), refresh: false);
        TrimIfNeeded();
        UpdateCount();
        UpdateEmpty();
        if (atEnd) ScrollToEnd();
    }

    private bool AtEnd()
    {
        var scroll = FindScroll();
        return scroll is null || scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
    }

    private ScrollViewer? FindScroll() =>
        Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<ScrollViewer>(LineList);

    private void ScrollToEnd() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_shown.Count > 0) LineList.ScrollIntoView(_shown[^1]);
        }, DispatcherPriority.Background);

    // ── the list of logs ─────────────────────────────────────────────────────

    private string GameDir => App.State.Packs.GameDir(_packId, _pack.Name);

    /// <summary>This session's output and the launcher's log, then every game log and crash report, newest
    /// first (crash reports ahead of logs).</summary>
    private void RefreshList()
    {
        var rows = new List<InstanceLogRow>
        {
            new("game", "Game Output", "This session: launch, game, transfers", "", null, InstanceLogKind.Game,
                "What the launch, the game and file transfers printed in this session, not a file on disk."),
            new("launcher", "Launcher Log", "What the launcher is doing right now", "", null, InstanceLogKind.Launcher,
                "The launcher's own log for this session, not a file on disk."),
        };
        var files = new List<(InstanceLogRow Row, DateTime At)>();
        try
        {
            var gameDir = GameDir;
            Collect(Path.Combine(gameDir, "logs"), "*.log*", crash: false);
            Collect(Path.Combine(gameDir, "crash-reports"), "crash-*.txt", crash: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.logs", ex);
            InstanceTabHelp.Say("The game's logs could not be listed: " + ex.Message, error: true);
        }
        rows.AddRange(files.OrderByDescending(f => f.Row.Kind == InstanceLogKind.CrashReport)
            .ThenByDescending(f => f.At).Select(f => f.Row));

        var logCount = files.Count(f => f.Row.Kind == InstanceLogKind.GameLog);
        var crashCount = files.Count - logCount;
        CountLabel.Text = (logCount, crashCount) switch
        {
            (0, 0) => "No Minecraft logs yet",
            (_, 0) => $"{logCount} log{(logCount == 1 ? "" : "s")}",
            (0, _) => $"{crashCount} crash report{(crashCount == 1 ? "" : "s")}",
            _ => $"{logCount} log{(logCount == 1 ? "" : "s")} · {crashCount} crash report{(crashCount == 1 ? "" : "s")}"
        };

        var previous = _current?.Key;
        LogList.ItemsSource = rows;
        var pick = previous is null ? null : rows.FirstOrDefault(r => r.Key == previous);
        // The same row stays on show (its text is read again below); a fresh tab opens on the first.
        _current = null;
        LogList.SelectedItem = pick ?? rows[0];

        void Collect(string dir, string pattern, bool crash)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in new DirectoryInfo(dir).GetFiles(pattern))
            {
                var meta = (crash ? "Crash report · " : "")
                           + $"{TimeFormat.DateTime(f.LastWriteTime)} · {InstanceTabHelp.FormatSize(f.Length)}";
                files.Add((new InstanceLogRow("file:" + f.FullName, f.Name, meta, crash ? "" : "", f.FullName,
                    crash ? InstanceLogKind.CrashReport : InstanceLogKind.GameLog, f.FullName), f.LastWriteTime));
            }
        }
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => RefreshList();

    private Control RowTemplate(InstanceLogRow row)
    {
        var (bg, fg) = row.Kind switch
        {
            InstanceLogKind.Launcher => ("Surface4Brush", "WarningBrush"),
            InstanceLogKind.Game => ("AccentSoftBrush", "AccentTextBrush"),
            InstanceLogKind.CrashReport => ("DangerBrush", null),
            _ => ("Surface3Brush", "TextSecondaryBrush")
        };
        var glyph = new TextBlock
        {
            Text = row.Glyph,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = fg is null ? Brushes.White : Res(fg)
        };
        glyph.Classes.Add("icon");
        var tile = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0),
            Background = Res(bg), Child = glyph, VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var meta = new TextBlock { Text = row.Meta, TextTrimming = TextTrimming.CharacterEllipsis };
        meta.Classes.Add("caption");
        var panel = new DockPanel { Margin = new Thickness(2, 4) };
        DockPanel.SetDock(tile, Dock.Left);
        panel.Children.Add(tile);
        panel.Children.Add(new StackPanel { Children = { name, meta } });
        ToolTip.SetTip(panel, row.Tip);
        return panel;
    }

    private Control LineTemplate(Line line)
    {
        var key = line.Level switch
        {
            Level.Error => "DangerBrush",
            Level.Warning => "WarningBrush",
            Level.Muted => "TextTertiaryBrush",
            _ => "TextSecondaryBrush"
        };
        return new TextBlock
        {
            Text = line.Text,
            FontFamily = InstancePage.MonoFont,
            FontSize = 11,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = Res(key)
        };
    }

    private IBrush Res(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    // ── showing one log ──────────────────────────────────────────────────────

    private async void OnRowSelected(object? sender, SelectionChangedEventArgs e)
    {
        AppLog.MessageAppended -= OnLauncherLine;
        _pending.Clear();
        var row = LogList.SelectedItem as InstanceLogRow;
        _current = row;
        var read = ++_read;
        if (row is null)
        {
            SetLines("");
            EmptyLabel.Text = "";
            EmptyLabel.IsVisible = false;
            return;
        }

        switch (row.Kind)
        {
            case InstanceLogKind.Game:
                SetLines(InstanceLog.Text(_packId));
                UpdateEmpty("Nothing yet. The launch, the game's own output and file transfers show here while they run.");
                break;
            case InstanceLogKind.Launcher:
                SetLines(AppLog.Buffer);
                UpdateEmpty("The launcher has logged nothing yet.");
                if (_attached) AppLog.MessageAppended += OnLauncherLine;
                break;
            default:
                SetLines("");
                UpdateEmpty("Reading...");
                string text;
                try
                {
                    // A modded latest.log can be tens of megabytes: read off the UI thread.
                    var path = row.Path!;
                    text = await Task.Run(() => ReadLogText(path));
                }
                catch (Exception ex)
                {
                    if (read == _read) UpdateEmpty("This log could not be read: " + ex.Message);
                    return;
                }
                if (read != _read) return;   // another row was picked meanwhile
                SetLines(text);
                UpdateEmpty("This log is empty.");
                break;
        }
    }

    /// <summary>A log file as text: un-gzipped when rolled, and only its last 200,000 characters when long,
    /// since the end is where the failure is.</summary>
    private static string ReadLogText(string path)
    {
        string text;
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var reader = new StreamReader(gz);
            text = reader.ReadToEnd();
        }
        else
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            text = reader.ReadToEnd();
        }
        const int maxChars = 2_000_000;
        if (text.Length > maxChars) text = text[^maxChars..];
        return text.Replace("\r\n", "\n");
    }

    private string _emptyText = "";

    private void UpdateEmpty(string? text = null)
    {
        if (text is not null) _emptyText = text;
        EmptyLabel.Text = _emptyText;
        EmptyLabel.IsVisible = _shown.Count == 0 && _emptyText.Length > 0
                               && (_all.Count == 0 || _emptyText == "Reading...");
        if (_all.Count > 0 && _shown.Count == 0)
        {
            EmptyLabel.Text = "No line matches.";
            EmptyLabel.IsVisible = true;
        }
    }

    private void SetLines(string? text)
    {
        _all.Clear();
        _trimmed = 0;
        if (!string.IsNullOrEmpty(text))
        {
            foreach (var raw in text.TrimEnd('\n').Split('\n'))
                _all.Add(new Line(raw.TrimEnd('\r')));
            TrimIfNeeded();
        }
        Refilter(scrollToEnd: true);
    }

    private void Add(string text, bool refresh)
    {
        var line = new Line(text);
        _all.Add(line);
        if (Passes(line)) _shown.Add(line);
        if (refresh) UpdateCount();
    }

    private void TrimIfNeeded()
    {
        if (_all.Count <= MaxLines + 1000) return;
        // In chunks: removing one line per append on a hot log is a lot of churn.
        _all.RemoveRange(0, _all.Count - MaxLines);
        _trimmed += 1000;
        _shown = new ObservableCollection<Line>(_all.Where(Passes));
        LineList.ItemsSource = _shown;
    }

    private bool IsFiltered => _filter.Length > 0 || _mode != Mode.All;

    private bool Passes(Line line)
    {
        if (_mode == Mode.Errors && line.Level != Level.Error) return false;
        if (_mode == Mode.Problems && line.Level is not (Level.Error or Level.Warning)) return false;
        return _filter.Length == 0 || line.Text.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private void Refilter(bool scrollToEnd = true)
    {
        _shown = new ObservableCollection<Line>(IsFiltered ? _all.Where(Passes) : _all);
        LineList.ItemsSource = _shown;
        UpdateCount();
        UpdateEmpty();
        if (scrollToEnd) ScrollToEnd();
    }

    /// <summary>The "N of M lines" caption, and a note when the cap has dropped the start of the log, so
    /// missing early lines are not mistaken for a mod that never loaded.</summary>
    private void UpdateCount()
    {
        var text = IsFiltered ? $"{_shown.Count:N0} of {_all.Count:N0} lines" : $"{_all.Count:N0} lines";
        if (_trimmed > 0) text += $" · earliest {_trimmed:N0} trimmed";
        LinesLabel.Text = text;
        ToolTip.SetTip(LinesLabel, text);
    }

    private static Level LevelOf(string line)
    {
        if (line.Length == 0) return Level.Normal;
        if (Has(line, "ERROR") || Has(line, "SEVERE") || Has(line, "FATAL") || Has(line, "Exception")
            || line.StartsWith("\tat ", StringComparison.Ordinal) || Has(line, "Caused by:"))
            return Level.Error;
        if (Has(line, "WARN")) return Level.Warning;
        if (Has(line, "DEBUG") || Has(line, "TRACE")) return Level.Muted;
        return Level.Normal;
    }

    private static bool Has(string line, string token) => line.Contains(token, StringComparison.OrdinalIgnoreCase);

    // ── header layout ────────────────────────────────────────────────────────

    /// <summary>Find and level sit beside the title when the row is wide enough, else on a line of their
    /// own under it; the buttons fold to icons when even the title row is tight.</summary>
    private void LayoutHeader()
    {
        var width = HeaderGrid.Bounds.Width;
        if (width <= 0) return;
        var wide = width >= 980;
        if (wide)
        {
            Grid.SetRow(FilterRow, 0);
            Grid.SetColumn(FilterRow, 1);
            Grid.SetColumnSpan(FilterRow, 1);
            FilterRow.Margin = new Thickness(0, 0, 12, 0);
        }
        else
        {
            Grid.SetRow(FilterRow, 1);
            Grid.SetColumn(FilterRow, 0);
            Grid.SetColumnSpan(FilterRow, 3);
            FilterRow.Margin = new Thickness(0, 10, 0, 0);
        }
        var labels = width >= 640;
        foreach (var label in new[] { CopyLabel, SaveLabel, FolderLabel }) label.IsVisible = labels;
    }

    // ── copy, save, folder ───────────────────────────────────────────────────

    private string VisibleText => string.Join("\n", _shown.Select(l => l.Text)) + (_shown.Count > 0 ? "\n" : "");
    private string WholeText => string.Join("\n", _all.Select(l => l.Text)) + (_all.Count > 0 ? "\n" : "");

    private async void OnCopyLog(object? sender, RoutedEventArgs e)
    {
        var text = IsFiltered ? VisibleText : WholeText;
        if (string.IsNullOrWhiteSpace(text)) { InstanceTabHelp.Say("There is nothing in this log to copy."); return; }
        if (await InstanceTabHelp.CopyTextAsync(this, text))
            InstanceTabHelp.Say(IsFiltered ? $"Copied {_shown.Count:N0} matching line(s)." : "Log copied to the clipboard.");
        else
            InstanceTabHelp.Say("The log could not be copied: the clipboard could not be reached.", error: true);
    }

    private async void OnSaveLogAs(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (LogList.SelectedItem is not InstanceLogRow row) return;
            var text = IsFiltered ? VisibleText : WholeText;
            if (string.IsNullOrWhiteSpace(text)) { InstanceTabHelp.Say("There is nothing in this log to save."); return; }

            var suggested = row.HasFile
                ? Path.GetFileNameWithoutExtension(row.Path!) + ".txt"
                : $"{InstanceTabHelp.SafeFileName(_pack?.Name ?? "instance")}-{row.Name.ToLowerInvariant().Replace(' ', '-')}.txt";
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Log",
                SuggestedFileName = suggested,
                DefaultExtension = "txt",
                FileTypeChoices =
                [
                    new FilePickerFileType("Text file") { Patterns = ["*.txt"] },
                    new FilePickerFileType("Log file") { Patterns = ["*.log"] },
                    FilePickerFileTypes.All
                ]
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            await Task.Run(() => File.WriteAllText(path, text));
            InstanceTabHelp.Say("Saved " + path);
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.logs", ex);
            InstanceTabHelp.Say("Could not save the log: " + ex.Message, error: true);
        }
    }

    private void OnOpenLogsFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(GameDir, "logs");
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) InstanceTabHelp.Say("The folder could not be opened.", error: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.logs", ex);
            InstanceTabHelp.Say("The folder could not be opened: " + ex.Message, error: true);
        }
    }

    // ── menus ────────────────────────────────────────────────────────────────

    /// <summary>The list's right-click menu, made fresh each time so it matches the row under the pointer.</summary>
    private void FillRowMenu()
    {
        var menu = LogList.ContextMenu!;
        menu.Items.Clear();
        menu.Items.Add(InstanceTabHelp.Item("Open in Editor", OpenInEditor, ""));
        menu.Items.Add(InstanceTabHelp.Item("Copy Contents", () => OnCopyLog(null, new RoutedEventArgs()), ""));
        menu.Items.Add(InstanceTabHelp.Item("Copy Path", CopyPath));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", Reveal, ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete...", () => _ = DeleteAsync(), "", danger: true));
    }

    /// <summary>The selected row if a file sits behind it, otherwise null with the reason shown. The launcher
    /// and game output rows are live buffers, so these actions do not apply to them.</summary>
    private InstanceLogRow? RequireFile()
    {
        if (LogList.SelectedItem is not InstanceLogRow row) { InstanceTabHelp.Say("Select a log first."); return null; }
        if (!row.HasFile)
        {
            InstanceTabHelp.Say($"'{row.Name}' is a live view, not a file on disk. Use Copy or Save As instead.");
            return null;
        }
        return row;
    }

    private void OpenInEditor()
    {
        if (RequireFile() is not { } row) return;
        if (!SafeLaunch.OpenFile(row.Path)) InstanceTabHelp.Say("Could not open that log.", error: true);
    }

    private async void CopyPath()
    {
        if (RequireFile() is not { } row) return;
        InstanceTabHelp.Say(await InstanceTabHelp.CopyTextAsync(this, row.Path!)
            ? "Path copied." : "Could not reach the clipboard.");
    }

    private void Reveal()
    {
        if (RequireFile() is not { } row) return;
        if (!SafeLaunch.RevealFile(row.Path)) InstanceTabHelp.Say("The folder could not be opened.", error: true);
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (RequireFile() is not { } row) return;
            var ok = await MainWindow.Current.ConfirmAsync("Delete Log",
                $"Delete {row.Name}? This removes the file from disk.", "Delete", "Cancel", danger: true);
            if (!ok) return;
            File.Delete(row.Path!);
            InstanceTabHelp.Say($"Deleted {row.Name}.");
            RefreshList();
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.logs", ex);
            InstanceTabHelp.Say("Could not delete that log: " + ex.Message, error: true);
        }
    }

    private ContextMenu BuildLineMenu()
    {
        var copySelected = InstanceTabHelp.Item("Copy Selected Lines", () => _ = CopySelectionOrShownAsync(), gesture: "Ctrl+C");
        var copyShown = InstanceTabHelp.Item("Copy Everything Shown", () => _ = CopyAsync(VisibleText));
        var copyAll = InstanceTabHelp.Item("Copy Whole Log", () => _ = CopyAsync(WholeText));
        var selectAll = InstanceTabHelp.Item("Select All", () => LineList.SelectAll(), gesture: "Ctrl+A");
        var menu = new ContextMenu { Items = { copySelected, copyShown, copyAll, new Separator(), selectAll } };
        menu.Opening += (_, _) =>
        {
            copySelected.IsEnabled = LineList.SelectedItems?.Count > 0;
            copyShown.IsVisible = IsFiltered;
            copyAll.Header = IsFiltered ? "Copy Whole Log" : "Copy All";
        };
        return menu;
    }

    private void OnLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            _ = CopySelectionOrShownAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
        {
            LineList.SelectAll();
            e.Handled = true;
        }
    }

    private Task CopySelectionOrShownAsync()
    {
        var text = LineList.SelectedItems is { Count: > 0 } selected
            ? string.Join("\n", selected.OfType<Line>().Select(l => l.Text))
            : VisibleText;
        return CopyAsync(text);
    }

    private async Task CopyAsync(string text)
    {
        if (!await InstanceTabHelp.CopyTextAsync(this, text))
            InstanceTabHelp.Say("The clipboard could not be reached.", error: true);
    }
}
