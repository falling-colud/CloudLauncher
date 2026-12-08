using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The tabs of the file-management page, in the order they appear.</summary>
public enum FileManagementTab
{
    Files = 0,
    Editor = 1,
    Share = 2,
    Hosting = 3,
    Cleanup = 4,
    Compare = 5
}

/// <summary>
/// Everything you can do to one instance's files: browse, edit, share and sync, host, clean up, and compare with
/// another instance. Each tab's panel is built the first time the tab is shown and then kept, so the folder you
/// had open is still open when you come back.
/// </summary>
public sealed class FileManagementPage : UserControl, IShellPage
{
    private static readonly string[] Headers = ["Files", "Editor", "Share & Sync", "Hosting", "Cleanup", "Compare"];

    private readonly PackDetail _pack;
    private readonly TabControl _tabs = new();
    private readonly Grid[] _hosts = new Grid[6];
    private readonly Control?[] _panels = new Control?[6];
    private readonly bool[] _announced = new bool[6];
    private bool _ready;

    public ShellNav Nav => ShellNav.Instances;

    public FileManagementPage(PackDetail pack, FileManagementTab start = FileManagementTab.Files)
    {
        _pack = pack;

        var back = new Button { Content = "", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        back.Classes.Add("icon");
        ToolTip.SetTip(back, "Back");
        back.Click += async (_, _) => await GoBackAsync();

        var title = new TextBlock { Text = "File Management" };
        title.Classes.Add("h2");
        var name = new TextBlock { Text = pack.Name };
        name.Classes.Add("muted");
        var header = new DockPanel { Margin = new Thickness(20, 16, 20, 8) };
        DockPanel.SetDock(back, Dock.Left);
        header.Children.Add(back);
        header.Children.Add(new StackPanel { Children = { title, name } });

        var items = new List<TabItem>();
        for (var i = 0; i < Headers.Length; i++)
        {
            var host = new Grid();
            host.Children.Add(Note("Open this tab to load it."));
            _hosts[i] = host;
            items.Add(new TabItem { Header = Headers[i], Content = host });
        }
        _tabs.ItemsSource = items;
        _tabs.SelectedIndex = (int)start;
        _tabs.Margin = new Thickness(20, 0, 20, 16);
        _tabs.SelectionChanged += (_, e) =>
        {
            // An inner ComboBox's selection change bubbles up as this same event.
            if (e.Source is not TabControl || !_ready) return;
            AnnounceCurrentTab();
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_tabs);
        Content = root;

        _ready = true;
        AttachedToVisualTree += (_, _) => AnnounceCurrentTab();
    }

    /// <summary>Opens the file-management page for an instance on a particular tab.</summary>
    public static void OpenOn(PackDetail pack, FileManagementTab tab) =>
        MainWindow.Current.Navigate(new FileManagementPage(pack, tab));

    /// <summary>Switches to a tab, building it if this is its first show.</summary>
    public void ShowTab(FileManagementTab tab)
    {
        _tabs.SelectedIndex = (int)tab;
        AnnounceCurrentTab();
    }

    private async Task GoBackAsync()
    {
        try
        {
            if (_panels[(int)FileManagementTab.Editor] is FileEditorPanel { } editor && !await editor.ConfirmCloseAsync()) return;
        }
        catch (Exception ex) { AppLog.LogError("file-management", ex); }
        MainWindow.Current.GoBack();
    }

    private void SetTabContent(FileManagementTab tab, Control content)
    {
        var host = _hosts[(int)tab];
        host.Children.Clear();
        host.Children.Add(content);
        _panels[(int)tab] = content;
    }

    private void AnnounceCurrentTab()
    {
        var index = Math.Clamp(_tabs.SelectedIndex, 0, _announced.Length - 1);
        if (_announced[index]) return;
        _announced[index] = true;
        var tab = (FileManagementTab)index;
        Control panel;
        try { panel = BuildPanelFor(tab); }
        catch (Exception ex)
        {
            // A panel that throws in its constructor shouldn't take the page down; the other tabs still work.
            AppLog.LogError($"file-management.{tab}", ex);
            panel = Note("That tab could not be opened. The error is in the launcher log.");
        }
        SetTabContent(tab, panel);
    }

    private Control BuildPanelFor(FileManagementTab tab)
    {
        switch (tab)
        {
            case FileManagementTab.Files:
                var browser = new FileBrowserPanel();
                browser.Load(_pack);
                browser.OpenInEditorTab = path =>
                {
                    ShowTab(FileManagementTab.Editor);
                    if (_panels[(int)FileManagementTab.Editor] is FileEditorPanel editor) editor.OpenFile(path);
                };
                return browser;

            case FileManagementTab.Editor:
                return new FileEditorPanel(_pack.Id, _pack.Name);

            case FileManagementTab.Share when App.State.Api.IsLocalPack(_pack.Id):
                return new ScrollViewer
                {
                    Padding = new Thickness(20),
                    Content = new FileLocalNote(_pack.Id, async added =>
                    {
                        var share = new InstanceSharePage(await App.State.Api.GetPackAsync(added.Id), embedded: true);
                        SetTabContent(FileManagementTab.Share, share);
                    })
                };

            case FileManagementTab.Share:
                return new InstanceSharePage(_pack, embedded: true);

            case FileManagementTab.Hosting:
                return new ServerHostingPage(_pack, embedded: true);

            case FileManagementTab.Cleanup:
                return new FileCleanupPanel(_pack);

            case FileManagementTab.Compare:
                return new FileComparePanel(_pack);

            default:
                return Note("");
        }
    }

    private static TextBlock Note(string text)
    {
        var t = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.Classes.Add("muted");
        return t;
    }
}
