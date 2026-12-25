// Ported from CloudLauncher/Views/InputDialogCard.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using Key = Avalonia.Input.Key;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CloudLauncher.Animations;

namespace CloudLauncher.Views;

/// <summary>An in-window text prompt card (shown via <c>MainWindow.PromptAsync</c>). The result
/// task yields the entered text, or null if cancelled.</summary>
public partial class InputDialogCard : UserControl
{
    private readonly TaskCompletionSource<string?> _tcs = new();

    public InputDialogCard(string title, string label, string initial)
    {
        InitializeComponent();
        TitleText.Text = title;
        LabelText.Text = label;
        InputBox.Text = initial;
        this.Loaded += (_, _) =>
        {
            Animate.SlideFadeIn(this, 0, 14, 200);
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    public Task<string?> Result => _tcs.Task;

    public void Cancel() => _tcs.TrySetResult(null);

    private void OnOk(object sender, RoutedEventArgs e) => _tcs.TrySetResult(InputBox.WpfText);
    private void OnCancel(object sender, RoutedEventArgs e) => _tcs.TrySetResult(null);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { _tcs.TrySetResult(null); e.Handled = true; }
        else if (e.Key == Key.Enter) { _tcs.TrySetResult(InputBox.WpfText); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }
}

partial class InputDialogCard
{
    /// <summary>For the XAML loader only.</summary>
    public InputDialogCard(System.IServiceProvider _) { }
}
