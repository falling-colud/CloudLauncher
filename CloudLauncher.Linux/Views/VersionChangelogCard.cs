using System.Collections;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// One version's changelog, opened from the right-click menu of a list of a mod's versions (the Windows
/// launcher's VersionChangelogCard). Previous / Next (or the arrow keys) step through that list in its
/// on-screen order.
/// </summary>
/// <remarks>Store versions load their notes on demand through <see cref="ModVersionCatalog.GetChangelogAsync"/>
/// (Modrinth writes Markdown, CurseForge HTML; both are shown as plain text), cached for the session.
/// Versions hosted on the launcher's server bring their notes with them and skip the catalog, which would
/// treat their id as a Modrinth one.</remarks>
public sealed class VersionChangelogCard : UserControl
{
    // The page-state wording, so loading, empty, error and offline read the way they do on every other
    // page. Shared with VersionChangelogPane.
    internal const string Loading = "Fetching the changelog...";
    internal const string EmptyTitle = "This version has no changelog";
    internal const string ErrorTitle = "Could not load the changelog";
    internal const string OfflineTitle = "You are offline";

    private readonly string _name;
    private readonly IReadOnlyList<ModVersion> _versions;
    private readonly ModSummary? _mod;
    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _meta = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _footer = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previous = new() { Content = "\uE76B" };
    private readonly Button _next = new() { Content = "\uE76C" };
    private readonly ModChangelogView _view = new();
    private int _index;
    private int _generation;
    private CancellationTokenSource? _loadCts;

    /// <param name="name">The mod (or pack) the versions belong to, for the title.</param>
    /// <param name="versions">The list the card was opened from, in its on-screen order.</param>
    /// <param name="index">Which of <paramref name="versions"/> to open on.</param>
    /// <param name="mod">The store project, when the caller has it. Optional: the catalog reads a
    /// CurseForge version's two ids from the version itself and only falls back to this.</param>
    public VersionChangelogCard(string name, IReadOnlyList<ModVersion> versions, int index, ModSummary? mod = null)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (versions.Count == 0) throw new ArgumentException("There is no version to show.", nameof(versions));
        _name = string.IsNullOrWhiteSpace(name) ? "Changelog" : name.Trim();
        _versions = versions;
        _index = Math.Clamp(index, 0, versions.Count - 1);
        _mod = mod;
        Width = 720;
        Height = 600;
        Focusable = true;
        Build();
        _view.RetryRequested += () => _ = LoadAsync();
        AttachedToVisualTree += (_, _) => Focus();
        // Started now rather than on attach, so the request is already on the wire while the card opens.
        _ = LoadAsync();
    }

    /// <summary>Opens the card over the launcher window and waits for it to close. A second card stacks
    /// over any card already open, which is how the version picker shows a changelog without closing
    /// itself.</summary>
    public static async Task ShowAsync(string name, IReadOnlyList<ModVersion> versions, int index, ModSummary? mod = null)
    {
        var card = new VersionChangelogCard(name, versions, index, mod);
        try { await MainWindow.Current.ShowCardAsync(card, card._tcs.Task, () => card._tcs.TrySetResult(false)); }
        finally { card.Release(); }
    }

    private void Build()
    {
        _title.Classes.Add("h2");
        _meta.Classes.Add("muted");
        _previous.Classes.Add("icon");
        _next.Classes.Add("icon");
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        var steppers = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 0, 0, 0), Children = { _previous, _next }
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(steppers, Dock.Right);
        head.Children.Add(steppers);
        head.Children.Add(new StackPanel { Children = { _title, _meta } });

        _footer.Classes.Add("caption");
        var close = new Button { Content = "Close", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Classes.Add("primary");
        close.Click += (_, _) => _tcs.TrySetResult(true);
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(_footer);
        footer.Children.Add(new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { close } });

        var well = new Border { Child = _view, Padding = new Thickness(2) };
        well.Classes.Add("well");
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(footer);
        root.Children.Add(well);
        var frame = new Border { Child = root };
        frame.Classes.Add("dialog");
        Content = frame;
    }

    /// <summary>Stops the fetch once the card is gone.</summary>
    private void Release()
    {
        _generation++;
        _loadCts?.Cancel();
    }

    // ── helpers shared with the pane and the lists ───────────────────────────

    /// <summary>The versions a list is showing, in the order it shows them, and where the clicked row sits.</summary>
    /// <param name="rows">The list's items, in their on-screen order.</param>
    /// <param name="versionOf">The row's version, or null for a row that has none.</param>
    public static (IReadOnlyList<ModVersion> Versions, int Index) FromList<TRow>(
        IEnumerable rows, TRow clicked, Func<TRow, ModVersion?> versionOf) where TRow : class
    {
        var list = new List<ModVersion>();
        var index = 0;
        foreach (var row in rows.OfType<TRow>())
        {
            if (versionOf(row) is not { } version) continue;
            if (ReferenceEquals(row, clicked)) index = list.Count;
            list.Add(version);
        }
        if (list.Count == 0 && versionOf(clicked) is { } only) list.Add(only);
        return (list, index);
    }

    /// <summary>One version's notes, and whether they are Markdown. The catalog is never asked about a
    /// hosted version: it would send the id to Modrinth, which throws. The Modrinth path throws on a
    /// failed call and the CurseForge path returns null, so the caller has to handle both.</summary>
    internal static async Task<(string? Text, bool IsMarkdown)> FetchAsync(ModSummary? mod, ModVersion version, CancellationToken ct)
    {
        if (version.Source == ModSource.External) return (version.Changelog, false);

        // The catalog only needs the mod as a CurseForge fallback (it reads "modId:fileId" from the
        // version id first), so a stand-in is enough when the caller has no ModSummary.
        var summary = mod is not null && mod.Source == version.Source ? mod : StandIn(version);
        return await App.State.ModVersions.GetChangelogAsync(summary, version, ct);
    }

    private static ModSummary StandIn(ModVersion version)
    {
        var modId = version.Source == ModSource.CurseForge && version.Id.Split(':', 2) is [var id, _] ? id : "";
        return new ModSummary(modId, "", "", null, null, 0, null, version.Source, Array.Empty<string>());
    }

    /// <summary>True when there is nothing to read. CurseForge stores an untouched editor as empty markup,
    /// such as an empty paragraph or a lone non-breaking space.</summary>
    internal static bool IsBlank(string? text, bool isMarkdown) =>
        string.IsNullOrWhiteSpace(text) || ModText.Plain(text, isMarkdown).Length == 0;

    internal static string EmptyBodyFor(ModSource source) => source switch
    {
        ModSource.CurseForge => "CurseForge has no notes for this file.",
        ModSource.External => "Nothing was written for it when it was uploaded.",
        _ => "Its author did not write any notes for it."
    };

    /// <summary>A sentence a person can act on. The exception itself goes to the launcher log.</summary>
    internal static string PlainReason(Exception ex) => ex switch
    {
        SessionExpiredException => "You have been signed out. Sign in again, then retry.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "The store no longer has this version.",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable }
            => "The store is busy right now. Wait a moment, then retry.",
        _ => "The store answered with an error."
    };

    /// <summary>Why nothing answered, or null when something did. An <see cref="HttpRequestException"/>
    /// with a status code (404, 429, 500) is the store answering, not a dead connection.</summary>
    internal static string? OfflineReason(Exception ex, CancellationToken ct) => ex switch
    {
        OfflineException offline => offline.Reason ?? App.State.Api.OfflineReason ?? "the connection failed",
        HttpRequestException { StatusCode: not null } => null,
        _ => Connectivity.DescribeTransportFailure(ex, ct)
    };

    internal static string OfflineBody(string why) =>
        $"The store cannot be reached ({why}). Try again once the connection is back.";

    // ── loading ──────────────────────────────────────────────────────────────

    /// <summary>Points the card at the current version and fetches its notes. Stepping quickly can start a
    /// fetch before the last one finishes: the previous one is cancelled, and the generation check drops
    /// its answer if it arrives anyway.</summary>
    private async Task LoadAsync()
    {
        var generation = ++_generation;
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        var version = _versions[_index];

        ShowHeader(version);
        _view.Loading(Loading);

        try
        {
            var (text, isMarkdown) = await FetchAsync(_mod, version, ct);
            if (generation != _generation) return;
            _view.ShowNotes(version, text, isMarkdown);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Superseded by a step, or the card closed.
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            AppLog.LogError(nameof(VersionChangelogCard), ex);
            _view.ShowFailure(ex, ct);
        }
    }

    private void ShowHeader(ModVersion version)
    {
        var title = TitleFor(_name, version.VersionNumber);
        _title.Text = title;
        ToolTip.SetTip(_title, title);
        _meta.Text = MetaFor(version);

        var count = _versions.Count;
        _previous.IsVisible = _next.IsVisible = count > 1;
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index < count - 1;
        ToolTip.SetTip(_previous, _index > 0
            ? $"Previous in the list: {_versions[_index - 1].VersionNumber} (Left arrow)"
            : "This is the first version in the list");
        ToolTip.SetTip(_next, _index < count - 1
            ? $"Next in the list: {_versions[_index + 1].VersionNumber} (Right arrow)"
            : "This is the last version in the list");
        _footer.Text = count > 1
            ? $"{_index + 1} of {count} · < > to step through · Esc to close"
            : "Esc to close";
    }

    /// <summary>"Sodium 0.6.3", but not "Sodium Sodium 0.6.3 for NeoForge": CurseForge names a version
    /// after its file, which usually starts with the mod's own name already.</summary>
    internal static string TitleFor(string name, string? versionNumber)
    {
        var number = versionNumber?.Trim() ?? "";
        if (number.Length == 0) return name;
        return number.Contains(name, StringComparison.OrdinalIgnoreCase) ? number : $"{name} {number}";
    }

    /// <summary>Channel, date, Minecraft versions, loaders and where the notes come from. CurseForge puts
    /// loaders, sides and Java versions in the same "game versions" array as Minecraft versions, so both
    /// lines are filtered here.</summary>
    internal static string MetaFor(ModVersion version)
    {
        var parts = new List<string> { ModUpdateChannel.Label(version.ReleaseChannel) };
        if (version.DatePublished != default)
            parts.Add("published " + TimeFormat.Date(version.DatePublished));

        var minecraft = version.GameVersions
            .Where(v => v.Length > 0 && char.IsDigit(v[0]))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (minecraft.Count > 0) parts.Add("MC " + JoinCapped(minecraft, 5));

        var loaders = version.Loaders
            .Where(IsLoaderName)
            .Select(LoaderLabel)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (loaders.Count > 0) parts.Add(JoinCapped(loaders, 4));

        parts.Add(version.Source switch
        {
            ModSource.CurseForge => "CurseForge",
            ModSource.External => "CloudLauncher",
            _ => "Modrinth"
        });
        return string.Join(" · ", parts);
    }

    private static bool IsLoaderName(string value) =>
        value.Length > 0
        && !char.IsDigit(value[0])
        && !value.StartsWith("Java", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("Client", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("Server", StringComparison.OrdinalIgnoreCase)
        // Modrinth's "loader" for a resource pack or data pack is the game itself.
        && !value.Equals("minecraft", StringComparison.OrdinalIgnoreCase);

    private static string LoaderLabel(string value) => value.ToLowerInvariant() switch
    {
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        _ => char.ToUpperInvariant(value[0]) + value[1..]
    };

    private static string JoinCapped(IReadOnlyList<string> values, int max) =>
        values.Count <= max
            ? string.Join(", ", values)
            : string.Join(", ", values.Take(max)) + $" and {values.Count - max} more";

    // ── stepping ─────────────────────────────────────────────────────────────

    private void Step(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _versions.Count) return;
        _index = next;
        _ = LoadAsync();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Left or Key.Right)
        {
            Step(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}

/// <summary>The body of the changelog card and pane: the notes as plain text, or the loading, empty,
/// error and offline panel in their place.</summary>
internal sealed class ModChangelogView : UserControl
{
    private readonly ModStatePanel _panel = new();
    private readonly SelectableTextBlock _text = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(14) };
    private readonly ScrollViewer _scroll;

    public event Action? RetryRequested;

    public ModChangelogView()
    {
        _scroll = new ScrollViewer
        {
            Content = _text,
            IsVisible = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        _panel.RetryRequested += () => RetryRequested?.Invoke();
        Content = new Grid { Children = { _scroll, _panel } };
    }

    public void Loading(string line)
    {
        _scroll.IsVisible = false;
        _panel.Loading(line);
    }

    public void Empty(string title, string body)
    {
        _scroll.IsVisible = false;
        _panel.Empty(title, body);
    }

    /// <summary>The notes of <paramref name="version"/>, or the empty or offline panel when there are none.</summary>
    public void ShowNotes(ModVersion version, string? text, bool isMarkdown)
    {
        if (VersionChangelogCard.IsBlank(text, isMarkdown))
        {
            // CurseForge returns no text on failure, so being offline is the only failure that can be told
            // apart from an empty changelog here.
            if (version.Source == ModSource.CurseForge && App.State.IsOffline)
            {
                ShowOffline(App.State.Api.OfflineReason ?? "the connection failed");
                return;
            }
            Empty(VersionChangelogCard.EmptyTitle, VersionChangelogCard.EmptyBodyFor(version.Source));
            return;
        }
        _text.Text = ModText.Plain(text, isMarkdown);
        _panel.Hide();
        _scroll.IsVisible = true;
        _scroll.Offset = default;
    }

    public void ShowOffline(string why)
    {
        _scroll.IsVisible = false;
        _panel.Offline(VersionChangelogCard.OfflineTitle, VersionChangelogCard.OfflineBody(why));
    }

    public void ShowFailure(Exception ex, CancellationToken ct)
    {
        _scroll.IsVisible = false;
        if (VersionChangelogCard.OfflineReason(ex, ct) is { } why) ShowOffline(why);
        else _panel.Error(VersionChangelogCard.ErrorTitle, VersionChangelogCard.PlainReason(ex));
    }
}
