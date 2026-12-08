using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// The pieces the Resource packs and Shader packs pages share. They are the Windows launcher's
// ContentListView types (ContentRow, ContentRowState, ContentListHost, ContentPlacement, ContentMenu)
// without WPF, under names of their own so nothing clashes with other pages of the Linux launcher.

/// <summary>Which of the two kinds of row this is: a library item, or one instance's own file.</summary>
public enum ContentLibraryRowClass { Library, InstanceOwned }

/// <summary>What a row draws at its right edge for the page's on/off question.</summary>
public enum ContentLibraryControl
{
    /// <summary>Nothing.</summary>
    None,
    /// <summary>An on/off switch: independent bits (resource packs).</summary>
    Toggle,
    /// <summary>A selection circle: rows compete for one slot (shader packs).</summary>
    Choice
}

/// <summary>Everything one row shows. Built by the page, replaced as a whole on a rescan.</summary>
public sealed record ContentLibraryRowState
{
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public LibraryItem? Item { get; init; }
    public ContentLibraryRowClass RowClass =>
        Item is not null ? ContentLibraryRowClass.Library : ContentLibraryRowClass.InstanceOwned;
    public Guid? PackId { get; init; }
    public string? Path { get; init; }
    public string MetaLine { get; init; } = "";
    public string RulesLine { get; init; } = "";
    public string CoverageLine { get; init; } = "";
    public string CoverageTip { get; init; } = "";
    public string Tooltip { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool HasOwnCopy { get; init; }
    public string OwnCopyTip { get; init; } = "";
    public string FolderLabel { get; init; } = "";
    public string FolderTip { get; init; } = "";
    public bool IsLocalOnly { get; init; }
    public string LocalTip { get; init; } = "";
    public bool OffHere { get; init; }
    public string OffHereTip { get; init; } = "";
    public bool NeedsLoader { get; init; }
    public string LoaderLabel { get; init; } = "";
    public string LoaderTip { get; init; } = "";
    public string AlwaysOnLabel { get; init; } = "";
    public string AlwaysOnTip { get; init; } = "";
    public string FormatLabel { get; init; } = "";
    public string FormatTip { get; init; } = "";
    public bool ToggleOn { get; init; }
    public string ToggleTip { get; init; } = "";
    public bool CanToggle { get; init; } = true;
    public bool CanOpen { get; init; } = true;
    public IImage? Icon { get; init; }
}

/// <summary>One row of the list. The state arrives whole through <see cref="CopyFrom"/>, so a rescan
/// updates the row on screen without replacing it.</summary>
public sealed class ContentLibraryRow
{
    private ContentLibraryRowState _state;
    private IImage? _icon;

    public ContentLibraryRow(ContentLibraryRowState state)
    {
        _state = state;
        _icon = state.Icon;
    }

    public ContentLibraryRowState State => _state;
    public string Key => _state.Key;
    public LibraryItem? Item => _state.Item;
    public Guid? PackId => _state.PackId;
    public string? Path => _state.Path;
    public ContentLibraryRowClass RowClass => _state.RowClass;
    public string DisplayName => _state.DisplayName;
    public string MetaLine => _state.MetaLine;
    public string Tooltip => _state.Tooltip;
    public bool IsDefault => _state.IsDefault;
    public bool ToggleOn => _state.ToggleOn;
    public bool CanOpen => _state.CanOpen;
    public IImage? Icon => _icon;

    /// <summary>The first letter, for the tile under the icon.</summary>
    public string Initial
    {
        get
        {
            var name = (_state.DisplayName ?? "").Trim();
            return name.Length == 0 ? "?" : char.ToUpperInvariant(name[0]).ToString();
        }
    }

    /// <summary>Raised on the UI thread when the state or the icon changed.</summary>
    public event Action? Changed;

    public void CopyFrom(ContentLibraryRow fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        _state = fresh._state;
        if (fresh._icon is not null) _icon = fresh._icon;
        Changed?.Invoke();
    }

    public void SetIcon(IImage? icon)
    {
        if (ReferenceEquals(_icon, icon)) return;
        _icon = icon;
        Changed?.Invoke();
    }
}

/// <summary>What the list asks of its page. Every callback is optional.</summary>
public sealed class ContentLibraryHost
{
    public Action<ContentLibraryRow>? Open { get; init; }
    public Func<ContentLibraryRow, bool, Task>? Toggled { get; init; }
    public ContentLibraryControl RowControl { get; init; } = ContentLibraryControl.None;
    public Func<ContentLibraryRow, bool, MenuFlyout?>? Menu { get; init; }
}

/// <summary>The one answer to "will this item be put into that instance?" (the Windows
/// ContentPlacement). Same calls and precedence, so counts agree with the engine.</summary>
public static class ContentLibraryPlacement
{
    public static bool GoesInto(LibraryItem item, PackSummary instance, InstanceContentOverrides? overrides,
                                ShaderLoader loader = ShaderLoader.Iris) =>
        GoesInto(item, instance, overrides, loader, out _);

    /// <summary>True when the launcher will place the item in the instance; <paramref name="why"/> is a
    /// sentence for the UI, filled in either way.</summary>
    public static bool GoesInto(LibraryItem item, PackSummary instance, InstanceContentOverrides? overrides,
                                ShaderLoader loader, out string why)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(instance);

        if (overrides is not null)
        {
            if (overrides.IsForced(item.Key))
            {
                why = $"Always in {instance.Name}: you said so on this item's page.";
                return true;
            }
            if (overrides.IsExcluded(item.Key))
            {
                why = $"Never in {instance.Name}: you said so on this item's page.";
                return false;
            }
            if (overrides.OptOutOfAllDefaults)
            {
                why = $"{instance.Name} takes none of your defaults.";
                return false;
            }
        }

        var policy = item.Defaults;
        if (policy is null || !policy.Enabled)
        {
            why = "Switched off, so nothing places it anywhere.";
            return false;
        }

        return ContentCompatibility.Matches(policy, instance, item, loader, out why,
                                            ContentFolderRules.EffectiveFor(item));
    }

    /// <summary>Whether the item's own page should draw this instance's box ticked. Ignores whether the
    /// item is switched on, so switching it off doesn't clear the ticks.</summary>
    public static bool IsTicked(LibraryItem item, PackSummary instance, InstanceContentOverrides? overrides)
    {
        if (overrides is not null)
        {
            if (overrides.IsForced(item.Key)) return true;
            if (overrides.IsExcluded(item.Key)) return false;
        }
        var policy = item.Defaults;
        if (policy is null) return true;
        if (policy.ExcludePackIds.Contains(instance.Id)) return false;
        if (policy.IncludePackIds.Count > 0) return policy.IncludePackIds.Contains(instance.Id);
        return true;
    }

    /// <summary>Writes the page's per-instance list back as one whole answer: afterwards there is only
    /// an exclude list of the unticked instances (so new instances are covered), and this item's
    /// per-instance overrides are back to Follow.</summary>
    public static void SetTicked(LibraryItem item, IReadOnlyList<PackSummary> instances,
                                 IReadOnlyCollection<Guid> ticked)
    {
        var policy = App.State.Library.GetDefaults(item.Key);
        policy.IncludePackIds.Clear();
        policy.ExcludePackIds.Clear();
        foreach (var instance in instances)
            if (!ticked.Contains(instance.Id)) policy.ExcludePackIds.Add(instance.Id);
        App.State.Library.SetDefaults(item.Key, policy);

        foreach (var instance in instances)
        {
            try
            {
                var overrides = App.State.ContentDefaults.OverridesFor(instance.Id);
                if (overrides.ChoiceFor(item.Key) != ContentDefaultChoice.Follow)
                    App.State.ContentDefaults.SetChoice(instance.Id, item.Key, ContentDefaultChoice.Follow);
            }
            catch (Exception ex) { AppLog.LogError("content-library.set-ticked", ex); }
        }
    }

    public static int Reach(LibraryItem item, IReadOnlyList<PackSummary> instances,
                            IReadOnlyDictionary<Guid, InstanceContentOverrides> overrides,
                            Func<PackSummary, ShaderLoader>? loaderOf = null) =>
        instances.Count(p => GoesInto(item, p, overrides.GetValueOrDefault(p.Id),
                                      loaderOf?.Invoke(p) ?? ShaderLoader.Iris));
}

/// <summary>A folder chip in the strip.</summary>
public sealed class ContentLibraryChip
{
    public ContentLibraryChip(string id, string label, string icon, int count, bool isActive, string tip)
    {
        Id = id;
        Label = label;
        Icon = icon;
        Tip = tip;
        Count = count;
        IsActive = isActive;
    }

    /// <summary>The folder name, "" for All, or ":new" for the trailing New Folder chip.</summary>
    public string Id { get; }
    public string Label { get; }
    public string Icon { get; }
    public string Tip { get; }
    public int Count { get; }
    public bool IsActive { get; }
    public bool IsUserFolder => Id.Length > 0 && !Id.StartsWith(':');
}

/// <summary>One entry in the instance scope box.</summary>
public sealed record ContentLibraryScope(Guid? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Small helpers every part of the library pages uses.</summary>
public static class ContentLibraryUi
{
    /// <summary>Binds a property to a theme resource, so a theme change repaints it.</summary>
    public static void Res(Control control, AvaloniaProperty property, string key) =>
        control.Bind(property, control.GetResourceObservable(key));

    /// <summary>A pixel-icon glyph cell for a menu.</summary>
    public static TextBlock Glyph(int code)
    {
        var glyph = new TextBlock
        {
            Text = code <= 0 ? "" : char.ConvertFromUtf32(code),
            FontSize = 13,
            Width = 16,
            TextAlignment = TextAlignment.Center
        };
        glyph.Classes.Add("icon");
        Res(glyph, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return glyph;
    }

    /// <summary>An ordinary command. <paramref name="note"/> is a short reason shown after the
    /// label, so a greyed-out item explains itself.</summary>
    public static MenuItem Item(string header, Action onClick, int icon = 0, string? note = null,
                                bool enabled = true, bool danger = false)
    {
        var mi = new MenuItem { Header = note is null ? header : $"{header}  ({note})", IsEnabled = enabled };
        if (icon > 0) mi.Icon = Glyph(icon);
        if (danger) Res(mi, TemplatedControl.ForegroundProperty, "DangerBrush");
        mi.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { AppLog.LogError("content-library.menu", ex); }
        };
        return mi;
    }

    /// <summary>A submenu's parent.</summary>
    public static MenuItem Parent(string header, int icon = 0)
    {
        var mi = new MenuItem { Header = header };
        if (icon > 0) mi.Icon = Glyph(icon);
        return mi;
    }

    /// <summary>A checkable item that stays open, so several can be flipped in a row.</summary>
    public static MenuItem Toggle(string header, bool active, Func<bool> toggle, int icon = 0)
    {
        var mi = new MenuItem
        {
            Header = header,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = active,
            StaysOpenOnClick = true
        };
        if (icon > 0) mi.Icon = Glyph(icon);
        mi.Click += (_, _) =>
        {
            // The toggle type flips the box itself; the callback says what the state really is.
            try { mi.IsChecked = toggle(); }
            catch (Exception ex) { AppLog.LogError("content-library.menu", ex); }
        };
        return mi;
    }

    /// <summary>The inert two-line header that names what the menu is about.</summary>
    public static MenuItem Header(string title, string subtitle)
    {
        var name = new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            MaxWidth = 250,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Res(name, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var panel = new StackPanel { Margin = new Thickness(2), Children = { name } };
        if (subtitle.Length > 0)
        {
            var under = new TextBlock { Text = subtitle, FontSize = 11, MaxWidth = 250, TextWrapping = TextWrapping.Wrap };
            Res(under, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            panel.Children.Add(under);
        }
        return new MenuItem { Header = panel, IsHitTestVisible = false, Focusable = false };
    }

    /// <summary>A menu already carrying its header and a separator.</summary>
    public static MenuFlyout NewMenu(string title, string subtitle)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(Header(title, subtitle));
        menu.Items.Add(new Separator());
        return menu;
    }

    /// <summary>Opens a second menu where the first one stood, once the first has gone away.</summary>
    public static void ShowInstead(MenuFlyout closing, Control anchor, Func<MenuFlyout> build)
    {
        closing.Hide();
        Dispatcher.UIThread.Post(() => build().ShowAt(anchor), DispatcherPriority.Background);
    }

    /// <summary>The same sync the Windows ListDiff does: makes <paramref name="target"/> hold the rows
    /// of <paramref name="desired"/> in order with only add, remove and move, so the rows on screen
    /// (and the scroll position) survive.</summary>
    public static void Sync(ObservableCollection<ContentLibraryRow> target, IReadOnlyList<ContentLibraryRow> desired,
                            bool copyOver)
    {
        var wanted = new HashSet<string>(desired.Select(r => r.Key), StringComparer.Ordinal);
        for (var i = target.Count - 1; i >= 0; i--)
            if (!wanted.Contains(target[i].Key)) target.RemoveAt(i);

        var have = new Dictionary<string, ContentLibraryRow>(StringComparer.Ordinal);
        foreach (var row in target) have[row.Key] = row;

        for (var i = 0; i < desired.Count; i++)
        {
            var want = desired[i];
            if (i < target.Count && target[i].Key == want.Key)
            {
                if (copyOver && !ReferenceEquals(target[i], want)) target[i].CopyFrom(want);
                continue;
            }
            if (have.TryGetValue(want.Key, out var existing))
            {
                var at = target.IndexOf(existing);
                target.Move(at, i);
                if (copyOver && !ReferenceEquals(existing, want)) existing.CopyFrom(want);
            }
            else
            {
                target.Insert(i, want);
                have[want.Key] = want;
            }
        }
    }

    /// <summary>A card asking for one line of text. Null when cancelled.</summary>
    public static async Task<string?> PromptAsync(string title, string label, string initial = "")
    {
        var done = new TaskCompletionSource<string?>();
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 12, 0, 0), MinWidth = 300 };
        var ok = new Button { Content = "OK", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("primary");
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => done.TrySetResult(box.Text);
        cancel.Click += (_, _) => done.TrySetResult(null);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { done.TrySetResult(box.Text); e.Handled = true; }
        };
        var card = MessageCard.Build(title, label, cancel, ok);
        ((StackPanel)card.Child!).Children.Insert(2, box);
        Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    /// <summary>A card asking which instance. Null when cancelled.</summary>
    public static async Task<PackSummary?> PickInstanceAsync(string title, string label,
                                                           IReadOnlyList<PackSummary> choices, string yes)
    {
        var done = new TaskCompletionSource<PackSummary?>();
        var list = new ComboBox
        {
            ItemsSource = choices.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 12, 0, 0),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PackSummary>(
                (p, _) => new TextBlock { Text = p?.Name ?? "" })
        };
        var ok = new Button { Content = yes, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("primary");
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => done.TrySetResult(list.SelectedItem as PackSummary);
        cancel.Click += (_, _) => done.TrySetResult(null);
        var card = MessageCard.Build(title, label, cancel, ok);
        ((StackPanel)card.Child!).Children.Insert(2, list);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }
}
