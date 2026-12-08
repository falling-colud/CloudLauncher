using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The small note popup: free text attached to one mod, saved to the modpack (ModMeta.Note in
/// game/.cloudlauncher/mods.json) so it syncs with everything else. Opened by a double-click on a mod
/// card of the planning board. Saves on close (click-away, Esc or the close button).</summary>
internal static class ModPlanNotePopup
{
    private static Flyout? _open;

    public static void Show(Control anchor, PackMod mod, Guid packId, PackModInventory inventory, Action? onSaved = null)
    {
        _open?.Hide(); // only one note is open at a time; opening another saves the first

        var original = mod.Meta.Note ?? "";
        var box = new TextBox
        {
            Text = original, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 132,
            Margin = new Thickness(0, 0, 0, 8), Watermark = "Why is this mod here? What still needs testing?",
            VerticalContentAlignment = VerticalAlignment.Top
        };

        var flyout = new Flyout { Placement = PlacementMode.Bottom, ShowMode = FlyoutShowMode.Transient };

        var name = new TextBlock { Text = mod.DisplayName, FontWeight = FontWeight.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { Text = "Note · saved to the modpack", FontSize = 10, Opacity = 0.65 };
        var clear = new Button { Content = "Clear", HorizontalAlignment = HorizontalAlignment.Left };
        clear.Classes.Add("link");
        clear.Click += (_, _) => { box.Text = ""; box.Focus(); };
        var hint = new TextBlock { Text = "Esc to save", FontSize = 10, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var footer = new Grid { Children = { clear, hint } };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { name, sub } };
        flyout.Content = new StackPanel { Width = 300, Children = { header, box, footer } };

        box.KeyDown += (_, e) =>
        {
            // Esc and Ctrl+Enter both commit. Plain Enter inserts a newline.
            if (e.Key == Key.Escape || (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Control) != 0))
            {
                flyout.Hide();
                e.Handled = true;
            }
        };
        flyout.Opened += (_, _) => { box.Focus(); box.CaretIndex = (box.Text ?? "").Length; };
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, flyout)) _open = null;
            var text = (box.Text ?? "").Trim();
            if (string.Equals(text, original.Trim(), StringComparison.Ordinal)) return;
            mod.Meta.Note = text.Length == 0 ? null : text;
            inventory.SaveMeta(packId, mod);
            onSaved?.Invoke();
        };
        _open = flyout;
        flyout.ShowAt(anchor);
    }
}
