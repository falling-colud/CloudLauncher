using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>Which access list the Players tab is showing.</summary>
public enum ServerAccessList { Ops = 0, Whitelist = 1, BannedPlayers = 2, BannedIps = 3 }

/// <summary>One row of an access list, flattened for the template.</summary>
public sealed class ServerAccessRow
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string RemoveHint { get; init; } = "";
}

/// <summary>
/// Hosting one instance as a dedicated server on this PC: install it, start and stop it, watch its
/// console, edit its settings and access lists, and see which parts of the pack reach it (the Windows
/// ServerHostingPanel, as a page of its own because the Linux instance page has no Hosting tab).
/// </summary>
/// <remarks>Everything here is local and works offline; the only network call is a best-effort Mojang
/// UUID lookup when a name is added to a list. The process side lives in <see cref="ServerHostService"/>.
/// The Servers page opens this with its "Host Server" button.</remarks>
public sealed class ServerHostingPage : UserControl, IShellPage
{
    /// <summary>The app-wide server tracker. A server outlives the page that started it, so there is
    /// one per app (AppState has none yet, as on Windows).</summary>
    public static ServerHostService Host => _host ??= ResolveHost();

    private static ServerHostService? _host;

    private static ServerHostService ResolveHost()
    {
        if (typeof(AppState).GetProperty("ServerHost")?.GetValue(App.State) is ServerHostService shared) return shared;
        return new ServerHostService(App.State.Settings, App.State.Packs, App.State.Launcher);
    }

    /// <summary>Command history per instance, newest last, for the session.</summary>
    private static readonly Dictionary<Guid, List<string>> CommandHistories = new();

    private const int MaxCommandHistory = 60;
    private const int MaxConsoleLines = 4000;

    private readonly PackDetail _pack;
    private readonly bool _canManage;
    /// <summary>Shown as File Management's Hosting tab, as the Windows ServerHostingPanel is: no Back and
    /// no page title, the tab strip says where you are.</summary>
    private readonly bool _embedded;
    private readonly string _runDir;
    private readonly string _overrideDir;
    private readonly ServerPropertiesPanel _props;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<Control, object?> _tips = new();

    // status header
    private readonly Border _badge = new() { VerticalAlignment = VerticalAlignment.Center, Padding = new(7, 1), CornerRadius = new(3) };
    private readonly TextBlock _badgeText = new() { FontSize = 11 };
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 7, 0, 0) };
    private readonly TextBlock _connect = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _crash = new() { IsVisible = false, Margin = new(0, 12, 0, 0), Padding = new(12, 9) };
    private readonly TextBlock _crashTitle = new() { FontWeight = FontWeight.SemiBold, FontSize = 12 };
    private readonly TextBlock _crashLines = new() { FontFamily = InstancePage.MonoFont, FontSize = 11, Margin = new(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly CheckBox _eula = new() { Content = "I accept the Minecraft EULA", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _eulaNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private readonly Button _install, _start, _stop, _restart;
    private readonly TextBlock _stopLabel = new() { Text = "Stop", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stopGlyph = new() { Text = "", FontSize = 12 };

    // console
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Background = Brushes.Transparent,
        BorderThickness = new(0), Padding = new(10, 8), FontSize = 12, FontFamily = InstancePage.MonoFont
    };
    private readonly TextBlock _logHint = new()
    {
        Text = "Nothing here yet. Install or Start the server and its whole output - the mirror, the loader installer and the server itself - arrives here.",
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 420,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };
    private readonly TextBox _command = new() { Padding = new(8, 6), FontFamily = InstancePage.MonoFont };
    private readonly Button _send = new() { Content = "Send", Padding = new(12, 4) };
    private readonly ToggleButton _follow = new() { Content = "", IsChecked = true };
    private readonly List<string> _lines = new();

    // settings
    private readonly Slider _ram = new() { Minimum = 1024, Maximum = 32768, TickFrequency = 512, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _ramLabel = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 190, TextAlignment = TextAlignment.Right };
    private readonly Button _ramInherit = new() { Content = "Use the Client's Value" };
    private readonly TextBox _jvm = new() { FontFamily = InstancePage.MonoFont };
    private readonly CheckBox _autoRestart = new() { Content = "Start it again by itself if it crashes" };

    // players
    private readonly ComboBox _listKind = new() { Width = 190, ItemsSource = new[] { "Operators", "Whitelist", "Banned players", "Banned IPs" }, SelectedIndex = 0 };
    private readonly CheckBox _whitelistOn = new() { Content = "Whitelist on", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _listCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
    private readonly TextBox _entryName = new() { Padding = new(8, 6) };
    private readonly TextBox _entryReason = new() { Padding = new(8, 6), Width = 220, IsVisible = false };
    private readonly TextBlock _addLabel = new() { Text = "Make an Operator", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _addEntry = new() { Padding = new(12, 4) };
    private readonly ItemsControl _entries = new();
    private readonly ModStatePanel _entriesState = new();

    // files and mirror
    private readonly TextBlock _mirrorSub = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
    private readonly TextBlock _mLinked = Count(), _mCopied = Count(), _mRemoved = Count(), _mSkipped = Count();
    private readonly TextBlock _clientOnlyHeading = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
    private readonly ListBox _clientOnlyList = new() { IsVisible = false, MaxHeight = 220, FontFamily = InstancePage.MonoFont, FontSize = 11 };
    private readonly Button _recheck = new() { Content = "" };
    private readonly ListBox _overrideFiles = new() { Background = Brushes.Transparent };
    private readonly TextBlock _overrideEmpty = new() { Text = "Nothing in this folder yet.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Width = 140, Height = 4, IsVisible = false, Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TabControl _tabs = new();

    private CancellationTokenSource? _work;
    private List<string> _history;
    private int _historyIndex;
    private bool _loaded, _filling, _followOn = true, _busy, _installed, _clientOnlyRead;
    private int _port = 25565, _tickCount;
    private string? _lanAddress;
    private (int Online, int Max)? _players;
    private IReadOnlyCollection<string>? _clientOnlyJars;

    public ServerHostingPage(PackDetail pack, bool embedded = false)
    {
        _pack = pack;
        _embedded = embedded;
        // Read-only collaborators on someone else's shared instance may not write to it. Your own
        // instances, including local never-uploaded ones, are always yours to host.
        _canManage = !pack.IsShared || App.State.OwnsPack(pack.Id, pack.OwnerId)
                     || pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
        _runDir = App.State.Packs.ServerRunDir(pack.Id);
        _overrideDir = App.State.Packs.ServerOverrideDir(pack.Id);
        _history = CommandHistories.TryGetValue(pack.Id, out var stored) ? stored : new List<string>();
        _historyIndex = _history.Count;

        _install = Action("Install", 0xE896, null, OnInstall, "Mirror the pack into server-run/ and install the loader's server, without starting it");
        _start = Action("Start", 0xE768, "primary", OnStart, "Start this instance as a dedicated server on this PC");
        _stop = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icon(_stopGlyph), _stopLabel } } };
        _stop.Click += (_, _) => OnStop();
        ToolTip.SetTip(_stop, "Save the world and shut the server down");
        _restart = Action("Restart", 0xE895, null, OnRestart, "Stop it, then start it again");

        _props = new ServerPropertiesPanel(_canManage);
        _props.Status += SetStatus;
        _props.PortChanged += port => { _port = port; PaintConnectHint(); };

        Content = Build();
        if (!_canManage) DisableForReadOnly();

        AttachedToVisualTree += (_, _) =>
        {
            Host.StateChanged += OnServerStateChanged;
            Host.LinesReceived += OnServerLines;
            _tick.Tick += OnTick;
            _tick.Start();
            if (_loaded) { Paint(); return; }
            _loaded = true;
            _ = LoadAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            Host.StateChanged -= OnServerStateChanged;
            Host.LinesReceived -= OnServerLines;
            _tick.Tick -= OnTick;
            _tick.Stop();
            // The server keeps running after the page closes; only this page's own reads are cancelled.
            _work?.Cancel();
            _work = null;
        };
    }

    public ShellNav Nav => ShellNav.Servers;

    private static TextBlock Count()
    {
        var t = new TextBlock { Text = "-", FontSize = 18 };
        t.Classes.Add("h3");
        return t;
    }

    private static TextBlock Icon(TextBlock t)
    {
        t.Classes.Add("icon");
        t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    private Button Action(string text, int glyph, string? cls, Action click, string tip)
    {
        var b = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { Icon(new TextBlock { Text = char.ConvertFromUtf32(glyph), FontSize = 12 }), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } }
            }
        };
        if (cls is not null) b.Classes.Add(cls);
        b.Click += (_, _) => click();
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static Button IconButton(int glyph, string tip, Action click)
    {
        var b = new Button { Content = char.ConvertFromUtf32(glyph), FontSize = 12 };
        b.Classes.Add("icon");
        b.Classes.Add("ghost");
        b.Click += (_, _) => click();
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static Button Mini(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Padding = new(9, 4), Margin = new(0, 0, 5, 0) };
        b.Click += (_, _) => click();
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static TextBlock Cap(string text, bool wrap = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        t.Classes.Add("caption");
        return t;
    }

    private static Border Card(Control child, Thickness? padding = null, Thickness? margin = null)
    {
        var b = new Border { Child = child };
        b.Classes.Add("card");
        if (padding is { } p) b.Padding = p;
        if (margin is { } m) b.Margin = m;
        return b;
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private Control Build()
    {
        var back = new Button { Content = "" };
        back.Classes.Add("icon");
        back.Classes.Add("ghost");
        ToolTip.SetTip(back, "Back to Servers");
        back.Click += (_, _) => MainWindow.Current.GoBack();
        var h1 = new TextBlock { Text = "Host a Server", Margin = new(8, 0, 0, 0) };
        h1.Classes.Add("h1");
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { back, h1 }, Margin = new(0, 0, 0, 0) };
        var sub = new TextBlock { Text = $"Run {_pack.Name} as a dedicated server on this PC.", Margin = new(36, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        sub.Classes.Add("muted");
        var head = new StackPanel { Margin = new(28, 22, 28, 12), Children = { titleRow, sub } };

        // status header
        var open = IconButton(0xE838, "Open the server-run folder", () => OpenFolder(_runDir));
        var refresh = IconButton(0xE72C, "Re-read the server folder (F5)", () => _ = LoadAsync());
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            Children = { _install, _start, _stop, _restart, open, refresh }
        };
        _badge.Child = _badgeText;
        _title.Classes.Add("h3");
        _title.Margin = new(10, 0, 0, 0);
        _detail.Classes.Add("caption");
        _connect.Classes.Add("caption");
        var copyAddr = IconButton(0xE8C8, "Copy the address players on your network type", OnCopyAddress);
        copyAddr.Margin = new(6, 0, 0, 0);
        var connectRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 5, 0, 0), Children = { _connect, copyAddr } };
        var left = new StackPanel
        {
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { _badge, _title } }, _detail, connectRow }
        };
        var top = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        top.Children.Add(actions);
        top.Children.Add(left);

        // The EULA gate: the server won't start until the user ticks this.
        _eula.IsCheckedChanged += (_, _) => OnEulaToggled();
        var eulaLink = new Button { Content = "Read the EULA" };
        eulaLink.Classes.Add("link");
        eulaLink.Click += (_, _) =>
        {
            if (!SafeLaunch.OpenUrl(LaunchService.ServerEulaNotAcceptedException.EulaUrl))
                SetStatus("The EULA page could not be opened. It is at " + LaunchService.ServerEulaNotAcceptedException.EulaUrl + ".");
        };
        var eulaDock = new DockPanel();
        DockPanel.SetDock(eulaLink, Dock.Right);
        eulaDock.Children.Add(eulaLink);
        eulaDock.Children.Add(_eula);
        var eulaPanel = new Border { Child = eulaDock, Margin = new(0, 14, 0, 0), Padding = new(12, 9), CornerRadius = new(4), BorderThickness = new(1) };
        Res(eulaPanel, Border.BackgroundProperty, "Surface1Brush");
        Res(eulaPanel, Border.BorderBrushProperty, "BorderBrush");
        _eulaNote.Classes.Add("caption");

        // After a crash, its last log lines stay on screen here.
        Res(_crash, Border.BackgroundProperty, "Surface2Brush");
        Res(_crash, Border.BorderBrushProperty, "DangerBrush");
        _crash.BorderThickness = new(1);
        _crash.CornerRadius = new(4);
        var crashGlyph = Glyph(0xE7BA);
        Res(crashGlyph, TextBlock.ForegroundProperty, "DangerBrush");
        crashGlyph.VerticalAlignment = VerticalAlignment.Top;
        crashGlyph.Margin = new(0, 0, 10, 0);
        DockPanel.SetDock(crashGlyph, Dock.Left);
        _crashLines.Classes.Add("caption");
        _crash.Child = new DockPanel { Children = { crashGlyph, new StackPanel { Children = { _crashTitle, _crashLines } } } };

        var statusCard = Card(new StackPanel { Children = { top, eulaPanel, _eulaNote, _crash } }, new(16), _embedded ? new(0, 4, 0, 0) : new(28, 0, 28, 0));

        _tabs.Margin = _embedded ? new(0, 12, 0, 0) : new(28, 12, 28, 0);
        _tabs.Items.Add(new TabItem { Header = "Console", Content = BuildConsole() });
        _tabs.Items.Add(new TabItem { Header = "Server Settings", Content = BuildSettings() });
        _tabs.Items.Add(new TabItem { Header = "Players", Content = BuildPlayers() });
        _tabs.Items.Add(new TabItem { Header = "Files & Mirror", Content = BuildFiles() });
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == _tabs && _followOn && _tabs.SelectedIndex == 0) ScrollLogToEnd();
        };

        _status.Classes.Add("caption");
        var bottom = new DockPanel { Margin = _embedded ? new(0, 10, 0, 0) : new(28, 10, 28, 10) };
        DockPanel.SetDock(_bar, Dock.Right);
        bottom.Children.Add(_bar);
        bottom.Children.Add(_status);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        if (!_embedded) grid.Children.Add(head);
        Grid.SetRow(statusCard, 1);
        grid.Children.Add(statusCard);
        Grid.SetRow(_tabs, 2);
        grid.Children.Add(_tabs);
        Grid.SetRow(bottom, 3);
        grid.Children.Add(bottom);
        return grid;
    }

    private Control BuildConsole()
    {
        _follow.Classes.Add("icon");
        _follow.Click += (_, _) =>
        {
            _followOn = _follow.IsChecked == true;
            if (_followOn) ScrollLogToEnd();
        };
        ToolTip.SetTip(_follow, "Follow the newest line. Scrolling up turns this off by itself.");
        var copy = IconButton(0xE8C8, "Copy the whole scrollback", OnCopyConsole);
        var clear = Mini("Clear", "Empty this view. The server's own log file is untouched.", () =>
        {
            _lines.Clear();
            _log.Text = "";
            _logHint.IsVisible = true;
            Host.ClearConsole(_pack.Id);
            SetStatus("The console view was emptied. The server's own log file in server-run/logs is untouched.");
        });
        clear.Margin = new(0);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _follow, copy, clear } };
        var quick = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Mini("list", "Who is online right now", () => _ = RunCommandAsync("list")),
                Mini("save-all", "Flush the world to disk", () => _ = RunCommandAsync("save-all")),
                Mini("tps", "Server tick rate - only on Paper/Spigot and some modded servers", () => _ = RunCommandAsync("tps")),
                Mini("whitelist", "Who is on the whitelist", () => _ = RunCommandAsync("whitelist list"))
            }
        };
        var bar = new DockPanel { Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(quick);

        _send.Click += async (_, _) => await SendTypedAsync();
        ToolTip.SetTip(_send, "Run this command (Enter)");
        _command.AddHandler(KeyDownEvent, OnCommandKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var input = new DockPanel { Margin = new(0, 8, 0, 0) };
        DockPanel.SetDock(_send, Dock.Right);
        _send.Margin = new(8, 0, 0, 0);
        input.Children.Add(_send);
        input.Children.Add(_command);

        var logBox = new Border { Child = new Panel { Children = { _log, _logHint } }, BorderThickness = new(1), CornerRadius = new(4), ClipToBounds = true };
        Res(logBox, Border.BackgroundProperty, "Surface1Brush");
        Res(logBox, Border.BorderBrushProperty, "BorderBrush");
        _log.AddHandler(ScrollViewer.ScrollChangedEvent, OnConsoleScrolled);

        var dock = new DockPanel { Margin = new(0, 10, 0, 0) };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(input, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(input);
        dock.Children.Add(logBox);
        return dock;
    }

    private Control BuildSettings()
    {
        var heading = new TextBlock { Text = "Memory, Java and Restarts", Margin = new(0, 0, 0, 12) };
        heading.Classes.Add("h3");
        _ram.ValueChanged += (_, _) => OnRamChanged();
        _ramLabel.Classes.Add("caption");
        _ramInherit.Click += (_, _) => OnRamInherit();
        ToolTip.SetTip(_ramInherit, "Forget the server's own figure and follow the instance's memory slider again");
        var ramRow = new DockPanel { Margin = new(0, 0, 0, 10) };
        var ramName = Cap("Server memory");
        ramName.Width = 150;
        ramName.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(ramName, Dock.Left);
        DockPanel.SetDock(_ramLabel, Dock.Right);
        _ram.Margin = new(10, 0, 14, 0);
        ramRow.Children.Add(ramName);
        ramRow.Children.Add(_ramLabel);
        ramRow.Children.Add(_ram);
        _ramInherit.Margin = new(150, 0, 0, 10);

        var jvmName = Cap("Server JVM arguments");
        jvmName.Width = 150;
        jvmName.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(jvmName, Dock.Left);
        _jvm.Margin = new(10, 0, 0, 0);
        _jvm.LostFocus += (_, _) => OnJvmArgsCommitted();
        ToolTip.SetTip(_jvm, "Added to the stock flags, not instead of them. Picking your own -XX:+Use...GC stands the stock G1 tuning aside.");
        var jvmRow = new DockPanel { Margin = new(0, 0, 0, 10), Children = { jvmName, _jvm } };
        _autoRestart.Margin = new(150, 2, 0, 0);
        _autoRestart.IsCheckedChanged += (_, _) => OnAutoRestartToggled();
        ToolTip.SetTip(_autoRestart, "Five tries with a growing delay, then it stays down with the reason on screen");

        var card = Card(new StackPanel { Children = { heading, ramRow, _ramInherit, jvmRow, _autoRestart } }, null, new(0, 0, 0, 12));
        var grid = new Grid { Margin = new(0, 10, 0, 0), RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(card);
        Grid.SetRow(_props, 1);
        grid.Children.Add(_props);
        return grid;
    }

    private Control BuildPlayers()
    {
        _listKind.SelectionChanged += (_, _) =>
        {
            if (!_loaded) return;
            PaintListKindChrome();
            _ = LoadAccessListAsync();
        };
        _whitelistOn.IsCheckedChanged += async (_, _) => await OnWhitelistToggledAsync();
        ToolTip.SetTip(_whitelistOn, "Turns the whitelist on or off. While the server is up this is sent as a command.");
        _listCount.Classes.Add("caption");
        var top = new DockPanel { Margin = new(0, 0, 0, 10) };
        DockPanel.SetDock(_whitelistOn, Dock.Right);
        top.Children.Add(_whitelistOn);
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _listKind, _listCount } });

        _addEntry.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { Icon(new TextBlock { Text = "", FontSize = 12 }), _addLabel }
        };
        _addEntry.Click += async (_, _) => await AddEntryAsync();
        _addEntry.Margin = new(8, 0, 0, 0);
        _entryReason.Margin = new(8, 0, 0, 0);
        ToolTip.SetTip(_entryReason, "Why they are banned. Players see this when they try to join.");
        _entryName.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await AddEntryAsync();
        };
        var addRow = new DockPanel { Margin = new(0, 0, 0, 10) };
        DockPanel.SetDock(_addEntry, Dock.Right);
        DockPanel.SetDock(_entryReason, Dock.Right);
        addRow.Children.Add(_addEntry);
        addRow.Children.Add(_entryReason);
        addRow.Children.Add(_entryName);

        _entries.ItemTemplate = new FuncDataTemplate<ServerAccessRow>((row, _) =>
        {
            if (row is null) return new TextBlock();
            var remove = new Button { Content = "", FontSize = 12, Tag = row.Name };
            remove.Classes.Add("icon");
            remove.Classes.Add("ghost");
            remove.Classes.Add("danger");
            ToolTip.SetTip(remove, row.RemoveHint);
            remove.IsEnabled = _canManage;
            remove.Click += async (_, _) => await RemoveEntryAsync(row.Name);
            var name = new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold };
            var detail = Cap(row.Detail);
            detail.Margin = new(0, 2, 0, 0);
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            var dock = new DockPanel { Margin = new(10, 7) };
            DockPanel.SetDock(remove, Dock.Right);
            dock.Children.Add(remove);
            dock.Children.Add(new StackPanel { Children = { name, detail } });
            return dock;
        });
        var listCard = Card(new Panel { Children = { new ScrollViewer { Content = _entries }, _entriesState } }, new(0));
        listCard.ClipToBounds = true;
        _entriesState.RetryRequested += () => _ = LoadAccessListAsync();

        var grid = new Grid { Margin = new(0, 10, 0, 0), RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        grid.Children.Add(top);
        Grid.SetRow(addRow, 1);
        grid.Children.Add(addRow);
        Grid.SetRow(listCard, 2);
        grid.Children.Add(listCard);
        return grid;
    }

    private Control BuildFiles()
    {
        _recheck.Classes.Add("icon");
        _recheck.Classes.Add("ghost");
        ToolTip.SetTip(_recheck, "Work out again what would go to the server");
        _recheck.Click += (_, _) =>
        {
            _clientOnlyRead = false;
            _ = RefreshMirrorAsync(CancellationToken.None);
        };
        var h = new TextBlock { Text = "What Goes to the Server" };
        h.Classes.Add("h3");
        _mirrorSub.Classes.Add("caption");
        var head = new DockPanel { Margin = new(0, 0, 0, 12) };
        DockPanel.SetDock(_recheck, Dock.Right);
        head.Children.Add(_recheck);
        head.Children.Add(new StackPanel { Children = { h, _mirrorSub } });

        Control Stat(TextBlock value, string label, Thickness margin) =>
            new StackPanel { Margin = margin, Children = { value, Cap(label, true) } };
        var stats = new UniformGrid { Columns = 2, Margin = new(0, 0, 0, 12) };
        stats.Children.Add(Stat(_mLinked, "jars linked", new(0, 0, 10, 10)));
        stats.Children.Add(Stat(_mCopied, "files copied", new(0, 0, 0, 10)));
        stats.Children.Add(Stat(_mRemoved, "stale files removed", new(0, 0, 10, 0)));
        stats.Children.Add(Stat(_mSkipped, "client-side or private files left out", new(0, 0, 0, 0)));
        _clientOnlyHeading.Classes.Add("caption");
        var leftStack = new StackPanel { Children = { head, stats, _clientOnlyHeading, _clientOnlyList } };
        var left = Card(new ScrollViewer { Content = leftStack });

        var oh = new TextBlock { Text = "Server-only Files" };
        oh.Classes.Add("h3");
        var osub = Cap("Anything in this folder is laid over the mirrored pack after it is copied, so a config here wins. Mods in its mods folder are kept even though the pack has no such jar.", true);
        osub.Margin = new(0, 2, 0, 0);
        var openOverride = IconButton(0xE838, "Open this folder", () => OpenFolder(_overrideDir));
        var ohead = new DockPanel { Margin = new(14, 14, 14, 10) };
        DockPanel.SetDock(openOverride, Dock.Right);
        ohead.Children.Add(openOverride);
        ohead.Children.Add(new StackPanel { Children = { oh, osub } });
        _overrideFiles.DoubleTapped += (_, _) => OnOverrideFileActivated();
        var rdock = new DockPanel();
        DockPanel.SetDock(ohead, Dock.Top);
        rdock.Children.Add(ohead);
        _overrideEmpty.Classes.Add("muted");
        rdock.Children.Add(new Panel { Children = { _overrideFiles, _overrideEmpty } });
        var right = Card(rdock, new(0));
        right.ClipToBounds = true;

        var grid = new Grid { Margin = new(0, 10, 0, 0), ColumnDefinitions = new ColumnDefinitions("360,14,*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    // ── lifetime and loading ─────────────────────────────────────────────────

    public void OnShown() { }

    private async Task LoadAsync()
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;

        Busy(true, "Reading the server folder...");
        try
        {
            _installed = await Task.Run(SafeIsInstalled, ct);
            _lanAddress ??= await Task.Run(LocalIPv4, ct);
            if (ct.IsCancellationRequested) return;

            _props.Load(_runDir);
            _port = _props.Port;

            FillSettings();
            FillEula();
            PaintListKindChrome();
            Paint();

            BackfillConsole();
            try { Directory.CreateDirectory(_overrideDir); }
            catch (Exception ex) { AppLog.LogError("server-host-ui", ex); }
            await FillOverrideFilesAsync();

            await LoadAccessListAsync();
            if (ct.IsCancellationRequested) return;
            await RefreshMirrorAsync(ct);

            SetStatus(_installed ? "" : "This instance has never been set up as a server. Install writes server-run/.");
        }
        catch (OperationCanceledException) { /* the page moved on */ }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The server folder could not be read. The full error is in the launcher log.");
        }
        finally
        {
            Busy(false, null);
            Paint();
        }
    }

    private bool SafeIsInstalled()
    {
        try { return App.State.Launcher.IsServerInstalled(_pack); }
        catch (Exception ex) { AppLog.LogError("server-host-ui", ex); return false; }
    }

    private void FillSettings()
    {
        _filling = true;
        try
        {
            var settings = App.State.Settings;
            var ram = settings.GetServerMaxRamFor(_pack.Id);
            // The ceiling is the PC's installed memory, raised only if the pack already asks for more.
            _ram.Maximum = AppSettings.RamSliderMaximum(ram);
            _ram.Value = Math.Clamp(ram, _ram.Minimum, _ram.Maximum);
            _jvm.Text = settings.GetServerJvmArgsFor(_pack.Id);
            _autoRestart.IsChecked = settings.GetServerAutoRestart(_pack.Id);
            PaintRamLabel();
        }
        finally { _filling = false; }
    }

    private void FillEula()
    {
        _filling = true;
        try
        {
            var inSettings = App.State.Settings.GetServerEulaAccepted(_pack.Id);
            var onDisk = LaunchService.EulaAcceptedOnDisk(_runDir);
            _eula.IsChecked = inSettings || onDisk;
            _eulaNote.Text = (inSettings, onDisk) switch
            {
                (true, _) => "Accepted for this instance. eula.txt is written into the server folder when it is installed.",
                (false, true) => "An eula.txt in the server folder already says eula=true, so this instance can start. Untick this to take that back.",
                _ => "A Minecraft server refuses to start until its EULA is accepted. The launcher will not tick this for you."
            };
        }
        finally { _filling = false; }
    }

    private void BackfillConsole()
    {
        var lines = Host.GetConsole(_pack.Id);
        _lines.Clear();
        if (lines.Count == 0) { _log.Text = ""; _logHint.IsVisible = true; return; }
        AppendLines(lines.Select(l => l.Text));
    }

    // ── painting ─────────────────────────────────────────────────────────────

    private void OnServerStateChanged(Guid packId)
    {
        if (packId != _pack.Id) return;
        Dispatcher.UIThread.Post(() =>
        {
            // An install, crash or stop changes the folder, so re-read what we show from it.
            _installed = _installed || Host.GetStatus(packId).Install is not null;
            Paint();
        });
    }

    private void OnServerLines(Guid packId, IReadOnlyList<ServerLogLine> batch)
    {
        if (packId != _pack.Id || batch.Count == 0) return;
        var texts = batch.Select(l => l.Text).ToList();
        Dispatcher.UIThread.Post(() => AppendLines(texts));
    }

    private void AppendLines(IEnumerable<string> texts)
    {
        _lines.AddRange(texts);
        if (_lines.Count > MaxConsoleLines) _lines.RemoveRange(0, _lines.Count - MaxConsoleLines);
        _log.Text = string.Join("\n", _lines);
        _logHint.IsVisible = _lines.Count == 0;
        if (_followOn) ScrollLogToEnd();
    }

    private void ScrollLogToEnd()
    {
        _log.CaretIndex = _log.Text?.Length ?? 0;
        Dispatcher.UIThread.Post(() => _log.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToEnd(), DispatcherPriority.Background);
    }

    private void OnConsoleScrolled(object? sender, ScrollChangedEventArgs e)
    {
        // Only user scrolls count. Appending a line raises this too, with the extent changing, and
        // treating that as a scroll would stop the console following.
        if (e.ExtentDelta != default || e.ViewportDelta != default) return;
        if (e.Source is not ScrollViewer sv) return;
        var atBottom = sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2;
        if (atBottom == _followOn) return;
        _followOn = atBottom;
        _follow.IsChecked = atBottom;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var state = Host.GetStatus(_pack.Id);
        if (state.Status is ServerStatus.Starting or ServerStatus.Running or ServerStatus.Stopping)
            PaintStatusDetail(state);

        _tickCount++;
        if (state.Status == ServerStatus.Running && _tickCount % 10 == 0) _ = PingAsync(state.Port);
        else if (state.Status != ServerStatus.Running) _players = null;
    }

    private void Paint()
    {
        var state = Host.GetStatus(_pack.Id);
        var playable = !_pack.IsEmpty && !string.IsNullOrEmpty(_pack.MinecraftVersion);

        var (badge, bg, fg) = state.Status switch
        {
            ServerStatus.Installing => ("Installing", "WarningBrush", "Surface0Brush"),
            ServerStatus.Starting => ("Starting", "WarningBrush", "Surface0Brush"),
            ServerStatus.Running => ("Running", "SuccessBrush", "Surface0Brush"),
            ServerStatus.Stopping => ("Stopping", "WarningBrush", "Surface0Brush"),
            ServerStatus.Crashed => ("Crashed", "DangerBrush", "TextPrimaryBrush"),
            _ => (_installed ? "Installed" : "Not installed", "Surface4Brush", "TextSecondaryBrush")
        };
        _badgeText.Text = badge;
        Res(_badge, Border.BackgroundProperty, bg);
        Res(_badgeText, TextBlock.ForegroundProperty, fg);

        _title.Text = state.Status switch
        {
            ServerStatus.Running => $"{_pack.Name} is up",
            ServerStatus.Crashed => $"{_pack.Name} crashed",
            ServerStatus.Installing or ServerStatus.Starting => $"{_pack.Name} is coming up",
            ServerStatus.Stopping => $"{_pack.Name} is shutting down",
            _ => _pack.Name
        };

        PaintStatusDetail(state);
        PaintConnectHint();

        _crash.IsVisible = state.Status == ServerStatus.Crashed && state.LastLines.Count > 0;
        if (_crash.IsVisible)
        {
            _crashTitle.Text = state.Message ?? "The server exited on its own.";
            _crashLines.Text = string.Join(Environment.NewLine, state.LastLines.TakeLast(6));
        }

        var live = state.IsLive;
        Enable(_install, _canManage && playable && !live && !_busy, WhyDisabled(playable, live));
        Enable(_start, _canManage && playable && !live && !_busy, WhyDisabled(playable, live));
        Enable(_stop, _canManage && live, live ? null : "The server is not running.");
        var restartable = state.Status is ServerStatus.Running or ServerStatus.Crashed;
        Enable(_restart, _canManage && playable && restartable, restartable ? null : "There is nothing to restart yet.");

        // While a stop is pending, the Stop button becomes Force stop.
        var forcing = state.Status == ServerStatus.Stopping;
        _stopLabel.Text = forcing ? "Force Stop" : "Stop";
        _stopGlyph.Text = forcing ? "" : "";

        var running = state.Status == ServerStatus.Running;
        _send.IsEnabled = running && _canManage;
        _command.IsEnabled = running && _canManage;
        ToolTip.SetTip(_command, running
            ? "Type a server command. Up and down walk back through what you have run here."
            : "The console takes commands while the server is running.");
        ToolTip.SetShowOnDisabled(_command, true);

        _props.SetRunning(running);
        _addEntry.IsEnabled = _canManage;
    }

    private string? WhyDisabled(bool playable, bool live)
    {
        if (!_canManage) return "You have read-only access to this instance, so you cannot host it.";
        if (_pack.IsEmpty) return "This instance has no files of its own, so there is nothing to serve.";
        if (!playable) return "This instance has no Minecraft version set, so no server can be installed for it.";
        if (live) return "The server is already running.";
        return null;
    }

    /// <summary>Enables or disables a control, and while it is off replaces its tooltip with the reason.
    /// The original tooltip is remembered the first time and restored on enable.</summary>
    private void Enable(Control element, bool enabled, string? why)
    {
        if (!_tips.ContainsKey(element)) _tips[element] = ToolTip.GetTip(element);
        element.IsEnabled = enabled;
        ToolTip.SetShowOnDisabled(element, true);
        ToolTip.SetTip(element, !enabled && why is { Length: > 0 } ? why : _tips[element]);
    }

    private void PaintStatusDetail(ServerState state)
    {
        var parts = new List<string>();
        switch (state.Status)
        {
            case ServerStatus.Running:
            case ServerStatus.Stopping:
                if (state.ProcessId is { } pid) parts.Add($"PID {pid}");
                if (state.Uptime is { } up) parts.Add("up " + Describe(up));
                parts.Add($"port {state.Port}");
                if (_players is { } p) parts.Add($"{p.Online} of {p.Max} player(s)");
                if (state.RestartCount > 0) parts.Add($"restarted {state.RestartCount}×");
                break;
            case ServerStatus.Installing:
            case ServerStatus.Starting:
                if (state.Message is { Length: > 0 }) parts.Add(state.Message);
                if (state.ProcessId is { } startingPid) parts.Add($"PID {startingPid}");
                break;
            case ServerStatus.Crashed:
                parts.Add(state.Message ?? "It exited on its own.");
                parts.Add("The console has the whole run.");
                break;
            default:
                parts.Add(_installed
                    ? $"{DescribeLoader()} is installed in server-run."
                    : $"Not installed yet. Install mirrors the pack into server-run and fetches the {DescribeLoader()} server.");
                if (state.LastExitCode is { } code)
                    parts.Add(code == 0 ? "The last run stopped cleanly." : $"The last run exited with code {code}.");
                break;
        }
        _detail.Text = string.Join(" · ", parts);
    }

    private string DescribeLoader()
    {
        var mc = string.IsNullOrEmpty(_pack.MinecraftVersion) ? "" : " " + _pack.MinecraftVersion;
        return _pack.Loader switch
        {
            LoaderKind.None => "A vanilla" + mc + " server",
            _ => $"{_pack.Loader} {_pack.LoaderVersion}{(mc.Length > 0 ? " for" + mc : "")}"
        };
    }

    private static string Describe(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
        : span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds}s"
        : $"{span.Seconds}s";

    private void PaintConnectHint()
    {
        var port = Host.GetStatus(_pack.Id).Status == ServerStatus.Stopped ? _port : Host.GetStatus(_pack.Id).Port;
        if (port <= 0) port = _port;
        var hint = $"On this PC: localhost:{port}";
        if (_lanAddress is { Length: > 0 }) hint += $"  ·  On your network: {_lanAddress}:{port}";
        hint += "  ·  Anyone outside your network needs that port forwarded.";
        _connect.Text = hint;
    }

    private void PaintRamLabel()
    {
        var mb = (int)_ram.Value;
        var own = App.State.Settings.HasServerMaxRamOverride(_pack.Id);
        _ramLabel.Text = own ? $"{mb:N0} MB for the server" : $"{mb:N0} MB - the same as the client";
        Enable(_ramInherit, own && _canManage, own ? null : "The server already follows the instance's own memory setting.");
    }

    private void Busy(bool busy, string? line)
    {
        _busy = busy;
        _bar.IsVisible = busy;
        if (line is not null) SetStatus(line);
    }

    private void SetStatus(string text) => Dispatcher.UIThread.Post(() => _status.Text = text);

    private void DisableForReadOnly()
    {
        const string why = "You have read-only access to this instance, so you cannot host it or change its server files.";
        foreach (var element in new Control[] { _eula, _ram, _jvm, _autoRestart, _ramInherit, _whitelistOn, _entryName, _entryReason, _addEntry })
        {
            element.IsEnabled = false;
            ToolTip.SetTip(element, why);
            ToolTip.SetShowOnDisabled(element, true);
        }
    }

    // ── install / start / stop ───────────────────────────────────────────────

    private async void OnInstall()
    {
        try
        {
            if (!_canManage) return;
            _work?.Cancel();
            _work = new CancellationTokenSource();
            var ct = _work.Token;

            Busy(true, "Installing the server...");
            var clientOnly = await ClientOnlyJarsAsync(ct);
            var log = new Progress<string>(line =>
            {
                SetStatus(line.Length > 140 ? line[..140] + "..." : line);
                AppendLines([line]);
            });

            var install = await App.State.Launcher.EnsureServerInstalledAsync(_pack, log, clientOnly, ct);
            _installed = true;
            _port = install.Port;
            _props.Load(_runDir);
            SetStatus($"The server is installed in {install.ServerRunDir}.");
            await RefreshMirrorAsync(ct);
        }
        catch (OperationCanceledException) { SetStatus("Install cancelled."); }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The server could not be installed. The full error is in the launcher log, and the console above has the installer's own output.");
        }
        finally { Busy(false, null); Paint(); }
    }

    private async void OnStart()
    {
        try
        {
            if (!_canManage) return;

            if (_props.IsDirty)
            {
                var save = await MessageCard.ConfirmAsync(MainWindow.Current, "Unsaved Server Settings",
                    "You changed server.properties on the Server Settings tab and have not saved it. A server reads that file as "
                    + "it starts, so anything unsaved will not apply to this run.", "Save and Start", "Start Anyway");
                if (save && !await _props.SaveAsync()) return;
            }

            if (!App.State.Launcher.IsServerEulaAccepted(_pack.Id))
            {
                await MessageCard.AlertAsync(MainWindow.Current, "Accept the Minecraft EULA First",
                    "A Minecraft server will not run until its EULA has been accepted. Read it at "
                    + LaunchService.ServerEulaNotAcceptedException.EulaUrl + ", then tick 'I accept the Minecraft EULA' at the top of this page.");
                _eula.Focus();
                return;
            }

            _work?.Cancel();
            _work = new CancellationTokenSource();
            var ct = _work.Token;

            Busy(true, "Preparing the server...");
            var clientOnly = await ClientOnlyJarsAsync(ct);
            var log = new Progress<string>(line => SetStatus(line.Length > 140 ? line[..140] + "..." : line));

            // The service already copies the install log into the console; appending here too would show it twice.
            var state = await Host.StartAsync(_pack, log, clientOnly, ct);
            _installed = true;
            _port = state.Port;
            _props.Load(_runDir);
            SetStatus($"Started. Players connect on port {state.Port}.");
        }
        catch (OperationCanceledException) { SetStatus("Start cancelled."); }
        catch (LaunchService.ServerEulaNotAcceptedException)
        {
            FillEula();
            await MessageCard.AlertAsync(MainWindow.Current, "Accept the Minecraft EULA First",
                "A Minecraft server will not run until its EULA has been accepted. Tick 'I accept the Minecraft EULA' at the top of this page.");
        }
        catch (InvalidOperationException ex)
        {
            // These ("already running", "empty pack", "no Minecraft version") are written for people.
            SetStatus(ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The server could not be started. The full error is in the launcher log, and the console above has its own output.");
        }
        finally { Busy(false, null); Paint(); }
    }

    private async void OnStop()
    {
        try
        {
            var state = Host.GetStatus(_pack.Id);
            if (!state.IsLive) return;
            var force = state.Status == ServerStatus.Stopping;

            var ok = force
                ? await MessageCard.ConfirmAsync(MainWindow.Current, "Kill the Server",
                    "The server is already saving and shutting down. Killing it now ends the JVM immediately: anything it had not "
                    + "finished writing - the chunks around each player, and player inventories - is lost.", "Kill It", "Wait", danger: true)
                : await MessageCard.ConfirmAsync(MainWindow.Current, "Stop the Server",
                    state.Status == ServerStatus.Running
                        ? "Everyone playing on it is disconnected. The world is saved first, and the server is given up to 90 seconds to finish before it is killed."
                        : "The server is still starting up. Stopping now cancels the run.",
                    "Stop", "Keep It Running");
            if (!ok) return;

            Busy(true, force ? "Killing the server..." : "Stopping the server...");
            await Host.StopAsync(_pack.Id, force);
            SetStatus(force ? "The server was killed." : "The server stopped.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The server could not be stopped. The full error is in the launcher log.");
        }
        finally { Busy(false, null); Paint(); }
    }

    private async void OnRestart()
    {
        try
        {
            if (!_canManage) return;
            var state = Host.GetStatus(_pack.Id);
            if (state.Status == ServerStatus.Running &&
                !await MessageCard.ConfirmAsync(MainWindow.Current, "Restart the Server",
                    "Everyone playing on it is disconnected while it comes back. The world is saved before it stops.", "Restart", "Cancel"))
                return;

            _work?.Cancel();
            _work = new CancellationTokenSource();
            var ct = _work.Token;

            Busy(true, "Restarting the server...");
            var clientOnly = await ClientOnlyJarsAsync(ct);
            var log = new Progress<string>(line => SetStatus(line.Length > 140 ? line[..140] + "..." : line));
            var next = await Host.RestartAsync(_pack, log, clientOnly, ct);
            _port = next.Port;
            SetStatus($"Restarted. Players connect on port {next.Port}.");
        }
        catch (OperationCanceledException) { SetStatus("Restart cancelled."); }
        catch (LaunchService.ServerEulaNotAcceptedException)
        {
            FillEula();
            SetStatus("The Minecraft EULA has not been accepted for this instance, so it cannot start.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The server could not be restarted. The full error is in the launcher log.");
        }
        finally { Busy(false, null); Paint(); }
    }

    private void OpenFolder(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) SetStatus("That folder could not be opened. The full error is in the launcher log.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("That folder could not be opened. The full error is in the launcher log.");
        }
    }

    /// <summary>A text or image file opens in its default app; anything else, a server jar included,
    /// is shown in the folder rather than run.</summary>
    private void OnOverrideFileActivated()
    {
        try
        {
            if (_overrideFiles.SelectedItem is not string relative) return;
            var full = Path.Combine(_overrideDir, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) return;
            if (!SafeLaunch.OpenFile(full)) SetStatus("That file could not be opened. The full error is in the launcher log.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("That file could not be opened. The full error is in the launcher log.");
        }
    }

    private async Task FillOverrideFilesAsync()
    {
        var dir = _overrideDir;
        var files = await Task.Run(() =>
        {
            try
            {
                return Directory.Exists(dir)
                    ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                        .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase).Take(500).ToList()
                    : new List<string>();
            }
            catch (Exception ex) { AppLog.LogError("server-host-ui", ex); return new List<string>(); }
        });
        _overrideFiles.ItemsSource = files;
        _overrideEmpty.IsVisible = files.Count == 0;
    }

    // ── EULA ─────────────────────────────────────────────────────────────────

    private void OnEulaToggled()
    {
        if (_filling || !_canManage) return;
        var accepted = _eula.IsChecked == true;
        App.State.Settings.SetServerEulaAccepted(_pack.Id, accepted);
        App.State.Settings.Save();

        // The server reads this file, so un-ticking writes eula=false rather than just deleting it.
        try
        {
            var path = Path.Combine(_runDir, "eula.txt");
            if (accepted)
            {
                if (Directory.Exists(_runDir)) File.WriteAllText(path, "eula=true\n");
            }
            else if (File.Exists(path)) File.WriteAllText(path, "eula=false\n");
        }
        catch (Exception ex) { AppLog.LogError("server-host-ui", ex); }

        AppLog.Log("server", $"Minecraft EULA {(accepted ? "accepted" : "withdrawn")} for '{_pack.Name}'.");
        FillEula();
        Paint();
    }

    // ── console ──────────────────────────────────────────────────────────────

    private async void OnCopyConsole()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(_log.Text ?? "");
                SetStatus("The console was copied to the clipboard.");
            }
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The clipboard is held by another program, so nothing was copied.");
        }
    }

    private async void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                await SendTypedAsync();
                break;

            // The index sits one past the end while nothing is recalled, so the first Up gets the newest
            // command and Down walks back out to an empty box, like a shell.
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

    private void SetCommandText(string text)
    {
        _command.Text = text;
        _command.CaretIndex = text.Length;
    }

    private async Task SendTypedAsync()
    {
        var command = _command.Text?.Trim() ?? "";
        if (command.Length == 0) return;
        _command.Text = "";
        await RunCommandAsync(command);
    }

    private async Task RunCommandAsync(string command)
    {
        try
        {
            if (!_canManage) return;
            if (Host.GetStatus(_pack.Id).Status != ServerStatus.Running)
            {
                SetStatus("The server is not running, so there is nothing to send the command to.");
                return;
            }

            // Server consoles take commands without the leading slash; a pasted "/list" would do nothing.
            var clean = command.TrimStart('/');
            Remember(command);
            var sent = await Host.SendCommandAsync(_pack.Id, clean);
            SetStatus(sent ? "" : "The server did not take that command - it may have just exited.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("That command could not be sent. The full error is in the launcher log.");
        }
    }

    private void Remember(string command)
    {
        if (_history.Count == 0 || !string.Equals(_history[^1], command, StringComparison.Ordinal))
        {
            _history.Add(command);
            while (_history.Count > MaxCommandHistory) _history.RemoveAt(0);
            CommandHistories[_pack.Id] = _history;
        }
        _historyIndex = _history.Count;
    }

    // ── memory / JVM / auto-restart ──────────────────────────────────────────

    private void OnRamChanged()
    {
        if (_filling || !_canManage) return;
        App.State.Settings.SetServerMaxRamFor(_pack.Id, (int)_ram.Value);
        App.State.Settings.Save();
        PaintRamLabel();
        SetStatus($"The server gets {(int)_ram.Value:N0} MB the next time it starts.");
    }

    private void OnRamInherit()
    {
        if (!_canManage) return;
        App.State.Settings.SetServerMaxRamFor(_pack.Id, null);
        App.State.Settings.Save();
        FillSettings();
        SetStatus("The server follows the instance's own memory setting again.");
    }

    private void OnJvmArgsCommitted()
    {
        if (_filling || !_canManage) return;
        var settings = App.State.Settings;
        var next = _jvm.Text?.Trim() ?? "";
        if (next == settings.GetServerJvmArgsFor(_pack.Id)) return;
        settings.SetServerJvmArgsFor(_pack.Id, next);
        settings.Save();
        SetStatus(next.Length == 0
            ? "The server runs with the stock flags again."
            : "Those arguments are added to the stock flags the next time the server starts.");
    }

    private void OnAutoRestartToggled()
    {
        if (_filling || !_canManage) return;
        var on = _autoRestart.IsChecked == true;
        App.State.Settings.SetServerAutoRestart(_pack.Id, on);
        App.State.Settings.Save();
        SetStatus(on
            ? "A crash brings the server back automatically - five tries with a growing delay, then it stays down."
            : "A crash leaves the server down.");
    }

    // ── access lists ─────────────────────────────────────────────────────────

    private ServerAccessList SelectedList => (ServerAccessList)Math.Clamp(_listKind.SelectedIndex, 0, 3);

    /// <summary>The add row's wording for the list that is showing.</summary>
    private void PaintListKindChrome()
    {
        var bans = SelectedList is ServerAccessList.BannedPlayers or ServerAccessList.BannedIps;
        _entryReason.IsVisible = bans;
        _addLabel.Text = SelectedList switch
        {
            ServerAccessList.Ops => "Make an Operator",
            ServerAccessList.Whitelist => "Add to Whitelist",
            ServerAccessList.BannedPlayers => "Ban",
            _ => "Ban This IP"
        };
        ToolTip.SetTip(_entryName, SelectedList == ServerAccessList.BannedIps
            ? "An IP address, e.g. 203.0.113.5"
            : "A player name");
    }

    private async Task LoadAccessListAsync()
    {
        var kind = SelectedList;
        _entriesState.Loading("Reading the server's ops, whitelist and ban lists.");
        try
        {
            var dir = _runDir;
            // Read the whitelist switch in the same background hop as the list.
            var (rows, whitelistOn) = await Task.Run(() =>
                (ReadRows(kind, dir), Directory.Exists(dir) && ServerPropertiesService.Read(dir).Properties.WhiteList));
            if (kind != SelectedList) return; // the user moved on while it was being read

            _entries.ItemsSource = rows;
            if (rows.Count == 0) _entriesState.Empty(EmptyTitleFor(kind), EmptyBodyFor(kind), "");
            else _entriesState.Hide();
            _listCount.Text = $"{rows.Count:N0} on the {NameOf(kind)}";

            _filling = true;
            try { _whitelistOn.IsChecked = whitelistOn; }
            finally { _filling = false; }
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            _entriesState.Error("Could not read the server's lists", "The server's " + NameOf(kind) + " could not be read.");
        }
    }

    private static string NameOf(ServerAccessList kind) => kind switch
    {
        ServerAccessList.Ops => "operator list",
        ServerAccessList.Whitelist => "whitelist",
        ServerAccessList.BannedPlayers => "banned-player list",
        _ => "banned-IP list"
    };

    private static string EmptyTitleFor(ServerAccessList kind) => kind switch
    {
        ServerAccessList.Ops => "Nobody is an operator",
        ServerAccessList.Whitelist => "The whitelist is empty",
        ServerAccessList.BannedPlayers => "Nobody is banned",
        _ => "No IP is banned"
    };

    private string EmptyBodyFor(ServerAccessList kind)
    {
        if (!Directory.Exists(_runDir))
            return "This server has not been installed yet, so it has no lists. Install it first.";
        return kind switch
        {
            ServerAccessList.Ops => "Add yourself by name so you can run commands in game.",
            ServerAccessList.Whitelist => "With the whitelist on and nobody on it, nobody can join. Add the players who may.",
            _ => "Nothing to show, which is the good case."
        };
    }

    private static List<ServerAccessRow> ReadRows(ServerAccessList kind, string dir)
    {
        if (!Directory.Exists(dir)) return new List<ServerAccessRow>();
        return kind switch
        {
            ServerAccessList.Ops => ServerAccessListService.ReadOps(dir).Select(o => new ServerAccessRow
            {
                Name = o.Name,
                Detail = $"level {o.Level}" + (o.Uuid.Length > 0 ? " · " + o.Uuid : " · no uuid on file"),
                RemoveHint = $"Take operator away from {o.Name}"
            }).ToList(),

            ServerAccessList.Whitelist => ServerAccessListService.ReadWhitelist(dir).Select(w => new ServerAccessRow
            {
                Name = w.Name,
                Detail = w.Uuid.Length > 0 ? w.Uuid : "no uuid on file",
                RemoveHint = $"Take {w.Name} off the whitelist"
            }).ToList(),

            ServerAccessList.BannedPlayers => ServerAccessListService.ReadBannedPlayers(dir).Select(b => new ServerAccessRow
            {
                Name = b.Name,
                Detail = $"{b.Reason} · banned {BanTime(b.Created)} by {b.Source} · expires {BanTime(b.Expires)}",
                RemoveHint = $"Unban {b.Name}"
            }).ToList(),

            _ => ServerAccessListService.ReadBannedIps(dir).Select(b => new ServerAccessRow
            {
                Name = b.Ip,
                Detail = $"{b.Reason} · banned {BanTime(b.Created)} by {b.Source} · expires {BanTime(b.Expires)}",
                RemoveHint = $"Unban {b.Ip}"
            }).ToList()
        };
    }

    /// <summary>Renders one of Minecraft's own ban timestamps (<c>2026-09-22 00:07:13 +0200</c>) in the
    /// reader's date order. Anything else, such as "forever" on a permanent ban, is shown as is.</summary>
    private static string BanTime(string raw) =>
        DateTimeOffset.TryParseExact(raw, "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? TimeFormat.DateTime(at)
            : raw;

    private async Task AddEntryAsync()
    {
        try
        {
            if (!_canManage) return;
            var name = _entryName.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                SetStatus(SelectedList == ServerAccessList.BannedIps ? "Type an IP address first." : "Type a player name first.");
                return;
            }

            var reason = _entryReason.Text?.Trim() ?? "";
            var kind = SelectedList;
            var running = Host.GetStatus(_pack.Id).Status == ServerStatus.Running;

            if (running)
            {
                // A running server keeps these lists in memory and overwrites the file on stop, so use the
                // command instead of editing the file.
                var command = kind switch
                {
                    ServerAccessList.Ops => ServerAccessCommands.Op(name),
                    ServerAccessList.Whitelist => ServerAccessCommands.WhitelistAdd(name),
                    ServerAccessList.BannedPlayers => ServerAccessCommands.Ban(name, reason),
                    _ => ServerAccessCommands.BanIp(name, reason)
                };
                var sent = await Host.SendCommandAsync(_pack.Id, command);
                SetStatus(sent ? $"Sent '{command}' to the running server." : "The server did not take that command - it may have just exited.");
            }
            else
            {
                if (!Directory.Exists(_runDir))
                {
                    SetStatus("This server has not been installed yet, so it has no lists to add to.");
                    return;
                }

                // Best effort with a short timeout: adding a name must work offline.
                Guid? uuid = null;
                if (kind != ServerAccessList.BannedIps)
                {
                    using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    uuid = await ServerAccessListService.LookupUuidAsync(name, lookup.Token);
                }

                var dir = _runDir;
                await Task.Run(() =>
                {
                    switch (kind)
                    {
                        case ServerAccessList.Ops: ServerAccessListService.AddOp(dir, name, uuid); break;
                        case ServerAccessList.Whitelist: ServerAccessListService.AddToWhitelist(dir, name, uuid); break;
                        case ServerAccessList.BannedPlayers:
                            ServerAccessListService.BanPlayer(dir, name, uuid, reason.Length > 0 ? reason : null);
                            break;
                        default:
                            ServerAccessListService.BanIp(dir, name, reason.Length > 0 ? reason : null);
                            break;
                    }
                });

                var file = kind switch
                {
                    ServerAccessList.Ops => ServerAccessListService.OpsFileName,
                    ServerAccessList.Whitelist => ServerAccessListService.WhitelistFileName,
                    ServerAccessList.BannedPlayers => ServerAccessListService.BannedPlayersFileName,
                    _ => ServerAccessListService.BannedIpsFileName
                };
                SetStatus($"Wrote {name} into {file}. The server reads it the next time it starts."
                        + (uuid is null && kind != ServerAccessList.BannedIps
                            ? " No uuid could be looked up, which is fine for an offline-mode server."
                            : ""));
            }

            _entryName.Text = "";
            _entryReason.Text = "";
            await LoadAccessListAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("That could not be added. The full error is in the launcher log.");
        }
    }

    private async Task RemoveEntryAsync(string name)
    {
        try
        {
            if (!_canManage || name.Length == 0) return;

            var kind = SelectedList;
            var (title, body, confirm) = kind switch
            {
                ServerAccessList.Ops => ("Take Operator Away",
                    $"{name} loses every operator command on this server, including the ones they are in the middle of using.", "Take It Away"),
                ServerAccessList.Whitelist => ("Take off the Whitelist",
                    $"{name} can no longer join, and is kicked immediately if 'Kick players removed from the whitelist' is on.", "Take Them Off"),
                ServerAccessList.BannedPlayers => ("Unban This Player",
                    $"{name} can join again, and the reason they were banned for is removed from the ban list.", "Unban"),
                _ => ("Unban This IP",
                    $"Anyone on {name} can join again, and the reason it was banned for is removed from the ban list.", "Unban")
            };

            if (!await MessageCard.ConfirmAsync(MainWindow.Current, title, body, confirm, "Cancel", danger: true)) return;

            var running = Host.GetStatus(_pack.Id).Status == ServerStatus.Running;
            if (running)
            {
                var command = kind switch
                {
                    ServerAccessList.Ops => ServerAccessCommands.Deop(name),
                    ServerAccessList.Whitelist => ServerAccessCommands.WhitelistRemove(name),
                    ServerAccessList.BannedPlayers => ServerAccessCommands.Pardon(name),
                    _ => ServerAccessCommands.PardonIp(name)
                };
                var sent = await Host.SendCommandAsync(_pack.Id, command);
                SetStatus(sent ? $"Sent '{command}' to the running server." : "The server did not take that command - it may have just exited.");
            }
            else
            {
                var dir = _runDir;
                await Task.Run(() =>
                {
                    switch (kind)
                    {
                        case ServerAccessList.Ops: ServerAccessListService.RemoveOp(dir, name); break;
                        case ServerAccessList.Whitelist: ServerAccessListService.RemoveFromWhitelist(dir, name); break;
                        case ServerAccessList.BannedPlayers: ServerAccessListService.PardonPlayer(dir, name); break;
                        default: ServerAccessListService.PardonIp(dir, name); break;
                    }
                });
                SetStatus($"Took {name} out of the {NameOf(kind)} on disk.");
            }

            await LoadAccessListAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("That could not be removed. The full error is in the launcher log.");
        }
    }

    private async Task OnWhitelistToggledAsync()
    {
        try
        {
            if (_filling || !_canManage) return;
            var on = _whitelistOn.IsChecked == true;

            if (Host.GetStatus(_pack.Id).Status == ServerStatus.Running)
            {
                var command = on ? ServerAccessCommands.WhitelistOn() : ServerAccessCommands.WhitelistOff();
                await Host.SendCommandAsync(_pack.Id, command);
                SetStatus($"Sent '{command}' to the running server, and wrote white-list={on.ToString().ToLowerInvariant()} so it survives a restart.");
            }
            else
            {
                SetStatus($"white-list={on.ToString().ToLowerInvariant()} written to server.properties.");
            }

            var dir = _runDir;
            await Task.Run(() =>
            {
                var file = ServerPropertiesService.Read(dir);
                file.Properties.WhiteList = on;
                if (file.Properties.IsDirty) ServerPropertiesService.Save(file);
            });

            // The Server Settings form is now out of date; re-read it unless it has unsaved edits.
            _props.ReloadIfClean();
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The whitelist switch could not be written. The full error is in the launcher log.");
        }
    }

    // ── mirror preview ───────────────────────────────────────────────────────

    private async Task RefreshMirrorAsync(CancellationToken ct)
    {
        // Never a placeholder zero: a dash until a real count arrives.
        foreach (var slot in new[] { _mLinked, _mCopied, _mRemoved, _mSkipped }) slot.Text = "-";
        _mirrorSub.Text = "Working out what a start would link, copy and leave behind...";
        _clientOnlyHeading.Text = "";
        _clientOnlyList.ItemsSource = null;
        _clientOnlyList.IsVisible = false;
        _recheck.IsEnabled = false;

        try
        {
            var clientOnly = await ClientOnlyJarsAsync(ct);
            var preview = await Task.Run(() => App.State.Launcher.PreviewServerMirror(_pack, clientOnly, ct), ct);
            if (ct.IsCancellationRequested) return;

            var s = preview.Stats;
            _mLinked.Text = s.Linked.ToString("N0");
            _mCopied.Text = s.Copied.ToString("N0");
            _mRemoved.Text = s.Removed.ToString("N0");
            _mSkipped.Text = s.Skipped.ToString("N0");

            _mirrorSub.Text = s.NothingToDo
                ? "The server folder is already in step with this instance."
                : "This is what Install or Start would do to server-run right now. Jars are hard-linked, so they cost no disk.";

            _clientOnlyList.ItemsSource = preview.ClientOnlyJars;
            _clientOnlyList.IsVisible = preview.ClientOnlyJars.Count > 0;
            _clientOnlyHeading.Text = preview.ClientOnlyJars.Count == 0
                ? "No mod is marked 'Client only' in Modpack Management, so every enabled jar goes to the server."
                : $"{preview.ClientOnlyJars.Count:N0} mod(s) marked 'Client only' in Modpack Management stay off the server - "
                + "this is the answer to 'why is my minimap missing on the server'.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            _mirrorSub.Text = "What would go to the server could not be worked out. The full error is in the launcher log.";
        }
        finally { _recheck.IsEnabled = true; }
    }

    private async Task<IReadOnlyCollection<string>?> ClientOnlyJarsAsync(CancellationToken ct)
    {
        if (_clientOnlyRead) return _clientOnlyJars;
        try
        {
            var mods = await App.State.ModInventory.LoadAsync(_pack.Id, _pack.IsShared, ct);
            _clientOnlyJars = mods.Where(m => m.Side == ModSide.Client).Select(m => m.FileName).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Side flags unreadable: fall back to mirroring every enabled mod, and let the page say so.
            AppLog.LogError("server-host-ui", ex);
            _clientOnlyJars = null;
        }
        _clientOnlyRead = true;
        return _clientOnlyJars;
    }

    // ── network hints ────────────────────────────────────────────────────────

    private async void OnCopyAddress()
    {
        try
        {
            var port = Host.GetStatus(_pack.Id).Port;
            if (port <= 0) port = _port;
            var address = $"{_lanAddress ?? "localhost"}:{port}";
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(address);
                SetStatus($"Copied {address}.");
            }
        }
        catch (Exception ex)
        {
            AppLog.LogError("server-host-ui", ex);
            SetStatus("The clipboard is held by another program, so nothing was copied.");
        }
    }

    /// <summary>This machine's address on the local network, or null when it has none. Reads the
    /// adapters; nothing is sent.</summary>
    private static string? LocalIPv4()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork
                                     && !IPAddress.IsLoopback(a)
                                     && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                ?.ToString();
        }
        catch (Exception ex) { AppLog.LogError("server-host-ui", ex); return null; }
    }

    /// <summary>Asks the server who is on it. A loopback ping, so it works offline and notices a server
    /// that has stopped answering.</summary>
    private async Task PingAsync(int port)
    {
        try
        {
            var result = await MinecraftServerPing.PingAsync("127.0.0.1", port, TimeSpan.FromSeconds(2), CancellationToken.None);
            _players = result.Online ? (result.PlayersOnline, result.PlayersMax) : null;
            PaintStatusDetail(Host.GetStatus(_pack.Id));
        }
        catch (Exception ex)
        {
            AppLog.Log("server", "Could not ping the local server: " + ex.Message);
            _players = null;
        }
    }
}
