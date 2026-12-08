using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The card shown where an instance's sharing controls would be, for an instance that is on this PC only: why
/// they are missing, and the one step that brings them (sign in, or add it to the account).
/// </summary>
public sealed class FileLocalNote : Border
{
    private readonly Guid _packId;
    private readonly Func<PackSummary, Task>? _onAdded;
    private readonly Button _action;
    private readonly TextBlock _status;

    /// <param name="onAdded">Run once the instance is on the account, to swap this card for the real controls.</param>
    public FileLocalNote(Guid packId, Func<PackSummary, Task>? onAdded = null)
    {
        _packId = packId;
        _onAdded = onAdded;
        Classes.Add("card");
        Margin = new Thickness(0, 0, 0, 14);
        Padding = new Thickness(22, 18);
        MaxWidth = 640;
        HorizontalAlignment = HorizontalAlignment.Left;

        var signedIn = App.State.Api.IsSignedIn;
        var title = new TextBlock { Text = "On This PC Only", Margin = new Thickness(0, 0, 0, 4) };
        title.Classes.Add("h3");
        var body = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16),
            Text = signedIn
                ? "This instance was made without a CloudLauncher account, so it lives on this PC only. Add it to your account to share it, invite people to it or sync it to your other PCs. Its files stay here until you choose to host them."
                : "This instance is not on a CloudLauncher account, so it can't be shared or synced. Playing, mods, worlds and everything else work the same. Sign in to add it to an account."
        };
        body.Classes.Add("muted");
        _action = new Button { Content = signedIn ? "Add to My Account" : "Sign In", HorizontalAlignment = HorizontalAlignment.Left };
        _action.Classes.Add("primary");
        _action.Click += async (_, _) => await OnActionAsync();
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        _status.Classes.Add("caption");
        Child = new StackPanel { Children = { title, body, _action, _status } };
    }

    private async Task OnActionAsync()
    {
        if (!App.State.Api.IsSignedIn)
        {
            MainWindow.Current.Navigate(new SignInPage(), clearHistory: true);
            return;
        }
        _action.IsEnabled = false;
        Say("Adding it to your account...", false);
        try
        {
            var added = await App.State.Api.AddLocalPackToAccountAsync(_packId);
            Say($"'{added.Name}' is on your account now.", false);
            if (_onAdded is not null) await _onAdded(added);
        }
        catch (ApiException ex)
        {
            AppLog.LogError(nameof(FileLocalNote), ex);
            Say("It could not be added: " + (ApiClient.ServerSentence(ex) ?? ex.Message), true);
            _action.IsEnabled = true;
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(FileLocalNote), ex);
            Say("It could not be added. The full error is in the launcher log.", true);
            _action.IsEnabled = true;
        }
    }

    private void Say(string text, bool error)
    {
        _status.Text = text;
        _status.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(error ? "DangerBrush" : "TextSecondaryBrush"));
        _status.IsVisible = true;
    }
}
