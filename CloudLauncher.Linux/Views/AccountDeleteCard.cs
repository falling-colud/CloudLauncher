using System.Net;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The in-page "delete account" card (the Windows launcher's AccountDeleteCard), shown via
/// <c>MainWindow.ShowCardAsync</c>.</summary>
/// <remarks>
/// Delete stays disabled until DELETE is typed, which the server also checks. The password is required
/// if this computer has seen the account use one; a Google account may have none, and the server says
/// when one is needed. It is read once when Delete is pressed and never stored. <see cref="Result"/>
/// completes with true only when the server deleted the account, by which point this computer is signed
/// out.
/// </remarks>
public sealed class AccountDeleteCard : UserControl
{
    private const string ConfirmWord = "DELETE";

    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly bool _passwordRequired;
    private readonly TextBox _password = new() { PasswordChar = '•', Padding = new(8, 6) };
    private readonly TextBox _confirm = new() { Padding = new(8, 6) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0), IsVisible = false };
    private readonly Button _cancelButton = new() { Content = "Cancel", HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _deleteButton = new() { Content = "Delete Account", IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Center };
    private bool _busy;

    public AccountDeleteCard(bool passwordRequired)
    {
        _passwordRequired = passwordRequired;
        Focusable = true;

        var title = new TextBlock { Text = "Delete Account", TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("h2");
        var body = new TextBlock
        {
            Text = "This deletes your CloudLauncher account. Instances, hosted content and teams you own are deleted too, for everyone who uses them.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0)
        };
        body.Classes.Add("muted");
        var undone = new TextBlock
        {
            Text = "This cannot be undone.", FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0)
        };
        undone.Classes.Add("danger");
        var files = new TextBlock { Text = "Files on this computer are not touched.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
        files.Classes.Add("caption");

        var passwordLabel = new TextBlock
        {
            Text = passwordRequired ? "Password" : "Password (leave it empty if you only sign in with Google)",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 16, 0, 4)
        };
        passwordLabel.Classes.Add("caption");

        var confirmLabel = new TextBlock { Margin = new(0, 12, 0, 4) };
        confirmLabel.Classes.Add("caption");
        confirmLabel.Inlines = new InlineCollection
        {
            new Run("Type "),
            new Run(ConfirmWord) { FontWeight = FontWeight.SemiBold },
            new Run(" to confirm")
        };

        _error.Classes.Add("danger");
        _cancelButton.Classes.Add("ghost");
        _cancelButton.Click += (_, _) => Cancel();
        _deleteButton.Classes.Add("destructive");
        _deleteButton.Click += (_, _) => OnSubmit();
        _confirm.TextChanged += (_, _) =>
        {
            HideError();
            _deleteButton.IsEnabled = Confirmed && !_busy;
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new(0, 20, 0, 0), Children = { _cancelButton, _deleteButton }
        };
        var card = new Border
        {
            Width = 440,
            Child = new StackPanel { Children = { title, body, undone, files, passwordLabel, _password, confirmLabel, _confirm, _error, buttons } }
        };
        card.Classes.Add("dialog");
        Content = card;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { Cancel(); e.Handled = true; }
            else if (e.Key == Key.Enter && e.Source is not Button)
            {
                if (_deleteButton.IsEnabled) OnSubmit();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _password.Focus(), Avalonia.Threading.DispatcherPriority.Background);
    }

    public Task<bool> Result => _tcs.Task;

    /// <summary>Dismisses the card from outside (the backdrop click).</summary>
    public void Cancel()
    {
        if (!_busy) _tcs.TrySetResult(false);
    }

    private bool Confirmed => string.Equals((_confirm.Text ?? "").Trim(), ConfirmWord, StringComparison.Ordinal);

    private void HideError() => _error.IsVisible = false;

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }

    private async void OnSubmit()
    {
        if (_busy) return;
        try { await SubmitAsync(); }
        catch (SessionExpiredException)
        {
            // The shell has already gone back to the login screen; there is nothing left to delete from here.
            _tcs.TrySetResult(false);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { SetBusy(false); }
    }

    private async Task SubmitAsync()
    {
        if (!Confirmed) return;
        var password = _password.Text ?? "";
        if (_passwordRequired && password.Length == 0)
        {
            ShowError("Enter your password.");
            _password.Focus();
            return;
        }

        SetBusy(true);
        HideError();
        try
        {
            await App.State.Api.DeleteAccountAsync(
                new DeleteAccountRequest(password.Length == 0 ? null : password, ConfirmWord));
            _tcs.TrySetResult(true);
        }
        catch (ApiException ex)
        {
            ShowError(Describe(ex));
            _password.Focus();
        }
    }

    /// <summary>The server's own sentence when it sent one, otherwise a plain one for the status.</summary>
    private static string Describe(ApiException ex)
    {
        var sentence = ApiClient.ServerSentence(ex);
        return ex.Status switch
        {
            HttpStatusCode.NotFound => sentence ?? "This server cannot delete accounts yet.",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                sentence ?? "The server did not accept that password.",
            _ => sentence ?? ex.Message
        };
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _deleteButton.IsEnabled = !busy && Confirmed;
        _deleteButton.Content = busy ? "Deleting..." : "Delete Account";
        _cancelButton.IsEnabled = !busy;
    }
}
