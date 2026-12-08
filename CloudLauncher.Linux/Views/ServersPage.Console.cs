using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The RCON console beside the Servers list (the Windows ServersView's console section).</summary>
public partial class ServersPage
{
    /// <summary>Commands kept per server for the up-arrow history.</summary>
    private const int MaxCommandHistory = 60;

    private RconClient? _rcon;
    private ServerRow? _consoleRow;
    private CancellationTokenSource? _consoleCts;
    private List<string> _history = new();
    private int _historyIndex = -1;

    /// <summary>Opens the console pane for a server, asking for its RCON details first if it has none.
    /// RCON is off by default on every server, so a console only opens once the user has entered RCON
    /// details for it.</summary>
    private async Task OpenConsoleAsync(ServerRow row)
    {
        var admin = App.State.Settings.GetServerAdmin(row.Address);
        if (admin?.HasConsole != true)
        {
            if (!await ConfigureConsoleAsync(row)) return;
            admin = App.State.Settings.GetServerAdmin(row.Address);
            if (admin?.HasConsole != true) return;
        }

        if (_consoleRow is not null && _consoleRow.Key != row.Key) CloseConsoleConnection();
        _consoleRow = row;

        ConsolePanel.IsVisible = true;
        ListArea.ColumnDefinitions[1].Width = new GridLength(460);
        ConsoleTitle.Text = row.DisplayName;
        var (host, port) = ConsoleTargetOf(row, admin!);
        ConsoleSubtitle.Text = $"RCON {host}:{port}";

        _history = admin!.CommandHistory.ToList();
        _historyIndex = _history.Count;

        if (_rcon is { IsConnected: true })
        {
            SetConsoleState(connected: true, "Connected.");
            CommandBox.Focus();
            return;
        }

        SetConsoleState(connected: false, "Not connected.");
        await ConnectConsoleAsync();
    }

    private async void OnConsole(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (RowOf(sender) is { } row) await OpenConsoleAsync(row);
        }
        catch (Exception ex) { Failed("That console could not be opened.", ex); }
    }

    /// <summary>Collects (or changes) a server's RCON details and stores them. True when something was saved.</summary>
    private async Task<bool> ConfigureConsoleAsync(ServerRow row)
    {
        try
        {
            var existing = App.State.Settings.GetServerAdmin(row.Address);
            var result = await ServerConsoleSetupCard.ShowAsync(MainWindow.Current, row.DisplayName, row.Address, existing);
            if (result is null) return false;

            if (result.Removed)
            {
                App.State.Settings.RemoveServerAdmin(row.Address);
                App.State.Settings.Save();
                if (_consoleRow?.Key == row.Key) CloseConsole();
                Refresh();
                Say($"Forgot the console details for {row.DisplayName}.");
                return false;
            }

            var entry = App.State.Settings.GetOrCreateServerAdmin(row.Address);
            entry.Label = result.Label;
            entry.RconHost = result.RconHost;
            entry.RconPort = result.RconPort;
            entry.RconPassword = result.Password;
            App.State.Settings.Save();

            // A changed password invalidates the open session, so drop it.
            if (_consoleRow?.Key == row.Key) CloseConsoleConnection();
            Refresh();
            Say($"Saved console details for {row.DisplayName}.");
            return true;
        }
        catch (Exception ex)
        {
            Failed("Those console settings could not be saved.", ex);
            return false;
        }
    }

    /// <summary>Where the console actually dials: the RCON host override when set, the game host otherwise.</summary>
    private static (string Host, int Port) ConsoleTargetOf(ServerRow row, ServerAdminEntry admin)
    {
        var host = string.IsNullOrWhiteSpace(admin.RconHost)
            ? MinecraftServerPing.ParseAddress(row.Address).Host
            : admin.RconHost.Trim();
        var port = admin.RconPort is > 0 and <= 65535 ? admin.RconPort : RconClient.DefaultPort;
        return (host, port);
    }

    private async void OnConsoleConnectToggle(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_rcon is { IsConnected: true })
            {
                CloseConsoleConnection();
                AppendConsole("- disconnected -");
                SetConsoleState(connected: false, "Not connected.");
                return;
            }
            await ConnectConsoleAsync();
        }
        catch (Exception ex) { SetConsoleState(connected: false, "Could not connect: " + ex.Message); }
    }

    private async Task ConnectConsoleAsync()
    {
        if (_consoleRow is not { } row) return;
        var admin = App.State.Settings.GetServerAdmin(row.Address);
        if (admin?.HasConsole != true) { SetConsoleState(false, "No RCON password saved for this server."); return; }

        var (host, port) = ConsoleTargetOf(row, admin);
        _consoleCts?.Cancel();
        _consoleCts = new CancellationTokenSource();
        ConnectButton.IsEnabled = false;
        SetConsoleState(connected: false, $"Connecting to {host}:{port}...");
        try
        {
            _rcon = await RconClient.ConnectAsync(host, port, admin.RconPassword!, ct: _consoleCts.Token);
            AppendConsole($"- connected to {host}:{port} -");
            SetConsoleState(connected: true, "Connected. Commands run as the server console.");
            CommandBox.Focus();
        }
        catch (OperationCanceledException) { SetConsoleState(false, "Connection cancelled."); }
        catch (RconAuthenticationException ex)
        {
            SetConsoleState(false, ex.Message + " Open the console settings to fix it.");
        }
        catch (TimeoutException ex)
        {
            SetConsoleState(false, ex.Message + " Check that enable-rcon=true and the port is reachable.");
        }
        catch (Exception ex) { SetConsoleState(false, "Could not connect: " + ex.Message); }
        finally { ConnectButton.IsEnabled = true; }
    }

    private async void OnConsoleSettings(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_consoleRow is { } row) await ConfigureConsoleAsync(row);
        }
        catch (Exception ex) { SetConsoleStatus("Could not save those console settings: " + ex.Message); }
    }

    private async void OnConsoleCopy(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(ConsoleLog.Text ?? "");
                SetConsoleStatus("Copied the scrollback.");
            }
        }
        catch (Exception ex) { SetConsoleStatus("Could not copy: " + ex.Message); }
    }

    private void OnConsoleClose(object? sender, RoutedEventArgs e) => CloseConsole();

    private void CloseConsole()
    {
        CloseConsoleConnection();
        _consoleRow = null;
        ConsolePanel.IsVisible = false;
        ListArea.ColumnDefinitions[1].Width = new GridLength(0);
        ConsoleLog.Text = "";
    }

    /// <summary>Drops the RCON socket without touching the pane, so reconnecting keeps the scrollback.</summary>
    private void CloseConsoleConnection()
    {
        _consoleCts?.Cancel();
        _consoleCts = null;
        _rcon?.Dispose();
        _rcon = null;
    }

    private async void OnQuickCommand(object? sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as Control)?.Tag is string command) await RunCommandAsync(command);
        }
        catch (Exception ex) { SetConsoleStatus("Command failed: " + ex.Message); }
    }

    private async void OnConsoleSend(object? sender, RoutedEventArgs e)
    {
        try { await SendTypedCommandAsync(); }
        catch (Exception ex) { SetConsoleStatus("Command failed: " + ex.Message); }
    }

    /// <summary>Enter runs the command; up and down walk the history for this server. The history index
    /// sits one past the end when nothing is recalled, so Up reaches the latest command and Down walks
    /// back out to an empty box, like a shell.</summary>
    private async void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        try
        {
            switch (e.Key)
            {
                case Key.Enter:
                    e.Handled = true;
                    await SendTypedCommandAsync();
                    break;

                case Key.Up when _history.Count > 0:
                    e.Handled = true;
                    _historyIndex = Math.Max(0, _historyIndex - 1);
                    SetCommandText(_history[_historyIndex]);
                    break;

                case Key.Down when _history.Count > 0:
                    e.Handled = true;
                    _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                    SetCommandText(_historyIndex >= _history.Count ? "" : _history[_historyIndex]);
                    break;
            }
        }
        catch (Exception ex) { SetConsoleStatus("Command failed: " + ex.Message); }
    }

    private void SetCommandText(string text)
    {
        CommandBox.Text = text;
        CommandBox.CaretIndex = text.Length;
    }

    private async Task SendTypedCommandAsync()
    {
        var command = CommandBox.Text?.Trim() ?? "";
        if (command.Length == 0) return;
        CommandBox.Text = "";
        await RunCommandAsync(command);
    }

    /// <summary>Runs one command against the open console and prints what came back. A command with no
    /// output still gets a line, so the console doesn't look broken. A leading slash is stripped, since
    /// RCON commands don't take one.</summary>
    private async Task RunCommandAsync(string command)
    {
        if (_rcon is not { IsConnected: true })
        {
            SetConsoleStatus("Not connected - press Connect first.");
            return;
        }

        var clean = command.TrimStart('/');
        RememberCommand(command);
        AppendConsole("> " + clean);
        SetConsoleStatus("Running...");
        try
        {
            var reply = await _rcon.SendCommandAsync(clean, ct: _consoleCts?.Token ?? CancellationToken.None);
            AppendConsole(string.IsNullOrWhiteSpace(reply)
                ? "(the server said nothing)"
                : MinecraftServerPing.StripFormatting(reply));
            // A half-finished command leaves the rest of its reply in the socket and RconClient marks the
            // connection unusable; otherwise the next command would read this one's tail.
            if (_rcon is { IsConnected: false }) DropDesynchronisedConsole("That command did not finish.");
            else SetConsoleStatus("");
        }
        catch (OperationCanceledException) { SetConsoleStatus("Cancelled."); }
        catch (TimeoutException ex) { DropDesynchronisedConsole(ex.Message); }
        catch (Exception ex)
        {
            // Usually a dead socket, so put the pane back into its disconnected state.
            CloseConsoleConnection();
            SetConsoleState(connected: false, "The console connection dropped: " + ex.Message);
        }
    }

    /// <summary>Drops an RCON connection that can no longer be read in step, and says so in the pane.
    /// The scrollback is kept for reconnecting.</summary>
    private void DropDesynchronisedConsole(string why)
    {
        CloseConsoleConnection();
        AppendConsole("- disconnected: the server did not finish answering -");
        SetConsoleState(connected: false, why + " The console disconnected so it cannot show you a " +
                                                "stale answer - press Connect to carry on.");
    }

    /// <summary>Stores the command in this server's history, newest last, without duplicating the one
    /// before it. Only what was typed into the command box is stored, never the password.</summary>
    private void RememberCommand(string command)
    {
        if (_consoleRow is not { } row) return;
        var admin = App.State.Settings.GetServerAdmin(row.Address);
        if (admin is null) return;

        if (admin.CommandHistory.Count == 0 ||
            !string.Equals(admin.CommandHistory[^1], command, StringComparison.Ordinal))
        {
            admin.CommandHistory.Add(command);
            while (admin.CommandHistory.Count > MaxCommandHistory) admin.CommandHistory.RemoveAt(0);
            App.State.Settings.Save();
        }

        _history = admin.CommandHistory.ToList();
        _historyIndex = _history.Count;
    }

    private void AppendConsole(string text)
    {
        ConsoleLog.Text = (ConsoleLog.Text ?? "") + text + Environment.NewLine;
        ConsoleLog.CaretIndex = ConsoleLog.Text.Length;
        Dispatcher.UIThread.Post(() =>
            ConsoleLog.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToEnd(),
            DispatcherPriority.Background);
    }

    private void SetConsoleState(bool connected, string status)
    {
        ConnectButton.Content = connected ? "Disconnect" : "Connect";
        ToolTip.SetTip(ConnectButton, connected ? "Close the RCON connection" : "Log in to this server's RCON console");
        CommandBox.IsEnabled = connected;
        SetConsoleStatus(status);
    }

    private void SetConsoleStatus(string status) => ConsoleStatus.Text = status;
}
