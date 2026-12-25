// Ported from CloudLauncher/Views/ConfirmDeleteDialog.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using System.Windows;

namespace CloudLauncher.Views;

public partial class ConfirmDeleteDialog : Window
{
    /// <param name="isLocal">The instance is on this PC only, so deleting it removes its files too.</param>
    public ConfirmDeleteDialog(string packName, bool isOwner, bool isLocal = false)
    {
        InitializeComponent();
        PackNameLabel.Text = packName;

        if (isLocal)
        {
            BodyLabel.Text = "This instance is only on this PC, so deleting it deletes its files: mods, worlds, "
                             + "settings and everything else in its folder.";
            FilesNote.Text = "The folder goes to the trash, so it can be restored from there.";
            return;
        }

        if (isOwner) return;

        this.Title = "Remove instance";
        HeaderLabel.Text = "Remove this instance?";
        BodyLabel.Text =
            "This removes the pack from your instance list. The original pack and other users are not affected.";
        DeleteButton.Content = "Remove instance";
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        this.DialogResult = true;
        this.Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        this.DialogResult = false;
        this.Close();
    }
}

partial class ConfirmDeleteDialog
{
    /// <summary>For the XAML loader only.</summary>
    public ConfirmDeleteDialog(System.IServiceProvider _) { }
}
