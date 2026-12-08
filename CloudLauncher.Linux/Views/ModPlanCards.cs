using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The two cards over the planning board: picking a mod for a card (the Windows launcher's
/// ModPickerDialog) and writing a note.</summary>
internal static class ModPlanCards
{
    private static Button Make(string text, string cls)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Classes.Add(cls);
        return b;
    }

    /// <summary>A searchable list of mods; null when cancelled.</summary>
    public static async Task<PackMod?> PickModAsync(IReadOnlyList<PackMod> candidates, string title = "Add a mod card", string okText = "Add")
    {
        var done = new TaskCompletionSource<PackMod?>();
        var heading = new TextBlock { Text = title };
        heading.Classes.Add("h2");
        var search = new TextBox { Watermark = "Search mods", Margin = new Thickness(0, 12, 0, 8) };
        var list = new ListBox { Height = 320 };
        var ordered = candidates.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        void Fill()
        {
            var q = (search.Text ?? "").Trim();
            list.ItemsSource = ordered
                .Where(m => q.Length == 0 || m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(m => new ListBoxItem { Content = m.DisplayName, Tag = m })
                .ToList();
        }
        search.TextChanged += (_, _) => Fill();
        Fill();

        var add = Make(okText, "primary");
        var cancel = Make("Cancel", "ghost");
        add.Click += (_, _) => done.TrySetResult((list.SelectedItem as ListBoxItem)?.Tag as PackMod);
        cancel.Click += (_, _) => done.TrySetResult(null);
        list.DoubleTapped += (_, _) => { if ((list.SelectedItem as ListBoxItem)?.Tag is PackMod m) done.TrySetResult(m); };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (list.ItemCount > 0 && list.SelectedItem is null) list.SelectedIndex = 0;
            done.TrySetResult((list.SelectedItem as ListBoxItem)?.Tag as PackMod);
            e.Handled = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0), Children = { cancel, add } };
        var card = new Border { Width = 480, Child = new StackPanel { Children = { heading, search, list, row } } };
        card.Classes.Add("dialog");
        Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    /// <summary>A note's title and description; null when cancelled.</summary>
    public static async Task<(string Title, string Body)?> EditNoteAsync(string title, string body)
    {
        var done = new TaskCompletionSource<(string, string)?>();
        var heading = new TextBlock { Text = "Edit note" };
        heading.Classes.Add("h2");
        var titleLabel = new TextBlock { Text = "Title", Margin = new Thickness(0, 12, 0, 4) };
        titleLabel.Classes.Add("caption");
        var titleBox = new TextBox { Text = title };
        var bodyLabel = new TextBlock { Text = "Description", Margin = new Thickness(0, 12, 0, 4) };
        bodyLabel.Classes.Add("caption");
        var bodyBox = new TextBox { Text = body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150 };
        var ok = Make("Save", "primary");
        var cancel = Make("Cancel", "ghost");
        ok.Click += (_, _) => done.TrySetResult((titleBox.Text ?? "", bodyBox.Text ?? ""));
        cancel.Click += (_, _) => done.TrySetResult(null);
        titleBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            bodyBox.Focus();
            e.Handled = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0), Children = { cancel, ok } };
        var card = new Border { Width = 460, Child = new StackPanel { Children = { heading, titleLabel, titleBox, bodyLabel, bodyBox, row } } };
        card.Classes.Add("dialog");
        Dispatcher.UIThread.Post(() => titleBox.Focus(), DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }
}
