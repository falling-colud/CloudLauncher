using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>One rule of the rules card.</summary>
public sealed partial class InstanceRuleRow : ObservableObject
{
    public InstanceRuleRow(PackRule rule, bool readOnly)
    {
        _pattern = rule.Pattern;
        _actionIndex = (int)rule.Action;
        ReadOnly = readOnly;
    }

    [ObservableProperty] private string _pattern;
    [ObservableProperty] private int _actionIndex;
    /// <summary>How many of the instance's files this rule wins: a number, "none", "..." while counting,
    /// or empty when there is nothing to count against.</summary>
    [ObservableProperty] private string _matchLabel = "...";

    public bool ReadOnly { get; }
    public bool CanEdit => !ReadOnly;
    public RuleAction Action => (RuleAction)Math.Clamp(ActionIndex, 0, 2);
}

/// <summary>
/// The file rules of an instance as a card (the Windows launcher's PackRulesDialog): the patterns that
/// decide which files are shared, kept local or ignored, how many files each one wins, and a box that
/// answers what happens to one exact path. On a hosted instance the rules belong to its owner: a
/// collaborator only reads them. Changes are written when the card closes (and pushed to the server by
/// the owner of a shared instance).
/// </summary>
public partial class InstanceFilesRulesCard : UserControl
{
    private readonly string _packRoot;
    private readonly Guid? _packId;
    private readonly bool _isOwner;
    private readonly ObservableCollection<InstanceRuleRow> _rows = new();
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly DispatcherTimer _recount = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _recountStamp;
    private bool _dirty;

    /// <summary>For the XAML previewer only.</summary>
    public InstanceFilesRulesCard() : this("", "Instance", null, false) { }

    /// <param name="packId">Set when the instance is shared (the owner's changes go to the server).</param>
    public InstanceFilesRulesCard(string packRoot, string packName, Guid? packId, bool isOwner)
    {
        InitializeComponent();
        _packRoot = packRoot;
        _packId = packId;
        _isOwner = isOwner;
        TitleText.Text = $"File Rules: {packName}";
        RuleList.ItemsSource = _rows;
        TestPathBox.TextChanged += (_, _) => OnTestPathChanged();
        NewPatternBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            OnAddRule(null, new RoutedEventArgs());
        };
        _recount.Tick += (_, _) =>
        {
            _recount.Stop();
            _ = RecountAsync();
        };
        if (packRoot.Length == 0) return;

        foreach (var r in App.State.Rules.Load(packRoot)) AddRow(r);
        if (ReadOnlyForMe)
        {
            NewPatternBox.IsEnabled = false;
            NewActionBox.IsEnabled = false;
            AddButton.IsEnabled = false;
            ResetButton.IsEnabled = false;
            StatusLabel.Text = "File rules for a hosted instance are set by its owner.";
        }
        _ = RecountAsync();
    }

    /// <summary>True when edits here would only ever be written to this computer: on a hosted instance the
    /// rules are the owner's, and the next sync would overwrite a collaborator's changes.</summary>
    private bool ReadOnlyForMe => _packId.HasValue && !_isOwner;

    private string GameDir => Path.Combine(_packRoot, "game");

    /// <summary>Shows the card over the page; the rules are saved when it closes.</summary>
    public static async Task ShowAsync(string packRoot, string packName, Guid? packId, bool isOwner)
    {
        var card = new InstanceFilesRulesCard(packRoot, packName, packId, isOwner);
        await MainWindow.Current.ShowCardAsync(card, card._done.Task, () => card.Close());
        card.Save();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void Close() => _done.TrySetResult(true);

    private void AddRow(PackRule rule)
    {
        var row = new InstanceRuleRow(rule, ReadOnlyForMe);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(InstanceRuleRow.Pattern) or nameof(InstanceRuleRow.ActionIndex))
            {
                _dirty = true;
                _recount.Stop();
                _recount.Start();
                OnTestPathChanged();
            }
        };
        _rows.Add(row);
    }

    private List<PackRule> Snapshot() =>
        _rows.Select(r => new PackRule { Pattern = r.Pattern, Action = r.Action }).ToList();

    private void Save()
    {
        if (ReadOnlyForMe || !_dirty) return;
        var rules = Snapshot().Where(r => r.Pattern.Trim().Length > 0).ToList();
        App.State.Rules.Save(_packRoot, rules);
        _dirty = false;
        // Pushed so every collaborator gets the updated rules.
        if (_packId.HasValue && _isOwner) _ = PushAsync(_packId.Value, rules);
    }

    private static async Task PushAsync(Guid packId, List<PackRule> rules)
    {
        try
        {
            await App.State.Api.PushPackRulesAsync(packId, PackRuleService.ToShared(rules));
            MainWindow.Current.Toast("Rules saved and synced to the server.");
        }
        catch (Exception ex)
        {
            MainWindow.Current.Toast($"Saved here, but the server sync failed: {ex.Message}", danger: true);
        }
    }

    /// <summary>Fills in how many files each rule actually wins. A premature zero would mean "matches
    /// nothing", so "..." shows until the walk returns.</summary>
    private async Task RecountAsync()
    {
        var stamp = ++_recountStamp;
        foreach (var row in _rows) row.MatchLabel = "...";
        var gameDir = GameDir;
        if (!Directory.Exists(gameDir))
        {
            foreach (var row in _rows) row.MatchLabel = "";
            StatusLabel.Text = "This instance has no game folder yet, so there is nothing to count against.";
            return;
        }
        var snapshot = Snapshot();
        try
        {
            var (counts, unmatched, total) = await Task.Run(() =>
            {
                var map = new Dictionary<PackRule, int>();
                var files = App.State.Packs.ListRelativeFiles(gameDir);
                var none = 0;
                foreach (var rel in files)
                {
                    var match = App.State.Rules.Match(rel, snapshot);
                    if (match.Rule is null) { none++; continue; }
                    map[match.Rule] = map.GetValueOrDefault(match.Rule) + 1;
                }
                return (snapshot.Select(r => map.GetValueOrDefault(r)).ToList(), none, files.Count);
            });
            if (stamp != _recountStamp) return;
            for (var i = 0; i < _rows.Count && i < counts.Count; i++)
                _rows[i].MatchLabel = counts[i] == 0 ? "none" : counts[i].ToString("N0");
            var note = unmatched > 0
                ? $"{total:N0} file(s) in this instance · {unmatched:N0} match no rule and stay on this computer."
                : $"{total:N0} file(s) in this instance · every one is covered by a rule.";
            StatusLabel.Text = ReadOnlyForMe ? "File rules for a hosted instance are set by its owner. " + note : note;
        }
        catch (Exception ex)
        {
            AppLog.LogError("rules.count", ex);
            if (stamp != _recountStamp) return;
            foreach (var row in _rows) row.MatchLabel = "";
            StatusLabel.Text = "Could not read the instance to count matches. The details are in the launcher log.";
        }
    }

    /// <summary>Answers what happens to this exact path against the rules as they stand now.</summary>
    private void OnTestPathChanged()
    {
        var path = (TestPathBox.Text ?? "").Trim().Replace('\\', '/').TrimStart('/');
        if (path.Length == 0) { TestResultLabel.Text = ""; return; }
        var match = App.State.Rules.Match(path, Snapshot());
        if (match.Rule is null)
        {
            TestResultLabel.Text = "No rule matches. It stays on this computer and is never uploaded.";
            return;
        }
        var outcome = match.Action switch
        {
            RuleAction.Shared => "uploaded with this instance",
            RuleAction.Ignored => "never uploaded and never downloaded",
            _ => "kept on this computer"
        };
        var privately = PrivateAssetPolicy.IsPrivate(path, App.State.Settings)
            ? " Held back from upload anyway: it is a private path."
            : "";
        TestResultLabel.Text = $"'{match.Rule.Pattern}' wins: {outcome}.{privately}";
    }

    private void OnAddRule(object? sender, RoutedEventArgs e)
    {
        if (ReadOnlyForMe) return;
        var pattern = (NewPatternBox.Text ?? "").Trim();
        if (pattern.Length == 0) { StatusLabel.Text = "Enter a pattern."; return; }
        var action = (RuleAction)Math.Clamp(NewActionBox.SelectedIndex, 0, 2);

        // With two rules for the same pattern the earlier one always wins, so replace rather than add a
        // dead duplicate.
        if (_rows.FirstOrDefault(r => string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            existing.ActionIndex = (int)action;
            NewPatternBox.Text = "";
            StatusLabel.Text = $"Updated the existing rule for '{pattern}'.";
            return;
        }
        AddRow(new PackRule { Pattern = pattern, Action = action });
        NewPatternBox.Text = "";
        StatusLabel.Text = "";
        _dirty = true;
        _recount.Stop();
        _recount.Start();
    }

    private async void OnDeleteRule(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not InstanceRuleRow row) return;
        try
        {
            // On a shared instance a removed rule reaches every collaborator, so ask first.
            if (_packId.HasValue && _isOwner &&
                !await MainWindow.Current.ConfirmAsync("Remove Rule",
                    $"Remove the rule for '{row.Pattern}'?\n\nThis syncs to everyone who shares this instance.",
                    "Remove", "Cancel", danger: true))
                return;
            _rows.Remove(row);
            _dirty = true;
            _recount.Stop();
            _recount.Start();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Couldn't remove that rule: " + ex.Message;
        }
    }

    private async void OnResetDefaults(object? sender, RoutedEventArgs e)
    {
        try
        {
            var message = _packId.HasValue && _isOwner
                ? $"Replace all {_rows.Count} rules with the defaults?\n\nThis syncs to everyone who shares this instance."
                : $"Replace all {_rows.Count} rules with the defaults?";
            if (!await MainWindow.Current.ConfirmAsync("Reset Rules", message, "Reset", "Cancel", danger: true)) return;
            _rows.Clear();
            foreach (var r in PackRuleService.DefaultRules()) AddRow(r);
            _dirty = true;
            _recount.Stop();
            _recount.Start();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Couldn't reset the rules: " + ex.Message;
        }
    }
}
