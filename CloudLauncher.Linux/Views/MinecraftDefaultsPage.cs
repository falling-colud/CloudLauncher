using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// The Minecraft options stamped into every new instance's <c>options.txt</c> (the Windows launcher's
/// MCDefaultsPanel): video, audio and the thirteen common keybindings, with Reset and "Apply to an
/// instance".
/// </summary>
/// <remarks>Saves on every change, like the Settings page, so nothing is lost on navigating away.
/// Opened from Settings with <c>MainWindow.Current.Navigate</c>; Back returns.</remarks>
public sealed class MinecraftDefaultsPage : UserControl, IShellPage
{
    private bool _suppress;

    private readonly Slider _fov = Slide(30, 110, 70, snap: true);
    private readonly Slider _render = Slide(2, 32, 12, snap: true);
    private readonly Slider _sim = Slide(5, 32, 10, snap: true);
    private readonly Slider _brightness = Slide(0, 100, 50, snap: true);
    private readonly ComboBox _guiScale = new() { Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _fullscreen = new() { Content = "Fullscreen" };
    private readonly CheckBox _vsync = new() { Content = "Enable VSync" };
    private readonly CheckBox _bobbing = new() { Content = "View bobbing" };
    private readonly CheckBox _autoJump = new() { Content = "Auto-jump" };
    private readonly Slider _master = Slide(0, 100, 100, snap: false);
    private readonly Slider _music = Slide(0, 100, 100, snap: false);
    private readonly Slider _fx = Slide(0, 100, 100, snap: false);
    private readonly TextBlock _fovValue = Value(80), _renderValue = Value(80), _simValue = Value(80), _brightValue = Value(80);
    private readonly TextBlock _masterValue = Value(80), _musicValue = Value(80), _fxValue = Value(80);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
    private readonly List<KeyRow> _keys = new();

    private KeyRow _forward = null!, _back = null!, _left = null!, _right = null!, _jump = null!, _sneak = null!,
        _sprint = null!, _inventory = null!, _chat = null!, _drop = null!, _attack = null!, _use = null!, _perspective = null!;

    public MinecraftDefaultsPage()
    {
        Content = Build();
        SettingsLook.UseSlateDisabledLook(this);
    }

    public ShellNav Nav => ShellNav.Settings;

    public void OnShown() => LoadFromSettings();

    // ── layout ───────────────────────────────────────────────────────────────

    private static Slider Slide(double min, double max, double value, bool snap) => new()
    {
        Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = snap,
        VerticalAlignment = VerticalAlignment.Center, Margin = new(12, -6, 12, -6)
    };

    private static TextBlock Value(double minWidth)
    {
        var t = new TextBlock
        {
            MinWidth = minWidth, TextAlignment = TextAlignment.Right, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("AccentTextBrush"));
        return t;
    }

    private static TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, Width = 160, VerticalAlignment = VerticalAlignment.Center };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("TextSecondaryBrush"));
        return t;
    }

    private static Grid SliderRow(string label, Slider slider, TextBlock value)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,Auto"), Margin = new(0, 0, 0, 14) };
        row.Children.Add(Label(label));
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        return row;
    }

    private static Border Card(string heading, string? note, params Control[] body)
    {
        var h = new TextBlock { Text = heading, Margin = new(0, 0, 0, note is null ? 16 : 4) };
        h.Classes.Add("h3");
        var stack = new StackPanel();
        stack.Children.Add(h);
        if (note is not null)
        {
            var n = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 16) };
            n.Classes.Add("muted");
            stack.Children.Add(n);
        }
        foreach (var c in body) stack.Children.Add(c);
        var card = new Border { Child = stack, Padding = new(22, 18), Margin = new(0, 0, 0, 16) };
        card.Classes.Add("card");
        return card;
    }

    private Control Build()
    {
        var back = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top, Margin = new(-8, 0, 8, 0) };
        back.Classes.Add("icon");
        ToolTip.SetTip(back, "Back");
        back.Click += (_, _) => MainWindow.Current.GoBack();

        var title = new TextBlock { Text = "Minecraft Defaults" };
        title.Classes.Add("h1");
        var intro = new TextBlock
        {
            Text = "These settings are stamped into the options.txt of new instances you create, and save as you change them. You can also apply them to an existing instance at any time.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 18)
        };
        intro.Classes.Add("muted");
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        head.Children.Add(back);
        var headText = new StackPanel { Children = { title, intro } };
        Grid.SetColumn(headText, 1);
        head.Children.Add(headText);

        foreach (var s in new[] { "Auto", "1×", "2×", "3×", "4×" }) _guiScale.Items.Add(new ComboBoxItem { Content = s });
        _guiScale.SelectedIndex = 0;
        var guiRow = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*"), Margin = new(0, 0, 0, 14) };
        guiRow.Children.Add(Label("GUI scale"));
        Grid.SetColumn(_guiScale, 1);
        guiRow.Children.Add(_guiScale);
        foreach (var c in new[] { _fullscreen, _vsync, _bobbing, _autoJump }) c.Margin = new(0, 0, 0, 8);
        _fullscreen.Margin = new(0, 4, 0, 8);
        _autoJump.Margin = new(0, 0, 0, 0);

        var video = Card("Video", null,
            SliderRow("Field of view", _fov, _fovValue),
            SliderRow("Render distance", _render, _renderValue),
            SliderRow("Simulation distance", _sim, _simValue),
            SliderRow("Brightness", _brightness, _brightValue),
            guiRow, _fullscreen, _vsync, _bobbing, _autoJump);

        var lastAudio = SliderRow("Sound effects", _fx, _fxValue);
        lastAudio.Margin = new(0);
        var audio = Card("Audio", null,
            SliderRow("Master volume", _master, _masterValue),
            SliderRow("Music", _music, _musicValue),
            lastAudio);

        _forward = AddKey("Forward"); _back = AddKey("Back"); _left = AddKey("Strafe left"); _right = AddKey("Strafe right");
        _jump = AddKey("Jump"); _sneak = AddKey("Sneak"); _perspective = AddKey("Toggle perspective");
        _sprint = AddKey("Sprint"); _inventory = AddKey("Inventory"); _chat = AddKey("Chat"); _drop = AddKey("Drop item");
        _attack = AddKey("Attack"); _use = AddKey("Use / place");
        var leftCol = new StackPanel { Spacing = 10, Children = { _forward, _back, _left, _right, _jump, _sneak, _perspective } };
        var rightCol = new StackPanel { Spacing = 10, Children = { _sprint, _inventory, _chat, _drop, _attack, _use } };
        var cols = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,*") };
        cols.Children.Add(leftCol);
        Grid.SetColumn(rightCol, 2);
        cols.Children.Add(rightCol);
        var controls = Card("Controls", "Click a binding then press a key. The launcher saves Minecraft-format identifiers.", cols);

        var reset = new Button { Content = "Reset to Minecraft Defaults", Margin = new(0, 0, 8, 0) };
        ToolTip.SetTip(reset, "Puts every option on this page back to vanilla Minecraft's own defaults");
        reset.Click += async (_, _) => await OnResetAsync();
        var apply = new Button { Content = "Apply to an Instance..." };
        apply.Classes.Add("primary");
        ToolTip.SetTip(apply, "Merges these defaults into an existing instance's options.txt");
        apply.Click += async (_, _) => await OnApplyToPackAsync();
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new(0, 4, 0, 0) };
        actions.Children.Add(reset);
        Grid.SetColumn(apply, 2);
        actions.Children.Add(apply);
        _status.Classes.Add("caption");

        // Saving on every change; nothing fires while the page fills the controls.
        foreach (var s in new[] { _fov, _render, _sim, _brightness, _master, _music, _fx })
            s.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) OnChanged(labels: true); };
        foreach (var c in new[] { _fullscreen, _vsync, _bobbing, _autoJump })
            c.IsCheckedChanged += (_, _) => OnChanged(labels: false);
        _guiScale.SelectionChanged += (_, _) => OnChanged(labels: false);
        foreach (var k in _keys) k.Changed += () => OnChanged(labels: false);

        var column = new StackPanel { Children = { head, video, audio, controls, actions, _status } };
        var grid = new Grid { Margin = new(28, 24, 28, 36), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.ColumnDefinitions[0].MaxWidth = 820;
        grid.Children.Add(column);
        return new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = grid };
    }

    private KeyRow AddKey(string label)
    {
        var row = new KeyRow(label);
        _keys.Add(row);
        return row;
    }

    // ── state ────────────────────────────────────────────────────────────────

    private void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            var d = App.State.Settings.McDefaults;
            _fov.Value = d.Fov;
            _render.Value = d.RenderDistance;
            _sim.Value = d.SimulationDistance;
            _brightness.Value = d.Brightness * 100;
            _guiScale.SelectedIndex = Math.Clamp(d.GuiScale, 0, 4);
            _fullscreen.IsChecked = d.Fullscreen;
            _vsync.IsChecked = d.VSync;
            _bobbing.IsChecked = d.ViewBobbing;
            _autoJump.IsChecked = d.AutoJump;
            _master.Value = d.MasterVolume * 100;
            _music.Value = d.MusicVolume * 100;
            _fx.Value = d.SoundFxVolume * 100;

            _forward.Bound = d.KeyForward;
            _back.Bound = d.KeyBack;
            _left.Bound = d.KeyLeft;
            _right.Bound = d.KeyRight;
            _jump.Bound = d.KeyJump;
            _sneak.Bound = d.KeySneak;
            _sprint.Bound = d.KeySprint;
            _inventory.Bound = d.KeyInventory;
            _chat.Bound = d.KeyChat;
            _drop.Bound = d.KeyDrop;
            _attack.Bound = d.KeyAttack;
            _use.Bound = d.KeyUse;
            _perspective.Bound = d.KeyTogglePerspective;
        }
        finally { _suppress = false; }
        UpdateLabels();
    }

    private void OnChanged(bool labels)
    {
        if (_suppress) return;
        if (labels) UpdateLabels();
        SaveNow();
    }

    private void UpdateLabels()
    {
        _fovValue.Text = $"{(int)_fov.Value}°";
        _renderValue.Text = $"{(int)_render.Value} chunks";
        _simValue.Text = $"{(int)_sim.Value} chunks";
        _brightValue.Text = $"{(int)_brightness.Value}%";
        _masterValue.Text = $"{(int)_master.Value}%";
        _musicValue.Text = $"{(int)_music.Value}%";
        _fxValue.Text = $"{(int)_fx.Value}%";
    }

    /// <summary>Writes every control's current value into the stored defaults.</summary>
    private void SaveNow()
    {
        var d = App.State.Settings.McDefaults;
        d.Fov = (int)_fov.Value;
        d.RenderDistance = (int)_render.Value;
        d.SimulationDistance = (int)_sim.Value;
        d.Brightness = _brightness.Value / 100.0;
        d.GuiScale = Math.Max(0, _guiScale.SelectedIndex);
        d.Fullscreen = _fullscreen.IsChecked == true;
        d.VSync = _vsync.IsChecked == true;
        d.ViewBobbing = _bobbing.IsChecked == true;
        d.AutoJump = _autoJump.IsChecked == true;
        d.MasterVolume = _master.Value / 100.0;
        d.MusicVolume = _music.Value / 100.0;
        d.SoundFxVolume = _fx.Value / 100.0;

        d.KeyForward = _forward.Bound;
        d.KeyBack = _back.Bound;
        d.KeyLeft = _left.Bound;
        d.KeyRight = _right.Bound;
        d.KeyJump = _jump.Bound;
        d.KeySneak = _sneak.Bound;
        d.KeySprint = _sprint.Bound;
        d.KeyInventory = _inventory.Bound;
        d.KeyChat = _chat.Bound;
        d.KeyDrop = _drop.Bound;
        d.KeyAttack = _attack.Bound;
        d.KeyUse = _use.Bound;
        d.KeyTogglePerspective = _perspective.Bound;

        App.State.Settings.Save();
        _status.Text = "Saved.";
    }

    private async Task OnResetAsync()
    {
        try
        {
            if (!await MainWindow.Current.ConfirmAsync("Reset Defaults",
                    "Put every option on this page back to vanilla Minecraft's defaults?\n\n"
                    + "Instances you already created keep their own options.txt - only new ones are affected.",
                    "Reset", "Cancel", danger: true))
                return;

            App.State.Settings.McDefaults = new McDefaults();
            App.State.Settings.Save();
            LoadFromSettings();
            _status.Text = "Reset to vanilla defaults.";
        }
        catch (Exception ex) { _status.Text = "Could not reset: " + ex.Message; }
    }

    private async Task OnApplyToPackAsync()
    {
        try
        {
            var packs = await App.State.Api.ListPacksAsync();
            var id = await ServerPickInstanceCard.ShowAsync(MainWindow.Current, packs, "Apply defaults to...",
                "Pick an instance - the options.txt inside its game folder will be merged with the launcher defaults.", "Apply");
            if (id is not { } packId) return;

            // The page saves as it is edited, so the stored defaults are already current.
            var pack = packs.First(p => p.Id == packId);
            App.State.Packs.EnsurePackFolder(pack.Id, pack.Name, pack.IsShared);
            var gameDir = App.State.Packs.GameDir(pack.Id);
            OptionsTxtService.MergeIntoExisting(gameDir, App.State.Settings.McDefaults);
            _status.Text = $"Applied defaults to {pack.Name}.";
        }
        catch (Exception ex) { _status.Text = "Failed: " + ex.Message; }
    }

    // ── a keybinding row ─────────────────────────────────────────────────────

    /// <summary>A label and a clickable key button (the Windows KeybindRow). Click, then press a key or
    /// a mouse button; Escape or leaving the button cancels.</summary>
    private sealed class KeyRow : Grid
    {
        private readonly Button _button = new() { MinHeight = 32, Padding = new(12, 6), HorizontalContentAlignment = HorizontalAlignment.Center };
        private readonly TextBlock _display = new() { FontFamily = new FontFamily("Consolas, DejaVu Sans Mono, Liberation Mono, monospace"), FontSize = 12, Text = "-" };
        private string _bound = "key.keyboard.unknown";
        private bool _capturing;

        public event Action? Changed;

        public KeyRow(string label)
        {
            ColumnDefinitions = new ColumnDefinitions("120,Auto");
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("TextSecondaryBrush"));
            Children.Add(text);
            _button.Content = _display;
            ToolTip.SetTip(_button, "Click then press a key to rebind");
            Grid.SetColumn(_button, 1);
            Children.Add(_button);

            _button.Click += (_, _) => { if (!_capturing) Begin(); };
            _button.AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _button.AddHandler(PointerPressedEvent, OnPointer, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _button.LostFocus += (_, _) => { if (_capturing) End(); };
        }

        public string Bound
        {
            get => _bound;
            set
            {
                var changed = _bound != value;
                _bound = value;
                _display.Text = PrettyName(value);
                if (changed) Changed?.Invoke();
            }
        }

        private void Begin()
        {
            _capturing = true;
            _display.Text = "Press a key...";
            _button.Focus();
        }

        private void End()
        {
            _capturing = false;
            _display.Text = PrettyName(_bound);
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (!_capturing) return;
            if (e.Key == Key.Escape) { End(); e.Handled = true; return; }
            if (ToMinecraft(e.Key) is { } mc)
            {
                _capturing = false;
                Bound = mc;
                _display.Text = PrettyName(_bound);
                e.Handled = true;
            }
        }

        private void OnPointer(object? sender, PointerPressedEventArgs e)
        {
            // The first click on the button starts the capture; the next mouse press is the binding.
            if (!_capturing) return;
            var props = e.GetCurrentPoint(_button).Properties;
            var mc = props.IsLeftButtonPressed ? "key.mouse.left"
                : props.IsRightButtonPressed ? "key.mouse.right"
                : props.IsMiddleButtonPressed ? "key.mouse.middle"
                : props.IsXButton1Pressed ? "key.mouse.4"
                : props.IsXButton2Pressed ? "key.mouse.5"
                : null;
            if (mc is null) return;
            _capturing = false;
            Bound = mc;
            _display.Text = PrettyName(_bound);
            e.Handled = true;
        }
    }

    /// <summary>The Minecraft identifier for a key, or null for one it has no binding for.</summary>
    internal static string? ToMinecraft(Key k)
    {
        if (k >= Key.A && k <= Key.Z) return "key.keyboard." + k.ToString().ToLowerInvariant();
        if (k >= Key.D0 && k <= Key.D9) return "key.keyboard." + k.ToString()[1..];
        if (k >= Key.NumPad0 && k <= Key.NumPad9) return "key.keyboard.keypad." + k.ToString()[6..];
        if (k >= Key.F1 && k <= Key.F12) return "key.keyboard." + k.ToString().ToLowerInvariant();

        return k switch
        {
            Key.Space => "key.keyboard.space",
            Key.Enter => "key.keyboard.enter",
            Key.Tab => "key.keyboard.tab",
            Key.Back => "key.keyboard.backspace",
            Key.LeftShift => "key.keyboard.left.shift",
            Key.RightShift => "key.keyboard.right.shift",
            Key.LeftCtrl => "key.keyboard.left.control",
            Key.RightCtrl => "key.keyboard.right.control",
            Key.LeftAlt => "key.keyboard.left.alt",
            Key.RightAlt => "key.keyboard.right.alt",
            Key.CapsLock => "key.keyboard.caps.lock",
            Key.OemPeriod => "key.keyboard.period",
            Key.OemComma => "key.keyboard.comma",
            Key.OemMinus => "key.keyboard.minus",
            Key.OemPlus => "key.keyboard.equal",
            Key.OemSemicolon => "key.keyboard.semicolon",
            Key.OemQuotes => "key.keyboard.apostrophe",
            Key.OemQuestion => "key.keyboard.slash",
            Key.OemPipe => "key.keyboard.backslash",
            Key.OemOpenBrackets => "key.keyboard.left.bracket",
            Key.OemCloseBrackets => "key.keyboard.right.bracket",
            Key.OemTilde => "key.keyboard.grave.accent",
            Key.Up => "key.keyboard.up",
            Key.Down => "key.keyboard.down",
            Key.Left => "key.keyboard.left",
            Key.Right => "key.keyboard.right",
            Key.Home => "key.keyboard.home",
            Key.End => "key.keyboard.end",
            Key.PageUp => "key.keyboard.page.up",
            Key.PageDown => "key.keyboard.page.down",
            Key.Insert => "key.keyboard.insert",
            Key.Delete => "key.keyboard.delete",
            _ => null
        };
    }

    /// <summary>A binding as a person reads it (the Windows LauncherKeybinds.PrettyName).</summary>
    internal static string PrettyName(string mcKey)
    {
        if (string.IsNullOrEmpty(mcKey)) return "-";
        if (mcKey.StartsWith("key.keyboard.", StringComparison.Ordinal))
        {
            var part = mcKey["key.keyboard.".Length..];
            return part switch
            {
                "left.shift" => "Left Shift",
                "right.shift" => "Right Shift",
                "left.control" => "Left Ctrl",
                "right.control" => "Right Ctrl",
                "left.alt" => "Left Alt",
                "right.alt" => "Right Alt",
                "space" => "Space",
                "enter" => "Enter",
                "tab" => "Tab",
                "escape" => "Esc",
                "backspace" => "Backspace",
                "caps.lock" => "Caps Lock",
                "page.up" => "Page Up",
                "page.down" => "Page Down",
                "grave.accent" => "`",
                "left.bracket" => "[",
                "right.bracket" => "]",
                "keypad.0" => "Numpad 0",
                "keypad.1" => "Numpad 1",
                "keypad.2" => "Numpad 2",
                "keypad.3" => "Numpad 3",
                "keypad.4" => "Numpad 4",
                "keypad.5" => "Numpad 5",
                "keypad.6" => "Numpad 6",
                "keypad.7" => "Numpad 7",
                "keypad.8" => "Numpad 8",
                "keypad.9" => "Numpad 9",
                _ => part.Length == 1 || (part.Length <= 3 && part[0] == 'f' && part[1..].All(char.IsDigit))
                    ? part.ToUpperInvariant()
                    : part
            };
        }

        if (mcKey.StartsWith("key.mouse.", StringComparison.Ordinal))
        {
            return mcKey switch
            {
                "key.mouse.left" => "Mouse Left",
                "key.mouse.right" => "Mouse Right",
                "key.mouse.middle" => "Mouse Middle",
                "key.mouse.4" => "Mouse 4",
                "key.mouse.5" => "Mouse 5",
                _ => mcKey
            };
        }

        return mcKey;
    }
}
