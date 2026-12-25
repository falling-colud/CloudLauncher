// Ported from CloudLauncher/Views/ModExplorerWindow.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using Button = Avalonia.Controls.Button;
using ComboBoxItem = Avalonia.Controls.ComboBoxItem;
using FrameworkElement = Avalonia.Controls.Control;
using Key = Avalonia.Input.Key;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using SelectionChangedEventArgs = Avalonia.Controls.SelectionChangedEventArgs;
using Separator = Avalonia.Controls.Separator;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

public partial class ModExplorerWindow : Window
{
    private readonly PackDetail _pack;
    private List<ModSummary> _results = new();
    private List<ModVersion> _allVersions = new();
    private ModSummary? _currentMod;
    private CancellationTokenSource _cts = new();
    private bool _isInitializing = true;

    public ModExplorerWindow(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        this.Title = $"Mod Explorer - {pack.Name}";
        PackContextLabel.Text = $"Adding mods to {pack.Name} · {PackVersionLabel()}";
        ModTabs.TabChanged += OnModTabsChanged;

        _isInitializing = false;
        this.Loaded += (_, _) => OnSearch(this, new RoutedEventArgs());
    }

    // The Overview tab hosts a WebView2, whose HWND draws over WPF (airspace), so hide it off-tab.
    private void OnModTabsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != ModTabs) return;
        var onOverview = ModTabs.SelectedIndex == 0;
        OverviewHost.Visibility = onOverview ? Visibility.Visible : Visibility.Collapsed;
        OverviewBrowser.Visibility = onOverview ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowOverview(string? content, bool isMarkdown = false) => OverviewBrowser.Show(content, isMarkdown);

    // ── search ────────────────────────────────────────────────────────────────

    private void OnSearchKeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnSearch(s, new RoutedEventArgs());
        else if (e.Key == Key.Escape && SearchBox.WpfText.Length > 0)
        {
            // Same as the X: empty the box and bring the default list back.
            e.Handled = true;
            SearchBox.Clear();
            OnSearch(s, new RoutedEventArgs());
        }
    }

    /// <summary>The X in the search box emptied it; list the default results again.</summary>
    private void OnSearchCleared(object? sender, EventArgs e) => OnSearch(this, new RoutedEventArgs());
    private void OnFilterChanged(object s, SelectionChangedEventArgs e)
    {
        if (_isInitializing || !this.IsLoaded) return;
        OnSearch(s, new RoutedEventArgs());
    }

    private async void OnSearch(object sender, RoutedEventArgs e)
    {
        _cts.Cancel(); _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var query = SearchBox.WpfText.Trim();
        var mc = PackMinecraftVersion();
        var loaderTag = PackLoaderTag();
        var source = (SourceBox.SelectedItem as ComboBoxItem)?.Content as string ?? "Modrinth";

        SearchStatus.Text = "Searching...";
        ResultsList.WpfItemsSource = null;
        ClearSelectedMod();
        try
        {
            _results = source == "CurseForge"
                ? await App.State.CurseForge.SearchAsync(query, mc.Length > 0 ? mc : null, loaderTag.Length > 0 ? loaderTag : null, ct: ct)
                : await App.State.Modrinth.SearchAsync(query, mc.Length > 0 ? mc : null, loaderTag.Length > 0 ? loaderTag : null, ct: ct);

            ResultsList.WpfItemsSource = _results.Select(m => new ModResultRow(m)).ToList();
            SearchStatus.Text = $"{_results.Count} result(s)";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SearchStatus.Text = "Error: " + ex.Message; }
    }

    private async void OnResultSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not ModResultRow row) return;
        await LoadModDetailAsync(row.Source);
    }

    private async void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsList.SelectedItem is not ModResultRow row) return;
        await LoadModDetailAsync(row.Source);
    }

    private async Task LoadModDetailAsync(ModSummary mod)
    {
        _cts.Cancel(); _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _currentMod = mod;
        DetailHeader.Visibility = Visibility.Visible;
        ModNameLabel.Text = mod.Name;
        ModMetaLabel.Text = $"by {mod.Author ?? "unknown"} · {FormatNumber(mod.DownloadCount)} downloads · {mod.Source}";
        SelectedIconFallback.Text = InitialFor(mod.Name);
        SetSelectedIcon(mod.IconUrl);
        DetailPlaceholder.Visibility = Visibility.Collapsed;
        ModTabs.Visibility = Visibility.Visible;
        ModTabs.SelectedIndex = 0;
        ShowOverview("Loading...");
        ScreenshotsEmptyText.Text = "Loading screenshots...";
        ScreenshotsEmptyText.Visibility = Visibility.Visible;
        ScreenshotList.WpfItemsSource = null;
        ScreenshotList.Visibility = Visibility.Collapsed;
        ConfigureLinks(new ModProjectLinks(BuildProjectUrl(mod), null, null, null, null));
        VersionsGrid.WpfItemsSource = null;
        VersionFilterNote.Text = "";
        try
        {
            var detail = mod.Source == ModSource.CurseForge
                ? await App.State.CurseForge.GetProjectDetailAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct)
                : await App.State.Modrinth.GetProjectDetailAsync(mod.Id, ct);
            ShowOverview(detail.Description ?? mod.Description, detail.IsMarkdown);
            ShowScreenshots(detail.Screenshots);
            ConfigureLinks(detail.Links with { WebsiteUrl = detail.Links.WebsiteUrl ?? BuildProjectUrl(mod) });

            _allVersions = await LoadVersionsForModAsync(mod, applyFilters: true, ct);

            ShowVersions(ShowAllVersionsBox.IsChecked == true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowOverview("Error: " + ex.Message); }
    }

    private void ShowVersions(bool all)
    {
        var mc = PackMinecraftVersion();
        var loader = PackLoaderTag();
        var filtered = all ? _allVersions : _allVersions.Where(v => MatchesFilters(v, mc, loader)).ToList();

        VersionFilterNote.Text = all ? $"(showing all {_allVersions.Count})" : $"(filtered: {filtered.Count}/{_allVersions.Count})";
        VersionsGrid.WpfItemsSource = filtered.Select(v => new VersionRow(v)).ToList();
    }

    private void OnShowAllVersionsChanged(object s, RoutedEventArgs e) =>
        ShowVersions(ShowAllVersionsBox.IsChecked == true);

    // ── download ──────────────────────────────────────────────────────────────

    private async void OnQuickDownloadMod(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.DataContext is not ModResultRow row) return;
        await QuickDownloadAsync(row.Source);
    }

    private async void OnDownloadVersion(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.DataContext is not VersionRow row) return;
        if (_currentMod is null) return;

        await DownloadVersionAsync(_currentMod, row.Source);
    }

    // ── versions tab: row menu and changelog ─────────────────────────────────

    private void OnVersionsGridPreviewRightDown(object sender, MouseButtonEventArgs e) =>
        VersionRowMenu.SelectRowUnder(VersionsGrid, e);

    /// <summary>The changelog under the list follows the selected version.</summary>
    private void OnVersionSelected(object sender, SelectionChangedEventArgs e) =>
        VersionChangelog.Show((VersionsGrid.SelectedItem as VersionRow)?.Source, _currentMod);

    /// <summary>Right-click menu for a version: changelog, download this version, copy its number.
    /// Same menu as the in-window browse page.</summary>
    private void OnVersionsGridRightClick(object sender, MouseButtonEventArgs e)
    {
        if (VersionRowMenu.RowAt<VersionRow>(e) is not { } row) return;
        e.Handled = true;
        VersionRowMenu.Open(BuildVersionMenu(row));
    }

    private ContextMenu BuildVersionMenu(VersionRow row)
    {
        var menu = VersionRowMenu.Create(VersionsGrid);
        VersionRowMenu.AddChangelog(menu, () => _ = ShowChangelogAsync(row));
        VersionRowMenu.Add(menu, "Download this version", VersionRowMenu.DownloadGlyph, () =>
        {
            if (_currentMod is { } mod) _ = DownloadVersionAsync(mod, row.Source);
        });
        menu.Items.Add(new Separator());
        VersionRowMenu.AddCopyVersion(menu, row.VersionNumber, copied => DownloadStatus.Text = copied
            ? $"Copied {row.VersionNumber}."
            : "The clipboard is in use by another program.");
        return menu;
    }

    /// <summary>Opens the changelog for one version. This window has no card layer, so the card opens
    /// as a small window owned by this one.</summary>
    private async Task ShowChangelogAsync(VersionRow row)
    {
        try
        {
            var (versions, index) = VersionChangelogCard.FromList(VersionsGrid.Items, row, r => r.Source);
            await VersionChangelogCard.ShowAsync(VersionsGrid, _currentMod?.Name ?? ModNameLabel.WpfText,
                versions, index, _currentMod);
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModExplorerWindow), ex);
            DownloadStatus.Text = "Could not open the changelog.";
        }
    }

    private async Task QuickDownloadAsync(ModSummary mod)
    {
        DownloadStatus.Text = $"Finding latest compatible file for {mod.Name}...";
        try
        {
            if (!CanInstallModsToPack())
            {
                DownloadStatus.Text = "Pick a non-empty Fabric, Forge, or NeoForge profile before installing mods.";
                return;
            }

            var versions = await LoadVersionsForModAsync(mod, applyFilters: true, CancellationToken.None);
            var version = PickBestVersion(versions);
            if (version is null)
            {
                DownloadStatus.Text = $"No compatible versions found for {PackVersionLabel()}.";
                return;
            }

            await DownloadVersionAsync(mod, version);
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = "Download failed: " + ex.Message;
        }
    }

    private async Task DownloadVersionAsync(ModSummary mod, ModVersion version)
    {
        if (!CanInstallModsToPack())
        {
            DownloadStatus.Text = "Pick a non-empty Fabric, Forge, or NeoForge profile before installing mods.";
            return;
        }

        if (!MatchesFilters(version, PackMinecraftVersion(), PackLoaderTag()))
        {
            DownloadStatus.Text = $"{version.VersionNumber} does not support {PackVersionLabel()}.";
            return;
        }

        var target = (DownloadTargetBox.SelectedItem as ComboBoxItem)?.Content as string ?? "game/mods/";
        var folder = target switch
        {
            "local/mods/" => Path.Combine(App.State.Packs.LocalDir(_pack.Id), "mods"),
            _             => Path.Combine(App.State.Packs.GameDir(_pack.Id), "mods")
        };
        Directory.CreateDirectory(folder);

        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.IsIndeterminate = true;
        DownloadProgress.Value = 0;
        DownloadStatus.Text = $"Resolving dependencies for {mod.Name}...";
        try
        {
            var progress = new Progress<(long done, long total)>(p =>
            {
                if (p.total > 0)
                {
                    DownloadProgress.IsIndeterminate = false;
                    DownloadProgress.Value = (double)p.done / p.total * 100;
                }
            });

            var downloads = await ModDependencyResolver.ResolveRequiredDownloadsAsync(
                mod,
                version,
                PackMinecraftVersion(),
                PackLoaderTag(),
                App.State.Modrinth,
                App.State.CurseForge,
                PackChannel(),
                App.State.ModVersions);
            if (downloads.Count == 0)
            {
                DownloadStatus.Text = "No downloadable file found.";
                return;
            }

            var saved = 0;
            var skipped = 0;
            var refused = new List<string>();
            var byHand = new List<ModDownloadItem>();
            foreach (var item in downloads)
            {
                // The file name comes from the store; anything but a plain name could land outside the folder.
                if (PathSafety.ResolveFileName(folder, item.File.Filename) is not { } dest)
                {
                    AppLog.Log(nameof(ModExplorerWindow), $"Skipped {item.Mod.Name}: the store's file name is not a plain file name: {item.File.Filename}");
                    refused.Add($"{item.Mod.Name} (the store gave an unusable file name)");
                    continue;
                }
                if (item.IsDependency && File.Exists(dest))
                {
                    skipped++;
                    continue;
                }
                // CurseForge only hands these to its own website and app: the user fetches them with
                // the browser, from the card this brings up in the main window.
                if (item.ByHand) { byHand.Add(item); continue; }

                DownloadProgress.IsIndeterminate = true;
                DownloadProgress.Value = 0;
                DownloadStatus.Text = item.IsDependency
                    ? $"Downloading dependency {item.File.Filename}..."
                    : $"Downloading {item.File.Filename}...";
                await App.State.Modrinth.DownloadFileAsync(item.File.DownloadUrl, dest, progress);
                saved++;
            }

            var byHandNote = "";
            if (byHand.Count > 0)
            {
                var queued = await App.State.ManualDownloads.QueueAsync(_pack.Id, _pack.Name, App.State.CurseForge,
                    byHand.Select(i => new ManualDownloadWant(i.Mod, i.Version, i.File, "mods", Local: target == "local/mods/")).ToList());
                byHandNote = queued.Count == 0
                    ? " CurseForge will not hand over the rest, and gave no file to list."
                    : $" {queued.Count} file(s) have to come from CurseForge's website: click Download in the launcher's window.";
            }
            if (refused.Count > 0) throw new InvalidOperationException(string.Join("; ", refused));

            DownloadProgress.Value = 100;
            var skippedText = skipped > 0 ? $" ({skipped} already present)" : "";
            DownloadStatus.Text = saved == 0 && byHand.Count > 0
                ? byHandNote.Trim()
                : (saved == 1 && downloads.Count == 1
                    ? $"Saved to {target}{downloads[0].File.Filename}"
                    : $"Saved {saved} file(s) to {target}{skippedText}") + byHandNote;
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = "Download failed: " + ex.Message;
        }
        finally
        {
            DownloadProgress.IsIndeterminate = false;
            DownloadProgress.Value = 0;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<List<ModVersion>> LoadVersionsForModAsync(ModSummary mod, bool applyFilters, CancellationToken ct)
    {
        var mcFilter = applyFilters ? PackMinecraftVersion() : "";
        var loaderFilter = applyFilters ? PackLoaderTag() : "";
        return mod.Source == ModSource.CurseForge
            ? await App.State.CurseForge.GetVersionsAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct)
            : await App.State.Modrinth.GetVersionsAsync(
                mod.Id,
                mcFilter.Length > 0 ? mcFilter : null,
                loaderFilter.Length > 0 ? loaderFilter : null,
                ct);
    }

    private async Task<ModVersionFile?> ResolveDownloadFileAsync(ModSummary mod, ModVersion version)
    {
        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        if (file is null || !string.IsNullOrWhiteSpace(file.DownloadUrl)) return file;

        if (version.Source != ModSource.CurseForge) return file;

        var ids = version.Id.Split(':', 2);
        var modId = ids.Length == 2 && int.TryParse(ids[0], out var parsedModId)
            ? parsedModId
            : int.TryParse(mod.Id, out var fallbackModId) ? fallbackModId : 0;
        var fileId = ids.Length == 2 && int.TryParse(ids[1], out var parsedFileId) ? parsedFileId : 0;
        if (modId == 0 || fileId == 0) return file;

        var url = await App.State.CurseForge.GetDownloadUrlAsync(modId, fileId);
        return string.IsNullOrWhiteSpace(url) ? file : file with { DownloadUrl = url };
    }

    private ModVersion? PickBestVersion(IReadOnlyList<ModVersion> versions)
    {
        if (!CanInstallModsToPack()) return null;

        var mc = PackMinecraftVersion();
        var loader = PackLoaderTag();
        var compatible = versions.Where(v => MatchesFilters(v, mc, loader));
        return ModUpdateChannel.PickNewest(compatible, PackChannel(), v => v.ReleaseChannel, v => v.DatePublished);
    }

    /// <summary>The release channel this pack's downloads follow (pack setting, else the launcher
    /// default in Settings > Mods).</summary>
    private string PackChannel() => App.State.ModMetadata.EffectiveUpdateChannel(_pack.Id);

    private static bool MatchesFilters(ModVersion version, string mc, string loader) =>
        (mc.Length == 0 || version.GameVersions.Contains(mc, StringComparer.OrdinalIgnoreCase)) &&
        (loader.Length == 0 || version.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase));

    private string PackMinecraftVersion() => _pack.MinecraftVersion?.Trim() ?? "";

    private string PackLoaderTag() =>
        _pack.Loader == LoaderKind.None ? "" : _pack.Loader.ToString().ToLowerInvariant();

    private bool CanInstallModsToPack() =>
        !_pack.IsEmpty
        && !string.IsNullOrWhiteSpace(_pack.MinecraftVersion)
        && _pack.Loader != LoaderKind.None;

    private string PackVersionLabel()
    {
        var mc = string.IsNullOrWhiteSpace(_pack.MinecraftVersion) ? "(no MC version)" : $"MC {_pack.MinecraftVersion}";
        return _pack.Loader == LoaderKind.None ? mc : $"{mc} · {_pack.Loader}";
    }

    private void ShowScreenshots(IReadOnlyList<ModMediaItem> screenshots)
    {
        var rows = screenshots.Select(s => new MediaRow(s)).ToList();
        ScreenshotList.WpfItemsSource = rows;
        ScreenshotList.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotsEmptyText.Text = "No screenshots are available for this mod.";
        ScreenshotsEmptyText.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ConfigureLinks(ModProjectLinks links)
    {
        ConfigureLinkButton(ProjectPageButton, links.WebsiteUrl);
        ConfigureLinkButton(IssuesButton, links.IssuesUrl);
        ConfigureLinkButton(SourceButton, links.SourceUrl);
        ConfigureLinkButton(WikiButton, links.WikiUrl);
        ConfigureLinkButton(DiscordButton, links.DiscordUrl);

        IssuesEmptyText.Visibility =
            ProjectPageButton.Visibility == Visibility.Visible ||
            IssuesButton.Visibility == Visibility.Visible ||
            SourceButton.Visibility == Visibility.Visible ||
            WikiButton.Visibility == Visibility.Visible ||
            DiscordButton.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
    }

    private static void ConfigureLinkButton(Button button, string? url)
    {
        button.Tag = url;
        button.Visibility = string.IsNullOrWhiteSpace(url) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnOpenLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;
        OpenUrl(url);
    }

    private void OnOpenScreenshot(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaRow row }) return;

        e.Handled = true;
        ScreenshotPreviewWindow.ShowFor(Window.GetWindow(this), row.FullImageUrl, row.Title);
    }

    /// <summary>Links come from store metadata, so only http and https ones are opened.</summary>
    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        if (!SafeLaunch.OpenUrl(url)) DownloadStatus.Text = "That link could not be opened.";
    }

    /// <summary>Sets the detail pane's icon through the shared icon cache. IconLoader owns this
    /// element's Source, so nothing else should assign it.</summary>
    private void SetSelectedIcon(string? iconUrl)
    {
        IconLoader.SetDecodeWidth(SelectedIconImage, 52);
        IconLoader.SetUrl(SelectedIconImage, string.IsNullOrWhiteSpace(iconUrl) ? null : iconUrl);
    }

    private void ClearSelectedMod()
    {
        _currentMod = null;
        _allVersions.Clear();
        DetailHeader.Visibility = Visibility.Collapsed;
        DetailPlaceholder.Visibility = Visibility.Visible;
        ModTabs.Visibility = Visibility.Collapsed;
        ModNameLabel.Text = "";
        ModMetaLabel.Text = "";
        SelectedIconFallback.Text = "";
        SetSelectedIcon(null);
        VersionsGrid.WpfItemsSource = null;
        VersionFilterNote.Text = "";
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static string FormatNumber(long n) =>
        n >= 1_000_000 ? $"{n / 1_000_000.0:F1}M"
      : n >= 1_000     ? $"{n / 1000.0:F1}K"
      : n.ToString();

    private static string InitialFor(string name) =>
        string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[0].ToString().ToUpperInvariant();

    private static string BuildProjectUrl(ModSummary mod)
    {
        var slug = string.IsNullOrWhiteSpace(mod.Slug) ? mod.Id : mod.Slug;
        return mod.Source == ModSource.CurseForge
            ? $"https://www.curseforge.com/minecraft/mc-mods/{slug}"
            : $"https://modrinth.com/mod/{slug}";
    }

    private static string FormatOverview(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "(no overview)";

        var text = html.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"(?i)<\s*br\s*/?\s*>", "\n");
        text = Regex.Replace(text, @"(?i)</\s*(p|div|h[1-6]|li|ul|ol|blockquote|section|article)\s*>", "\n\n");
        text = Regex.Replace(text, @"(?i)<\s*li[^>]*>", "- ");
        text = Regex.Replace(text, "<[^>]+>", "");
        text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @" *\n *", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();

        return string.IsNullOrWhiteSpace(text) ? "(no overview)" : text;
    }
}

// ── row view-models ──────────────────────────────────────────────────────────

/// <summary>
/// One store search result. <see cref="IsDownloaded"/> raises change notification so a finished
/// download can grey out its button without refreshing the whole list, which would re-realize every
/// row and lose the scroll position.
/// </summary>
public sealed class ModResultRow(ModSummary src, bool isDownloaded = false) : INotifyPropertyChanged
{
    public ModSummary Source { get; } = src;

    private bool _isDownloaded = isDownloaded;
    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (_isDownloaded == value) return;
            _isDownloaded = value;
            // Null refreshes every binding on the row; CanDownload and DownloadTooltip derive from
            // this flag.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public bool CanDownload => !IsDownloaded;
    public string DownloadTooltip => IsDownloaded
        ? "Already downloaded in this pack"
        : "Download the latest compatible file";
    public string Name => Source.Name;
    public string IconUrl => Source.IconUrl ?? "";
    public string Initial => string.IsNullOrWhiteSpace(Source.Name)
        ? "?"
        : Source.Name.Trim()[0].ToString().ToUpperInvariant();
    public string[] Categories => Source.Categories.Take(3).ToArray();
    public string MetaLabel =>
        $"by {Source.Author ?? "unknown"} · {FormatDownloads(Source.DownloadCount)} downloads · {Source.Source}";

    private static string FormatDownloads(long n) =>
        n >= 1_000_000 ? $"{n / 1_000_000.0:F1}M"
      : n >= 1_000     ? $"{n / 1000.0:F0}K"
      : n.ToString();

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class VersionRow(
    ModVersion src,
    bool isDownloaded = false,
    bool isCompatible = true,
    string compatibilityLabel = "")
{
    public ModVersion Source { get; } = src;
    public bool IsDownloaded { get; set; } = isDownloaded;
    public bool IsCompatible { get; } = isCompatible;
    public bool CanDownload => !IsDownloaded && IsCompatible;
    public string DownloadTooltip =>
        IsDownloaded ? "Already downloaded in this pack"
        : !IsCompatible ? $"Not compatible with {compatibilityLabel}"
        : "Download this version";
    public string VersionNumber  => Source.VersionNumber;
    public string McVersions     => string.Join(", ", Source.GameVersions.Take(3)) + (Source.GameVersions.Length > 3 ? "..." : "");
    public string LoaderList     => string.Join(", ", Source.Loaders);
    public string ReleaseChannel => Source.ReleaseChannel;
    public string DateLabel      => TimeFormat.Date(Source.DatePublished);
    public string SizeLabel      => Source.Files.FirstOrDefault()?.Size is long s
        ? s > 1024 * 1024 ? $"{s / (1024.0 * 1024):F1} MB" : $"{s / 1024.0:F0} KB"
        : "";
}

public sealed class MediaRow(ModMediaItem src)
{
    public string FullImageUrl => src.Url;
    public string ImageUrl => string.IsNullOrWhiteSpace(src.ThumbnailUrl) ? src.Url : src.ThumbnailUrl!;
    public string Title => string.IsNullOrWhiteSpace(src.Title)
        ? string.IsNullOrWhiteSpace(src.Description) ? "Screenshot" : src.Description!
        : src.Title!;
}

partial class ModExplorerWindow
{
    /// <summary>For the XAML loader only.</summary>
    public ModExplorerWindow(System.IServiceProvider _) { }
}
