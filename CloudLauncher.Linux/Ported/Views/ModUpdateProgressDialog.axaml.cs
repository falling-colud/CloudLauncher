// Ported from CloudLauncher/Views/ModUpdateProgressDialog.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CloudLauncher.Animations;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// Progress card for "Update all": one row and bar per mod (several run at once) plus an overall bar.
/// </summary>
public partial class ModUpdateProgressDialog : UserControl
{
    private readonly List<ModUpdateRunner.Job> _jobs;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<ModUpdateRunner.Summary> _tcs = new();
    private readonly DispatcherTimer _tick;
    private readonly int _concurrency;

    public ModUpdateProgressDialog(PackDetail pack, IReadOnlyList<(PackMod Mod, ModVersion Target)> updates, int concurrency)
    {
        InitializeComponent();
        _concurrency = concurrency;
        _jobs = updates.Select(u => new ModUpdateRunner.Job(u.Mod, u.Target)).ToList();
        JobList.WpfItemsSource = _jobs;

        TitleLabel.Text = $"Updating mods · {pack.Name}";
        SubLabel.Text = $"{_jobs.Count} mod(s), {concurrency} at a time. " +
                        "Change how many run together in Settings > Downloads.";
        FooterNote.Text = "You can keep using the launcher while this runs.";

        // The overall bar is recomputed on a timer, not per chunk: summing every job on every chunk would
        // be the most expensive part of the batch.
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += (_, _) => RefreshOverall();
        _tick.Start();

        this.Loaded += (_, _) => Animate.SlideFadeIn(this, 0, 14, 200);
        RefreshOverall();
    }

    public Task<ModUpdateRunner.Summary> Result => _tcs.Task;

    /// <summary>Runs the batch and returns its summary. The card closes itself if nothing failed;
    /// otherwise it stays up so the failed rows can be read.</summary>
    public static async Task<ModUpdateRunner.Summary> RunAsync(
        MainWindow host, PackDetail pack, IReadOnlyList<(PackMod Mod, ModVersion Target)> updates)
    {
        var card = new ModUpdateProgressDialog(pack, updates, App.State.Settings.EffectiveModDownloadConcurrency);
        _ = card.StartAsync();
        // No backdrop cancel: a stray click outside shouldn't abandon a half-finished batch.
        await host.ShowCardAsync(card, card.Result);
        return await card.Result;
    }

    private async Task StartAsync()
    {
        ModUpdateRunner.Summary summary;
        try
        {
            summary = await ModUpdateRunner.RunAsync(_jobs, _concurrency, _cts.Token);
        }
        catch (Exception ex)
        {
            summary = new ModUpdateRunner.Summary(0, new[] { ex.Message }, _cts.IsCancellationRequested);
        }

        _tick.Stop();
        RefreshOverall();
        CancelButton.Visibility = Visibility.Collapsed;
        FooterNote.Text = summary.Describe();

        // Close on success; after a failure, wait for the user to dismiss it.
        if (summary.Failed.Count == 0)
        {
            await Task.Delay(500);
            _tcs.TrySetResult(summary);
            return;
        }
        CloseButton.Visibility = Visibility.Visible;
        _pending = summary;
    }

    private ModUpdateRunner.Summary? _pending;

    private void RefreshOverall()
    {
        var total = _jobs.Count;
        if (total == 0) return;
        var finished = _jobs.Count(j => j.IsFinished);
        var running = _jobs.Count(j => j.IsRunning);
        // A running job contributes its own fraction, so the bar keeps moving between completions.
        var fraction = _jobs.Sum(j => j.IsFinished ? 1.0 : j.IsRunning && !j.IsIndeterminate ? j.Percent / 100.0 : 0.0) / total;

        OverallBar.Value = Math.Clamp(fraction * 100, 0, 100);
        OverallPercent.Text = $"{fraction * 100:0}%";
        OverallLabel.Text = finished >= total
            ? $"Finished {finished} of {total}"
            : $"{finished} of {total} done · {running} downloading";
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        CancelButton.IsEnabled = false;
        FooterNote.Text = "Stopping - downloads already under way will finish.";
    }

    private void OnClose(object sender, RoutedEventArgs e) =>
        _tcs.TrySetResult(_pending ?? new ModUpdateRunner.Summary(0, Array.Empty<string>(), true));
}

partial class ModUpdateProgressDialog
{
    /// <summary>For the XAML loader only.</summary>
    public ModUpdateProgressDialog(System.IServiceProvider _) { }
}
