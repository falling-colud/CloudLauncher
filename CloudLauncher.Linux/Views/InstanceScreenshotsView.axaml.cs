using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One screenshot card on the instance's Screenshots tab. The card shows a down-sampled
/// thumbnail, not the file: a 4K capture would be decoded at full size for a 230 pixel card.</summary>
public sealed class InstanceScreenshotRow : INotifyPropertyChanged
{
    /// <summary>Width the card decodes at, equal to the card's picture width.</summary>
    public const int ThumbnailWidth = 230;

    public InstanceScreenshotRow(FileInfo file, string sourceLabel, bool canSetAsIcon)
    {
        Source = file;
        CanSetAsIcon = canSetAsIcon;
        Title = Path.GetFileNameWithoutExtension(file.Name);
        MetaLabel = $"{sourceLabel} · {TimeFormat.DateTime(file.LastWriteTime)} · {InstanceTabHelp.FormatSize(file.Length)}";
        ToolTipText = $"{file.FullName}\n{MetaLabel}\nClick to open · right-click for more";
    }

    public FileInfo Source { get; }
    public string Title { get; }
    public string MetaLabel { get; }
    public string ToolTipText { get; }
    public DateTime LastWriteTime => Source.LastWriteTime;

    /// <summary>False on an instance someone else owns, whose cover art we cannot change.</summary>
    public bool CanSetAsIcon { get; }

    private IImage? _thumbnail;

    /// <summary>The card's picture. Null until the background pass has decoded it.</summary>
    public IImage? Thumbnail
    {
        get => _thumbnail;
        private set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public void SetThumbnail(IImage? image) => Thumbnail = image;

    /// <summary>Decodes a card-sized copy of a screenshot. Safe off the UI thread; null rather than a
    /// throw for a file that is half written or not an image. The file is read whole and closed first,
    /// so renaming or deleting it from the card's menu never meets an open handle.</summary>
    public static Bitmap? DecodeThumbnail(string path)
    {
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            return Bitmap.DecodeToWidth(stream, ThumbnailWidth, BitmapInterpolationMode.HighQuality);
        }
        catch { return null; }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// An instance's screenshots (the instance page's Screenshots tab): a grid of cards for the pictures in
/// the game's <c>screenshots</c> folder, newest first. A click opens the preview; the right-click menu
/// has Open, Copy Image, Copy File Path, Show in Folder, Set as Instance Image, Rename and Delete.
/// </summary>
public partial class InstanceScreenshotsView : UserControl
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    private readonly PackDetail _pack;
    private readonly bool _isOwner;
    private readonly ObservableCollection<InstanceScreenshotRow> _rows = new();
    private CancellationTokenSource? _cts;

    /// <summary>For the XAML previewer only.</summary>
    public InstanceScreenshotsView() : this(null!) { }

    public InstanceScreenshotsView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        ShotList.ItemsSource = _rows;
        DetachedFromVisualTree += (_, _) => _cts?.Cancel();
        if (pack is null) return;
        _isOwner = App.State.OwnsPack(pack.Id, pack.OwnerId);
        AttachedToVisualTree += (_, _) => Refresh();
    }

    private string ShotsDir => Path.Combine(App.State.Packs.GameDir(_pack.Id, _pack.Name), "screenshots");

    /// <summary>Rebuilds the grid: the folder scan runs off the UI thread, the cards appear at once and
    /// their pictures are decoded afterwards in small batches.</summary>
    private async void Refresh()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;

        _rows.Clear();
        CountLabel.Text = "Looking for screenshots...";
        try
        {
            var dir = ShotsDir;
            var canSetAsIcon = _isOwner;
            var rows = await Task.Run(() =>
            {
                var found = new List<InstanceScreenshotRow>();
                if (Directory.Exists(dir))
                {
                    foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                            found.Add(new InstanceScreenshotRow(file, "Game", canSetAsIcon));
                    }
                }
                return found.OrderByDescending(r => r.LastWriteTime).ToList();
            }, ct);
            if (ct.IsCancellationRequested) return;

            foreach (var row in rows) _rows.Add(row);
            Scroller.IsVisible = _rows.Count > 0;
            EmptyLabel.IsVisible = _rows.Count == 0;
            CountLabel.Text = _rows.Count switch
            {
                0 => "No screenshots found in this instance.",
                1 => "1 screenshot found in this instance.",
                var count => $"{count} screenshots found in this instance."
            };

            // A batch at a time, handed back to the UI before the next, so the tab stays usable.
            const int batch = 8;
            for (var i = 0; i < rows.Count; i += batch)
            {
                ct.ThrowIfCancellationRequested();
                var slice = rows.Skip(i).Take(batch).ToList();
                var decoded = await Task.Run(
                    () => slice.Select(r => (Row: r, Image: InstanceScreenshotRow.DecodeThumbnail(r.Source.FullName))).ToList(), ct);
                if (ct.IsCancellationRequested) return;
                foreach (var (row, image) in decoded) row.SetThumbnail(image);
            }
        }
        catch (OperationCanceledException) { /* a newer refresh, or the tab went away */ }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("Could not read screenshots: " + ex.Message, error: true);
            CountLabel.Text = "Could not read the screenshots folder.";
        }
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => Refresh();

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ShotsDir;
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) InstanceTabHelp.Say("The folder could not be opened.", error: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("The folder could not be opened: " + ex.Message, error: true);
        }
    }

    // ── the preview ──────────────────────────────────────────────────────────

    private void OnCardReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if ((sender as Control)?.DataContext is not InstanceScreenshotRow row) return;
        e.Handled = true;
        OpenPreview(row);
    }

    /// <summary>Opens the preview on <paramref name="row"/>, handing it the whole tab so the arrow keys can
    /// walk the rest of the folder.</summary>
    private void OpenPreview(InstanceScreenshotRow row)
    {
        var items = _rows.Select(r => (r.Source.FullName, r.Title)).ToList();
        _ = ScreenshotPreviewCard.ShowAsync(items, _rows.IndexOf(row));
    }

    // ── the right-click menu ─────────────────────────────────────────────────

    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var row = menu.DataContext as InstanceScreenshotRow ?? (menu.PlacementTarget as Control)?.DataContext as InstanceScreenshotRow;
        if (row is null) { e.Cancel = true; return; }
        FillMenu(menu, row);
    }

    internal void FillMenu(ContextMenu menu, InstanceScreenshotRow row)
    {
        menu.Items.Clear();
        menu.Items.Add(InstanceTabHelp.Item("Open", () => OpenPreview(row), ""));
        menu.Items.Add(InstanceTabHelp.Item("Copy Image", () => _ = CopyImageAsync(row), "",
            tip: "Put the picture itself on the clipboard, ready to paste into Discord"));
        menu.Items.Add(InstanceTabHelp.Item("Copy File Path", () => _ = CopyPathAsync(row)));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", () =>
        {
            if (!SafeLaunch.RevealFile(row.Source.FullName)) InstanceTabHelp.Say("The folder could not be opened.", error: true);
        }, ""));
        menu.Items.Add(InstanceTabHelp.Item("Set as Instance Image", () => SetAsIcon(row), "",
            enabled: row.CanSetAsIcon, tip: "Use this screenshot as the instance's cover art"));
        menu.Items.Add(InstanceTabHelp.Item("Rename...", () => _ = RenameAsync(row), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete...", () => _ = DeleteAsync(row), "", danger: true));
    }

    private async Task CopyImageAsync(InstanceScreenshotRow row)
    {
        try
        {
            // The picture itself, so it can be pasted into a chat or an issue, at full size.
            await InstanceTabHelp.CopyImageFileAsync(this, row.Source.FullName);
            InstanceTabHelp.Say($"Copied {row.Source.Name} to the clipboard.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("Could not copy that image: " + ex.Message, error: true);
        }
    }

    private async Task CopyPathAsync(InstanceScreenshotRow row) =>
        InstanceTabHelp.Say(await InstanceTabHelp.CopyTextAsync(this, row.Source.FullName)
            ? "Path copied." : "Could not reach the clipboard.");

    private void SetAsIcon(InstanceScreenshotRow row)
    {
        if (!_isOwner) { InstanceTabHelp.Say("Only the instance owner can change its image."); return; }
        try
        {
            App.State.PackAssets.SaveIconFromFile(_pack.Id, row.Source.FullName);
            InstanceTabHelp.PageOf(this)?.RefreshCover();
            InstanceTabHelp.Say($"'{row.Title}' is now this instance's image.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("Couldn't set image: " + ex.Message, error: true);
        }
    }

    private async Task RenameAsync(InstanceScreenshotRow row)
    {
        try
        {
            var extension = row.Source.Extension;
            var answer = await InstanceTabHelp.AskTextAsync("Rename Screenshot", "New name", row.Title, "Rename");
            if (answer is null) return;

            var name = answer.Trim();
            if (name.Length == 0 || string.Equals(name, row.Title, StringComparison.Ordinal)) return;
            if (name.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
            {
                InstanceTabHelp.Say("That name has characters a file name cannot hold.", error: true);
                return;
            }
            // Keep the extension: the tab's own scanner goes by it.
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
            if (!PathSafety.IsSafeFileName(name))
            {
                InstanceTabHelp.Say("That is not allowed as a file name.", error: true);
                return;
            }
            var target = Path.Combine(row.Source.DirectoryName ?? "", name);
            if (File.Exists(target)) { InstanceTabHelp.Say("There is already a screenshot with that name.", error: true); return; }

            File.Move(row.Source.FullName, target);
            InstanceTabHelp.Say($"Renamed to {name}.");
            Refresh();
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("Could not rename that screenshot: " + ex.Message, error: true);
        }
    }

    private async Task DeleteAsync(InstanceScreenshotRow row)
    {
        try
        {
            var ok = await MainWindow.Current.ConfirmAsync("Delete Screenshot",
                $"Delete {row.Source.Name}? It is removed from disk and cannot be recovered from the launcher.",
                "Delete", "Cancel", danger: true);
            if (!ok) return;
            File.Delete(row.Source.FullName);
            InstanceTabHelp.Say($"Deleted {row.Source.Name}.");
            Refresh();
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.screenshots", ex);
            InstanceTabHelp.Say("Could not delete that screenshot: " + ex.Message, error: true);
        }
    }
}
