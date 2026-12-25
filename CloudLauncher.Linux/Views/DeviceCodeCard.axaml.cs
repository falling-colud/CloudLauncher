using Avalonia.Interactivity;
using Avalonia.Threading;
using CloudLauncher.Animations;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The Microsoft sign-in code, where Windows opens a browser window of its own: the user opens microsoft.com/link here or
/// on a phone, types the code and signs in there. The card closes by itself once the launcher has the account.</summary>
public partial class DeviceCodeCard : System.Windows.Controls.UserControl
{
    private readonly DeviceCodePrompt _prompt = new("", "", default);
    private readonly TaskCompletionSource<bool> _closed = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>For the XAML loader only.</summary>
    public DeviceCodeCard() => InitializeComponent();

    public DeviceCodeCard(DeviceCodePrompt prompt) : this()
    {
        _prompt = prompt;
        Code.Text = prompt.UserCode;
        Address.Text = prompt.VerificationUri;
        Loaded += (_, _) => { Animate.SlideFadeIn(this, 0, 14, 200); OpenButton.Focus(); };
        _clock.Tick += (_, _) => TellTime();
        _clock.Start();
        TellTime();
    }

    /// <summary>Has every sign-in that needs the user show its code in the launcher's window.</summary>
    public static void Install() => DeviceCodeSignIn.CodeReady = (prompt, cancel) => Dispatcher.UIThread.InvokeAsync(() => { _ = Show(prompt, cancel); }).GetTask();

    public static async Task Show(DeviceCodePrompt prompt, CancellationTokenSource cancel)
    {
        if (System.Windows.Application.Current?.MainWindow is not MainWindow shell) { cancel.Cancel(); return; }
        var card = new DeviceCodeCard(prompt);
        void Done() => Dispatcher.UIThread.Post(() => card._closed.TrySetResult(true));
        DeviceCodeSignIn.Finished += Done;
        try
        {
            await shell.ShowCardAsync(card, card._closed.Task, card.Cancel);
            if (!card._closed.Task.Result) cancel.Cancel();
        }
        finally
        {
            card._clock.Stop();
            DeviceCodeSignIn.Finished -= Done;
        }
    }

    private void Cancel() => _closed.TrySetResult(false);

    /// <summary>A code that is about to run out says so.</summary>
    private void TellTime()
    {
        var left = _prompt.ExpiresAt - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) Status.Text = "The code expired. Cancel and start the sign-in again.";
        else if (string.IsNullOrEmpty(Status.Text) || Status.Text.StartsWith("The code works for", StringComparison.Ordinal))
            Status.Text = $"The code works for {(int)left.TotalMinutes}:{left.Seconds:00} more.";
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Cancel();

    private void OnCopy(object? sender, RoutedEventArgs e) => Status.Text = ClipboardHelper.TrySetText(_prompt.UserCode) ? "Copied." : "The code could not be copied.";

    private void OnOpen(object? sender, RoutedEventArgs e)
    {
        ClipboardHelper.TrySetText(_prompt.UserCode);
        Status.Text = SafeLaunch.OpenUrl(_prompt.VerificationUri)
            ? "The code is copied: paste it on the page that opened."
            : "Your browser could not be opened. Go to " + _prompt.VerificationUri + " and enter the code.";
    }
}
