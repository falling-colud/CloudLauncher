using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The two cards of the launcher-wide Mods page that the Windows ModsView shows as popups: the
/// default rules of one mod, and the picker for which instances get a mod.</summary>
internal static class ModsHubCards
{
    private static TextBlock Text(string text, string cls, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin ?? default };
        t.Classes.Add(cls);
        return t;
    }

    private static Button Btn(string text, bool primary)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (primary) b.Classes.Add("primary");
        return b;
    }

    private static Border Frame(Control body)
    {
        var frame = new Border { Width = 480, Child = body };
        frame.Classes.Add("dialog");
        return frame;
    }

    // ── default rules ────────────────────────────────────────────────────────

    /// <summary>Edits a default's rules. Returns the new policy, or null when cancelled.</summary>
    public static async Task<ContentDefaultPolicy?> RulesAsync(GlobalModRow row, IReadOnlyList<PackSummary> instances)
    {
        if (row.Library is not { } item) return null;
        var draft = App.State.ModLibrary.Rules(item.Key);
        var done = new TaskCompletionSource<ContentDefaultPolicy?>();

        var enabled = new CheckBox { Content = "Put this in every compatible instance automatically", IsChecked = draft.Enabled, Margin = new Thickness(0, 0, 0, 10) };
        var mc = new TextBox { Text = draft.McVersionsCsv ?? "", Watermark = "Any version", Margin = new Thickness(0, 4, 0, 10) };
        ToolTip.SetTip(mc, "1.21.1, or 1.21 for the whole family, or 1.21.* - empty means any");
        var loaders = new TextBox { Text = draft.LoadersCsv ?? "", Watermark = "Any loader", Margin = new Thickness(0, 4, 0, 10) };
        ToolTip.SetTip(loaders, "neoforge, fabric - empty means any");
        var keepLocal = new CheckBox { Content = "Keep on this machine (never upload to collaborators)", IsChecked = draft.KeepLocal, Margin = new Thickness(0, 0, 0, 8) };
        ToolTip.SetTip(keepLocal, "A shared instance's mods folder is uploaded; this holds your own copy back");
        var reach = Text("", "muted", new Thickness(0, 0, 0, 12));

        ContentDefaultPolicy Draft()
        {
            var d = draft.Clone();
            d.Enabled = enabled.IsChecked == true;
            d.McVersionsCsv = ContentDefaults.Join(ContentDefaults.Split(mc.Text));
            d.LoadersCsv = ContentDefaults.Join(ContentDefaults.Split(loaders.Text));
            d.KeepLocal = keepLocal.IsChecked == true;
            return d;
        }

        void UpdateReach()
        {
            var d = Draft();
            if (!d.Enabled)
            {
                reach.Text = "Switched off: the launcher still keeps this, and it is only placed by hand.";
                return;
            }
            var matched = instances.Where(i => ContentCompatibility.Matches(d, i, item, ShaderLoader.Iris, out _)).Select(i => i.Name).ToList();
            reach.Text = matched.Count == 0
                ? "No instance matches this rule yet."
                : matched.Count <= 6
                    ? $"Reaches {matched.Count} instance{(matched.Count == 1 ? "" : "s")}: {string.Join(", ", matched)}."
                    : $"Reaches {matched.Count} instances, including {string.Join(", ", matched.Take(6))}.";
        }
        enabled.IsCheckedChanged += (_, _) => UpdateReach();
        keepLocal.IsCheckedChanged += (_, _) => UpdateReach();
        mc.TextChanged += (_, _) => UpdateReach();
        loaders.TextChanged += (_, _) => UpdateReach();
        UpdateReach();

        var cancel = Btn("Cancel", false);
        var save = Btn("Save", true);
        cancel.Click += (_, _) => done.TrySetResult(null);
        save.Click += (_, _) => done.TrySetResult(Draft());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } };

        var title = new TextBlock { Text = "Default Rules", TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var name = Text(row.Mod.DisplayName, "muted", new Thickness(0, 0, 0, 8));
        var body = new StackPanel
        {
            Children =
            {
                title, name,
                Text("A default is placed into every instance these rules admit, and taken back out of the ones they stop admitting. An instance can still turn it off for itself.", "caption", new Thickness(0, 0, 0, 12)),
                enabled,
                Text("Minecraft versions", "caption"), mc,
                Text("Loaders", "caption"), loaders,
                keepLocal, reach, buttons
            }
        };
        return await MainWindow.Current.ShowCardAsync(Frame(body), done.Task, () => done.TrySetResult(null));
    }

    // ── which instances ──────────────────────────────────────────────────────

    /// <summary>One instance in the picker.</summary>
    public sealed class Pick
    {
        public required PackSummary Instance { get; init; }
        public required string Detail { get; init; }
        public required string Tip { get; init; }
        public bool CanChoose { get; init; } = true;
        public bool Chosen { get; set; }
    }

    /// <summary>Asks which instances should get something. Returns the ticked ones the user may choose,
    /// or null when cancelled.</summary>
    public static async Task<List<PackSummary>?> PickInstancesAsync(string heading, string intro, IReadOnlyList<Pick> picks,
        string applyLabel, Func<int, string> reach, bool allowNone = false)
    {
        var done = new TaskCompletionSource<List<PackSummary>?>();
        var apply = Btn(applyLabel, true);
        var cancel = Btn("Cancel", false);
        var reachLabel = Text("", "muted", new Thickness(0, 10, 0, 12));
        var list = new StackPanel { Spacing = 8 };

        void Update()
        {
            var n = picks.Count(p => p.Chosen && p.CanChoose);
            apply.IsEnabled = allowNone || n > 0;
            reachLabel.Text = reach(n);
        }

        foreach (var p in picks)
        {
            var box = new CheckBox
            {
                IsChecked = p.Chosen,
                IsEnabled = p.CanChoose,
                Content = new StackPanel
                {
                    Margin = new Thickness(4, 0, 0, 0),
                    Children = { new TextBlock { Text = p.Instance.Name }, Text(p.Detail, "caption") }
                }
            };
            ToolTip.SetTip(box, p.Tip);
            var captured = p;
            box.IsCheckedChanged += (_, _) => { captured.Chosen = box.IsChecked == true; Update(); };
            list.Children.Add(box);
        }
        Update();

        cancel.Click += (_, _) => done.TrySetResult(null);
        apply.Click += (_, _) => done.TrySetResult(picks.Where(p => p.Chosen && p.CanChoose).Select(p => p.Instance).ToList());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } };
        var title = new TextBlock { Text = heading, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var body = new StackPanel
        {
            Children =
            {
                title,
                Text(intro, "muted", new Thickness(0, 4, 0, 12)),
                new ScrollViewer { MaxHeight = 280, Content = list },
                reachLabel, buttons
            }
        };
        return await MainWindow.Current.ShowCardAsync(Frame(body), done.Task, () => done.TrySetResult(null));
    }
}
