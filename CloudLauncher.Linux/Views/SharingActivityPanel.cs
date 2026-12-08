using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// The sharing page's Activity tab: what has been happening, newest first, grouped by day, each entry
/// naming what it is about with a link to open it. The Windows launcher's SharingActivityPanel.
/// </summary>
/// <remarks>The personal feed is cached, so offline the last first page still shows. A feed about one
/// thing can be shown with <see cref="ShowSubject"/> and goes back with Back to Everything.</remarks>
public sealed class SharingActivityPanel : UserControl, ISharingHubTab
{
    private const int PageSize = 50;

    private readonly ActivityFeedService _activity = new(App.State.Api, App.State.Settings);
    private readonly PanelFrame _frame;
    private readonly StackPanel _feed = new();
    private readonly Button _loadMore = new() { Content = "Show Older", Margin = new Thickness(0, 14, 0, 0), IsVisible = false };
    private readonly TextBlock _title = Text("What has been happening", "h3");
    private readonly TextBlock _sub = Text("", "caption");
    private readonly Button _backToMine = new() { Content = "Back to Everything", IsVisible = false };
    private readonly TextBox _search = Search("Filter this feed", 260);
    private readonly List<ActivityFeedEntry> _entries = [];

    private CancellationTokenSource? _cts;
    private int _total;
    private string? _offlineWhy;
    private string? _cacheAge;
    private ActivitySubjectType? _subjectType;
    private Guid _subjectId;
    private bool _started;

    public SharingActivityPanel()
    {
        var head = new Grid { Margin = new Thickness(0, 12, 0, 8), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(new StackPanel { Children = { _title, _sub } });
        var refresh = IconBtn("", "Reload the feed (F5)", () => _ = LoadAsync(reset: true));
        Grid.SetColumn(refresh, 1);
        head.Children.Add(refresh);

        var tools = new Grid { Margin = new Thickness(0, 0, 0, 10), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        tools.Children.Add(_backToMine);
        Grid.SetColumn(_search, 2);
        tools.Children.Add(_search);
        _backToMine.Click += (_, _) =>
        {
            _subjectType = null;
            _subjectId = Guid.Empty;
            _title.Text = "What has been happening";
            _backToMine.IsVisible = false;
            _ = LoadAsync(reset: true);
        };
        _search.TextChanged += (_, _) => Render();
        _loadMore.Click += (_, _) => _ = LoadAsync(reset: false);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { _feed, _loadMore } }
        };
        _frame = new PanelFrame(scroll);
        _frame.RetryRequested += () => _ = LoadAsync(reset: true);
        _frame.StopRequested += () => _cts?.Cancel();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var f = _frame;
        Grid.SetRow(tools, 1);
        Grid.SetRow(f, 2);
        root.Children.Add(head);
        root.Children.Add(tools);
        root.Children.Add(f);
        Content = root;

        AttachedToVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            App.State.ConnectivityChanged += OnConnectivityChanged;
            if (!_started) _ = LoadAsync(reset: true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            _cts?.Cancel();
        };
    }

    public Task RefreshAsync() => LoadAsync(reset: true);

    /// <summary>Shows what has happened to one thing.</summary>
    public void ShowSubject(ActivitySubjectType type, Guid id, string name)
    {
        _subjectType = type;
        _subjectId = id;
        _title.Text = $"What has happened to {name}";
        _backToMine.IsVisible = true;
        _ = LoadAsync(reset: true);
    }

    private void OnConnectivityChanged()
    {
        if (!App.State.IsOffline && _offlineWhy is not null) _ = LoadAsync(reset: true);
        else Render();
    }

    private async Task LoadAsync(bool reset)
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        _started = true;

        if (!App.State.Settings.IsLoggedIn)
        {
            _frame.Empty("Sign in to see this", "The activity feed is kept on the server, so it has nothing to show until this launcher is signed in.", "");
            return;
        }

        if (reset) { _entries.Clear(); _total = 0; }
        if (_entries.Count == 0) _frame.Loading("Reading what has happened lately.", stoppable: true);
        else _frame.Busy("Reading older entries.", stoppable: true);

        try
        {
            var page = _subjectType is { } type
                ? await _activity.ForSubjectAsync(type, _subjectId, _entries.Count, PageSize, ct)
                : await _activity.MineAsync(_entries.Count, PageSize, ct);
            if (ct.IsCancellationRequested) return;
            _offlineWhy = null;
            _cacheAge = null;
            _total = page.Total;
            var known = _entries.Select(x => x.Id).ToHashSet();
            foreach (var entry in page.Items)
                if (known.Add(entry.Id)) _entries.Add(entry);
            if (reset && _subjectType is null) ActivityFeedCache.Save(page);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (OfflineException ex)
        {
            _offlineWhy = ex.Reason ?? "the server is unreachable";
            if (_entries.Count == 0 && _subjectType is null && ActivityFeedCache.Load() is { } cached)
            {
                _entries.AddRange(cached.Items);
                _total = cached.Total;
                _cacheAge = ActivityFeedCache.AgeInWords();
                AppLog.Log("sharing", $"Activity unavailable ({_offlineWhy}); showing the last known {_entries.Count} entries.");
            }
        }
        catch (SessionExpiredException)
        {
            _frame.Error("Could not load the activity feed", "Your session has expired - sign in again.");
            return;
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.activity", ex);
            _frame.Error("Could not load the activity feed", ContentBundleService.Explain(ex, "the server refused the request"));
            return;
        }

        try { Render(); }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.activity", ex);
            _frame.Error("Could not load the activity feed", "The feed could not be drawn.");
        }
    }

    private void Render()
    {
        if (!_started) return;
        var offline = App.State.IsOffline || _offlineWhy is not null;
        var query = (_search.Text ?? "").Trim();
        var visible = query.Length == 0
            ? _entries
            : _entries.Where(e => ActivityFeedService.Describe(e).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        _feed.Children.Clear();
        string? day = null;
        foreach (var entry in visible)
        {
            var heading = ActivityFeedService.DayHeading(entry.CreatedAt);
            if (heading != day)
            {
                day = heading;
                var h = Text(heading, "h3");
                h.Margin = new Thickness(0, _feed.Children.Count == 0 ? 4 : 18, 0, 6);
                _feed.Children.Add(h);
            }
            _feed.Children.Add(BuildEntry(entry, offline));
        }

        var more = _entries.Count < _total && query.Length == 0;
        _loadMore.IsVisible = more;
        _loadMore.IsEnabled = more && !offline;
        ToolTip.SetTip(_loadMore, offline
            ? "Older entries are only kept on the server, which is not answering."
            : $"Show the next {PageSize} entries");

        _sub.Text = _entries.Count == 0 ? "" : $"{visible.Count:N0} entries";

        if (query.Length > 0 && visible.Count == 0 && _entries.Count > 0)
        {
            _frame.Empty("Nothing matched", "Every entry is still here - the filter above is hiding them.", "");
            return;
        }
        if (visible.Count == 0 && _offlineWhy is not null)
        {
            _frame.Offline("Showing the last feed you were given",
                $"The server is not answering ({_offlineWhy}). Activity is only kept server-side, so this is as far back as this PC can see.");
            return;
        }
        if (visible.Count == 0)
        {
            _frame.Empty("Nothing recorded yet",
                "Share something, publish a version or add somebody to a team and it will show up here.", "");
            return;
        }
        var note = _total > _entries.Count && query.Length == 0
            ? $"Showing the newest {_entries.Count:N0} of {_total:N0}."
            : null;
        if (_offlineWhy is not null)
            note = (note is null ? "" : note + " ") + $"Offline ({_offlineWhy})" + (_cacheAge is null ? "." : $", as of {_cacheAge}.");
        _frame.Ready(note);
    }

    private Control BuildEntry(ActivityFeedEntry entry, bool offline)
    {
        var sentence = ActivityFeedService.Describe(entry);
        var subject = entry.SubjectName;
        var at = subject.Length == 0 ? -1 : sentence.IndexOf(subject, StringComparison.Ordinal);

        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (at >= 0)
        {
            line.Children.Add(Text(sentence[..at]));
            var canOpen = entry.SubjectType switch
            {
                ActivitySubjectType.Pack or ActivitySubjectType.Mod or ActivitySubjectType.ResourcePack => true,
                ActivitySubjectType.Team => true,
                ActivitySubjectType.Bundle or ActivitySubjectType.World => !offline,
                _ => false
            };
            var link = Btn(subject, "link", () => OpenSubject(entry));
            link.IsEnabled = canOpen;
            ToolTip.SetTip(link, canOpen
                ? $"Open this {ActivityFeedService.SubjectLabel(entry.SubjectType).ToLowerInvariant()}"
                : entry.SubjectType == ActivitySubjectType.Bundle
                    ? "Opening a bundle reads it from the server, which is not answering."
                    : "There is no page in the launcher for this one yet.");
            line.Children.Add(link);
            line.Children.Add(Text(sentence[(at + subject.Length)..]));
        }
        else line.Children.Add(Text(sentence));

        var glyph = entry.Kind switch
        {
            ActivityKind.Shared or ActivityKind.Unshared => "",
            ActivityKind.VersionPublished or ActivityKind.Uploaded => "",
            ActivityKind.MemberAdded or ActivityKind.MemberRemoved or ActivityKind.RoleChanged => "",
            ActivityKind.InviteSent or ActivityKind.InviteAccepted => "",
            ActivityKind.OwnershipTransferred => "",
            ActivityKind.VisibilityChanged => "",
            _ => ""
        };
        var g = Glyph(glyph, 13);
        g.Margin = new Thickness(0, 0, 12, 0);

        var when = Text(ActivityFeedService.When(entry.CreatedAt), "caption");
        ToolTip.SetTip(when, TimeFormat.LongDateTime(entry.CreatedAt));
        var grid = new Grid { Margin = new Thickness(2, 7), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(g);
        Grid.SetColumn(line, 1);
        Grid.SetColumn(when, 2);
        grid.Children.Add(line);
        grid.Children.Add(when);
        var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BorderSubtleBrush"));
        return border;
    }

    private void OpenSubject(ActivityFeedEntry entry)
    {
        switch (entry.SubjectType)
        {
            case ActivitySubjectType.Pack:
                SharingOpen.Open(SharedFamily.Instance, entry.SubjectId, entry.SubjectName);
                break;
            case ActivitySubjectType.Mod:
                SharingOpen.Open(SharedFamily.Mod, entry.SubjectId, entry.SubjectName);
                break;
            case ActivitySubjectType.ResourcePack:
                SharingOpen.Open(SharedFamily.ResourcePack, entry.SubjectId, entry.SubjectName);
                break;
            case ActivitySubjectType.Team:
                MainWindow.Current.Navigate(new TeamsPage());
                break;
            case ActivitySubjectType.Bundle:
                SharingOpen.Open(SharedFamily.Bundle, entry.SubjectId, entry.SubjectName);
                break;
            case ActivitySubjectType.World:
                SharingOpen.Open(SharedFamily.World, entry.SubjectId, entry.SubjectName);
                break;
            default:
                _ = MainWindow.Current.AlertAsync(entry.SubjectName,
                    $"This is a {ActivityFeedService.SubjectLabel(entry.SubjectType).ToLowerInvariant()}, and there is no page for it from here.");
                break;
        }
    }
}
