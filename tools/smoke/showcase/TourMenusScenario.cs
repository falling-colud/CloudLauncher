using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace Showcase;

/// <summary>The tour's menus: what every button with a list behind it and every right click opens, each kind of menu once, with its submenus,
/// and the small windows of the filter buttons.</summary>
public static partial class TourScenario
{
    private static readonly HashSet<string> _menusSeen = [], _menuNames = [];

    private static string Words(ItemsControl menu) => string.Join("|", menu.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).Select(i => i.Header?.ToString()));

    /// <summary>Does what opens a menu, shoots the menu and each list inside it, and closes it.</summary>
    /// <param name="page">Where it happens, for the name.</param>
    /// <param name="open">The click.</param>
    /// <param name="must">False where there may be nothing to open.</param>
    private static void Menu(string page, Action open, bool must = true)
    {
        Step(page, () =>
        {
            Program.LastMenu = null;
            open();
            Program.Pump(420);
            if (Program.LastMenu is not { IsOpen: true } menu) { if (must) Program.Log($"{page}: no menu came up"); return; }
            if (_menusSeen.Add(page.Split('-')[0] + ":" + Words(menu)))
            {
                var first = menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled && i.Visibility == Visibility.Visible && i.Header is string);
                var name = $"menu-{page}-{Slug(first?.Header)}";
                for (var n = 2; !_menuNames.Add(name); n++) name = $"menu-{page}-{Slug(first?.Header)}-{n}";
                Program.Shoot(menu, name, 1);
                foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.HasItems && i.IsEnabled && i.Visibility == Visibility.Visible).ToList())
                {
                    item.IsSubmenuOpen = true;
                    Program.Pump(380);
                    if (item.Template.FindName("PART_Popup", item) is Popup { Child: FrameworkElement list }) Program.Shoot(list, $"{name}-{Slug(item.Header)}", 1);
                    else Program.Log($"{name}: no list behind {item.Header}");
                    item.IsSubmenuOpen = false;
                    Program.Pump(60);
                }
            }
            menu.IsOpen = false;
            Program.Pump(180);
        });
    }

    /// <summary>The menus of one page: behind the buttons named, on the first row of each list, and on everything that carries one.</summary>
    private static void Menus(FrameworkElement? page, string name, params string[] buttons)
    {
        if (page is null) { Program.Log("no page for the menus of " + name); return; }
        foreach (var button in buttons)
            if (page.FindName(button) is Button { IsVisible: true, IsEnabled: true } b) Menu(name, () => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)));
            else Program.Log($"{name}: {button} is not there");
        // (Windows' tables have a list in every row, for its cells.)
        foreach (var list in Program.Find<ItemsControl>(page).Where(l => l.IsVisible && l is not TabControl && l.Items.Count > 0 && !l.GetType().Name.EndsWith("sPresenter")).ToList())
            for (var i = 0; i < Math.Min(list.Items.Count, list is DataGrid ? 5 : 1); i++)
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement { IsVisible: true } row
                    && Program.Find<TextBlock>(row).FirstOrDefault(t => t.IsVisible && t.ActualWidth > 4) is { } words) Menu(name, () => Program.RightClick(words), must: false);
        foreach (var owner in Program.Find<FrameworkElement>(page).Where(e => e.IsVisible && e.ContextMenu is not null && e is not TextBox)
                     .GroupBy(e => Words(e.ContextMenu!)).SelectMany(g => g.Take(4)).ToList())
            Menu(name, () => Program.RightClick(owner), must: false);
        foreach (var popup in (string[])["FiltersPopup", "RulesPopup", "InstancesPopup"])
            if (page.FindName(popup) is Popup { Child: FrameworkElement inside } window)
                Step($"{name} {popup}", () =>
                {
                    window.IsOpen = true;
                    Program.Pump(500);
                    Program.Shoot(inside, $"popup-{name}-{Slug(popup)}", 1);
                    window.IsOpen = false;
                    Program.Pump(200);
                });
    }

    /// <summary>The menus of every tab of a page.</summary>
    private static void TabMenus(FrameworkElement? page, string name, int wait, params string[] buttons)
    {
        if (page is null || Program.Find<TabControl>(page).FirstOrDefault(t => t.IsVisible) is not { } tabs) { Program.Log("no tabs on " + name); return; }
        for (var i = 0; i < tabs.Items.Count; i++)
        {
            if (tabs.Items[i] is not TabItem item || item.Visibility != Visibility.Visible) continue;
            tabs.SelectedIndex = i;
            Program.Pump(wait);
            Menus(page, $"{name}-{Slug(item.Header)}", buttons.Where(b => page.FindName(b) is Button { IsVisible: true }).ToArray());
        }
    }

    private static void PageMenus()
    {
        void At(string name, Action go, params string[] buttons) => Step(name, () => { go(); Program.Pump(1500); Menus(Main, name, buttons); });
        App.State.Settings.CreatePackFolder("Favourites");
        App.State.Settings.Save();
        At("packs", _shell.NavigateToPacks, "SortButton");
        At("worlds", _shell.NavigateToWorlds, "SortButton", "OpenFolderButton");
        At("resourcepacks", _shell.NavigateToResourcePacks, "SortButton", "OpenFolderButton");
        At("shaders", _shell.NavigateToShaders, "SortButton", "OpenFolderButton");
        At("servers", _shell.NavigateToServers, "SortButton");
        At("configs", _shell.NavigateToConfigs, "DefaultsButton", "SortButton");
        At("storage", _shell.NavigateToStorage);
        Step("mods", () => { _shell.NavigateToMods(); Program.Pump(1800); TabMenus(Main, "mods", 1200, "SortButton"); });
        Step("sharing", () => { _shell.NavigateToSharing(); Program.Pump(1500); TabMenus(Main, "sharing", 1000, "ShareButton", "SortButton"); });
    }

    private static void SideMenus()
    {
        void At(string name, Action go, params string[] buttons) => Step(name, () => { go(); Program.Pump(1800); Menus(Side, name, buttons); Close(); });
        At("teams", _shell.OpenTeams, "SortButton");
        At("mcaccount", _shell.OpenMcAccount);
        Step("instance", () => { _shell.OpenPackDetail(FakeWorld.Hearthstone, "Hearthstone Valley"); Program.Pump(2500); TabMenus(Side, "instance", 1200, "SortButton"); Close(); });
        Step("files", () => { _shell.OpenFileManagementForPack(Hearthstone); Program.Pump(2500); TabMenus(Side, "files", 1500, "NewButton", "SortButton", "RecentButton"); Close(); });
        var world = App.State.Worlds.ScanPack(FakeWorld.Hearthstone, "Hearthstone Valley").First(w => w.FolderName == "Valley Survival");
        var pack = App.State.ResourcePacks.ScanPack(FakeWorld.Hearthstone, "Hearthstone Valley").First(p => p.Key.Contains("Soft", StringComparison.OrdinalIgnoreCase));
        Step("world", () => { _shell.OpenWorldDetail(world.Key, world.DisplayName); Program.Pump(1800); TabMenus(Side, "world", 700, "WorldActionsButton"); Close(); });
        At("hostedworld", () => _shell.OpenHostedWorld(FakeWorld.G(310), "Valley Survival"));
        At("localresourcepack", () => _shell.OpenLocalResourcePackDetail(pack.Key, "Soft Ores 1.4"));
        At("hostedmod", () => _shell.OpenModDetail(FakeWorld.G(300), "Lantern Tweaks"));
        At("hostedresourcepack", () => _shell.OpenResourcePackDetail(FakeWorld.G(320), "Soft Ores"));
        At("bundle", () => _shell.OpenBundleDetail(FakeWorld.G(330), "Valley Shaders"));
    }

    private static void ModMenus()
    {
        _shell.OpenModManagementForPack(Hearthstone);
        Program.Pump(3000);
        TabMenus(Side, "modmanagement", 1800);
        Close();
    }

    private static void StoreMenus()
    {
        void At(string name, Action go) => Step(name, () => { go(); Program.Pump(2200); Menus(Side, name, Side?.FindName("SortButton") is Button { IsVisible: true } ? ["SortButton"] : []); Close(); });
        At("modstore", () => _shell.OpenModExplorerForPack(Hearthstone));
        At("packstore", () => _shell.OpenPackBrowser());
        At("resourcepackstore-instance", () => _shell.OpenResourcePackExplorerForPack(Hearthstone));
        At("worldstore", () => _shell.OpenWorldBrowser());
        At("resourcepackstore", () => _shell.OpenResourcePackBrowser());
        At("shaderstore", () => _shell.OpenShaderBrowser(Packs, FakeWorld.Hearthstone));
        At("datapackstore", () => _shell.OpenDataPackBrowser(Packs, FakeWorld.Hearthstone, null, false));
    }
}
