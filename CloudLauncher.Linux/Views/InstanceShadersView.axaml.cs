using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The instance page's Shaders tab: the shader packs in this instance's <c>shaderpacks</c> folders,
/// with the one its shader loader is set to use switched on (the Windows launcher's ShaderPackListView).
/// </summary>
/// <remarks>An instance has one shader slot, so switching a pack on switches the previous one off, and
/// switching the active one off turns shaders off (<see cref="ShaderPackService.SetActiveShader"/> writes
/// Iris' or OptiFine's own config). The Shaders page in the sidebar is the library across every instance;
/// this tab is the same files seen from one instance.</remarks>
public partial class InstanceShadersView : UserControl
{
    private readonly PackDetail _pack;
    private List<ShaderPackInfo> _rows = new();
    private ShaderLoader _loader;
    private int _scanGeneration;
    private bool _scanned;
    private readonly ContextMenu _menu = new();

    /// <summary>For the XAML previewer only.</summary>
    public InstanceShadersView()
    {
        InitializeComponent();
        _pack = null!;
    }

    public InstanceShadersView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;

        ShaderList.ContextMenu = _menu;
        _menu.Opening += OnMenuOpening;
        StatePanel.RetryRequested += () => _ = ScanAsync();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ListBorder.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        ListBorder.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ListBorder.Classes.Set("dropTarget", false));
        ListBorder.AddHandler(DragDrop.DropEvent, OnDrop);
        // Back on the tab (or first shown): the folder is read again.
        AttachedToVisualTree += (_, _) => _ = ScanAsync(quiet: _scanned);
    }

    private void Say(string text) => StatusLabel.Text = text;

    // ── scan ──────────────────────────────────────────────────────────────────

    /// <summary>Lists both shaderpacks folders (the synced one and this PC's own) and which pack the
    /// loader is set to, and works out whether the instance has a loader at all.</summary>
    private async Task ScanAsync(bool quiet = false)
    {
        var pack = _pack;
        var generation = ++_scanGeneration;
        if (!quiet)
        {
            Say("Reading this instance's shaderpacks folder.");
            if (_rows.Count == 0) StatePanel.Loading("Reading this instance's shaderpacks folder.");
        }
        RefreshButton.IsEnabled = false;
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
            NoLoaderBar.IsVisible = loader == ShaderLoader.None;
            _rows = shaders;
            ShaderList.ItemsSource = _rows;
            _scanned = true;
            if (_rows.Count == 0)
            {
                StatePanel.Empty("No shader packs", "Browse the store, import a zip or drop one onto this list.");
                Say("");
            }
            else
            {
                StatePanel.Hide();
                var active = shaders.FirstOrDefault(s => s.IsActive);
                Say(active is null ? "Shaders are off." : $"Using {active.DisplayName}.");
            }
        }
        catch (Exception ex)
        {
            if (generation != _scanGeneration) return;
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("");
            StatePanel.Error("The shaderpacks folder could not be read.", "The full error is in the launcher log.");
        }
        finally
        {
            if (generation == _scanGeneration) RefreshButton.IsEnabled = true;
        }
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = ScanAsync();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            _ = ScanAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ShaderList.IsKeyboardFocusWithin && ShaderList.SelectedItem is ShaderPackInfo shader)
        {
            _ = DeleteAsync(shader);   // asks first
            e.Handled = true;
        }
    }

    // ── switching ─────────────────────────────────────────────────────────────

    private void OnToggleActive(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: ShaderPackInfo shader } toggle) return;
        var wanted = toggle.IsChecked == true;
        // Equal means the binding is catching up, not a click.
        if (wanted == shader.IsActive) return;
        // The rescan draws the real state; until then the switch stays where it was.
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, shader.IsActive);
        _ = SetActiveAsync(shader, wanted);
    }

    /// <summary>Makes <paramref name="shader"/> the pack this instance loads, or turns shaders off.
    /// Asks first where nothing would read the setting (no loader) and while the game runs (the loader
    /// rewrites its config as it closes), as the Shaders page does.</summary>
    private async Task SetActiveAsync(ShaderPackInfo shader, bool wanted)
    {
        if (wanted == shader.IsActive) return;
        try
        {
            if (wanted && _loader == ShaderLoader.None
                && !await MainWindow.Current.ConfirmAsync("No shader loader",
                    $"Nothing in {_pack.Name} can load a shader pack. Set it anyway?",
                    "Set It Anyway", "Cancel"))
                return;
            if (App.State.Instances.IsBusy(_pack.Id)
                && !await MainWindow.Current.ConfirmAsync("Minecraft is running",
                    "The change applies the next time the game starts, and the game may write over it. Do it anyway?",
                    "Do It Anyway", "Cancel", danger: true))
                return;

            App.State.Shaders.SetActiveShader(_pack.Id, wanted ? shader.FileName : null);
            await ScanAsync();
            Say(wanted ? $"Using {shader.DisplayName} from the next start." : "Shaders are off.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("The shader pack could not be switched.");
        }
    }

    // ── adding ────────────────────────────────────────────────────────────────

    /// <summary>The Linux launcher has no shader pack browser yet: the store's website opens for this
    /// instance's Minecraft version.</summary>
    private void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (!SafeLaunch.OpenUrl(InstanceTabsUi.StoreUrl("shaders", _pack.MinecraftVersion)))
            Say("Your browser could not be opened.");
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await InstanceTabsUi.PickZipsAsync(this, "Select shader pack zips");
            if (files.Count > 0) await ImportAsync(files);
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("The shader pack could not be added.");
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var ok = InstanceTabsUi.CarriesFiles(e) && Dropped(e).Count > 0;
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        ListBorder.Classes.Set("dropTarget", ok);
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        ListBorder.Classes.Set("dropTarget", false);
        e.Handled = true;
        if (Dropped(e) is { Count: > 0 } files) await ImportAsync(files);
    }

    /// <summary>Zips and unpacked pack folders, the two shapes a shader loader reads.</summary>
    private static List<string> Dropped(DragEventArgs e) => InstanceTabsUi.DroppedPaths(e)
        .Where(p => Directory.Exists(p) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Copies the packs in. One already here of the same name is kept, and the new copy is
    /// numbered (see <see cref="ShaderPackService.Install"/>).</summary>
    private async Task ImportAsync(IReadOnlyList<string> files)
    {
        try
        {
            foreach (var file in files) await App.State.Shaders.InstallAsync(_pack.Id, file);
            await ScanAsync();
            Say(files.Count == 1 ? $"Added {Path.GetFileName(files[0])}." : $"Added {files.Count} shader packs.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("The shader pack could not be added.");
        }
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = App.State.Shaders.FolderFor(_pack.Id);
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) Say("The shaderpacks folder could not be opened.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("The shaderpacks folder could not be opened.");
        }
    }

    // ── row menu ──────────────────────────────────────────────────────────────

    /// <summary>Right-click on a row: use or turn off, show the file, delete.</summary>
    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (ShaderList.SelectedItem is not ShaderPackInfo shader)
        {
            e.Cancel = true;
            return;
        }
        var items = _menu.Items;
        items.Clear();
        items.Add(InstanceTabsUi.MenuItem(shader.IsActive ? "Turn Off" : "Use",
            () => _ = SetActiveAsync(shader, !shader.IsActive)));
        items.Add(InstanceTabsUi.MenuItem("Show in Folder", () =>
        {
            if (Path.GetDirectoryName(shader.FilePath) is not { } dir || !SafeLaunch.OpenFolder(dir))
                Say("The folder could not be opened.");
        }));
        items.Add(new Separator());
        items.Add(InstanceTabsUi.MenuItem("Delete...", () => _ = DeleteAsync(shader), danger: true));
    }

    private async Task DeleteAsync(ShaderPackInfo shader)
    {
        if (!await MainWindow.Current.ConfirmAsync("Delete shader pack",
                $"Delete {shader.FileName}?", "Delete", "Cancel", danger: true))
            return;
        try
        {
            await App.State.Shaders.DeleteAsync(shader);
            await ScanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceShadersView), ex);
            Say("The shader pack could not be deleted.");
        }
    }
}
