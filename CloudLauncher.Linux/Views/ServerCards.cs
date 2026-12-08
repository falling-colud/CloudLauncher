using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>Small builders the Servers cards share.</summary>
internal static class ServerCardUi
{
    public static TextBlock Text(string text, string? cls = null, bool wrap = false, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text };
        if (cls is not null) t.Classes.Add(cls);
        if (wrap) t.TextWrapping = TextWrapping.Wrap;
        if (margin is { } m) t.Margin = m;
        return t;
    }

    public static Button Button(string text, string? cls, Action click, int minWidth = 0)
    {
        var b = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (minWidth > 0) b.MinWidth = minWidth;
        if (cls is not null) foreach (var c in cls.Split(' ')) b.Classes.Add(c);
        b.Click += (_, _) => click();
        return b;
    }

    public static Border Card(int width, params Control[] children)
    {
        var stack = new StackPanel();
        foreach (var c in children) stack.Children.Add(c);
        var card = new Border { Width = width, Child = stack, Focusable = true };
        card.Classes.Add("dialog");
        return card;
    }

    /// <summary>Focuses a control once the card is on screen.</summary>
    public static void FocusLater(Control card, Control target) =>
        card.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => target.Focus(), DispatcherPriority.Background);
}

/// <summary>
/// The card for adding a server to an instance's multiplayer list, or editing one already in it (the
/// Windows ServerEditDialog). One card for both: adding asks which instance's list to write to, editing
/// keeps the entry where it is. The address is checked as it is typed so the hint line shows the host
/// and port that will be used.
/// </summary>
public sealed class ServerEditCard : ServerCardBase
{
    /// <summary>What the card came back with.</summary>
    public sealed record EditResult(Guid PackId, string Name, string Address);

    private sealed record InstanceItem(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly TaskCompletionSource<EditResult?> _tcs = new();
    private readonly bool _editing;
    private readonly TextBox _name = new() { Padding = new(8, 6) };
    private readonly TextBox _address = new() { Padding = new(8, 6) };
    private readonly TextBlock _hint = ServerCardUi.Text("Leave the port off for 25565.", "caption", true, new(0, 4, 0, 14));
    private readonly ComboBox _instance = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _error = ServerCardUi.Text("", "danger", true, new(0, 10, 0, 0));

    public Task<EditResult?> Result => _tcs.Task;
    public void Cancel() => _tcs.TrySetResult(null);

    private ServerEditCard(string title, string subtitle, string actionText, bool editing,
                           IReadOnlyList<PackSummary> instances, Guid? fixedPackId, string name, string address)
    {
        _editing = editing;

        _name.Text = name;
        _address.Text = address;
        ToolTip.SetTip(_name, "What the server is called on the multiplayer screen");
        ToolTip.SetTip(_address, "host, or host:port - Minecraft's default port is 25565");

        var items = instances.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                             .Select(p => new InstanceItem(p.Id, p.Name)).ToList();
        _instance.ItemsSource = items;
        _instance.SelectedItem = items.FirstOrDefault(i => i.Id == fixedPackId) ?? items.FirstOrDefault();
        // Editing writes back to the file the entry came from. Moving an entry between instances is
        // "copy to instance" plus a delete, which the page offers as two separate, reversible actions.
        _instance.IsEnabled = !editing;
        ToolTip.SetTip(_instance, editing
            ? "The instance this entry lives in. Use 'Copy to instance...' to put it in another one."
            : "Which instance's server list this entry goes into");

        _error.IsVisible = false;
        _address.TextChanged += (_, _) => UpdateHint();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.Source is not Button) { Accept(); e.Handled = true; }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new(0, 18, 0, 0),
            Children = { ServerCardUi.Button("Cancel", "ghost", Cancel), ServerCardUi.Button(actionText, "primary", Accept) }
        };
        var body = new StackPanel
        {
            Children =
            {
                ServerCardUi.Text(title, "h2"),
                ServerCardUi.Text(subtitle, "muted", true, new(0, 2, 0, 16)),
                ServerCardUi.Text("Name", "caption", margin: new(0, 0, 0, 4)),
                _name,
                new Border { Height = 14 },
                ServerCardUi.Text("Address", "caption", margin: new(0, 0, 0, 4)),
                _address, _hint,
                ServerCardUi.Text("Instance", "caption", margin: new(0, 0, 0, 4)),
                _instance,
                ServerCardUi.Text("Server lists are per-machine - servers.dat is never synced to a shared pack, so this only changes your own copy.",
                    "caption", true, new(0, 6, 0, 0)),
                _error, buttons
            }
        };
        SetCard(470, body);
        UpdateHint();
        ServerCardUi.FocusLater(this, name.Length == 0 ? _name : _address);
    }

    /// <summary>Asks for a new server. <paramref name="preselect"/> is the instance the page is
    /// filtered to, so the obvious destination is already chosen.</summary>
    public static async Task<EditResult?> AddAsync(MainWindow host, IReadOnlyList<PackSummary> instances, Guid? preselect)
    {
        var card = new ServerEditCard(
            "Add Server",
            "Adds the server to one instance's multiplayer list, exactly as the in-game 'Add Server' button would.",
            "Add", false, instances, preselect, "", "");
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    /// <summary>Edits an existing entry in place, keeping it where it is in the instance's list.</summary>
    public static async Task<EditResult?> EditAsync(MainWindow host, IReadOnlyList<PackSummary> instances, ServerEntry entry)
    {
        var card = new ServerEditCard(
            "Edit Server",
            $"Changes this entry in {entry.SourcePackName}'s multiplayer list. Its place in the list is kept.",
            "Save", true, instances, entry.SourcePackId, entry.Name, entry.Address);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    /// <summary>Shows what the typed address resolves to, which is the quickest way to notice that a
    /// pasted URL or an IPv6 literal is not being read the way it looks.</summary>
    private void UpdateHint()
    {
        var raw = _address.Text?.Trim() ?? "";
        if (raw.Length == 0) { _hint.Text = "Leave the port off for 25565."; return; }
        var (host, port) = MinecraftServerPing.ParseAddress(raw);
        _hint.Text = host.Length == 0 ? "That does not look like an address." : $"Connects to {host} on port {port}.";
    }

    /// <summary>Validates and answers, or explains what is wrong and stays open. An empty name falls
    /// back to the address, as the game does for direct-connect entries.</summary>
    private void Accept()
    {
        var address = _address.Text?.Trim() ?? "";
        if (address.Length == 0) { Fail("Enter the server's address."); return; }
        var (host, _) = MinecraftServerPing.ParseAddress(address);
        if (host.Length == 0 || host.Contains(' ') || host.Contains('/'))
        {
            Fail("That is not a server address - it should be a host name or IP, optionally with :port.");
            return;
        }
        if (_instance.SelectedItem is not InstanceItem instance)
        {
            Fail(_editing ? "This entry's instance is missing." : "Pick an instance to add it to.");
            return;
        }
        var name = _name.Text?.Trim() ?? "";
        _tcs.TrySetResult(new EditResult(instance.Id, name.Length > 0 ? name : address, address));
    }

    private void Fail(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}

/// <summary>
/// The card that collects a server's RCON details, with a Test button to check them before they are
/// saved (the Windows ServerConsoleSetupDialog). The password is never written to the log, a status
/// message or the console scrollback.
/// </summary>
public sealed class ServerConsoleSetupCard : ServerCardBase
{
    /// <summary>What the card came back with. <paramref name="Removed"/> means the user chose to forget
    /// this server's console entirely; the other fields are then meaningless.</summary>
    public sealed record SetupResult(bool Removed, string? Label, string? RconHost, int RconPort, string? Password);

    private readonly TaskCompletionSource<SetupResult?> _tcs = new();
    private readonly string _gameHost;
    private CancellationTokenSource? _testCts;
    private readonly TextBox _label = new() { Padding = new(8, 6) };
    private readonly TextBox _host = new() { Padding = new(8, 6) };
    private readonly TextBox _port = new() { Padding = new(8, 6) };
    private readonly TextBox _password = new() { Padding = new(8, 6), PasswordChar = '•' };
    private readonly TextBlock _status = ServerCardUi.Text("", "caption", true, new(0, 12, 0, 0));
    private readonly Button _test;

    public Task<SetupResult?> Result => _tcs.Task;
    public void Cancel() { _testCts?.Cancel(); _tcs.TrySetResult(null); }

    private ServerConsoleSetupCard(string serverName, string gameAddress, ServerAdminEntry? existing)
    {
        _gameHost = MinecraftServerPing.ParseAddress(gameAddress).Host;

        _label.Text = existing?.Label ?? "";
        _host.Text = existing?.RconHost ?? "";
        _port.Text = (existing?.RconPort is > 0 and <= 65535 ? existing.RconPort : RconClient.DefaultPort).ToString();
        _password.Text = existing?.RconPassword ?? "";
        ToolTip.SetTip(_label, "What to call this server in the launcher. Blank uses the name from the server list.");
        ToolTip.SetTip(_host, $"Leave blank to use the same host as the game address ({_gameHost}). Set it when RCON is only reachable on another address, e.g. through an SSH tunnel on localhost.");
        ToolTip.SetTip(_port, "server.properties > rcon.port. The default is 25575.");
        ToolTip.SetTip(_password, "server.properties > rcon.password");

        _test = ServerCardUi.Button("Test", null, OnTest);
        ToolTip.SetTip(_test, "Log in and run nothing - just checks the host, port and password");

        var remove = ServerCardUi.Button("Remove Console", "ghost danger", () =>
            _tcs.TrySetResult(new SetupResult(true, null, null, RconClient.DefaultPort, null)));
        remove.IsVisible = existing is not null;
        ToolTip.SetTip(remove, "Forget this server's RCON details");
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _test, ServerCardUi.Button("Cancel", "ghost", Cancel), ServerCardUi.Button("Save", "primary", Accept) }
        };
        var bottom = new Grid { Margin = new(0, 16, 0, 0) };
        bottom.Children.Add(remove);
        bottom.Children.Add(right);
        remove.HorizontalAlignment = HorizontalAlignment.Left;

        var hostPort = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new(0, 0, 0, 14) };
        var hostCol = new StackPanel { Margin = new(0, 0, 10, 0), Children = { ServerCardUi.Text("RCON host", "caption", margin: new(0, 0, 0, 4)), _host } };
        var portCol = new StackPanel { Width = 110, Children = { ServerCardUi.Text("RCON port", "caption", margin: new(0, 0, 0, 4)), _port } };
        Grid.SetColumn(portCol, 1);
        hostPort.Children.Add(hostCol);
        hostPort.Children.Add(portCol);

        var warn = ServerCardUi.Text("Kept in a private file on this PC. RCON itself sends it unencrypted.", "caption", true, new(0, 6, 0, 0));
        Res(warn, TextBlock.ForegroundProperty, "WarningBrush");
        var body = new StackPanel
        {
            Children =
            {
                ServerCardUi.Text(existing?.HasConsole == true ? "Console Settings" : "Set Up Console", "h2"),
                ServerCardUi.Text($"Connects to {serverName} over RCON so you can run commands from the launcher.", "muted", true, new(0, 2, 0, 16)),
                ServerCardUi.Text("Label (optional)", "caption", margin: new(0, 0, 0, 4)), _label,
                new Border { Height = 14 },
                hostPort,
                ServerCardUi.Text("RCON password", "caption", margin: new(0, 0, 0, 4)), _password, warn,
                ServerCardUi.Text("The server needs enable-rcon=true in its server.properties, and its RCON port reachable from this PC.",
                    "caption", true, new(0, 10, 0, 0)),
                _status, bottom
            }
        };
        SetCard(500, body);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.Source is not Button) { Accept(); e.Handled = true; }
        };
        DetachedFromVisualTree += (_, _) => _testCts?.Cancel();
        ServerCardUi.FocusLater(this, _password.Text!.Length == 0 ? _password : _label);
    }

    public static async Task<SetupResult?> ShowAsync(MainWindow host, string serverName, string gameAddress, ServerAdminEntry? existing)
    {
        var card = new ServerConsoleSetupCard(serverName, gameAddress, existing);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    private string EffectiveHost => string.IsNullOrWhiteSpace(_host.Text) ? _gameHost : _host.Text.Trim();

    private bool TryReadPort(out int port)
    {
        var text = _port.Text?.Trim() ?? "";
        if (text.Length == 0) { port = RconClient.DefaultPort; return true; }
        return int.TryParse(text, out port) && port is > 0 and <= 65535;
    }

    private async void OnTest()
    {
        try
        {
            if (!TryReadPort(out var port)) { Say("That port is not a number between 1 and 65535.", danger: true); return; }
            if (EffectiveHost.Length == 0) { Say("There is no host to connect to.", danger: true); return; }
            if (string.IsNullOrEmpty(_password.Text)) { Say("Enter the RCON password first.", danger: true); return; }

            _testCts?.Cancel();
            _testCts = new CancellationTokenSource();
            _test.IsEnabled = false;
            Say($"Connecting to {EffectiveHost}:{port}...");
            using var client = await RconClient.ConnectAsync(EffectiveHost, port, _password.Text, ct: _testCts.Token);
            Say("Connected - the password works.", success: true);
        }
        catch (OperationCanceledException) { }
        catch (RconAuthenticationException ex) { Say(ex.Message, danger: true); }
        catch (TimeoutException ex) { Say(ex.Message + " Check the port is open and enable-rcon=true.", danger: true); }
        catch (Exception ex) { Say("Could not connect: " + ex.Message, danger: true); }
        finally { _test.IsEnabled = true; }
    }

    private void Say(string message, bool danger = false, bool success = false)
    {
        _status.Text = message;
        Res(_status, TextBlock.ForegroundProperty, danger ? "DangerBrush" : success ? "SuccessBrush" : "TextSecondaryBrush");
    }

    private void Accept()
    {
        if (!TryReadPort(out var port)) { Say("That port is not a number between 1 and 65535.", danger: true); return; }
        if (string.IsNullOrEmpty(_password.Text))
        {
            Say("Without a password there is nothing to connect with - use 'Remove Console' to forget this server instead.", danger: true);
            return;
        }
        _testCts?.Cancel();
        _tcs.TrySetResult(new SetupResult(false,
            string.IsNullOrWhiteSpace(_label.Text) ? null : _label.Text.Trim(),
            string.IsNullOrWhiteSpace(_host.Text) ? null : _host.Text.Trim(),
            port, _password.Text));
    }
}

/// <summary>A card that picks one instance from a list (the Windows PackPickerDialog), used to copy a
/// server into another instance.</summary>
public sealed class ServerPickInstanceCard : ServerCardBase
{
    private readonly TaskCompletionSource<Guid?> _tcs = new();
    private readonly ListBox _list = new() { MaxHeight = 300, MinHeight = 120 };
    private readonly Button _accept;

    public Task<Guid?> Result => _tcs.Task;
    public void Cancel() => _tcs.TrySetResult(null);

    private ServerPickInstanceCard(IReadOnlyList<PackSummary> packs, string title, string subtitle, string actionText)
    {
        _list.ItemsSource = packs.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PackSummary>((p, _) =>
            new TextBlock { Text = p?.Name ?? "", Margin = new(8, 6), TextTrimming = TextTrimming.CharacterEllipsis });
        _accept = ServerCardUi.Button(actionText, "primary", Accept);
        _accept.IsEnabled = false;
        _list.SelectionChanged += (_, _) => _accept.IsEnabled = _list.SelectedItem is PackSummary;
        _list.DoubleTapped += (_, _) => Accept();
        var well = new Border { Child = _list, Margin = new(0, 14, 0, 0) };
        well.Classes.Add("well");
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new(0, 16, 0, 0),
            Children = { ServerCardUi.Button("Cancel", "ghost", Cancel), _accept }
        };
        var body = new StackPanel
        {
            Children = { ServerCardUi.Text(title, "h2"), ServerCardUi.Text(subtitle, "muted", true, new(0, 2, 0, 0)), well, buttons }
        };
        SetCard(460, body);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.Source is not Button) { Accept(); e.Handled = true; }
        };
        ServerCardUi.FocusLater(this, _list);
    }

    private void Accept()
    {
        if (_list.SelectedItem is PackSummary p) _tcs.TrySetResult(p.Id);
    }

    public static async Task<Guid?> ShowAsync(MainWindow host, IReadOnlyList<PackSummary> packs, string title, string subtitle, string action)
    {
        var card = new ServerPickInstanceCard(packs, title, subtitle, action);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }
}

/// <summary>A card whose body sits in a plain Border with the dialog look: the Slate style matches that
/// exact type, so a Border subclass would draw without a background.</summary>
public abstract class ServerCardBase : UserControl
{
    protected ServerCardBase() => Focusable = true;

    protected void SetCard(int width, Control body)
    {
        var card = new Border { Width = width, Child = body };
        card.Classes.Add("dialog");
        Content = card;
    }
}
