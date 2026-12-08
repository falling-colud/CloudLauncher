using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

public sealed record ShareInstanceChoice(PackSummary Pack, PackDetail? Detail);

/// <summary>
/// "Share an instance": pick one of your instances, then go to its Share and sync page. Lists the
/// instances this account can manage, the ones not yet shared first. The Windows launcher's
/// ShareInstanceDialog.
/// </summary>
public sealed class SharingPickInstanceCard : Border
{
    private sealed class PickRow
    {
        public required PackSummary Pack { get; init; }
        public PackDetail? Detail { get; init; }
        public string Name => Pack.Name;
        public required string SubLine { get; init; }
        public required string StateTag { get; init; }
        public required bool AlreadyShared { get; init; }
        public string? AudienceLine { get; init; }
        public required string Haystack { get; init; }
    }

    private const int SearchFrom = 8;
    private const int OwnerNameCap = 3;

    private readonly TaskCompletionSource<ShareInstanceChoice?> _tcs = new();
    private readonly CancellationTokenSource _work = new();
    private readonly List<PickRow> _all = [];
    private readonly TextBox _search = Search("Search by name, Minecraft version or loader", 500);
    private readonly ListBox _list = new() { MaxHeight = 320, MinHeight = 120, IsVisible = false };
    private readonly TextBlock _noteTitle = Text("", "h3", wrap: true);
    private readonly TextBlock _noteBody = Text("", "muted", wrap: true);
    private readonly StackPanel _notePanel = new() { Margin = new Thickness(8, 16), Spacing = 6 };
    private readonly TextBlock _excluded = Text("", "caption", wrap: true);
    private readonly TextBlock _selectionNote = Text("", "caption", wrap: true);
    private readonly Button _accept;
    private bool _resolving;

    private SharingPickInstanceCard()
    {
        Width = 560;
        Classes.Add("dialog");
        _search.IsVisible = false;
        _search.Margin = new Thickness(0, 14, 0, 8);
        _search.TextChanged += (_, _) => ApplyFilter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount > 0) { _list.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter) { _ = AcceptAsync(); e.Handled = true; }
        };
        _list.SelectionChanged += (_, _) => UpdateSelection();
        _list.DoubleTapped += (_, _) => _ = AcceptAsync();
        _list.ItemTemplate = new FuncDataTemplate<PickRow>((row, _) =>
        {
            if (row is null) return new TextBlock();
            var initial = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 12, 0),
                Child = new TextBlock { Text = row.Name.Length > 0 ? row.Name[..1].ToUpperInvariant() : "?", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = Avalonia.Media.FontWeight.SemiBold }
            };
            initial.Bind(Border.BackgroundProperty, initial.GetResourceObservable("AccentSoftBrush"));
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(row.Name, null, trim: true), Text(row.SubLine, "caption", trim: true) } };
            var tag = Pill(row.StateTag);
            tag.IsVisible = row.StateTag.Length > 0;
            tag.Margin = new Thickness(8, 0, 0, 0);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(tag, 2);
            grid.Children.Add(initial);
            grid.Children.Add(texts);
            grid.Children.Add(tag);
            return grid;
        });
        var well = new Border { Child = new StackPanel { Children = { _list, _notePanel } } };
        well.Classes.Add("well");
        _notePanel.Children.Add(_noteTitle);
        _notePanel.Children.Add(_noteBody);
        _excluded.IsVisible = false;
        _excluded.Margin = new Thickness(0, 8, 0, 0);
        _selectionNote.Margin = new Thickness(0, 8, 0, 0);
        _selectionNote.MinHeight = 36;

        _accept = Btn("Share It", "primary", () => _ = AcceptAsync());
        _accept.IsEnabled = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(Btn("Cancel", "ghost", Cancel));
        buttons.Children.Add(_accept);

        Child = new StackPanel
        {
            Children =
            {
                Text("Share an Instance", "h2"),
                Text("Pick the one you want other people to have. The next page is its Share and sync page, where you invite them, copy a link and choose what they may do.", "muted", wrap: true),
                _search, well, _excluded, _selectionNote, buttons
            }
        };
        Focusable = true;
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(FocusEntry, DispatcherPriority.Background);
    }

    private void FocusEntry()
    {
        if (_search.IsVisible) _search.Focus();
        else if (_list.IsVisible && _list.ItemCount > 0) _list.Focus();
        else Focus();
    }

    private Task<ShareInstanceChoice?> Result => _tcs.Task;

    private void Cancel()
    {
        _work.Cancel();
        _tcs.TrySetResult(null);
    }

    public static async Task<ShareInstanceChoice?> ShowAsync(MainWindow host, SharingHubService sharing)
    {
        var card = new SharingPickInstanceCard();
        var shown = host.ShowCardAsync(card, card.Result, card.Cancel);
        _ = card.FillAsync(sharing);
        return await shown;
    }

    private async Task FillAsync(SharingHubService sharing)
    {
        if (!App.State.Settings.IsLoggedIn)
        {
            ShowNote("Sign in to share an instance",
                "Sharing lives on the server, so it has to know who you are before it can give anybody else access to something of yours.");
            return;
        }
        ShowNote("Looking for your instances...", "");
        try
        {
            var snap = await sharing.LoadAsync(force: false, _work.Token);
            Apply(snap, sharing.MyUserId);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.picker", ex);
            ShowNote("Your instances could not be read", SharingHubService.Explain(ex));
        }
    }

    private void Apply(SharingSnapshot snap, Guid me)
    {
        _all.Clear();
        var blocked = 0;
        var owners = new List<string>();
        foreach (var pack in snap.Packs)
        {
            var mine = me != Guid.Empty && pack.OwnerId == me;
            if (!mine && !pack.EffectivePermissions.HasFlag(PackPermissions.ManageCollaborators))
            {
                blocked++;
                if (pack.OwnerUsername is { Length: > 0 } owner && !owners.Contains(owner)) owners.Add(owner);
                continue;
            }
            snap.Details.TryGetValue(pack.Id, out var detail);
            _all.Add(BuildRow(pack, detail));
        }
        // Not shared first, then newest: the button says "Share an instance".
        _all.Sort((a, b) =>
        {
            if (a.AlreadyShared != b.AlreadyShared) return a.AlreadyShared ? 1 : -1;
            return b.Pack.UpdatedAt.CompareTo(a.Pack.UpdatedAt);
        });
        _search.IsVisible = _all.Count >= SearchFrom;
        SetExcluded(blocked, owners);
        ApplyFilter();
        FocusEntry();
    }

    private static PickRow BuildRow(PackSummary pack, PackDetail? detail)
    {
        var people = detail?.Collaborators.Count ?? 0;
        var teams = detail?.Teams.Count ?? 0;
        var pending = detail?.PendingInvitations?.Count(i => i.AcceptedAt is null && i.RevokedAt is null) ?? 0;
        var shared = pack.IsShared || pack.Visibility != PackVisibility.Private || people > 0 || teams > 0 || pending > 0;
        var bits = new List<string> { pack.MinecraftVersion is { Length: > 0 } mc ? mc : "no Minecraft version" };
        if (pack.Loader != LoaderKind.None) bits.Add(pack.Loader.ToString());
        var audience = Audience(detail, people, teams, pending, pack.Visibility);
        bits.Add(shared ? audience ?? "shared - who has access is not known" : "not shared yet");
        return new PickRow
        {
            Pack = pack,
            Detail = detail,
            SubLine = string.Join(" · ", bits),
            StateTag = !shared ? "" : pack.Visibility switch
            {
                PackVisibility.Public => "public",
                PackVisibility.Team => "team",
                _ => "shared"
            },
            AlreadyShared = shared,
            AudienceLine = audience,
            Haystack = $"{pack.Name}\n{pack.MinecraftVersion}\n{pack.Loader}"
        };
    }

    private static string? Audience(PackDetail? detail, int people, int teams, int pending, PackVisibility visibility)
    {
        if (visibility == PackVisibility.Public) return "public on this server";
        if (detail is null) return null;
        var bits = new List<string>();
        if (people > 0) bits.Add(SharingHubService.Plural(people, "person", "people"));
        if (teams > 0) bits.Add(SharingHubService.Plural(teams, "team"));
        var who = bits.Count > 0 ? "shared with " + string.Join(" and ", bits) : "nobody else yet";
        if (pending > 0) who += " · " + SharingHubService.Plural(pending, "invitation") + " pending";
        return who;
    }

    private void SetExcluded(int blocked, IReadOnlyList<string> owners)
    {
        _excluded.IsVisible = blocked > 0;
        if (blocked == 0) return;
        _excluded.Text = $"{SharingHubService.Plural(blocked, "instance")} in your library {(blocked == 1 ? "is" : "are")} not listed: "
                         + $"{(blocked == 1 ? "it belongs" : "they belong")} to {Whose(owners)}, and only an owner can change who reaches an instance.";
    }

    private static string Whose(IReadOnlyList<string> owners)
    {
        if (owners.Count == 0) return "somebody else";
        if (owners.Count == 1) return owners[0];
        var named = owners.Take(OwnerNameCap).ToList();
        var rest = owners.Count - named.Count;
        if (rest > 0) named.Add(SharingHubService.Plural(rest, "other"));
        return string.Join(", ", named.Take(named.Count - 1)) + " and " + named[^1];
    }

    private void ApplyFilter()
    {
        var query = (_search.Text ?? "").Trim();
        var rows = query.Length == 0 ? _all : _all.Where(r => r.Haystack.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _list.ItemsSource = rows;
        if (rows.Count > 0) _list.SelectedIndex = 0;
        if (_all.Count == 0)
            ShowNote("Nothing here is yours to share",
                "Sharing is always a property of an instance you own. Create one, or download one somebody shared with you and make a copy of it, and it will be here.");
        else if (rows.Count == 0)
            ShowNote("Nothing matched", "No instance's name, Minecraft version or loader contains that.");
        else
        {
            _notePanel.IsVisible = false;
            _list.IsVisible = true;
        }
        UpdateSelection();
    }

    private void ShowNote(string title, string body)
    {
        _noteTitle.Text = title;
        _noteBody.Text = body;
        _noteBody.IsVisible = body.Length > 0;
        _notePanel.IsVisible = true;
        _list.IsVisible = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (_resolving) return;
        if (!_list.IsVisible || _list.SelectedItem is not PickRow row)
        {
            _accept.Content = "Share It";
            _accept.IsEnabled = false;
            _selectionNote.Text = _all.Count == 0 ? "" : "Pick an instance to see what sharing it does.";
            return;
        }
        _accept.Content = row.AlreadyShared ? "Manage Sharing" : "Share It";
        _accept.IsEnabled = true;
        var name = ShortName(row.Name);
        _selectionNote.Text = (row.AlreadyShared
            ? $"'{name}' is already shared - {row.AudienceLine ?? "who has it is not known"}. Opening it goes to its Share and sync page: invite somebody else, or stop sharing it."
            : $"'{name}' is not shared yet. Opening it goes to its Share and sync page: publish it, then invite people or copy a link.")
            + (App.State.IsOffline ? " Offline: that page opens read-only." : "");
    }

    private static string ShortName(string name)
    {
        const int max = 44;
        if (name.Length <= max) return name;
        var cut = name[..(max - 1)].TrimEnd();
        var space = cut.LastIndexOf(' ');
        if (space >= max / 2) cut = cut[..space].TrimEnd(' ', ',', '-', '·');
        return cut + "...";
    }

    private async Task AcceptAsync()
    {
        if (_resolving) return;
        if (!_list.IsVisible || _list.SelectedItem is not PickRow row) return;
        var detail = row.Detail ?? PackDetailCache.Load(row.Pack.Id);
        if (detail is null)
        {
            _resolving = true;
            var label = _accept.Content;
            _accept.Content = "Opening...";
            _accept.IsEnabled = false;
            try { detail = await App.State.Api.GetPackAsync(row.Pack.Id, _work.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { AppLog.LogError("sharing.picker.detail", ex); }
            finally
            {
                _resolving = false;
                _accept.Content = label;
                _accept.IsEnabled = true;
            }
        }
        _work.Cancel();
        _tcs.TrySetResult(new ShareInstanceChoice(row.Pack, detail));
    }
}
