using System.ComponentModel;
using Avalonia.Media.Imaging;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>Where a server row's status has got to.</summary>
public enum ServerPingState { Unknown, Pinging, Online, Offline }

/// <summary>
/// One server as the Servers page shows it: an address, every instance that lists it, and whatever the
/// last ping said (the Windows ServersView.ServerRow).
/// </summary>
/// <remarks>Raises change notifications so a ping repaints one row instead of rebuilding the list. The
/// status colour is a style on the three <c>Is...</c> flags, so it follows a theme change.</remarks>
public sealed class ServerRow(string key, List<ServerEntry> sources) : INotifyPropertyChanged
{
    public string Key { get; } = key;

    /// <summary>Every list entry pointing at this address, one per instance that has it.</summary>
    public List<ServerEntry> Sources { get; } = sources;

    /// <summary>The entry the single-instance actions (edit, move, copy-from) work on.</summary>
    public ServerEntry Primary => Sources[0];

    public string Address => Primary.Address;

    /// <summary>The label saved in the launcher wins over the name in servers.dat.</summary>
    public string DisplayName
    {
        get
        {
            var label = App.State.Settings.GetServerAdmin(Address)?.Label;
            return !string.IsNullOrWhiteSpace(label) ? label
                 : !string.IsNullOrWhiteSpace(Primary.Name) ? Primary.Name
                 : Address;
        }
    }

    public bool IsHidden => Sources.All(s => s.Hidden);
    public bool HasConsole => App.State.Settings.GetServerAdmin(Address)?.HasConsole == true;

    public ServerPingState State { get; private set; } = ServerPingState.Unknown;
    public int PlayersOnline { get; private set; }

    private ServerPingResult? _result;
    private Bitmap? _icon;

    public Bitmap? Icon => _icon;
    public bool HasIcon => _icon is not null;
    public bool NoIcon => _icon is null;
    public string Letter => DisplayName.Length > 0 ? DisplayName[..1].ToUpperInvariant() : "?";

    public bool IsOnline => State == ServerPingState.Online;
    public bool IsOffline => State == ServerPingState.Offline;
    public bool IsPinging => State == ServerPingState.Pinging;

    public string StatusText => State switch
    {
        ServerPingState.Online => $"{_result?.PlayersOnline ?? 0}/{_result?.PlayersMax ?? 0}",
        ServerPingState.Pinging => "...",
        ServerPingState.Offline => "OFFLINE",
        _ => "-"
    };

    /// <summary>The line under the name: where it is, which instances have it, and what the last ping
    /// made of it.</summary>
    public string MetaLabel
    {
        get
        {
            var instances = Sources.Select(s => s.SourcePackName)
                                   .Distinct(StringComparer.OrdinalIgnoreCase)
                                   .ToList();
            var where = instances.Count switch
            {
                1 => instances[0],
                2 => $"{instances[0]} + 1 more",
                _ => $"{instances[0]} + {instances.Count - 1} more"
            };
            var status = State switch
            {
                ServerPingState.Online =>
                    $"{_result?.VersionName ?? "online"}{(_result?.LatencyMs is { } ms ? $" · {ms} ms" : "")}",
                ServerPingState.Offline => _result?.Error ?? "offline",
                ServerPingState.Pinging => "pinging...",
                _ => "not pinged yet"
            };
            return $"{Address}  ·  {where}  ·  {status}";
        }
    }

    public string MotdLabel => _result?.Motd?.Replace('\n', ' ') ?? "";
    public bool HasMotd => !string.IsNullOrWhiteSpace(MotdLabel);

    public string JoinTooltip
    {
        get
        {
            var instances = Sources.Select(s => s.SourcePackName)
                                   .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return instances.Count == 1
                ? $"Launch {instances[0]} and connect straight to {Address}"
                : $"Launch one of {instances.Count} instances and connect straight to {Address}";
        }
    }

    public string ConsoleTooltip => HasConsole
        ? "Open this server's RCON console"
        : "Set up an RCON console for this server";

    public string ConsoleSetupLabel => HasConsole ? "Console settings..." : "Set up console...";

    public string RemoveTooltip => Sources.Count == 1
        ? $"Remove this server from {Primary.SourcePackName}'s list"
        : $"Remove this server from all {Sources.Count} instances that list it";

    /// <summary>Everything known about the server, for the row's tooltip, including who is online.</summary>
    public string Tooltip
    {
        get
        {
            var lines = new List<string> { DisplayName, Address };
            lines.Add("In: " + string.Join(", ", Sources.Select(s => s.SourcePackName)
                                                        .Distinct(StringComparer.OrdinalIgnoreCase)));
            if (_result is { Online: true } r)
            {
                lines.Add($"{r.PlayersOnline}/{r.PlayersMax} players" +
                          (r.LatencyMs is { } ms ? $" · {ms} ms" : ""));
                if (r.VersionName is { Length: > 0 } v)
                    lines.Add($"Version: {v}{(r.Protocol is { } p ? $" (protocol {p})" : "")}");
                if (r.Motd is { Length: > 0 } motd) lines.Add(motd);
                if (r.PlayerSample.Count > 0) lines.Add("Online: " + string.Join(", ", r.PlayerSample));
            }
            else if (_result is { } offline)
            {
                lines.Add("Offline - " + offline.Error);
            }
            if (IsHidden) lines.Add("A hidden direct-connect entry.");
            return string.Join(Environment.NewLine, lines);
        }
    }

    public bool Matches(string query) =>
        DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Address.Contains(query, StringComparison.OrdinalIgnoreCase)
        || MotdLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Sources.Any(s => s.SourcePackName.Contains(query, StringComparison.OrdinalIgnoreCase));

    public void SetPinging()
    {
        State = ServerPingState.Pinging;
        RaiseAll();
    }

    public void Apply(ServerPingResult result, Bitmap? icon)
    {
        _result = result;
        State = result.Online ? ServerPingState.Online : ServerPingState.Offline;
        PlayersOnline = result.PlayersOnline;
        if (icon is not null) _icon = icon;
        RaiseAll();
    }

    public void ApplyIcon(Bitmap? icon)
    {
        if (icon is null) return;
        _icon = icon;
        RaiseAll();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Almost every displayed property derives from the ping or the settings, so one
    /// "everything changed" notification is simpler than listing them.</summary>
    private void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
