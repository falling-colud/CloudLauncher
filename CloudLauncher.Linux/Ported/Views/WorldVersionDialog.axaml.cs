// Ported from CloudLauncher/Views/WorldVersionDialog.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using System.Windows;

namespace CloudLauncher.Views;

/// <summary>Collects the version string and changelog for a hosted world upload.</summary>
public partial class WorldVersionDialog : Window
{
    public string Version { get; private set; } = "";
    public string? Changelog { get; private set; }

    /// <param name="subtitle">Names the world and the upload size, so the person can back out
    /// before a long upload starts.</param>
    public WorldVersionDialog(string subtitle, string suggestedVersion)
    {
        InitializeComponent();
        SubtitleLabel.Text = subtitle;
        VersionBox.Text = suggestedVersion;
        this.Loaded += (_, _) => { VersionBox.Focus(); VersionBox.SelectAll(); };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var version = VersionBox.WpfText.Trim();
        if (string.IsNullOrEmpty(version))
        {
            VersionBox.Focus();
            return; // keep the dialog open rather than guess a version
        }
        Version = version;
        Changelog = string.IsNullOrWhiteSpace(ChangelogBox.WpfText) ? null : ChangelogBox.WpfText.Trim();
        this.DialogResult = true;
        this.Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        this.DialogResult = false;
        this.Close();
    }
}

partial class WorldVersionDialog
{
    /// <summary>For the XAML loader only.</summary>
    public WorldVersionDialog(System.IServiceProvider _) { }
}
