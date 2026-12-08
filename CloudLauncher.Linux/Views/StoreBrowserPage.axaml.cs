using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The page the resource pack, shader pack, data pack and world browsers are: a search box, source
/// chips, a result list that pages as it scrolls, and a detail pane with Overview, Screenshots, Links and
/// Versions. The Windows launcher's browsers differ in what they search and where a download goes; this
/// holds the part they share and each browser fills in the rest (<see cref="FetchAsync"/>,
/// <see cref="LoadDetailAsync"/>, <see cref="InstallAsync"/>).
/// </summary>
public abstract partial class StoreBrowserPage : UserControl, IShellPage, IRefreshable
{
    protected const int PageSize = 50;
    private const int MaxResults = 2000;
    private const double NarrowWidth = 700;

    private readonly ObservableCollection<StoreRow> _rows = new();
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly List<StoreChip> _chips = new();
    private readonly StackPanel _categoryBox = new() { Spacing = 2 };
    private readonly StackPanel _categorySection = new() { IsVisible = false, Margin = new(0, 0, 0, 10) };
    private readonly TextBox _mcBox = new() { Width = 220, Watermark = "Any" };
    private readonly Flyout _filters = new() { Placement = PlacementMode.BottomEdgeAlignedRight };

    private CancellationTokenSource _cts = new();
    private CancellationTokenSource _detailCts = new();
    private CancellationTokenSource? _installCts;
    private Task? _loading;
    private bool _isLoading;
    private bool _hasMore;
    private int _offset;
    private bool _started;
    private bool _installing;
    private string _searchText = "";
    private string _lastSearched = "";
    private string? _filterMc;
    private List<string> _filterCategories = new();
    private int _categoryGeneration;
    private int _sortIndex;
    private StoreChip? _active;
    private StoreRow? _current;

    public StoreBrowserPage()
    {
        InitializeComponent();
        BodyGrid.SizeChanged += (_, e) => LayoutBody(e.NewSize.Width);
        ResultsList.ItemsSource = _rows;
        ResultsList.SelectionChanged += (_, _) =>
        {
            if (ResultsList.SelectedItem is StoreRow row) _ = ShowDetailAsync(row);
        };
        ResultsList.DoubleTapped += (_, _) =>
        {
            if (ResultsList.SelectedItem is StoreRow row && row.CanAct) _ = RunInstallAsync(row, null);
        };
        ResultsList.AddHandler(ScrollViewer.ScrollChangedEvent, OnResultsScroll);
        ResultsState.RetryRequested += () => _ = ResetAndLoadAsync();

        SearchBox.TextChanged += (_, _) =>
        {
            if (!SearchLive) return;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _searchDebounce.Stop();
                _searchText = SearchBox.Text?.Trim() ?? "";
                _ = ResetAndLoadAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(SearchBox.Text))
            {
                _searchDebounce.Stop();
                SearchBox.Text = "";
                _searchText = "";
                _ = ResetAndLoadAsync();
                e.Handled = true;
            }
        };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _searchText = SearchBox.Text?.Trim() ?? "";
            if (!string.Equals(_searchText, _lastSearched, StringComparison.Ordinal)) _ = ResetAndLoadAsync();
        };
        SortBox.SelectionChanged += (_, _) =>
        {
            var index = Math.Max(0, SortBox.SelectedIndex);
            if (index == _sortIndex || !_started) return;
            _sortIndex = index;
            _ = ResetAndLoadAsync();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                _ = ResetAndLoadAsync();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += (_, _) =>
        {
            _searchDebounce.Stop();
            _installCts?.Cancel();
        };
    }

    // ── what each browser says and does ──────────────────────────────────────

    protected abstract string PageTitle { get; }
    protected abstract string PageSubtitle { get; }
    protected abstract string SearchWatermark { get; }
    protected abstract string PlaceholderLine { get; }
    protected abstract string LogName { get; }

    /// <summary>The key the headless shots feed this page under.</summary>
    protected virtual string FeedKey => LogName;

    public virtual ShellNav Nav => ShellNav.None;
    public virtual void OnShown() => BackButton.IsVisible = MainWindow.Current.CanGoBack;

    /// <summary>Search as you type (a short pause after the last key), or on Enter only.</summary>
    protected virtual bool SearchLive => true;

    /// <summary>The labels of the sort box, or null for a page with no sort.</summary>
    protected virtual string[]? SortLabels => null;

    protected virtual bool HasMcFilter => true;
    protected virtual string McFilterTip => "e.g. 1.20.1 - leave empty for any";
    protected virtual bool ScreenshotsFirst => false;
    protected virtual string EmptyTitle => "Nothing found";
    protected virtual string EmptyBody => "Try a different search or pick another source.";
    protected virtual string SearchingLine => "Searching...";
    protected virtual string InstallLabel => "Download";
    protected virtual string NoScreenshotsLine => "No screenshots.";
    protected virtual string NoLinksLine => "This project did not expose extra links.";

    /// <summary>Extra controls under the Minecraft version in the filter flyout.</summary>
    protected virtual Control? FilterExtras => null;

    /// <summary>The Minecraft version a search is narrowed to.</summary>
    protected virtual string? McForQuery() => _filterMc;

    /// <summary>Called when the filter flyout is opened, so a page can refresh what it shows in it.</summary>
    protected virtual void OnFiltersOpening() { }

    protected abstract Task<List<StoreChip>> BuildChipsAsync();

    /// <summary>The categories the stores list for what the chip points at (none by default).</summary>
    protected virtual Task<List<ModBrowseCategory>> CategoriesAsync(StoreChip chip) =>
        Task.FromResult(new List<ModBrowseCategory>());

    /// <summary>One page of results for the chip. A thrown exception is shown as the page's offline or
    /// error state (or under the rows already there).</summary>
    protected abstract Task<StorePage> FetchAsync(StoreChip chip, StoreQuery query, int offset, CancellationToken ct);

    /// <summary>Fills the detail pane for the picked row, through the Set... methods; <paramref name="ct"/>
    /// is cancelled when another row is picked.</summary>
    protected abstract Task LoadDetailAsync(StoreRow row, CancellationToken ct);

    /// <summary>Downloads and places the row's content (a pinned version, or the newest one). Use
    /// <see cref="InstallToken"/> and <see cref="DownloadAsync"/>; say the result with <see cref="Say"/>.</summary>
    protected abstract Task InstallAsync(StoreRow row, StoreVersionRow? version);

    /// <summary>The chip to start on, when the page was opened for something in particular (null: the first).</summary>
    protected virtual Task<StoreChip?> OpenedOnAsync(IReadOnlyList<StoreChip> chips) => Task.FromResult<StoreChip?>(null);

    /// <summary>Runs once, after the first search.</summary>
    protected virtual Task AfterFirstLoadAsync() => Task.CompletedTask;

    /// <summary>Before each fresh search (a page clears its own paging state here).</summary>
    protected virtual void OnReset() { }

    /// <summary>Called when a row is picked, before its detail loads.</summary>
    protected virtual void OnDetailShown(StoreRow row) { }

    /// <summary>Called when the detail pane is emptied.</summary>
    protected virtual void OnDetailCleared() { }

    /// <summary>Menu items a page adds to a result's right-click menu, after Install.</summary>
    protected virtual IEnumerable<MenuItem> RowMenuExtras(StoreRow row) => [];

    // ── for the browsers ─────────────────────────────────────────────────────

    protected StoreRow? CurrentRow => _current;
    protected StoreChip? ActiveChip => _active;
    protected CancellationToken InstallToken => _installCts?.Token ?? CancellationToken.None;
    protected string SearchText => _searchText;
    /// <summary>The Minecraft version typed into the filter flyout, or null.</summary>
    protected string? FilterMc => _filterMc;
    protected int SortIndex => _sortIndex;
    protected IReadOnlyList<StoreRow> Rows => _rows;

    public event Action<Guid>? Installed;
    protected void RaiseInstalled(Guid packId) => Installed?.Invoke(packId);

    public Task RefreshAsync() => ResetAndLoadAsync();

    /// <summary>Searches again from the first page.</summary>
    protected Task ReloadAsync() => ResetAndLoadAsync();

    /// <summary>Puts a row at the top of the list and picks it (a row the search did not return).</summary>
    protected void PickRowAtTop(StoreRow row)
    {
        _rows.Insert(0, row);
        ResultsState.Hide();
        ResultsList.SelectedItem = row;
        ResultsList.ScrollIntoView(row);
    }

    /// <summary>Picks a row that is already listed.</summary>
    protected bool PickRow(Func<StoreRow, bool> match)
    {
        var row = _rows.FirstOrDefault(match);
        if (row is null) return false;
        ResultsList.SelectedItem = row;
        ResultsList.ScrollIntoView(row);
        return true;
    }

    protected void SetSubtitle(string text) { SubtitleText.Text = text; SubtitleText.IsVisible = text.Length > 0; }

    protected void Say(string text, bool danger = false)
    {
        DownloadStatus.Text = text;
        DownloadStatus.Classes.Set("danger", danger);
        StatusText.Text = DetailContent.IsVisible ? "" : text;
        StatusText.Classes.Set("danger", danger);
    }

    protected void SetOverview(string text)
    {
        if (_detailCts.IsCancellationRequested) return;
        OverviewText.Text = text;
    }

    protected void SetShots(IReadOnlyList<ModMediaItem> items, string? emptyText = null)
    {
        if (_detailCts.IsCancellationRequested) return;
        var list = items.Select(i => new StoreMedia(i)).ToList();
        ShotList.ItemsSource = list;
        ShotsEmpty.Text = emptyText ?? NoScreenshotsLine;
        ShotsEmpty.IsVisible = list.Count == 0;
    }

    protected void SetLinks(ModProjectLinks? links)
    {
        if (_detailCts.IsCancellationRequested) return;
        var page = links?.WebsiteUrl ?? _current?.PageUrl;
        ShowLink(LinkPage, page);
        ShowLink(LinkIssues, links?.IssuesUrl);
        ShowLink(LinkSource, links?.SourceUrl);
        ShowLink(LinkWiki, links?.WikiUrl);
        ShowLink(LinkDiscord, links?.DiscordUrl);
        LinksEmpty.Text = NoLinksLine;
        LinksEmpty.IsVisible = new[] { LinkPage, LinkIssues, LinkSource, LinkWiki, LinkDiscord }.All(b => !b.IsVisible);
    }

    private static void ShowLink(Button button, string? url)
    {
        button.Tag = url;
        button.IsVisible = !string.IsNullOrWhiteSpace(url);
    }

    protected void SetVersions(IEnumerable<StoreVersionRow> versions, string note)
    {
        if (_detailCts.IsCancellationRequested) return;
        var list = versions.ToList();
        VersionsList.ItemsSource = list;
        VersionNote.Text = note;
        InstallButton.IsEnabled = _current?.CanAct == true && !_installing;
    }

    /// <summary>Hands the shell's clipboard some text.</summary>
    protected async void CopyText(string text, string done)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                Say(done);
            }
            else Say("The clipboard is busy - nothing was copied.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(LogName, ex);
            Say("The clipboard is busy - nothing was copied.");
        }
    }

    protected void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!SafeLaunch.OpenUrl(url)) Say("That link could not be opened.", danger: true);
    }

    /// <summary>Downloads <paramref name="url"/> to <paramref name="dest"/> with a bar and a working Cancel.</summary>
    protected async Task DownloadAsync(string url, string dest, string label, CancellationToken ct)
    {
        Say(label);
        DownloadBar.IsIndeterminate = true;
        DownloadBar.Value = 0;
        DownloadRow.IsVisible = true;
        var progress = new Progress<(long done, long total)>(p =>
        {
            if (p.total <= 0) { DownloadBar.IsIndeterminate = true; return; }
            DownloadBar.IsIndeterminate = false;
            DownloadBar.Value = Math.Clamp(p.done * 100.0 / p.total, 0, 100);
            Say($"{label}  {StoreVersionRow.SizeText(p.done)} of {StoreVersionRow.SizeText(p.total)}");
        });
        try { await App.State.Modrinth.DownloadFileAsync(url, dest, progress, ct); }
        finally
        {
            DownloadRow.IsVisible = false;
            DownloadBar.IsIndeterminate = false;
        }
    }

    /// <summary>Hides the transfer bar (a card is about to take over the window).</summary>
    protected void EndDownloadUi() => DownloadRow.IsVisible = false;

    // ── start ────────────────────────────────────────────────────────────────

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_started) return;
        _started = true;
        TitleText.Text = PageTitle;
        SubtitleText.Text = PageSubtitle;
        SubtitleText.IsVisible = PageSubtitle.Length > 0;
        SearchBox.Watermark = SearchWatermark;
        PlaceholderText.Text = PlaceholderLine;
        InstallButtonText.Text = InstallLabel;
        BackButton.IsVisible = MainWindow.Current.CanGoBack;
        if (SortLabels is { } sorts)
        {
            SortBox.ItemsSource = sorts;
            SortBox.SelectedIndex = 0;
            SortBox.IsVisible = true;
        }
        if (ScreenshotsFirst)
        {
            DetailTabs.Items.Remove(TabShots);
            DetailTabs.Items.Insert(0, TabShots);
            DetailTabs.SelectedIndex = 0;
        }
        BuildFilters();
        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            _chips.Clear();
            _chips.AddRange(await BuildChipsAsync());
            _active = _chips.FirstOrDefault(c => !c.Divider);
            if (await OpenedOnAsync(_chips) is { } first) _active = first;
            RenderChips();
            await RefreshCategoriesAsync();
            await ResetAndLoadAsync();
            await AfterFirstLoadAsync();
        }
        catch (Exception ex) { AppLog.LogError(LogName, ex); }
    }

    // ── layout ───────────────────────────────────────────────────────────────

    /// <summary>Results and detail side by side when both columns fit, stacked otherwise.</summary>
    private void LayoutBody(double width)
    {
        var narrow = width < NarrowWidth;
        BodyGrid.ColumnDefinitions[0].Width = new GridLength(narrow ? 1 : 5, GridUnitType.Star);
        BodyGrid.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 16);
        BodyGrid.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : new GridLength(4, GridUnitType.Star);
        BodyGrid.RowDefinitions[1].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(DetailPane, narrow ? 0 : 2);
        Grid.SetRow(DetailPane, narrow ? 1 : 0);
        DetailPane.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(0);
        DetailScroll.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        DetailContent.MinHeight = narrow ? 460 : 0;
    }

    // ── chips and filters ────────────────────────────────────────────────────

    private void RenderChips()
    {
        ChipsPanel.Children.Clear();
        ChipsPanel.IsVisible = _chips.Count > 0;
        foreach (var chip in _chips)
        {
            if (chip.Divider)
            {
                var bar = new TextBlock { Text = "|", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Margin = new(2, 0, 8, 6) };
                bar.Bind(TextBlock.ForegroundProperty, bar.GetResourceObservable("TextTertiaryBrush"));
                ChipsPanel.Children.Add(bar);
                continue;
            }
            var button = new Button { Content = chip.Label, Tag = chip };
            button.Classes.Add("chip");
            button.Classes.Set("active", chip == _active);
            button.Click += OnChip;
            ChipsPanel.Children.Add(button);
        }
    }

    private async void OnChip(object? sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as Control)?.Tag is not StoreChip chip || chip == _active) return;
            _active = chip;
            _filterCategories = new();
            RenderChips();
            await RefreshCategoriesAsync();
            await ResetAndLoadAsync();
        }
        catch (Exception ex) { AppLog.LogError(LogName, ex); }
    }

    private void BuildFilters()
    {
        var head = new TextBlock { Text = "Filters", Margin = new(0, 0, 0, 10) };
        head.Classes.Add("h3");
        var catHead = new DockPanel { Margin = new(0, 0, 0, 4) };
        var clear = new Button { Content = "Clear" };
        clear.Classes.Add("link");
        DockPanel.SetDock(clear, Dock.Right);
        clear.Click += (_, _) =>
        {
            foreach (var box in _categoryBox.Children.OfType<CheckBox>()) box.IsChecked = false;
        };
        var catLabel = new TextBlock { Text = "Categories" };
        catLabel.Classes.Add("caption");
        catHead.Children.Add(clear);
        catHead.Children.Add(catLabel);
        var catWell = new Border { Padding = new(8, 6), MaxHeight = 168 };
        catWell.Classes.Add("well");
        catWell.Child = new ScrollViewer { Content = _categoryBox };
        _categorySection.Children.Add(catHead);
        _categorySection.Children.Add(catWell);

        var panel = new StackPanel { Width = 260, Children = { head, _categorySection } };
        if (HasMcFilter)
        {
            var mcLabel = new TextBlock { Text = "Minecraft Version" };
            mcLabel.Classes.Add("caption");
            ToolTip.SetTip(_mcBox, McFilterTip);
            _mcBox.Margin = new(0, 4, 0, 10);
            _mcBox.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            _mcBox.Width = double.NaN;
            panel.Children.Add(mcLabel);
            panel.Children.Add(_mcBox);
        }
        if (FilterExtras is { } extras) panel.Children.Add(extras);
        var apply = new Button { Content = "Apply", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        apply.Classes.Add("primary");
        apply.Click += (_, _) =>
        {
            _filterMc = string.IsNullOrWhiteSpace(_mcBox.Text) ? null : _mcBox.Text.Trim();
            _filterCategories = _categoryBox.Children.OfType<CheckBox>()
                .Where(b => b.IsChecked == true).Select(b => (string)b.Tag!).ToList();
            _filters.Hide();
            _ = ResetAndLoadAsync();
        };
        panel.Children.Add(apply);
        _filters.Content = panel;
        _filters.Opening += (_, _) => OnFiltersOpening();
        FiltersButton.Flyout = _filters;
    }

    private async Task RefreshCategoriesAsync()
    {
        var generation = ++_categoryGeneration;
        _categoryBox.Children.Clear();
        _categorySection.IsVisible = false;
        if (_active is null) return;
        List<ModBrowseCategory> categories;
        try { categories = await CategoriesAsync(_active); }
        catch (Exception ex)
        {
            AppLog.Log(LogName, $"The categories could not be loaded: {ex.Message}");
            return;
        }
        if (generation != _categoryGeneration) return;
        foreach (var c in categories)
            _categoryBox.Children.Add(new CheckBox { Content = c.Label, Tag = c.Value });
        _categorySection.IsVisible = categories.Count > 0;
    }

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task ResetAndLoadAsync()
    {
        try
        {
            _lastSearched = _searchText.Trim();
            _cts.Cancel();
            if (_loading is { } running)
            {
                try { await running; } catch { /* reported by the load itself */ }
            }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _offset = 0;
            _rows.Clear();
            _hasMore = true;
            CountLabel.Text = "";
            ListStatus.Text = "";
            ResultsState.Loading(SearchingLine);
            ClearDetail();
            OnReset();
            await LoadPageAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (_rows.Count > 0 && ResultsList.SelectedItem is null) ResultsList.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.LogError(LogName, ex); }
    }

    private Task LoadPageAsync(CancellationToken ct)
    {
        if (_isLoading || !_hasMore || _rows.Count >= MaxResults || _active is null) return Task.CompletedTask;
        return _loading = LoadMoreAsync(ct);
    }

    private void OnResultsScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer sv) return;
        if (sv.Offset.Y + sv.Viewport.Height < sv.Extent.Height - 300) return;
        _ = LoadPageAsync(_cts.Token);
    }

    private async Task LoadMoreAsync(CancellationToken ct)
    {
        _isLoading = true;
        try
        {
            var chip = _active!;
            var query = new StoreQuery(_searchText, McForQuery(), _filterCategories, _sortIndex);
            var page = StoreFeed.Pages?.Invoke(FeedKey, chip, query, _offset)
                       ?? await FetchAsync(chip, query, _offset, ct);
            if (ct.IsCancellationRequested) return;
            foreach (var row in page.Rows) _rows.Add(row);
            _offset += page.Advance;
            _hasMore = page.HasMore && page.Advance > 0;
            ListStatus.Text = page.Note ?? "";
            if (_rows.Count > 0)
            {
                ResultsState.Hide();
                CountLabel.Text = ModText.Count(_rows.Count, "result", "results");
            }
            else if (page.OfflineWhy is { } why)
                ResultsState.Offline("You are offline",
                    $"The store cannot be searched ({why}). What you have installed still works.");
            else if (page.ErrorWhy is { } bad)
                ResultsState.Error("Could not search", bad);
            else if (!_hasMore)
                ResultsState.Empty(EmptyTitle, EmptyBody, "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _hasMore = false;
            var why = ex is OfflineException offline
                ? offline.Reason ?? App.State.OfflineReason ?? "the connection failed"
                : Connectivity.DescribeTransportFailure(ex, ct);
            if (why is null) AppLog.LogError(LogName, ex);
            if (_rows.Count > 0)
                ListStatus.Text = why is not null ? $"The next page could not be loaded ({why})." : "The next page could not be loaded.";
            else if (why is not null)
                ResultsState.Offline("You are offline",
                    $"The store cannot be searched ({why}). What you have installed still works.");
            else
                ResultsState.Error("Could not search", StoreRequestException.PlainFor(ex) ?? "The store did not answer.");
        }
        finally { _isLoading = false; }
    }

    // ── the picked row ───────────────────────────────────────────────────────

    private async Task ShowDetailAsync(StoreRow row)
    {
        _detailCts.Cancel();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;
        _current = row;
        DetailPlaceholder.IsVisible = false;
        DetailContent.IsVisible = true;
        DetailName.Text = row.Title;
        DetailMeta.Text = row.Meta;
        DetailInitial.Text = row.Initial;
        ModIconLoader.SetDecodeWidth(DetailIcon, 128);
        ModIconLoader.SetUrl(DetailIcon, row.IconUrl);
        DownloadStatus.Text = "";
        InstallButton.IsEnabled = row.CanAct && !_installing;
        ToolTip.SetTip(InstallButton, row.ActionTip);
        ProjectButton.IsVisible = !string.IsNullOrWhiteSpace(row.PageUrl);
        OverviewText.Text = "Loading...";
        ShotList.ItemsSource = null;
        ShotsEmpty.Text = "Loading screenshots...";
        ShotsEmpty.IsVisible = true;
        VersionsList.ItemsSource = null;
        VersionNote.Text = "Loading versions...";
        DetailTabs.SelectedIndex = 0;
        foreach (var b in new[] { LinkPage, LinkIssues, LinkSource, LinkWiki, LinkDiscord }) b.IsVisible = false;
        LinksEmpty.Text = "";
        OnDetailShown(row);

        try
        {
            if (StoreFeed.Details?.Invoke(FeedKey, row) is { } fed)
            {
                SetOverview(string.IsNullOrWhiteSpace(fed.Overview) ? "(no overview)" : fed.Overview!);
                SetShots(fed.Shots);
                SetLinks(fed.Links);
                SetVersions(fed.Versions, ModText.Count(fed.Versions.Count, "version", "versions"));
                return;
            }
            await LoadDetailAsync(row, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            AppLog.Log(LogName, $"The page of {row.Title} could not be loaded: {ex.Message}");
            var why = StoreRequestException.PlainFor(ex) ?? "The details could not be loaded.";
            OverviewText.Text = why;
            ShotsEmpty.Text = why;
            VersionNote.Text = why;
        }
    }

    private void ClearDetail()
    {
        _detailCts.Cancel();
        _current = null;
        DetailContent.IsVisible = false;
        DetailPlaceholder.IsVisible = true;
        VersionsList.ItemsSource = null;
        ShotList.ItemsSource = null;
        DownloadStatus.Text = "";
        StatusText.Text = "";
        ModIconLoader.SetUrl(DetailIcon, null);
        OnDetailCleared();
    }

    // ── buttons ──────────────────────────────────────────────────────────────

    private void OnBack(object? sender, RoutedEventArgs e) => MainWindow.Current.GoBack();

    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = ResetAndLoadAsync();

    private void OnOpenProject(object? sender, RoutedEventArgs e) => OpenUrl(_current?.PageUrl);

    private void OnOpenLink(object? sender, RoutedEventArgs e) => OpenUrl((sender as Control)?.Tag as string);

    private void OnInstallSelected(object? sender, RoutedEventArgs e)
    {
        if (_current is { } row) _ = RunInstallAsync(row, null);
    }

    private void OnRowAction(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is StoreRow row) _ = RunInstallAsync(row, null);
    }

    private void OnVersionAction(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is StoreVersionRow version && _current is { } row)
            _ = RunInstallAsync(row, version);
    }

    private void OnCancelDownload(object? sender, RoutedEventArgs e)
    {
        _installCts?.Cancel();
        Say("Cancelling...");
    }

    private void OnShotTapped(object? sender, TappedEventArgs e)
    {
        if (ShotList.ItemsSource is not IEnumerable<StoreMedia> media || (sender as Control)?.DataContext is not StoreMedia tapped)
            return;
        var list = media.ToList();
        _ = ScreenshotPreviewCard.ShowAsync(list.Select(m => (m.Url, m.Title)).ToList(), Math.Max(0, list.IndexOf(tapped)));
    }

    /// <summary>Runs an install with the page's guards: one at a time, the buttons off meanwhile, and a
    /// sentence for whatever goes wrong.</summary>
    protected async Task RunInstallAsync(StoreRow row, StoreVersionRow? version)
    {
        if (_installing) return;
        if (!row.CanAct)
        {
            Say(row.ActionTip.Length > 0 ? row.ActionTip : "There is nothing to download.", danger: true);
            return;
        }
        _installing = true;
        InstallButton.IsEnabled = false;
        _installCts?.Cancel();
        _installCts = new CancellationTokenSource();
        try { await InstallAsync(row, version); }
        catch (OperationCanceledException) { Say("Download cancelled."); }
        catch (Exception ex)
        {
            AppLog.LogError(LogName, ex);
            Say($"{row.Title} could not be installed. " + (StoreRequestException.PlainFor(ex) ?? ex.Message), danger: true);
        }
        finally
        {
            _installing = false;
            EndDownloadUi();
            InstallButton.IsEnabled = _current?.CanAct == true;
        }
    }

    // ── menus ────────────────────────────────────────────────────────────────

    private void OnRowMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.PlacementTarget?.DataContext is not StoreRow row)
        {
            e.Cancel = true;
            return;
        }
        var items = new List<MenuItem>();
        var install = new MenuItem { Header = row.ActionLabel, IsEnabled = row.CanAct };
        install.Click += (_, _) => _ = RunInstallAsync(row, null);
        items.Add(install);
        items.AddRange(RowMenuExtras(row));
        if (!string.IsNullOrWhiteSpace(row.PageUrl))
        {
            var open = new MenuItem { Header = "Open Page" };
            open.Click += (_, _) => OpenUrl(row.PageUrl);
            var copy = new MenuItem { Header = "Copy Link" };
            copy.Click += (_, _) => CopyText(row.PageUrl!, "Copied the link.");
            items.Add(open);
            items.Add(copy);
        }
        menu.ItemsSource = items;
    }

    private void OnVersionMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.PlacementTarget?.DataContext is not StoreVersionRow version)
        {
            e.Cancel = true;
            return;
        }
        var download = new MenuItem { Header = "Download This Version", IsEnabled = version.CanDownload };
        download.Click += (_, _) => { if (_current is { } row) _ = RunInstallAsync(row, version); };
        var copy = new MenuItem { Header = "Copy Version" };
        copy.Click += (_, _) => CopyText(version.VersionNumber, $"Copied {version.VersionNumber}.");
        menu.ItemsSource = new[] { download, copy };
    }
}
