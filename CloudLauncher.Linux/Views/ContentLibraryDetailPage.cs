using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// One resource pack's or shader pack's own page: a hero card, an Overview tab with the display name and
/// the file, and an Instances tab where each instance is ticked or not. Port of the Windows launcher's
/// ResourcePackDetailView / LocalResourcePackDetailView / ShaderPackDetailView for the launcher's own
/// copy of a pack (the list's row opens it); a pack that only sits inside one instance gets the same page
/// without the tick list.
/// </summary>
public sealed class ContentLibraryDetailPage : UserControl, IShellPage
{
    private readonly LibraryKind _kind;
    private readonly string _logName;
    private LibraryItem? _item;
    private readonly string _displayName;
    private readonly string? _instanceKey;
    private readonly string? _instancePath;
    private readonly string? _instancePackName;
    private List<PackSummary> _packs = new();
    private Dictionary<Guid, LibraryTargetState>? _placement;
    private bool _suppress;

    private readonly TextBlock _nameLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _nameBox = new();
    private readonly TextBlock _meta = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _path = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _provenance = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _scopeNote = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _instanceNote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _checks = new() { Spacing = 8 };
    private readonly Border _checksWrap = new() { Padding = new(10), IsVisible = false };
    private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(28, 8, 28, 16) };
    private readonly Image _icon = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _initial = new() { HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The launcher's copy: the page with the tick list.</summary>
    public ContentLibraryDetailPage(LibraryKind kind, LibraryItem item)
        : this(kind, item.DisplayName, item, null, null, null) { }

    /// <summary>A pack that only sits inside one instance.</summary>
    public ContentLibraryDetailPage(LibraryKind kind, string displayName, string instanceKey, string path,
                                    string instancePackName)
        : this(kind, displayName, null, instanceKey, path, instancePackName) { }

    private ContentLibraryDetailPage(LibraryKind kind, string displayName, LibraryItem? item, string? instanceKey,
                                     string? path, string? instancePackName)
    {
        _kind = kind;
        _logName = kind == LibraryKind.ShaderPack ? "ShaderPackDetail" : "ResourcePackDetail";
        _displayName = displayName;
        _item = item;
        _instanceKey = instanceKey;
        _instancePath = path;
        _instancePackName = instancePackName;
        Build();
        _ = LoadAsync();
    }

    public ShellNav Nav => _kind == LibraryKind.ShaderPack ? ShellNav.Shaders : ShellNav.ResourcePacks;

    private string Noun => _kind == LibraryKind.ShaderPack ? "shader pack" : "resource pack";
    private string ListName => _kind == LibraryKind.ShaderPack ? "Shaders" : "Resource packs";

    private void Build()
    {
        var back = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top, Margin = new(-8, 0, 8, 0) };
        back.Classes.Add("icon");
        back.Click += (_, _) => MainWindow.Current.GoBack();
        ToolTip.SetTip(back, "Back");

        _nameLabel.Classes.Add("h2");
        _nameLabel.Text = _displayName;
        _initial.Classes.Add("h3");
        var initial = _displayName.Trim();
        _initial.Text = initial.Length == 0 ? "?" : initial[..1].ToUpperInvariant();
        Res(_initial, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var tile = new Border
        {
            Width = 44, Height = 44, Margin = new(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new Grid { Children = { _initial, _icon } }
        };
        tile.Classes.Add("tile");

        var sourcePill = new Border { Child = new TextBlock { Text = _item is not null ? "SHARED COPY" : (_instancePackName ?? "").ToUpperInvariant() },
            HorizontalAlignment = HorizontalAlignment.Right };
        sourcePill.Classes.Add("pill");

        var top = new DockPanel();
        DockPanel.SetDock(sourcePill, Dock.Right);
        DockPanel.SetDock(tile, Dock.Left);
        top.Children.Add(sourcePill);
        top.Children.Add(tile);
        top.Children.Add(_nameLabel);

        _meta.Classes.Add("muted");
        var open = new Button { Content = "Show in Folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 12, 0, 0) };
        open.Click += OnReveal;
        var heroBody = new StackPanel { Spacing = 8, Children = { top, _meta, _pills, open } };
        var hero = new Border { Margin = new(28, 22, 28, 14), Child = new DockPanel { Children = { back, heroBody } } };
        hero.Classes.Add("card");
        DockPanel.SetDock(back, Dock.Left);

        // Overview: the display name, then the file.
        var save = new Button { Content = "Save" };
        save.Click += OnSaveName;
        var nameRow = new DockPanel { Children = { save, _nameBox } };
        DockPanel.SetDock(save, Dock.Right);
        _nameBox.Margin = new(0, 0, 8, 0);
        _nameBox.Text = _displayName;
        var nameCard = Card("Display Name", nameRow);

        _path.Classes.Add("muted");
        _provenance.Classes.Add("caption");
        _scopeNote.Classes.Add("caption");
        var reveal = new Button { Content = "Show in Folder", HorizontalAlignment = HorizontalAlignment.Left };
        reveal.Click += OnReveal;
        var fileCard = Card("Local File", new StackPanel { Spacing = 10, Children = { _path, _provenance, _scopeNote, reveal } });
        var overview = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 12, Margin = new(0, 14, 0, 14), Children = { nameCard, fileCard } }
        };

        // Instances: one tick per instance.
        _instanceNote.Classes.Add("muted");
        _checksWrap.Classes.Add("well");
        _checksWrap.Child = _checks;
        var instances = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new(0, 14, 0, 14),
                Children = { Card("Where This Goes", new StackPanel { Spacing = 10, Children = { _instanceNote, _checksWrap } }) }
            }
        };

        var tabs = new TabControl
        {
            Margin = new(28, 0, 28, 0),
            Items =
            {
                new TabItem { Header = "Overview", Content = overview },
                new TabItem { Header = "Instances", Content = instances }
            }
        };
        _status.Classes.Add("caption");

        var root = new Grid { RowDefinitions = new("Auto,*,Auto") };
        root.Children.Add(hero);
        Grid.SetRow(tabs, 1);
        Grid.SetRow(_status, 2);
        root.Children.Add(tabs);
        root.Children.Add(_status);
        Content = root;
    }

    private static Border Card(string title, Control body)
    {
        var heading = new TextBlock { Text = title, Margin = new(0, 0, 0, 8) };
        heading.Classes.Add("h3");
        var card = new Border { Child = new StackPanel { Children = { heading, body } } };
        card.Classes.Add("card");
        return card;
    }

    private async Task LoadAsync()
    {
        try
        {
            try { _packs = await App.State.Api.ListPacksQuickAsync(default); }
            catch (Exception ex) { AppLog.LogError(_logName, ex); }

            // The library may have changed since the list scanned it: read the item again.
            if (_item is not null)
            {
                _item = await Task.Run(() => App.State.Library.Scan(_kind)
                    .FirstOrDefault(i => string.Equals(i.Key, _item.Key, StringComparison.OrdinalIgnoreCase)));
                if (_item is null)
                {
                    _status.Text = $"The launcher no longer has that {Noun}.";
                    _instanceNote.Text = "The launcher no longer has a copy of this pack, so there is "
                                       + "nothing to hand out and nothing to tick here.";
                    _checksWrap.IsVisible = false;
                    return;
                }
                try
                {
                    var states = await App.State.Library.InspectAsync(_item, _packs);
                    _placement = states.ToDictionary(s => s.PackId);
                }
                catch (Exception ex) { _placement = null; AppLog.LogError(_logName, ex); }
            }
            await FillAsync();
        }
        catch (Exception ex) { _status.Text = $"That {Noun} could not be read."; AppLog.LogError(_logName, ex); }
    }

    private async Task FillAsync()
    {
        _suppress = true;
        try
        {
            var path = _item?.Path ?? _instancePath ?? "";
            var name = _item?.DisplayName ?? _displayName;
            _nameLabel.Text = name;
            _path.Text = path;

            // The pack's own art and description, for resource packs.
            string? description = null;
            int? format = null;
            if (_kind == LibraryKind.ResourcePack && path.Length > 0)
            {
                var meta = await Task.Run(() => ResourcePackService.ReadMeta(path, Directory.Exists(path)));
                _icon.Source = meta.Icon;
                description = meta.Description;
                format = meta.PackFormat;
            }

            var size = _item?.SizeLabel ?? "";
            var when = _item is not null ? TimeFormat.DateTime(_item.LastModified) : "";
            _meta.Text = _item is not null
                ? $"Modified {when} · {size}" + (description is { Length: > 0 } d ? $"\n{d.ReplaceLineEndings(" ")}" : "")
                : (description is { Length: > 0 } d2 ? d2.ReplaceLineEndings(" ") : "");
            _meta.IsVisible = _meta.Text.Length > 0;

            _pills.Children.Clear();
            if (_item is not null)
            {
                var holding = _placement?.Values.Count(s => s.Applied);
                if (holding is not null)
                    _pills.Children.Add(Pill(holding switch
                    {
                        0 => "IN NO INSTANCE YET",
                        1 => "IN 1 INSTANCE",
                        _ => $"IN {holding} INSTANCES"
                    }, HoldingSentence()));
                if (_item.IsFolder) _pills.Children.Add(Pill(_kind == LibraryKind.ShaderPack ? "SHADER FOLDER" : "PACK FOLDER", ""));
            }
            if (format is int f) _pills.Children.Add(Pill($"pack_format {f}", ResourcePackFormats.Describe(f)));
            _pills.IsVisible = _pills.Children.Count > 0;

            if (_item is { } item)
            {
                _provenance.Text = !item.HasProvenance
                    ? ""
                    : (item.Source == ModSource.CurseForge ? "CurseForge" : "Modrinth")
                      + (item.VersionNumber is { Length: > 0 } v ? $"  ·  {v}" : "");
                _provenance.IsVisible = _provenance.Text.Length > 0;
                _scopeNote.Text = "This is the shared copy: one file, linked into each instance that gets it. "
                                + "\"Show in Folder\" opens it here. " + HoldingSentence();
                _scopeNote.IsVisible = true;
                await FillInstancesAsync(item);
            }
            else
            {
                _checksWrap.IsVisible = false;
                _instanceNote.Text = $"This pack is only inside {_instancePackName ?? "one instance"}, so there is "
                    + $"nothing to hand out yet. Switch it on on the {ListName} page and the launcher takes its "
                    + "own copy. Then this list decides which instances get it.";
            }
        }
        finally { _suppress = false; }
    }

    private static Border Pill(string text, string tip)
    {
        var pill = new Border { Child = new TextBlock { Text = text } };
        pill.Classes.Add("pill");
        if (tip.Length > 0) ToolTip.SetTip(pill, tip);
        return pill;
    }

    private string HoldingSentence() => _placement?.Values.Count(s => s.Applied) switch
    {
        null => "The launcher could not read your instances just now, so it cannot say which of them "
                + "hold a copy.",
        0 => "No instance has taken a copy yet. Every instance ticked below takes one the next time it starts.",
        1 => "One instance holds a copy; the rest that are ticked below take one the next time they start.",
        var n when n == _packs.Count => $"All {n} of your instances hold a copy.",
        var n => $"{n} of your {_packs.Count} instances hold a copy; the rest that are ticked below take one "
                 + "the next time they start."
    };

    private async Task FillInstancesAsync(LibraryItem item)
    {
        _checks.Children.Clear();
        _checksWrap.IsVisible = true;
        var on = item.AutoApply;
        _instanceNote.Text = _kind == LibraryKind.ShaderPack
            ? on
                ? "Every instance is ticked to begin with. Untick one and the launcher leaves it alone: "
                  + "anything already there stays where it is. An instance loads one shader pack, so this "
                  + "one being on means the others are off. A ticked instance that has no copy yet takes "
                  + "one the next time it starts, so \"will get it\" and \"has it\" are two different "
                  + "answers and each line below says which it is."
                : "Every instance is ticked to begin with. This pack is switched off on the Shaders page, "
                  + "so nothing is placed anywhere yet. These ticks are what will happen when you switch "
                  + "it on."
            : on
                ? "Every instance is ticked to begin with. Untick one and the launcher leaves it alone: "
                  + "anything already there stays where it is. A ticked instance that has no copy yet "
                  + "takes one the next time it starts."
                : "Every instance is ticked to begin with. This pack is switched off on the Resource packs "
                  + "page, so nothing is placed anywhere yet. These ticks are what will happen when you "
                  + "switch it on.";

        var rows = await Task.Run(() => _packs
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(pack =>
            {
                InstanceContentOverrides? overrides = null;
                try { overrides = App.State.ContentDefaults.OverridesFor(pack.Id); }
                catch (Exception ex) { AppLog.LogError(_logName, ex); }
                return (Pack: pack, Ticked: ContentLibraryPlacement.IsTicked(item, pack, overrides),
                        Line: Describe(item, pack, overrides));
            }).ToList());

        foreach (var (pack, ticked, line) in rows)
        {
            var version = pack.IsEmpty ? "EMPTY"
                : pack.Loader == LoaderKind.None ? $"MC {pack.MinecraftVersion}"
                : $"MC {pack.MinecraftVersion} · {pack.Loader}";
            var box = new CheckBox { Content = pack.Name, IsChecked = ticked, Tag = pack.Id };
            ToolTip.SetTip(box, line);
            box.IsCheckedChanged += OnTickChanged;
            var versionPill = Pill(version, "");
            var head = new DockPanel { Children = { versionPill, box } };
            DockPanel.SetDock(versionPill, Dock.Right);
            var sentence = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new(28, 2, 0, 0) };
            sentence.Classes.Add("caption");
            Res(sentence, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            _checks.Children.Add(new StackPanel { Children = { head, sentence } });
        }
    }

    private string Describe(LibraryItem item, PackSummary pack, InstanceContentOverrides? overrides)
    {
        if (overrides?.OptOutOfAllDefaults == true)
            return $"{pack.Name} takes nothing the launcher hands out, whatever is ticked here.";

        var loader = ShaderLoader.Iris;
        if (_kind == LibraryKind.ShaderPack)
        {
            try { loader = App.State.Shaders.DetectLoader(pack.Id, pack.Name); }
            catch { loader = ShaderLoader.Iris; }
            if (loader == ShaderLoader.None)
                return "Nothing here can load a shader pack. Install Iris (Fabric/NeoForge) or Oculus "
                     + "(Forge) and this starts working.";
        }

        var goesIn = ContentLibraryPlacement.GoesInto(item, pack, overrides, loader, out var why);
        return why + PlacementClause(pack, goesIn);
    }

    private string PlacementClause(PackSummary instance, bool goesIn)
    {
        if (_placement is null || !_placement.TryGetValue(instance.Id, out var state)) return "";
        if (state.HasOwnCopy)
            return $" {instance.Name} has its own file of that name, which wins at launch, so the "
                 + "shared copy sits there unused.";
        if (state.Applied)
            return goesIn
                ? $" {instance.Name} has a copy already."
                : $" {instance.Name} has a copy already, and it stays there.";
        return goesIn ? $" {instance.Name} takes its copy the next time it starts." : "";
    }

    /// <summary>A box was ticked or unticked: the whole list is written back, then read again.</summary>
    private void OnTickChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_suppress || _item is null) return;
        try
        {
            var ticked = _checks.Children.OfType<StackPanel>()
                .Select(p => ((p.Children[0] as DockPanel)?.Children.OfType<CheckBox>().FirstOrDefault()))
                .Where(c => c is { IsChecked: true, Tag: Guid })
                .Select(c => (Guid)c!.Tag!)
                .ToHashSet();
            ContentLibraryPlacement.SetTicked(_item, _packs, ticked);
            _status.Text = ticked.Count == _packs.Count
                ? $"Every instance gets this {Noun}."
                : $"{ticked.Count} of {_packs.Count} instance(s) get this {Noun}. The rest are left "
                  + "alone; anything already in them stays.";
            _ = LoadAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError(_logName, ex);
            _status.Text = "That could not be saved.";
        }
    }

    private void OnSaveName(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var name = (_nameBox.Text ?? "").Trim();
        if (name.Length == 0) { _status.Text = "Name cannot be empty."; return; }
        try
        {
            if (_item is not null) App.State.Library.Rename(_item.Key, name);
            else if (_instanceKey is not null)
            {
                if (_kind == LibraryKind.ShaderPack) App.State.Shaders.Rename(_instanceKey, name);
                else App.State.ResourcePacks.Rename(_instanceKey, name);
            }
            _nameLabel.Text = name;
            _status.Text = "Name saved.";
        }
        catch (Exception ex)
        {
            AppLog.LogError(_logName, ex);
            _status.Text = "That name could not be saved.";
        }
    }

    private void OnReveal(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var path = _item?.Path ?? _instancePath;
        if (path is not { Length: > 0 }) { _status.Text = "There is no file to show."; return; }
        if (!File.Exists(path) && !Directory.Exists(path)) { _status.Text = "That file is no longer on disk."; return; }
        if (!SafeLaunch.RevealFile(path)) _status.Text = "The folder could not be opened.";
    }
}
