// Ported from CloudLauncher/Views/ShaderPackListView.xaml.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using DependencyObject = Avalonia.AvaloniaObject;
using Key = Avalonia.Input.Key;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using MenuItem = Avalonia.Controls.MenuItem;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;
using Separator = Avalonia.Controls.Separator;
using SizeChangedEventArgs = Avalonia.Controls.SizeChangedEventArgs;
using ToggleButton = Avalonia.Controls.Primitives.ToggleButton;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using Microsoft.Win32;

namespace CloudLauncher.Views;

/// <summary>
/// The pack page's Shaders tab: the shader packs in this instance's <c>shaderpacks</c> folders, with
/// the one its shader loader is set to use switched on.
/// </summary>
/// <remarks>
/// <para>An instance has one shader slot, so switching a pack on switches the previous one off, and
/// switching the active one off turns shaders off (<see cref="ShaderPackService.SetActiveShader"/>
/// writes Iris' or OptiFine's own config).</para>
/// <para>The Shaders page in the sidebar is the library across every instance; this tab is the same
/// files seen from one instance, as the Resources tab is for resource packs.</para>
/// </remarks>
public partial class ShaderPackListView : UserControl
{
    private PackDetail? _pack;
    private Window? _ownerWindow;
    private readonly ObservableCollection<ShaderPackInfo> _rows = new();
    private readonly PageState _state;
    private ShaderLoader _loader;
    private int _scanGeneration;

    /// <summary>The store browser this tab opened last, so a second Browse does not hear the first one.</summary>
    private ShaderBrowserView? _browser;

    /// <summary>Set when the tab leaves the screen: another tab, or the store pushed over the page in
    /// the side panel. Its folder is read again when it comes back.</summary>
    private bool _stale;

    /// <summary>The page's wording for one instance rather than all of them.</summary>
    private static readonly PageCopy InstanceCopy = PageCopy.Shaders with
    {
        LoadingLine = "Reading this instance's shaderpacks folder.",
        EmptyTitle = "No shader packs",
        EmptyBody = "Browse the store, import a zip or drop one onto this list."
    };

    public ShaderPackListView()
    {
        InitializeComponent();
        ShaderGrid.WpfItemsSource = _rows;
        _state = new PageState(ShaderGrid, PageStateHost, nameof(ShaderPackListView))
            .Copy(InstanceCopy)
            .Slots(null, StatusLabel)
            .DisableWhileBusy(RefreshButton);
        _state.RetryRequested += () => _ = ScanAsync();
        this.Unloaded += (_, _) => _stale = true;
        this.Loaded += (_, _) =>
        {
            if (!_stale || _pack is null) return;
            _stale = false;
            _ = ScanAsync();
        };
    }

    public void Load(PackDetail pack, Window owner)
    {
        _pack = pack;
        _ownerWindow = owner;
        _stale = false;
        // The store opens in the launcher's side panel, which the game window does not have.
        BrowseButton.Visibility = owner is MainWindow ? Visibility.Visible : Visibility.Collapsed;
        _ = ScanAsync();
    }

    // ── scan ──────────────────────────────────────────────────────────────────

    /// <summary>Lists both shaderpacks folders (the synced one and this PC's own) and which pack the
    /// loader is set to, and works out whether the instance has a loader at all.</summary>
    private async Task ScanAsync()
    {
        if (_pack is null) return;
        var pack = _pack;
        var generation = ++_scanGeneration;
        _state.Begin(InstanceCopy.LoadingLine);
        try
        {
            var (shaders, loader) = await Task.Run(() =>
            (
                App.State.Shaders.ScanPack(pack.Id, pack.Name)
                    .OrderByDescending(s => s.IsActive)
                    .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                App.State.Shaders.DetectLoader(pack.Id, pack.Name)
            ));
            if (generation != _scanGeneration) return;

            _loader = loader;
            NoLoaderBar.Visibility = loader == ShaderLoader.None ? Visibility.Visible : Visibility.Collapsed;
            _rows.Clear();
            foreach (var s in shaders) _rows.Add(s);
            var active = shaders.FirstOrDefault(s => s.IsActive);
            _state.Content(_rows.Count, note: _rows.Count == 0 ? null
                : active is null ? "Shaders are off." : $"Using {active.DisplayName}.");
        }
        catch (Exception ex)
        {
            if (generation == _scanGeneration) _state.Error("The shaderpacks folder could not be read.", ex);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = ScanAsync();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            _ = ScanAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ShaderGrid.SelectedItem is ShaderPackInfo shader)
        {
            _ = DeleteAsync(shader);   // asks first
            e.Handled = true;
        }
    }

    /// <summary>Drops the Size column first when the tab sits in the narrow side panel.</summary>
    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) SizeColumn.Visibility = e.NewSize.Width < 340 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── switching ─────────────────────────────────────────────────────────────

    private async void OnToggleActive(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: ShaderPackInfo shader } toggle) return;
        var wanted = toggle.IsChecked == true;
        // The rescan draws the real state; until then the switch stays where it was.
        toggle.IsChecked = shader.IsActive;
        await SetActiveAsync(shader, wanted);
    }

    /// <summary>
    /// Makes <paramref name="shader"/> the pack this instance loads, or turns shaders off.
    /// </summary>
    /// <remarks>Asks first where nothing would read the setting (no loader) and while the game runs (the
    /// loader rewrites its config as it closes), as the Shaders page does.</remarks>
    private async Task SetActiveAsync(ShaderPackInfo shader, bool wanted)
    {
        if (_pack is null || wanted == shader.IsActive) return;
        try
        {
            if (wanted && _loader == ShaderLoader.None
                && !await AppDialog.ConfirmAsync(_ownerWindow, "No shader loader",
                    $"Nothing in {_pack.Name} can load a shader pack. Set it anyway?",
                    "Set it anyway", "Cancel"))
                return;
            if (App.State.Instances.IsBusy(_pack.Id)
                && !await AppDialog.ConfirmAsync(_ownerWindow, "Minecraft is running",
                    "The change applies the next time the game starts, and the game may write over it. Do it anyway?",
                    "Do it anyway", "Cancel", danger: true))
                return;

            App.State.Shaders.SetActiveShader(_pack.Id, wanted ? shader.FileName : null);
            await ScanAsync();
            _state.Note(wanted ? $"Using {shader.DisplayName} from the next start." : "Shaders are off.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ShaderPackListView), ex);
            _state.Note("The shader pack could not be switched.");
        }
    }

    // ── adding ────────────────────────────────────────────────────────────────

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (_pack is null || _ownerWindow is not MainWindow main) return;
        if (_browser is not null) _browser.Installed -= OnBrowserInstalled;
        _browser = main.OpenShaderBrowserForPack(SummaryOf(_pack));
        _browser.Installed += OnBrowserInstalled;
    }

    private void OnBrowserInstalled(Guid packId)
    {
        if (packId == _pack?.Id) this.Dispatcher.Invoke(() => _ = ScanAsync());
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_pack is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select shader pack zips",
            Filter = "Shader pack zip (*.zip)|*.zip|All files|*",
            Multiselect = true
        };
        if (dlg.ShowDialog(_ownerWindow) != true) return;
        await ImportAsync(dlg.FileNames);
    }

    private void OnGridDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnGridDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Dropped(e) is { Count: > 0 } files) await ImportAsync(files);
    }

    /// <summary>Zips and unpacked pack folders, the two shapes a shader loader reads.</summary>
    private static List<string> Dropped(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths.Where(p => Directory.Exists(p) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<string>();

    /// <summary>Copies the packs in. One already here of the same name is kept, and the new copy is
    /// numbered (see <see cref="ShaderPackService.Install"/>).</summary>
    private async Task ImportAsync(IReadOnlyList<string> files)
    {
        if (_pack is null) return;
        try
        {
            foreach (var file in files) await App.State.Shaders.InstallAsync(_pack.Id, file);
            await ScanAsync();
            _state.Note(files.Count == 1 ? $"Added {Path.GetFileName(files[0])}." : $"Added {files.Count} shader packs.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ShaderPackListView), ex);
            _state.Note("The shader pack could not be added.");
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_pack is null) return;
        try
        {
            var dir = App.State.Shaders.FolderFor(_pack.Id);
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) _state.Note("The shaderpacks folder could not be opened.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ShaderPackListView), ex);
            _state.Note("The shaderpacks folder could not be opened.");
        }
    }

    // ── row menu ──────────────────────────────────────────────────────────────

    private void OnGridPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is not DataGridRow row) continue;
            ShaderGrid.SelectedItem = row.Item;
            return;
        }
    }

    /// <summary>Right-click on a row: use or turn off, show the file, delete.</summary>
    private void OnGridRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ShaderGrid.SelectedItem is not ShaderPackInfo shader) return;
        var menu = new ContextMenu { PlacementTarget = ShaderGrid };
        menu.Items.Add(Item(shader.IsActive ? "Turn off" : "Use", () => _ = SetActiveAsync(shader, !shader.IsActive)));
        menu.Items.Add(Item("Show in folder", () =>
        {
            if (Path.GetDirectoryName(shader.FilePath) is not { } dir || !SafeLaunch.OpenFolder(dir))
                _state.Note("The folder could not be opened.");
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete...", () => _ = DeleteAsync(shader)));
        menu.IsOpen = true;
        e.Handled = true;

        static MenuItem Item(string header, Action onClick)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => onClick();
            return item;
        }
    }

    private async Task DeleteAsync(ShaderPackInfo shader)
    {
        if (!await AppDialog.ConfirmAsync(_ownerWindow, "Delete shader pack",
                $"Delete {shader.FileName}?", "Delete", "Cancel", danger: true))
            return;
        try
        {
            await App.State.Shaders.DeleteAsync(shader);
            await ScanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ShaderPackListView), ex);
            _state.Note("The shader pack could not be deleted.");
        }
    }

    private static PackSummary SummaryOf(PackDetail pack) => new(
        pack.Id, pack.Name, pack.Description, pack.OwnerId, pack.OwnerUsername, pack.Visibility,
        pack.IsShared, pack.IsEmpty, pack.MinecraftVersion, pack.Loader, pack.LoaderVersion,
        pack.CreatedAt, pack.UpdatedAt, pack.EffectivePermissions, pack.Summary);
}
