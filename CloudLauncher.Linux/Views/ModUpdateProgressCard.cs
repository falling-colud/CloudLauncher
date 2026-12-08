using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// Progress card for "Update All" (the Windows launcher's ModUpdateProgressDialog): one row and bar per
/// mod (several run at once) plus an overall bar.
/// </summary>
public sealed class ModUpdateProgressCard : UserControl
{
    private sealed class RowView
    {
        public required ModUpdateRunner.Job Job { get; init; }
        public ProgressBar Bar = null!;
        public TextBlock Status = null!;
    }

    private readonly List<ModUpdateRunner.Job> _jobs;
    private readonly List<RowView> _rows = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<ModUpdateRunner.Summary> _tcs = new();
    private readonly DispatcherTimer _tick;
    private readonly int _concurrency;
    private readonly TextBlock _overallLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _overallPercent = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
    private readonly ProgressBar _overallBar = new() { Minimum = 0, Maximum = 100, Height = 6 };
    private readonly TextBlock _footerNote = new();
    private readonly Button _stop = new() { Content = "Stop", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _close = new() { Content = "Close", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsVisible = false };
    private ModUpdateRunner.Summary? _pending;

    private ModUpdateProgressCard(PackDetail pack, IReadOnlyList<(PackMod Mod, ModVersion Target)> updates, int concurrency)
    {
        _concurrency = concurrency;
        _jobs = updates.Select(u => new ModUpdateRunner.Job(u.Mod, u.Target)).ToList();
        Width = 640;

        var title = new TextBlock { Text = $"Updating mods · {pack.Name}", TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var sub = new TextBlock
        {
            Text = $"{_jobs.Count} mod(s), {concurrency} at a time. Change how many run together in Settings > Downloads.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 12)
        };
        sub.Classes.Add("muted");

        _overallLabel.Classes.Add("caption");
        _overallPercent.Classes.Add("caption");
        _overallPercent.Foreground = null;
        var overallHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_overallPercent, Dock.Right);
        overallHead.Children.Add(_overallPercent);
        overallHead.Children.Add(_overallLabel);
        var overall = new StackPanel { Margin = new Thickness(0, 0, 0, 14), Children = { overallHead, _overallBar } };

        var list = new StackPanel();
        foreach (var job in _jobs) list.Children.Add(BuildRow(job));
        var well = new Border { Child = new ScrollViewer { Content = list, MaxHeight = 380, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        well.Classes.Add("well");

        _footerNote.Text = "You can keep using the launcher while this runs.";
        _footerNote.Classes.Add("caption");
        _footerNote.VerticalAlignment = VerticalAlignment.Center;
        _footerNote.TextWrapping = TextWrapping.Wrap;
        _footerNote.Margin = new Thickness(0, 0, 200, 0);
        ToolTip.SetTip(_stop, "Finish the downloads already running, then stop");
        _stop.Click += (_, _) =>
        {
            _cts.Cancel();
            _stop.IsEnabled = false;
            _footerNote.Text = "Stopping - downloads already under way will finish.";
        };
        _close.Classes.Add("primary");
        _close.Click += (_, _) => _tcs.TrySetResult(_pending ?? new ModUpdateRunner.Summary(0, Array.Empty<string>(), true));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _stop, _close } };
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(_footerNote);
        footer.Children.Add(buttons);

        var frame = new Border { Child = new StackPanel { Children = { title, sub, overall, well, footer } } };
        frame.Classes.Add("dialog");
        Content = frame;

        // The overall bar is recomputed on a timer, not per chunk: summing every job on every chunk would
        // be the most expensive part of the batch.
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += (_, _) => RefreshOverall();
        _tick.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            _tick.Stop();
            foreach (var r in _rows) r.Job.PropertyChanged -= OnJobChanged;
        };
        RefreshOverall();
    }

    /// <summary>Runs the batch and returns its summary. The card closes itself if nothing failed;
    /// otherwise it stays up so the failed rows can be read.</summary>
    public static async Task<ModUpdateRunner.Summary> RunAsync(PackDetail pack, IReadOnlyList<(PackMod Mod, ModVersion Target)> updates)
    {
        var card = new ModUpdateProgressCard(pack, updates, App.State.Settings.EffectiveModDownloadConcurrency);
        _ = card.StartAsync();
        // No backdrop cancel: a stray click outside shouldn't abandon a half-finished batch.
        return await MainWindow.Current.ShowCardAsync(card, card._tcs.Task);
    }

    private Control BuildRow(ModUpdateRunner.Job job)
    {
        var view = new RowView { Job = job };
        var name = new TextBlock { Text = job.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280, VerticalAlignment = VerticalAlignment.Center };
        var versions = new TextBlock { Text = job.VersionsLabel, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        versions.Classes.Add("caption");
        view.Status = new TextBlock { Text = job.Status, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        view.Status.Classes.Add("caption");
        view.Bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(view.Status, Dock.Right);
        head.Children.Add(view.Status);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { name, versions } });
        Apply(view);
        job.PropertyChanged += OnJobChanged;
        _rows.Add(view);
        return new StackPanel { Margin = new Thickness(8, 7), Children = { head, view.Bar } };
    }

    private void OnJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var row = _rows.FirstOrDefault(r => ReferenceEquals(r.Job, sender));
        if (row is null) return;
        if (Dispatcher.UIThread.CheckAccess()) Apply(row);
        else Dispatcher.UIThread.Post(() => Apply(row));
    }

    private static void Apply(RowView row)
    {
        row.Status.Text = row.Job.Status;
        row.Bar.IsIndeterminate = row.Job.IsIndeterminate;
        row.Bar.Value = row.Job.Percent;
    }

    private async Task StartAsync()
    {
        ModUpdateRunner.Summary summary;
        try { summary = await ModUpdateRunner.RunAsync(_jobs, _concurrency, _cts.Token); }
        catch (Exception ex) { summary = new ModUpdateRunner.Summary(0, new[] { ex.Message }, _cts.IsCancellationRequested); }

        _tick.Stop();
        RefreshOverall();
        _stop.IsVisible = false;
        _footerNote.Text = summary.Describe();

        // Close on success; after a failure, wait for the user to dismiss it.
        if (summary.Failed.Count == 0)
        {
            await Task.Delay(500);
            _tcs.TrySetResult(summary);
            return;
        }
        _close.IsVisible = true;
        _pending = summary;
    }

    private void RefreshOverall()
    {
        var total = _jobs.Count;
        if (total == 0) return;
        var finished = _jobs.Count(j => j.IsFinished);
        var running = _jobs.Count(j => j.IsRunning);
        // A running job contributes its own fraction, so the bar keeps moving between completions.
        var fraction = _jobs.Sum(j => j.IsFinished ? 1.0 : j.IsRunning && !j.IsIndeterminate ? j.Percent / 100.0 : 0.0) / total;

        _overallBar.Value = Math.Clamp(fraction * 100, 0, 100);
        _overallPercent.Text = $"{fraction * 100:0}%";
        _overallLabel.Text = finished >= total
            ? $"Finished {finished} of {total}"
            : $"{finished} of {total} done · {running} downloading";
    }
}
