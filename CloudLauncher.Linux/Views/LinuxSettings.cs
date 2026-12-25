using Avalonia.Controls;
using Avalonia.LogicalTree;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The settings page as Windows has it, without the one card for something that is not here yet, and with the one button a
/// launcher that comes without an installer needs.</summary>
internal static class LinuxSettings
{
    private const string ButtonName = "AppMenuButton";

    public static void Install() => Control.LoadedEvent.AddClassHandler<SettingsPanel>((page, _) => Fit(page));

    private static void Fit(SettingsPanel page)
    {
        // The window that holds the game with the instance beside it: MinecraftHostWindow.
        var card = page.UseCustomGameWindowBox.GetLogicalAncestors().OfType<Control>().FirstOrDefault(c => c.Parent == page.SettingsStack);
        if (card is not null) page.SettingsStack.Children.Remove(card);

        var last = page.SettingsStack.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Content is "Report a problem");
        if (last?.Parent is not Panel row || row.Children.Any(c => c.Name == ButtonName) || !DesktopIntegration.IsSupported) return;
        var button = new Button { Name = ButtonName, Margin = last.Margin };
        button.Click += async (_, _) => await Toggle(page, button);
        Show(button);
        row.Children.Add(button);
    }

    private static void Show(Button button)
    {
        var there = DesktopIntegration.IsInstalled;
        button.Content = there ? "Remove from app menu" : "Add to app menu";
        var other = there && !DesktopIntegration.PointsHere ? DesktopIntegration.InstalledTarget : null;
        ToolTip.SetTip(button, other is not null ? $"The menu entry starts the copy in {Path.GetDirectoryName(other)}."
            : there ? "CloudLauncher is in your applications menu." : "Puts CloudLauncher in your applications menu.");
    }

    private static async Task Toggle(SettingsPanel page, Button button)
    {
        var remove = DesktopIntegration.IsInstalled;
        button.IsEnabled = false;
        try
        {
            await Task.Run(remove ? DesktopIntegration.Uninstall : DesktopIntegration.Install);
            page.StatusLabel.Text = remove ? "CloudLauncher is no longer in the app menu." : "CloudLauncher is in your app menu now.";
        }
        catch (Exception ex)
        {
            AppLog.LogError("desktop", ex);
            page.StatusLabel.Text = (remove ? "Could not remove the menu entry: " : "Could not add the menu entry: ") + ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
            Show(button);
        }
    }
}
