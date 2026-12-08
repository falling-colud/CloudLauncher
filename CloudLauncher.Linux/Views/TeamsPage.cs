using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// Teams as a page of its own: page chrome around <see cref="SharingPeoplePanel"/>, which is also the
/// sharing page's People and teams tab. The Windows launcher's TeamsView. Reached from the Sharing page
/// (Back returns there).
/// </summary>
public sealed class TeamsPage : UserControl, IShellPage
{
    private readonly SharingPeoplePanel _panel = new() { HostProvidesPrimaryAction = true };
    private readonly Button _newTeam;

    public TeamsPage()
    {
        var back = IconBtn("", "Back", () => MainWindow.Current.GoBack());
        _newTeam = IconLabel("", "New Team", "primary", () => _panel.BeginCreateTeam(), "Create a team. The name only has to be unique among your own teams.");
        _panel.PrimaryActionAvailabilityChanged += (available, reason) =>
        {
            _newTeam.IsEnabled = available;
            ToolTip.SetTip(_newTeam, available ? "Create a team. The name only has to be unique among your own teams." : reason);
        };

        var head = new DockPanel { Margin = new Thickness(28, 22, 28, 0) };
        DockPanel.SetDock(_newTeam, Dock.Right);
        head.Children.Add(_newTeam);
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                back,
                new StackPanel { Children = { Text("Teams", "h1"), Text("Groups you can share instances, mods, worlds and packs with in one go.", "muted") } }
            }
        });
        var divider = Divider();
        divider.Margin = new Thickness(28, 16, 28, 0);
        _panel.Margin = new Thickness(28, 0, 28, 14);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(divider, 1);
        Grid.SetRow(_panel, 2);
        root.Children.Add(head);
        root.Children.Add(divider);
        root.Children.Add(_panel);
        Content = root;
    }

    public ShellNav Nav => ShellNav.Sharing;
}
