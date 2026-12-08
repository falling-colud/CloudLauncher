using CloudLauncher.Services;
using Kind = CloudLauncher.Services.ConfigHubService.FileKind;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;
using GroupState = CloudLauncher.Services.ConfigHubService.GroupState;
using FileEdit = CloudLauncher.Services.ConfigEditTracker.FileEdit;
using DefaultCopyState = CloudLauncher.Services.ConfigEditTracker.DefaultCopyState;

namespace CloudLauncher.Views;

/// <summary>An entry of the instance box on the Config &amp; scripts page.</summary>
internal sealed record ConfigPackItem(Guid? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One chip in the kind strip. A null count means not counted yet and shows as a dash.</summary>
internal sealed class ConfigKindChip(Kind? kind, string label, int? count, bool selected, string hint)
{
    public Kind? Kind { get; } = kind;
    public string Label { get; } = label;
    public string CountLabel { get; } = count is { } n ? n.ToString("N0") : "-";
    public bool IsSelected { get; } = selected;
    public string Hint { get; } = hint;
}

/// <summary>
/// One row of the file list: a game-relative path, the instance whose copy this row shows, and every
/// instance that has a file at the same path. Labels are computed once, since the list is rebuilt on
/// every filter change.
/// </summary>
internal sealed class ConfigFileRow
{
    public ConfigFileRow(Entry entry, IReadOnlyList<Entry> copies, GroupState state,
                         bool pinned, int errorCount, int hitCount, bool missing = false, FileEdit? edit = null)
    {
        Entry = entry;
        Copies = copies;
        State = state;
        Pinned = pinned;
        Missing = missing;
        Edit = edit;

        var differing = state == GroupState.Differs ? " · differs somewhere" : "";
        var where = missing
            ? "file no longer on disk"
            : copies.Count > 1
                ? $"in {copies.Count} instances{differing}"
                : $"only in {entry.PackName}";

        MetaLabel = missing
            ? $"{entry.RelativePath} · {where}"
            : hitCount > 0
                ? $"{entry.RelativePath} · {hitCount} match(es) · {where}"
                : $"{entry.RelativePath} · {ConfigHubService.FormatSize(entry.Size)} · " +
                  $"{ConfigHubService.FormatAge(entry.ModifiedUtc)} · {where}";

        FullPathHint = missing ? entry.RelativePath : entry.FullPath;
        HasError = errorCount > 0;
        ErrorHint = errorCount > 0
            ? $"KubeJS logged {errorCount} error line(s) naming this script - open it to see them."
            : "";
    }

    public Entry Entry { get; }
    public IReadOnlyList<Entry> Copies { get; }
    public GroupState State { get; }
    public bool Pinned { get; }
    public bool Missing { get; }

    public Guid PackId => Entry.PackId;
    public string RelativePath => Entry.RelativePath;
    public string FileName => Entry.FileName;
    public string MetaLabel { get; }
    public string FullPathHint { get; }

    public string Glyph => Entry.Kind switch
    {
        Kind.KubeJs => "",
        Kind.KubeJsLog => "",
        _ => ""
    };

    public double MissingOpacity => Missing ? 0.45 : 1.0;

    public bool IsDiffers => State == GroupState.Differs;
    public bool IsIdentical => State == GroupState.Identical;

    public string StateLabel => State switch
    {
        GroupState.Differs => "DIFFERS",
        GroupState.Identical => "SAME",
        GroupState.Unknown => "?",
        _ => "ONLY HERE"
    };

    public bool HasState => !Missing && State != GroupState.Unique;

    public string StateHint => State switch
    {
        GroupState.Differs =>
            $"{Copies.Count} instances have a file here and at least one differs. Compare them to see how.",
        GroupState.Identical => $"All {Copies.Count} instances have exactly the same file here.",
        GroupState.Unknown => "Too large to compare, or locked by a running game.",
        _ => $"Only {Entry.PackName} has a file at this path."
    };

    public bool CanCompare => Copies.Count > 1 && !Missing;
    public string CompareHint => $"Compare this file across {Copies.Count} instances";

    public bool HasError { get; }
    public string ErrorHint { get; }

    public string PinGlyph => Pinned ? "" : "";
    public double PinOpacity => Pinned ? 1.0 : 0.55;
    public string PinHint => Pinned ? "Unpin" : "Pin to the top of the list";

    /// <summary>Edit tracking's answer for this file, or null when it isn't tracked or hasn't been
    /// checked yet.</summary>
    public FileEdit? Edit { get; }

    public bool IsEdited => Edit?.Edited == true && !Missing;

    public string EditedHint => Edit is { Created: true }
        ? "Created in the launcher, so no mod wrote it."
        : Edit?.FirstSeenUtc is { } seen
            ? $"Changed since the launcher first saw it, {TimeFormat.DateTime(seen)}."
            : "Changed since the launcher first saw it.";

    private DefaultCopyState DefaultState => Edit?.DefaultState ?? DefaultCopyState.NotApplicable;

    public bool DefaultsDiffer => DefaultState == DefaultCopyState.Differs;
    public bool DefaultsSame => DefaultState == DefaultCopyState.Same;

    public bool HasDefaults =>
        !Missing && DefaultState is DefaultCopyState.Same or DefaultCopyState.Differs or DefaultCopyState.Unknown;

    public string DefaultsLabel => DefaultState switch
    {
        DefaultCopyState.Same => "IN DEFAULTS",
        DefaultCopyState.Differs => "DEFAULTS DIFFER",
        _ => "IN DEFAULTS ?"
    };

    public string DefaultsHint => DefaultState switch
    {
        DefaultCopyState.Same => $"{Edit?.DefaultPath} is identical to this file.",
        DefaultCopyState.Differs =>
            $"{Edit?.DefaultPath} holds a different version. Compare them, or copy this one over it.",
        _ => $"{Edit?.DefaultPath} exists but could not be read to compare."
    };
}

/// <summary>One instance's copy of the selected file, in the detail pane.</summary>
internal sealed class ConfigCopyRow(Entry entry, bool isSelf, bool? same)
{
    public Entry Entry { get; } = entry;
    public string PackName => Entry.PackName;

    public string MetaLabel =>
        $"{ConfigHubService.FormatSize(Entry.Size)} · modified {ConfigHubService.FormatAge(Entry.ModifiedUtc)}";

    public string StateLabel => isSelf ? "THIS ONE" : same switch
    {
        true => "SAME",
        false => "DIFFERS",
        _ => "?"
    };

    public bool IsSame => !isSelf && same == true;
    public bool IsDifferent => !isSelf && same == false;

    public string StateHint => isSelf
        ? "The copy shown above."
        : same switch
        {
            true => "Byte-for-byte identical to the copy shown above.",
            false => "Differs from the copy shown above - compare to see how.",
            _ => "Could not be read to compare: too large, or locked by a running game."
        };

    public bool CanCompare => !isSelf;
}

/// <summary>One content-search hit inside the selected file.</summary>
internal sealed class ConfigHitRow(ConfigHubService.SearchHit hit)
{
    public string LineLabel { get; } = $"L{hit.LineNumber}";
    public string Line { get; } = hit.Line;
}
