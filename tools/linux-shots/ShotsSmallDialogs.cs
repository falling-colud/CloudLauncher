using Avalonia.Controls;
using Avalonia.Input;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the small dialogs: "small-color-category", "small-color-tag" (the colour picker
/// as a category and a tag open it), "small-delete-account" (the card, never submitted),
/// "small-account" (the page with its Delete Account entry), "small-settings" (the Minecraft section),
/// "small-mc-defaults" (the page) and "small-download-options" (the card).</summary>
public static class ShotsSmallDialogs
{
    public static bool TryRun(string name)
    {
        switch (name)
        {
            case "small-color-category":
                ShowCard(new ColorPickerCard("Colour for 'Magic'", "#CFAEFF", ["#E87D3E", "#3FB950", "#8A5CF6"]), name);
                return true;

            case "small-color-tag":
                ShowCard(new ColorPickerCard("Colour for 'Favourite'", "#E3B341", ["#E87D3E", "#3EC8C1"], allowNone: false), name);
                return true;

            case "small-delete-account":
            {
                var card = new AccountDeleteCard(passwordRequired: true);
                ShowCard(card, name);
                return true;
            }

            case "small-account":
                Shell.Navigate(new AccountPage(), clearHistory: true);
                Pump(1500);
                // Scroll to the end so the new entry is in the picture.
                foreach (var sv in Find<ScrollViewer>(Shell)) sv.ScrollToEnd();
                Pump(300);
                Shoot(name);
                return true;

            case "small-settings":
            {
                Shell.Navigate(new SettingsPage(), clearHistory: true);
                Pump(1500);
                Shoot(name);
                return true;
            }

            case "small-mc-defaults":
            {
                Shell.Navigate(new SettingsPage(), clearHistory: true);
                Pump(800);
                var page = new MinecraftDefaultsPage();
                Shell.Navigate(page);
                Pump(1200);
                Shoot(name + "-1");
                foreach (var sv in Find<ScrollViewer>(page)) sv.ScrollToEnd();
                Pump(400);
                Shoot(name + "-2");
                // A change must reach the stored defaults.
                var fov = Find<Slider>(page).First();
                fov.Value = 90;
                Pump(300);
                Log("mc defaults fov saved = " + App.State.Settings.McDefaults.Fov);
                return true;
            }

            case "small-download-options":
            {
                var packs = Await(App.State.Api.ListPacksAsync(), 5000);
                var id = packs?.FirstOrDefault()?.Id;
                if (id is { } packId)
                {
                    App.State.ModMetadata.AddCategory(packId, "Magic", "#CFAEFF");
                    App.State.ModMetadata.AddCategory(packId, "Tech", "#3EC8C1");
                }
                ShowCard(new ModDownloadOptionsCard("Create", id), name);
                return true;
            }
        }
        return false;
    }

    private static void ShowCard(Control card, string name)
    {
        Shell.Navigate(new SettingsPage(), clearHistory: true);
        Pump(600);
        var closed = new TaskCompletionSource<bool>();
        Task result = card switch
        {
            ColorPickerCard c => c.Result,
            AccountDeleteCard d => d.Result,
            ModDownloadOptionsCard m => m.Result,
            _ => closed.Task
        };
        _ = result.ContinueWith(_ => closed.TrySetResult(true));
        var task = Shell.ShowCardAsync(card, closed.Task, () => closed.TrySetResult(true));
        Pump(1200);
        Shoot(name);
        if (card is AccountDeleteCard)
        {
            foreach (var box in Find<TextBox>(card)) if (box.PasswordChar != '\0') box.Text = "secret";
            foreach (var box in Find<TextBox>(card)) if (box.PasswordChar == '\0') box.Text = "DELETE";
            Pump(400);
            Shoot(name + "-typed");
        }
        // Escape closes the top card, as it does for the user; the next scenario starts clean.
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Escape
        });
        Pump(300);
        _ = task;
    }

    private static T? Await<T>(Task<T> t, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!t.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return t.IsCompletedSuccessfully ? t.Result : default;
    }
}
