using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The instance page's Overview tab (the Windows launcher's Overview tab): the summary and the
/// description, saved by themselves a moment after typing stops (to the server for a shared instance, to
/// this computer for a local one), and imported from or exported to a file.
/// </summary>
/// <remarks>The Windows tab edits the description in a rich web editor. Here it is a Markdown text box
/// that saves the same canonical HTML (<see cref="PackText.NormalizeEditorHtmlForSave"/>), so the two
/// launchers read each other's descriptions. The description is only written when it was typed in, so
/// formatting made in the rich editor survives until someone edits that text. An imported description is
/// shown read-only, as on Windows.</remarks>
public partial class InstanceOverviewView : UserControl
{
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private PackDetail _pack;
    private readonly bool _isOwner;
    private bool _isLocal;
    private bool _editingDescription;
    private bool _descriptionTyped;
    private bool _suppress;
    private bool _saving;
    private bool _savePending;
    private string _lastSavedSummary = "";
    private string _lastSavedDescription = "";

    /// <summary>For the XAML previewer only.</summary>
    public InstanceOverviewView() : this(null!) { }

    public InstanceOverviewView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveAsync();
        };
        SummaryBox.TextChanged += (_, _) => OnEdited(summary: true);
        DescriptionBox.TextChanged += (_, _) => OnEdited(summary: false);
        SummaryBox.LostFocus += async (_, _) => await FlushAsync();
        DescriptionBox.LostFocus += async (_, _) => await FlushAsync();
        DetachedFromVisualTree += async (_, _) => await FlushAsync();
        if (pack is null) return;

        _isOwner = App.State.OwnsPack(pack.Id, pack.OwnerId);
        _isLocal = App.State.Api.IsLocalPack(pack.Id);
        Apply();
    }

    // ── showing the record ───────────────────────────────────────────────────

    private void Apply()
    {
        _suppress = true;
        try
        {
            var summary = _pack.Summary ?? "";
            var description = _pack.Description ?? "";
            _lastSavedSummary = summary;
            _lastSavedDescription = description;
            SummaryBox.Text = summary;
            SummaryBox.IsReadOnly = !_isOwner;
            ToolTip.SetTip(SummaryBox, _isOwner
                ? _isLocal ? "Summary changes save automatically." : "Summary changes auto-save to the server."
                : "Only the instance owner can edit this summary.");
            SaveStatusLabel.Text = !_isOwner ? "Read-only" : _isLocal ? "Auto-saves" : "Auto-saves to server";
            ApplyDescription(description);
            // Importing replaces the editable description, so it is owner-only. Export is always there.
            ImportButton.IsVisible = _isOwner;
            UpdateCounts();
        }
        finally { _suppress = false; }
    }

    private void ApplyDescription(string plainDescription)
    {
        var id = _pack.Id;
        var assets = App.State.PackAssets;
        if (_pack.IsShared)
        {
            assets.ApplyFromSharedFolder(id);
            if (_isOwner) assets.MirrorToSharedFolder(id);
        }

        var imported = assets.IsImportedDescription(id) && assets.TryReadDescriptionForDisplay(id, out _, out _);
        string? content = null;
        var isMarkdown = false;
        if (imported)
        {
            _editingDescription = false;
            assets.TryReadDescriptionForDisplay(id, out var importedContent, out var importedIsMarkdown);
            content = importedContent;
            isMarkdown = importedIsMarkdown;
        }
        else
        {
            _editingDescription = _isOwner;
            if (assets.TryReadCustomDescription(id, out var local, out var localIsMarkdown))
            {
                content = local;
                isMarkdown = localIsMarkdown;
            }
            else if (!string.IsNullOrWhiteSpace(plainDescription))
            {
                content = plainDescription;
                isMarkdown = !PackText.LooksLikeHtml(plainDescription);
            }
        }

        DescriptionBox.Text = AsMarkdown(content, isMarkdown);
        DescriptionBox.IsReadOnly = !_editingDescription;
        _descriptionTyped = false;
        EmptyLabel.IsVisible = !_editingDescription && string.IsNullOrWhiteSpace(DescriptionBox.Text);
        NoteLabel.Text = imported ? "This description was imported. Import another file to replace it." : "";
    }

    /// <summary>The description as Markdown text to show: Markdown stays as written, HTML turns into
    /// Markdown (commands as <c>[label](/command)</c>, as the export writes them).</summary>
    private static string AsMarkdown(string? content, bool isMarkdown)
    {
        if (string.IsNullOrWhiteSpace(content)) return "";
        if (isMarkdown || !PackText.LooksLikeHtml(content)) return content;
        return PackText.DescriptionHtmlToMarkdown(NormalizeSource(content, isMarkdown: false));
    }

    /// <summary>Description source (Markdown or HTML) as the canonical HTML the files and the server
    /// hold.</summary>
    private static string NormalizeSource(string? content, bool isMarkdown)
    {
        if (string.IsNullOrWhiteSpace(content)) return "";
        if (isMarkdown || !PackText.LooksLikeHtml(content))
            return PackText.NormalizeEditorHtmlForSave(PackText.MarkdownLiteToHtml(content));
        return PackText.NormalizeEditorHtmlForSave(PackText.SanitizeDescriptionHtml(content) ?? content);
    }

    // ── saving ───────────────────────────────────────────────────────────────

    private void OnEdited(bool summary)
    {
        if (_suppress) return;
        if (!summary && _editingDescription) _descriptionTyped = true;
        UpdateCounts();
        if (_pack is null || !_isOwner) return;
        _saveTimer.Stop();
        if (!Changed())
        {
            SaveStatusLabel.Text = "Saved";
            return;
        }
        SaveStatusLabel.Text = "Unsaved changes";
        _saveTimer.Start();
    }

    private bool Changed() => (SummaryBox.Text ?? "") != _lastSavedSummary || _descriptionTyped;

    private async Task FlushAsync()
    {
        if (_suppress || _pack is null || !_isOwner || !_saveTimer.IsEnabled) return;
        _saveTimer.Stop();
        await SaveAsync();
    }

    private void UpdateCounts()
    {
        SummaryCountLabel.Text = $"{(SummaryBox.Text ?? "").Length}/{PackText.SummaryMaxLength}";
        if (!_editingDescription)
        {
            CharCountLabel.Text = "";
            return;
        }
        var excerpt = PackText.ExcerptFromDescriptionHtml(NormalizeSource(DescriptionBox.Text, isMarkdown: true));
        CharCountLabel.Text = $"{excerpt.Length}/{PackText.DescriptionMaxLength} server excerpt";
    }

    /// <summary>The description as the server keeps it: a plain excerpt of the HTML.</summary>
    private string DescriptionForServer()
    {
        if (_editingDescription && _descriptionTyped)
            return PackText.ExcerptFromDescriptionHtml(NormalizeSource(DescriptionBox.Text, isMarkdown: true));
        if (App.State.PackAssets.TryReadDescriptionHtml(_pack.Id, out var html))
            return PackText.ExcerptFromDescriptionHtml(html);
        return _lastSavedDescription;
    }

    private async Task SaveAsync()
    {
        if (_pack is null || !_isOwner) return;

        var summary = SummaryBox.Text ?? "";
        var description = DescriptionForServer();
        if (_editingDescription && _descriptionTyped)
            App.State.PackAssets.SaveCustomDescriptionHtml(_pack.Id, NormalizeSource(DescriptionBox.Text, isMarkdown: true));
        else if (!string.IsNullOrWhiteSpace(description))
            App.State.PackAssets.MirrorToSharedFolder(_pack.Id);
        if (summary == _lastSavedSummary && description == _lastSavedDescription)
        {
            SaveStatusLabel.Text = "Saved";
            return;
        }
        if (_saving)
        {
            _savePending = true;
            return;
        }

        try
        {
            _saving = true;
            _savePending = false;
            SaveStatusLabel.Text = "Saving...";
            var updated = await App.State.Api.UpdatePackAsync(_pack.Id,
                new UpdatePackRequest(null, description, null, null, null, null, null, null, null, summary));
            _lastSavedSummary = summary;
            _lastSavedDescription = description;
            _descriptionTyped = false;
            _pack = _pack with { Summary = summary, Description = description, UpdatedAt = updated.UpdatedAt };
            // The page's head shows the summary and the update time; its record is this one now.
            InstanceTabHelp.PageOf(this)?.ApplySavedOverview(_pack, this);
            SaveStatusLabel.Text = "Saved";
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.overview", ex);
            SaveStatusLabel.Text = "Save failed";
            InstanceTabHelp.Say("Overview save failed: " + ex.Message, error: true);
        }
        finally
        {
            _saving = false;
            if (_savePending)
            {
                _savePending = false;
                _saveTimer.Start();
            }
        }
    }

    // ── import and export ────────────────────────────────────────────────────

    /// <summary>The description as HTML for a file: what is typed, else what is stored, else the
    /// server's excerpt.</summary>
    private string CurrentHtmlForExport()
    {
        if (_editingDescription && _descriptionTyped)
        {
            var typed = NormalizeSource(DescriptionBox.Text, isMarkdown: true);
            if (!string.IsNullOrWhiteSpace(typed)) return typed;
        }
        if (App.State.PackAssets.TryReadDescriptionHtml(_pack.Id, out var stored) && !string.IsNullOrWhiteSpace(stored))
            return stored;
        if (!string.IsNullOrWhiteSpace(_pack.Description))
            return PackText.PrepareDescriptionHtml(_pack.Description, isMarkdown: !PackText.LooksLikeHtml(_pack.Description));
        return "";
    }

    private async void OnExportDescription(object? sender, RoutedEventArgs e)
    {
        if (_pack is null) return;
        try
        {
            var html = CurrentHtmlForExport();
            var markdown = PackText.DescriptionHtmlToMarkdown(html);
            if (string.IsNullOrWhiteSpace(markdown))
            {
                InstanceTabHelp.Say("This instance has no description to export.");
                return;
            }
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Description",
                SuggestedFileName = InstanceTabHelp.SafeFileName(_pack.Name, "description") + ".md",
                DefaultExtension = "md",
                FileTypeChoices =
                [
                    new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                    new FilePickerFileType("HTML") { Patterns = ["*.html"] }
                ]
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            await File.WriteAllTextAsync(path, ext is ".html" or ".htm" ? html : markdown);
            InstanceTabHelp.Say($"Exported description to {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.overview", ex);
            InstanceTabHelp.Say("Export failed: " + ex.Message, error: true);
        }
    }

    private async void OnImportDescription(object? sender, RoutedEventArgs e)
    {
        if (_pack is null || !_isOwner) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Description",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Description files") { Patterns = ["*.md", "*.markdown", "*.txt", "*.html", "*.htm"] },
                    new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.markdown", "*.txt"] },
                    new FilePickerFileType("HTML") { Patterns = ["*.html", "*.htm"] },
                    FilePickerFileTypes.All
                ]
            });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;

            var raw = await File.ReadAllTextAsync(path);
            if (string.IsNullOrWhiteSpace(raw))
            {
                InstanceTabHelp.Say("That file is empty.");
                return;
            }
            // .html is HTML; otherwise sniff the content (Markdown unless it already looks like HTML).
            // MarkdownLiteToHtml turns [label](/command) links and bare /command lines into command
            // blocks, so commands survive the import.
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var isMarkdown = ext is not (".html" or ".htm") && !PackText.LooksLikeHtml(raw);
            var html = NormalizeSource(raw, isMarkdown);
            if (string.IsNullOrWhiteSpace(html))
            {
                InstanceTabHelp.Say("Nothing to import from that file.");
                return;
            }

            App.State.PackAssets.SaveCustomDescriptionHtml(_pack.Id, html);
            // Show what was imported, then save the excerpt and the summary the normal way.
            _suppress = true;
            try { ApplyDescription(PackText.ExcerptFromDescriptionHtml(html)); }
            finally { _suppress = false; }
            UpdateCounts();
            await SaveAsync();
            InstanceTabHelp.Say($"Imported description from {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            AppLog.LogError("instance.overview", ex);
            InstanceTabHelp.Say("Import failed: " + ex.Message, error: true);
        }
    }
}
