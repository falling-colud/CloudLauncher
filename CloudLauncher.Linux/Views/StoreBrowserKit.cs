using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// The pieces the resource pack, shader pack, data pack and world browsers share: what a result row, a
// version row and a source chip hold, the staging of a download, and the "which instances?" card that
// follows it (the Windows launcher's ImportContentCard, for the kinds that are placed by the library).

/// <summary>One source chip over the results (a store, or one of the hosted lists). A divider is the
/// thin bar between stores and hosted lists.</summary>
public sealed record StoreChip(string Label, string Kind, Guid? TeamId = null, bool Divider = false);

/// <summary>What one search asks for.</summary>
/// <param name="Mc">The Minecraft version to narrow to, or null for any.</param>
/// <param name="Sort">The index of the sort box (what each page puts there is its own).</param>
public sealed record StoreQuery(string Text, string? Mc, IReadOnlyList<string> Categories, int Sort);

/// <summary>One page of results. <paramref name="Advance"/> is added to the offset for the next page.</summary>
/// <param name="OfflineWhy">Set, with no rows, when the store could not be reached.</param>
/// <param name="ErrorWhy">Set, with no rows, when the store answered with an error.</param>
public sealed record StorePage(List<StoreRow> Rows, int Advance, bool HasMore, string? Note = null,
                               string? OfflineWhy = null, string? ErrorWhy = null);

/// <summary>What the detail pane shows for a row, when a preview feeds it instead of the stores.</summary>
public sealed record StoreDetail(string? Overview, IReadOnlyList<ModMediaItem> Shots, ModProjectLinks? Links,
                                 IReadOnlyList<StoreVersionRow> Versions);

/// <summary>Lets the headless shots feed the pages, which cannot reach the stores. Never set by the
/// launcher itself.</summary>
public static class StoreFeed
{
    public static Func<string, StoreChip, StoreQuery, int, StorePage?>? Pages { get; set; }
    public static Func<string, StoreRow, StoreDetail?>? Details { get; set; }
}

/// <summary>A result in a store list.</summary>
public sealed class StoreRow : INotifyPropertyChanged
{
    private string _actionLabel = "Download";
    private bool _canAct = true;
    private string _actionTip = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The page's own payload (a ModSummary, a hosted summary ...).</summary>
    public object? Tag { get; init; }
    public ModSummary? Project => Tag as ModSummary;

    public string Title { get; init; } = "";
    public string Initial => ModText.Initial(Title);
    public string Meta { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Badge { get; init; } = "";
    public bool HasBadge => Badge.Length > 0;
    public string? IconUrl { get; init; }
    public string? PageUrl { get; init; }
    public string RowTip { get; init; } = "";

    public string ActionLabel { get => _actionLabel; set => Set(ref _actionLabel, value, nameof(ActionLabel)); }
    public bool CanAct { get => _canAct; set => Set(ref _canAct, value, nameof(CanAct)); }
    public string ActionTip { get => _actionTip; set => Set(ref _actionTip, value, nameof(ActionTip)); }

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>A row for a store listing: "by author . N downloads", the store as its badge.</summary>
    public static StoreRow ForListing(ModSummary m, string pageUrl, string actionLabel = "Download",
                                      string actionTip = "", string tip = "") => new()
    {
        Tag = m,
        Title = m.Name,
        Meta = $"by {m.Author ?? "unknown"}  ·  {ModText.Number(m.DownloadCount)} downloads",
        Summary = m.Description?.Trim() ?? "",
        Badge = ModText.Store(m.Source),
        IconUrl = m.IconUrl,
        PageUrl = pageUrl,
        RowTip = tip.Length > 0 ? tip : m.Name,
        ActionLabel = actionLabel,
        ActionTip = actionTip
    };
}

/// <summary>A version in the detail pane's Versions list.</summary>
public sealed class StoreVersionRow
{
    public object? Tag { get; init; }
    public string VersionNumber { get; init; } = "";
    public string Channel { get; init; } = "";
    public bool HasChannel => Channel.Length > 0;
    public bool IsPreview => HasChannel && !string.Equals(Channel, "release", StringComparison.OrdinalIgnoreCase);
    public string Meta { get; init; } = "";
    public bool CanDownload { get; init; } = true;
    public string Hint { get; init; } = "Download this version";

    public static string SizeText(long bytes) => bytes switch
    {
        <= 0 => "",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB"
    };

    /// <summary>"1.20.1, 1.20.2 . 3 Mar 2026 . 12 MB", the way the mod browser words a store version.</summary>
    public static StoreVersionRow From(ModVersion v, string? hint = null, bool canDownload = true)
    {
        var file = v.Files.FirstOrDefault(f => f.IsPrimary) ?? v.Files.FirstOrDefault();
        var parts = new List<string>();
        if (v.GameVersions.Length > 0)
            parts.Add(string.Join(", ", v.GameVersions.Take(3)) + (v.GameVersions.Length > 3 ? "..." : ""));
        parts.Add(TimeFormat.Date(v.DatePublished));
        if (file is { Size: > 0 }) parts.Add(SizeText(file.Size));
        return new StoreVersionRow
        {
            Tag = v,
            VersionNumber = v.VersionNumber,
            Channel = v.ReleaseChannel,
            Meta = string.Join("  ·  ", parts.Where(p => p.Length > 0)),
            CanDownload = canDownload,
            Hint = hint ?? "Download this version"
        };
    }
}

/// <summary>One screenshot tile.</summary>
public sealed class StoreMedia(ModMediaItem item)
{
    public string Url => item.Url;
    public string ThumbUrl => string.IsNullOrWhiteSpace(item.ThumbnailUrl) ? item.Url : item.ThumbnailUrl!;
    public string Title => string.IsNullOrWhiteSpace(item.Title)
        ? string.IsNullOrWhiteSpace(item.Description) ? "Screenshot" : item.Description!
        : item.Title!;
}

/// <summary>A download waiting in a private temp folder, named as the content should be named. The
/// folder goes when this is disposed, on every exit.</summary>
public sealed class StagedFile : IDisposable
{
    private readonly string _folder;
    private bool _gone;

    private StagedFile(string folder, string path) { _folder = folder; FilePath = path; }

    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);

    /// <summary>Reserves <paramref name="fileName"/> against the library's folder for the kind, so the
    /// library does not rename it to name-2.zip and the provenance record matches the file.</summary>
    public static StagedFile For(LibraryKind kind, string fileName)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cloudlauncher-download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var reserved = Path.GetFileName(ShaderPackService.NextFreePath(App.State.Library.FolderFor(kind), CleanName(fileName)));
        return new StagedFile(folder, PathSafety.ResolveFileName(folder, reserved)
            ?? throw new IOException($"'{reserved}' cannot be used as a file name."));
    }

    /// <summary>Stages a file with exactly this name (no library check), for a kind with no library.</summary>
    public static StagedFile Plain(string fileName)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cloudlauncher-download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return new StagedFile(folder, PathSafety.ResolveFileName(folder, CleanName(fileName))
            ?? throw new IOException($"'{fileName}' cannot be used as a file name."));
    }

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) { AppLog.LogError(nameof(StagedFile), ex); }
    }

    /// <summary>A store listing's title or file name as a plain file name with an extension.</summary>
    public static string CleanName(string fileName, string fallback = "download.zip")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(fileName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray())
            .Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0) cleaned = fallback;
        var ext = Path.GetExtension(cleaned);
        var stem = Path.GetFileNameWithoutExtension(cleaned);
        if (stem.Length > 96) stem = stem[..96].Trim();
        var name = (stem.Length == 0 ? "download" + ext : stem + ext).TrimEnd('.', ' ');
        if (PathSafety.IsSafeFileName(name)) return name;
        var prefixed = "download-" + name;
        return PathSafety.IsSafeFileName(prefixed) ? prefixed : fallback;
    }
}

/// <summary>Store lookups the browsers share.</summary>
public static class StoreFiles
{
    /// <summary>The file to take from a version: the primary one, with a download address (CurseForge
    /// hands that out separately). Null when there is none.</summary>
    public static async Task<ModVersionFile?> ResolveFileAsync(ModSummary mod, ModVersion version, ModVersionFile? file = null)
    {
        file ??= version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        if (file is null) return null;
        if (!string.IsNullOrWhiteSpace(file.DownloadUrl) || version.Source != ModSource.CurseForge) return file;

        var ids = version.Id.Split(':', 2);
        var modId = ids.Length == 2 && int.TryParse(ids[0], out var parsedMod) ? parsedMod
            : int.TryParse(mod.Id, out var fallback) ? fallback : 0;
        var fileId = ids.Length == 2 && int.TryParse(ids[1], out var parsedFile) ? parsedFile : 0;
        if (modId == 0 || fileId == 0) return file;
        var url = await App.State.CurseForge.GetDownloadUrlAsync(modId, fileId);
        return string.IsNullOrWhiteSpace(url) ? file : file with { DownloadUrl = url };
    }

    /// <summary>A project's versions from the store it lives on, all of them.</summary>
    public static async Task<List<ModVersion>> AllVersionsAsync(ModSummary mod, CancellationToken ct) =>
        mod.Source == ModSource.CurseForge && int.TryParse(mod.Id, out var curseId)
            ? await App.State.CurseForge.GetVersionsAsync(curseId, ct)
            : await App.State.Modrinth.GetVersionsAsync(mod.Id, mcVersion: null, loader: null, ct);

    /// <summary>The list form of an instance, for the pages that offer instances to pick from.</summary>
    public static PackSummary SummaryOf(PackDetail d) => new(d.Id, d.Name, d.Description, d.OwnerId, d.OwnerUsername,
        d.Visibility, d.IsShared, d.IsEmpty, d.MinecraftVersion, d.Loader, d.LoaderVersion, d.CreatedAt, d.UpdatedAt,
        d.EffectivePermissions);

    /// <summary>A project's page on its store, under the store's own section.</summary>
    public static string ProjectUrl(ModSummary mod, string curseSection, string modrinthSection)
    {
        var slug = string.IsNullOrWhiteSpace(mod.Slug) || mod.Slug.Any(char.IsWhiteSpace) ? mod.Id : mod.Slug;
        return mod.Source == ModSource.CurseForge
            ? $"https://www.curseforge.com/minecraft/{curseSection}/{slug}"
            : $"https://modrinth.com/{modrinthSection}/{slug}";
    }
}

/// <summary>
/// "Which instances get it?" after a download: every instance as a tick, none being fine (the launcher
/// keeps its own copy for later). The Windows ImportContentCard's instance step for resource and
/// shader packs; the placement itself is <see cref="Place"/>.
/// </summary>
public sealed class StoreInstallCard : Border
{
    private readonly TaskCompletionSource<List<PackSummary>?> _tcs = new();
    private readonly List<(CheckBox Box, PackSummary Pack)> _boxes = new();

    private StoreInstallCard(string heading, string fileName, string intro, IReadOnlyList<PackSummary> packs,
                             Guid? preferred, Func<PackSummary, string?>? warn)
    {
        var title = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("h2");
        var file = new TextBlock { Text = fileName, Margin = new(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        file.Classes.Add("caption");
        var note = new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 10) };
        note.Classes.Add("muted");

        var list = new StackPanel { Spacing = 2 };
        foreach (var pack in packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var box = new CheckBox
            {
                Content = pack.Name,
                IsChecked = preferred == pack.Id || (preferred is null && packs.Count == 1)
            };
            _boxes.Add((box, pack));
            var row = new StackPanel();
            row.Children.Add(box);
            var line = pack.IsEmpty
                ? "Nothing in it yet"
                : $"Minecraft {pack.MinecraftVersion}" + (pack.Loader == LoaderKind.None ? "" : $"  ·  {pack.Loader}");
            var meta = new TextBlock { Text = line, Margin = new(28, 0, 0, 4) };
            meta.Classes.Add("caption");
            row.Children.Add(meta);
            if (warn?.Invoke(pack) is { Length: > 0 } warning)
            {
                var w = new TextBlock { Text = warning, Margin = new(28, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
                w.Classes.Add("caption");
                w.Bind(TextBlock.ForegroundProperty, w.GetResourceObservable("WarningBrush"));
                row.Children.Add(w);
            }
            list.Children.Add(row);
        }
        var empty = new TextBlock
        {
            Text = "There are no instances yet. The launcher keeps the file, and any instance you make later can have it.",
            TextWrapping = TextWrapping.Wrap,
            IsVisible = packs.Count == 0
        };
        empty.Classes.Add("caption");

        var well = new Border { Padding = new(10, 6) };
        well.Classes.Add("well");
        well.Child = new Panel { MinHeight = 50, Children = { new ScrollViewer { MaxHeight = 260, Content = list }, empty } };

        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        var install = new Button { Content = "Install" };
        install.Classes.Add("primary");
        cancel.Click += (_, _) => _tcs.TrySetResult(null);
        install.Click += (_, _) =>
            _tcs.TrySetResult(_boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Pack).ToList());
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new(0, 16, 0, 0),
            Children = { cancel, install }
        };
        Child = new StackPanel { Children = { title, file, note, well, buttons } };
    }

    /// <summary>The ticked instances (possibly none), or null when the user backed out.</summary>
    public static async Task<List<PackSummary>?> ShowAsync(string heading, string fileName, string intro,
        IReadOnlyList<PackSummary> packs, Guid? preferred, Func<PackSummary, string?>? warn = null)
    {
        var card = new StoreInstallCard(heading, fileName, intro, packs, preferred, warn);
        // A plain Border carries the card look; Slate's dialog style does not apply to a Border subclass.
        var frame = new Border { Width = 520, Child = card };
        frame.Classes.Add("dialog");
        return await MainWindow.Current.ShowCardAsync(frame, card._tcs.Task, () => card._tcs.TrySetResult(null));
    }

    /// <summary>Puts the staged file in the library and hands it to every ticked instance, the way the
    /// Windows card does for a resource or shader pack. Returns the receipt line and whether the
    /// library kept a copy.</summary>
    public static async Task<(string Summary, bool InLibrary, LibraryItem? Item)> PlaceAsync(
        string path, LibraryKind kind, string? displayName, IReadOnlyList<PackSummary> targets,
        ModSource? source, string? projectId, string? versionId, string? versionNumber, CancellationToken ct)
    {
        var item = await App.State.Library.AddAsync(path, kind, displayName, source, projectId, versionId,
            versionNumber, ct);
        if (item is null) return ("The launcher did not keep a copy: it is not a pack as far as it can tell.", false, null);
        if (targets.Count == 0)
            return ($"{item.FileName} was added. No instance has it yet - hand it to one whenever you want it there.",
                true, item);
        var result = await App.State.Library.ApplyAsync([item], targets, replaceOwnCopy: false, null, ct);
        return (result.Summary(), true, item);
    }
}
