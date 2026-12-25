// Ported from CloudLauncher/Views/SimpleInputDialog.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using System.Windows;

namespace CloudLauncher.Views;

public partial class SimpleInputDialog : Window
{
    public string? Result { get; private set; }

    public SimpleInputDialog(string title, string prompt, string initialValue)
    {
        InitializeComponent();
        this.Title = title;
        TitleLabel.Text = title;
        PromptLabel.Content = prompt;
        InputBox.Text = initialValue ?? "";
        this.Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        Result = InputBox.WpfText;
        this.DialogResult = true;
        this.Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        this.DialogResult = false;
        this.Close();
    }
}

partial class SimpleInputDialog
{
    /// <summary>For the XAML loader only.</summary>
    public SimpleInputDialog(System.IServiceProvider _) { }
}
