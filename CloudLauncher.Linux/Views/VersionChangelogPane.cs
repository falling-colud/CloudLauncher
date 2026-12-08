using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The selected version's changelog, shown under a list of a mod's versions (the Windows launcher's
/// VersionChangelogPane). Fetches and renders the notes the way <see cref="VersionChangelogCard"/> does
/// (the right-click "View Changelog" item), with the same wording for loading, empty, error and offline.
/// </summary>
/// <remarks>Easy on the stores' rate limits: only the selected version is ever fetched, and only once the
/// selection has stayed put for <see cref="SettleDelay"/>, so holding an arrow key down the list costs one
/// request rather than one per row. Answers are kept for the life of the pane, so going back to a version
/// is instant, with the catalog's session cache behind that. An answer that arrives after the selection
/// has moved on is dropped.</remarks>
public sealed class VersionChangelogPane : UserControl
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>More than a picker ever shows in one sitting; past it the cache starts over rather than
    /// growing for the life of a long-open mod page.</summary>
    private const int CacheLimit = 64;

    private readonly ModChangelogView _view = new();
    private readonly TextBlock _header = new() { Text = "Changelog", Margin = new Thickness(2, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Dictionary<string, (string? Text, bool IsMarkdown)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _settle = new() { Interval = SettleDelay };
    private ModVersion? _version;
    private ModSummary? _mod;
    private int _generation;
    private CancellationTokenSource? _loadCts;

    public VersionChangelogPane()
    {
        _header.Classes.Add("caption");
        var well = new Border { Child = _view, Padding = new Thickness(2) };
        well.Classes.Add("well");
        var root = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        root.Children.Add(_header);
        root.Children.Add(well);
        Content = root;

        _view.RetryRequested += () =>
        {
            if (_version is not { } version) return;
            _view.Loading(VersionChangelogCard.Loading);
            _ = LoadAsync(version, _mod, ++_generation);
        };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            if (_version is { } version) _ = LoadAsync(version, _mod, _generation);
        };
        DetachedFromVisualTree += (_, _) => Release();
        ShowNothingSelected();
    }

    /// <summary>Shows <paramref name="version"/>'s changelog, or the "pick a version" note for null. Call it
    /// from the list's selection change.</summary>
    /// <param name="mod">The store project, when the caller has it. Optional, as for the card.</param>
    public void Show(ModVersion? version, ModSummary? mod = null)
    {
        _settle.Stop();
        _loadCts?.Cancel();
        var generation = ++_generation;
        _version = version;
        _mod = mod;
        if (version is null)
        {
            ShowNothingSelected();
            return;
        }

        _header.Text = $"Changelog for {version.VersionNumber}";
        if (_cache.TryGetValue(Key(version), out var known))
        {
            _view.ShowNotes(version, known.Text, known.IsMarkdown);
            return;
        }

        // Loading straight away, so the last version's notes never sit under this one's name.
        _view.Loading(VersionChangelogCard.Loading);
        // A version hosted on the launcher's server brings its notes with it: nothing to wait for.
        if (version.Source == ModSource.External || !string.IsNullOrWhiteSpace(version.Changelog))
            _ = LoadAsync(version, mod, generation);
        else
            _settle.Start();
    }

    /// <summary>Stops any fetch. Called when the pane leaves the screen.</summary>
    public void Release()
    {
        _generation++;
        _settle.Stop();
        _loadCts?.Cancel();
    }

    private async Task LoadAsync(ModVersion version, ModSummary? mod, int generation)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        try
        {
            var notes = await VersionChangelogCard.FetchAsync(mod, version, cts.Token);
            // Neither a failure nor an empty CurseForge answer is remembered: a retry or a second look
            // should ask again.
            if (notes.Text is not null || version.Source != ModSource.CurseForge) Remember(version, notes);
            if (generation != _generation) return;
            _view.ShowNotes(version, notes.Text, notes.IsMarkdown);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // The selection moved on, or the pane was released.
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            AppLog.LogError(nameof(VersionChangelogPane), ex);
            _view.ShowFailure(ex, cts.Token);
        }
    }

    private void ShowNothingSelected()
    {
        _header.Text = "Changelog";
        _view.Empty("No version selected", "Pick a version to read its changelog.");
    }

    private void Remember(ModVersion version, (string? Text, bool IsMarkdown) notes)
    {
        if (_cache.Count >= CacheLimit) _cache.Clear();
        _cache[Key(version)] = notes;
    }

    private static string Key(ModVersion version) => $"{version.Source}:{version.Id}";
}
