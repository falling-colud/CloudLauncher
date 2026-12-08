using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// A form over a server's <c>server.properties</c>: the keys people usually change, plus a list of every
/// key in the file (the Windows ServerPropertiesEditor).
/// </summary>
/// <remarks>
/// <see cref="ServerPropertiesService"/> keeps comments, key order, unknown keys and line endings, and
/// the form only writes keys whose value was changed. Saving a fresh server therefore does not add dozens
/// of guessed defaults, which matters because modded servers write their own settings into this file.
/// </remarks>
public sealed class ServerPropertiesPanel : UserControl
{
    private enum Kind { Text, Combo, Check }

    /// <summary>One form field: its control, how to read it from the file and how to write it back.</summary>
    private sealed class Field
    {
        public required string Label { get; init; }
        public required Kind Kind { get; init; }
        public string? Tip { get; init; }
        public string[] Options { get; init; } = [];
        public bool Numeric { get; init; }
        public long Min { get; init; }
        public long Max { get; init; }
        public required Func<ServerProperties, string> Get { get; init; }
        public required Action<ServerProperties, string> Apply { get; init; }
        public Control Ctl { get; set; } = null!;
        public string Saved { get; set; } = "";
    }

    /// <summary>One row of the every-key list. A row is only written back when it differs from what it
    /// was filled with, so unchanged rows cannot overwrite edits made in the form.</summary>
    private sealed class RawRow
    {
        public string Key = "";
        public string Original = "";
        public string Value = "";
        public Control View = null!;
        public bool Changed => !string.Equals(Value, Original, StringComparison.Ordinal);
    }

    private readonly bool _canEdit;
    private readonly List<Field> _fields = [];
    private readonly List<RawRow> _raw = [];
    private readonly StackPanel _rawList = new() { Spacing = 4 };
    private readonly TextBlock _rawCount = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _notice = new() { IsVisible = false, Margin = new(0, 0, 0, 12), Padding = new(12, 9) };
    private readonly TextBlock _noticeText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), IsVisible = false };
    private readonly Button _save = new() { Content = "Save", IsEnabled = false };
    private readonly Expander _rawExpander = new() { Header = "Every key in this file", Margin = new(0, 0, 0, 4) };

    private ServerPropertiesFile? _file;
    private string? _dir;
    private bool _running;

    /// <summary>Set while the form is being filled, so those writes are not taken for user edits.</summary>
    private bool _filling;

    /// <summary>True when the form holds changes that are not in the file.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>The port the form is showing. The hosting page prints it in its connect hint.</summary>
    public int Port { get; private set; } = 25565;

    /// <summary>A sentence for the host's status line. Never an exception's own words.</summary>
    public event Action<string>? Status;

    /// <summary>Raised after a save that changed the port.</summary>
    public event Action<int>? PortChanged;

    public ServerPropertiesPanel(bool canEdit)
    {
        _canEdit = canEdit;
        Define();

        _path.Classes.Add("caption");
        _path.Margin = new(0, 2, 0, 0);
        var heading = new TextBlock { Text = "server.properties" };
        heading.Classes.Add("h3");

        var reload = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { Glyph(0xE72C), new TextBlock { Text = "Reload", VerticalAlignment = VerticalAlignment.Center } }
            }
        };
        ToolTip.SetTip(reload, "Read the file again and throw away anything not saved");
        reload.Click += async (_, _) => await ReloadAsync();
        _save.Click += async (_, _) =>
        {
            try { await SaveAsync(); }
            catch (Exception ex)
            {
                AppLog.LogError("server-props", ex);
                Status?.Invoke("server.properties could not be saved. The full error is in the launcher log.");
            }
        };
        ToolTip.SetTip(_save, "Write these settings back to server.properties");
        var headerRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { reload, _save } };
        var header = new DockPanel { Margin = new(18, 0, 18, 10) };
        DockPanel.SetDock(headerRight, Dock.Right);
        header.Children.Add(headerRight);
        header.Children.Add(new StackPanel { Children = { heading, _path } });

        _notice.Background = Brush("Surface2Brush");
        _notice.BorderBrush = Brush("WarningBrush");
        _notice.BorderThickness = new(1);
        _notice.CornerRadius = new(4);
        _noticeText.Classes.Add("caption");
        var warn = Glyph(0xE7BA);
        Res(warn, TextBlock.ForegroundProperty, "WarningBrush");
        warn.VerticalAlignment = VerticalAlignment.Top;
        warn.Margin = new(0, 0, 10, 0);
        DockPanel.SetDock(warn, Dock.Left);
        _notice.Child = new DockPanel { Children = { warn, _noticeText } };

        _error.Classes.Add("danger");
        var addKey = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { Glyph(0xE710), new TextBlock { Text = "Add a Key", VerticalAlignment = VerticalAlignment.Center } }
            },
            IsEnabled = canEdit
        };
        addKey.Click += async (_, _) => await AddKeyAsync();
        _rawCount.Classes.Add("caption");
        var rawHead = new DockPanel { Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(addKey, Dock.Right);
        rawHead.Children.Add(addKey);
        rawHead.Children.Add(_rawCount);
        _rawExpander.Content = new StackPanel
        {
            Margin = new(0, 10, 0, 0),
            Children = { rawHead, new ScrollViewer { MaxHeight = 320, Content = _rawList } }
        };

        var body = new StackPanel
        {
            Children =
            {
                Section("World", ["Message of the day", "World folder (level-name)", "Seed (blank = random)",
                    "Spawn protection (blocks)", "Game mode", "Difficulty", "Max world size (blocks)",
                    "Hardcore", "Allow the Nether", "Command blocks"]),
                Section("Players", ["Max players", "Idle kick after (minutes, 0 = never)", "View distance (chunks)",
                    "Simulation distance (chunks)", "Online mode (Mojang accounts)", "Whitelist",
                    "Kick players removed from the whitelist", "PvP", "Allow flight"]),
                Section("Network", ["Port", "Query port", "RCON port", "RCON password", "Query protocol", "RCON"]),
                _rawExpander, _error
            }
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        grid.Children.Add(header);
        Grid.SetRow(_notice, 1);
        grid.Children.Add(_notice);
        var scroll = new ScrollViewer { Content = body, Padding = new(0, 0, 6, 0), VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);
        Content = grid;

        if (!canEdit)
        {
            const string why = "You have read-only access to this instance, so its server settings cannot be changed here.";
            _save.IsEnabled = false;
            ToolTip.SetTip(_save, why);
            ToolTip.SetTip(addKey, why);
            foreach (var f in _fields) f.Ctl.IsEnabled = false;
        }
    }

    // ── the fields ───────────────────────────────────────────────────────────

    private void Define()
    {
        string I(int v) => v.ToString(CultureInfo.InvariantCulture);
        string L(long v) => v.ToString(CultureInfo.InvariantCulture);
        string B(bool v) => v ? "true" : "false";

        void Text(string label, Func<ServerProperties, string> get, Action<ServerProperties, string> set, string? tip = null) =>
            _fields.Add(new Field { Label = label, Kind = Kind.Text, Tip = tip, Get = get, Apply = set });
        void Num(string label, long min, long max, Func<ServerProperties, string> get, Action<ServerProperties, long> set, bool wide = false) =>
            _fields.Add(new Field
            {
                Label = label, Kind = Kind.Text, Numeric = true, Min = min, Max = max, Get = get,
                Apply = (p, s) => set(p, long.Parse(s.Trim(), CultureInfo.InvariantCulture))
            });
        void Combo(string label, string[] options, Func<ServerProperties, string> get, Action<ServerProperties, string> set) =>
            _fields.Add(new Field { Label = label, Kind = Kind.Combo, Options = options, Get = get, Apply = set });
        void Check(string label, Func<ServerProperties, bool> get, Action<ServerProperties, bool> set, string? tip = null) =>
            _fields.Add(new Field { Label = label, Kind = Kind.Check, Tip = tip, Get = p => B(get(p)), Apply = (p, s) => set(p, s == "true") });

        // World
        Text("Message of the day", p => p.Motd, (p, s) => p.Motd = s, "The line players see beside this server in their list");
        Text("World folder (level-name)", p => p.LevelName, (p, s) => p.LevelName = s.Trim());
        Text("Seed (blank = random)", p => p.LevelSeed, (p, s) => p.LevelSeed = s.Trim());
        Num("Spawn protection (blocks)", 0, 100000, p => I(p.SpawnProtection), (p, v) => p.SpawnProtection = (int)v);
        Combo("Game mode", ["survival", "creative", "adventure", "spectator"], p => p.Gamemode, (p, s) => p.Gamemode = s);
        Combo("Difficulty", ["peaceful", "easy", "normal", "hard"], p => p.Difficulty, (p, s) => p.Difficulty = s);
        Num("Max world size (blocks)", 1, 29999984, p => L(p.MaxWorldSize), (p, v) => p.MaxWorldSize = v);
        Check("Hardcore", p => p.Hardcore, (p, v) => p.Hardcore = v, "Death is permanent and the difficulty is locked to hard");
        Check("Allow the Nether", p => p.AllowNether, (p, v) => p.AllowNether = v);
        Check("Command blocks", p => p.EnableCommandBlock, (p, v) => p.EnableCommandBlock = v);

        // Players
        Num("Max players", 1, 100000, p => I(p.MaxPlayers), (p, v) => p.MaxPlayers = (int)v);
        Num("Idle kick after (minutes, 0 = never)", 0, 100000, p => I(p.PlayerIdleTimeout), (p, v) => p.PlayerIdleTimeout = (int)v);
        Num("View distance (chunks)", 2, 64, p => I(p.ViewDistance), (p, v) => p.ViewDistance = (int)v);
        Num("Simulation distance (chunks)", 2, 64, p => I(p.SimulationDistance), (p, v) => p.SimulationDistance = (int)v);
        Check("Online mode (Mojang accounts)", p => p.OnlineMode, (p, v) => p.OnlineMode = v,
            "Off skips the Microsoft account check, so anyone can join under any name");
        Check("Whitelist", p => p.WhiteList, (p, v) => p.WhiteList = v);
        Check("Kick players removed from the whitelist", p => p.EnforceWhitelist, (p, v) => p.EnforceWhitelist = v);
        Check("PvP", p => p.Pvp, (p, v) => p.Pvp = v);
        Check("Allow flight", p => p.AllowFlight, (p, v) => p.AllowFlight = v,
            "Leave on for packs with jetpacks or elytra mods, or players get kicked for flying");

        // Network
        Num("Port", 1, 65535, p => I(p.ServerPort), (p, v) => p.ServerPort = (int)v);
        Num("Query port", 1, 65535, p => I(p.QueryPort), (p, v) => p.QueryPort = (int)v);
        Num("RCON port", 1, 65535, p => I(p.RconPort), (p, v) => p.RconPort = (int)v);
        Text("RCON password", p => p.RconPassword, (p, s) => p.RconPassword = s);
        Check("Query protocol", p => p.EnableQuery, (p, v) => p.EnableQuery = v);
        Check("RCON", p => p.EnableRcon, (p, v) => p.EnableRcon = v, "Lets the Servers page's remote console log in to this server");

        foreach (var f in _fields)
        {
            switch (f.Kind)
            {
                case Kind.Check:
                    var check = new CheckBox { Content = f.Label, Margin = new(0, 0, 20, 10) };
                    check.IsCheckedChanged += (_, _) => OnFieldChanged();
                    f.Ctl = check;
                    break;
                case Kind.Combo:
                    var combo = new ComboBox { ItemsSource = f.Options.ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
                    combo.SelectionChanged += (_, _) => OnFieldChanged();
                    f.Ctl = combo;
                    break;
                default:
                    var box = new TextBox();
                    box.TextChanged += (_, _) => OnFieldChanged();
                    f.Ctl = box;
                    break;
            }
            if (f.Tip is not null) ToolTip.SetTip(f.Ctl, f.Tip);
        }
    }

    /// <summary>A card of fields, in the order of <paramref name="labels"/>: boxes in a wrapping grid
    /// first, then the check boxes.</summary>
    private Border Section(string title, string[] labels)
    {
        var heading = new TextBlock { Text = title, Margin = new(0, 0, 0, 12) };
        heading.Classes.Add("h3");
        var boxes = new WrapPanel();
        var checks = new WrapPanel();
        foreach (var label in labels)
        {
            var f = _fields.First(x => x.Label == label);
            if (f.Kind == Kind.Check) { checks.Children.Add(f.Ctl); continue; }
            var caption = new TextBlock { Text = f.Label, Margin = new(0, 0, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis };
            caption.Classes.Add("caption");
            boxes.Children.Add(new StackPanel { Width = f.Label is "Message of the day" or "RCON password" ? 520 : 250, Margin = new(0, 0, 16, 12), Children = { caption, f.Ctl } });
        }
        var stack = new StackPanel { Children = { heading, boxes } };
        if (checks.Children.Count > 0) stack.Children.Add(checks);
        if (title == "Network")
        {
            var note = new TextBlock { Text = "server.properties stores the RCON password in plain text - that is the file format, not a launcher choice. Anyone who can read the folder can read the password.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
            note.Classes.Add("caption");
            stack.Children.Insert(2, note);
        }
        var card = new Border { Child = stack, Margin = new(0, 0, 0, 12) };
        card.Classes.Add("card");
        return card;
    }

    // ── loading ──────────────────────────────────────────────────────────────

    /// <summary>Reads the file in <paramref name="serverRunDir"/> and fills the form. A folder with no
    /// file yet is not an error: the form shows Minecraft's defaults, so it works before the server has
    /// ever run.</summary>
    public void Load(string serverRunDir)
    {
        _dir = serverRunDir;
        try { _file = ServerPropertiesService.Read(serverRunDir); }
        catch (Exception ex)
        {
            AppLog.LogError("server-props", ex);
            _file = null;
            _path.Text = ServerPropertiesService.PathFor(serverRunDir);
            ShowNotice("This server.properties could not be read, so the form is showing nothing. The full error is in the launcher log.");
            Status?.Invoke("server.properties could not be read.");
            return;
        }
        FillForm();
    }

    /// <summary>Re-reads the file, but only when nothing would be lost.</summary>
    public void ReloadIfClean()
    {
        if (IsDirty || _dir is null) return;
        Load(_dir);
    }

    /// <summary>Tells the form whether the server is up, which changes what a save means.</summary>
    public void SetRunning(bool running)
    {
        if (_running == running) return;
        _running = running;
        UpdateNotice();
    }

    private void FillForm()
    {
        if (_file is null) return;
        var p = _file.Properties;
        _filling = true;
        try
        {
            _path.Text = _file.ExistsOnDisk ? _file.Path : _file.Path + " - not written yet; the server writes it on its first start";
            foreach (var f in _fields)
            {
                var value = f.Get(p);
                switch (f.Ctl)
                {
                    case CheckBox c: c.IsChecked = value == "true"; break;
                    case ComboBox combo:
                        var items = f.Options.ToList();
                        // Show values the drop-down does not know (a modded gamemode, "1" for survival)
                        // instead of replacing them with the first entry.
                        if (!items.Contains(value, StringComparer.OrdinalIgnoreCase)) items.Add(value);
                        combo.ItemsSource = items;
                        combo.SelectedItem = items.First(i => string.Equals(i, value, StringComparison.OrdinalIgnoreCase));
                        break;
                    case TextBox t: t.Text = value; break;
                }
                f.Saved = Cur(f);
            }
            Port = p.ServerPort;
            FillRawRows();
        }
        finally { _filling = false; }
        SetDirty(false);
        UpdateNotice();
    }

    private void FillRawRows()
    {
        _raw.Clear();
        _rawList.Children.Clear();
        if (_file is null) return;
        foreach (var pair in _file.Properties.Pairs) AddRawRow(pair.Key, pair.Value, pair.Value);
        UpdateRawCount();
    }

    private void AddRawRow(string key, string original, string value)
    {
        var row = new RawRow { Key = key, Original = original, Value = value };
        var name = new TextBlock { Text = key, Width = 240, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        name.Classes.Add("caption");
        var box = new TextBox { Text = value, IsEnabled = _canEdit };
        box.TextChanged += (_, _) =>
        {
            row.Value = box.Text ?? "";
            if (!_filling) SetDirty(true);
        };
        var remove = new Button { Content = "", IsEnabled = _canEdit };
        remove.Classes.Add("icon");
        remove.Classes.Add("ghost");
        remove.Classes.Add("danger");
        ToolTip.SetTip(remove, "Remove this key");
        remove.Click += async (_, _) => await RemoveKeyAsync(row);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(box, 1);
        Grid.SetColumn(remove, 2);
        grid.Children.Add(name);
        grid.Children.Add(box);
        grid.Children.Add(remove);
        row.View = grid;
        _raw.Add(row);
        _rawList.Children.Add(grid);
    }

    private void UpdateRawCount() => _rawCount.Text = _raw.Count == 1 ? "1 key in the file" : $"{_raw.Count:N0} keys in the file";

    private static string Cur(Field f) => f.Ctl switch
    {
        CheckBox c => c.IsChecked == true ? "true" : "false",
        ComboBox combo => combo.SelectedItem as string ?? "",
        TextBox t => t.Text ?? "",
        _ => ""
    };

    private void OnFieldChanged()
    {
        if (_filling) return;
        SetDirty(_fields.Any(f => Cur(f) != f.Saved));
    }

    private void SetDirty(bool dirty)
    {
        var next = dirty || _file?.Properties.IsDirty == true;
        _save.IsEnabled = next && _canEdit;
        IsDirty = next;
    }

    // ── save ─────────────────────────────────────────────────────────────────

    /// <summary>Writes the form back. False when nothing was written: an invalid number, a file that
    /// changed underneath us, or a declined overwrite.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_file is null || _dir is null || !_canEdit) return false;

        var errors = new List<string>();
        foreach (var f in _fields.Where(f => f.Numeric))
        {
            var text = Cur(f).Trim();
            if (!(long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= f.Min && v <= f.Max))
                errors.Add($"{f.Label.Split(" (")[0]} must be a whole number between {f.Min} and {f.Max}.");
        }
        if (errors.Count > 0)
        {
            _error.Text = string.Join("  ", errors);
            _error.IsVisible = true;
            Status?.Invoke("Nothing was saved: " + errors[0]);
            return false;
        }
        _error.IsVisible = false;

        // Ask before overwriting an edit made since the form was filled (by hand, or by the server itself).
        if (ServerPropertiesService.ChangedOnDisk(_file))
        {
            var overwrite = await MessageCard.ConfirmAsync(MainWindow.Current, "server.properties Changed on Disk",
                "This file has been edited since the form was filled in - by hand, or by the server itself. "
                + "Saving now writes what is on screen and loses that edit.", "Overwrite", "Cancel", danger: true);
            if (!overwrite)
            {
                Status?.Invoke("Nothing was saved. Reload to pick up the change on disk.");
                return false;
            }
        }

        var p = _file.Properties;
        // Raw rows first, and only the ones that were edited; applying unchanged rows would overwrite the
        // form's edits with the old values.
        foreach (var row in _raw.Where(r => r.Changed)) p.Set(row.Key, row.Value);
        // Then the form, so a key changed in both places ends up as the box shows. Only changed fields:
        // Set() appends missing keys, so writing everything would add every vanilla default.
        foreach (var f in _fields.Where(f => Cur(f) != f.Saved)) f.Apply(p, Cur(f));

        if (!p.IsDirty)
        {
            SetDirty(false);
            Status?.Invoke("Nothing to save - the file already says this.");
            return true;
        }

        var previousPort = Port;
        var file = _file;
        _file = await Task.Run(() => ServerPropertiesService.Save(file));
        AppLog.Log("server", $"Wrote {_file.Path}.");
        FillForm();
        Status?.Invoke("Saved server.properties.");
        if (Port != previousPort) PortChanged?.Invoke(Port);
        return true;
    }

    // ── raw keys ─────────────────────────────────────────────────────────────

    private async Task AddKeyAsync()
    {
        try
        {
            if (_file is null || !_canEdit) return;
            var key = (await PromptAsync("Add a Server Property", "Key", ""))?.Trim() ?? "";
            if (key.Length == 0) return;
            if (_file.Properties.Contains(key))
            {
                Status?.Invoke($"'{key}' is already in the file.");
                _rawExpander.IsExpanded = true;
                return;
            }
            // Appended rather than rebuilding the list, which would lose other unsaved row edits.
            _file.Properties.Set(key, "");
            AddRawRow(key, "", "");
            UpdateRawCount();
            _rawExpander.IsExpanded = true;
            SetDirty(true);
            Status?.Invoke($"Added '{key}'. Give it a value and save.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-props", ex);
            Status?.Invoke("That key could not be added. The full error is in the launcher log.");
        }
    }

    private async Task RemoveKeyAsync(RawRow row)
    {
        try
        {
            if (_file is null || !_canEdit) return;
            if (!await MessageCard.ConfirmAsync(MainWindow.Current, "Remove This Key",
                    $"'{row.Key}' will be taken out of server.properties when you save. Minecraft writes the key back "
                    + "with its own default the next time the server starts.", "Remove", "Cancel", danger: true)) return;
            _file.Properties.Remove(row.Key);
            _raw.Remove(row);
            _rawList.Children.Remove(row.View);
            UpdateRawCount();
            SetDirty(true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-props", ex);
            Status?.Invoke("That key could not be removed. The full error is in the launcher log.");
        }
    }

    private async Task ReloadAsync()
    {
        try
        {
            if (_dir is null) return;
            if (IsDirty && !await MessageCard.ConfirmAsync(MainWindow.Current, "Throw Away These Changes",
                    "Reloading reads server.properties again. Everything you changed on this form and have not saved is lost.",
                    "Reload", "Keep Editing", danger: true)) return;
            Load(_dir);
            Status?.Invoke("Reloaded server.properties.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-props", ex);
            Status?.Invoke("server.properties could not be read. The full error is in the launcher log.");
        }
    }

    // ── notice ───────────────────────────────────────────────────────────────

    private void UpdateNotice()
    {
        if (_file is null) return;
        var notes = new List<string>();
        if (_running)
            notes.Add("The server is running. Saved changes take effect the next time it starts - and the whitelist and "
                    + "op lists are better changed from the Players tab, which sends the command instead.");
        if (!_file.ExistsOnDisk)
            notes.Add("This server has never run, so the file is not there yet. Saving writes it.");
        if (notes.Count == 0) _notice.IsVisible = false;
        else ShowNotice(string.Join(" ", notes));
    }

    private void ShowNotice(string text)
    {
        _noticeText.Text = text;
        _notice.IsVisible = true;
    }

    private static IBrush? Brush(string key) =>
        Application.Current?.FindResource(key) as IBrush;
}
