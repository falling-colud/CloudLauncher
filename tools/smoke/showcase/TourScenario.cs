using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;

namespace Showcase;

/// <summary>
/// Opens every page, tab, card and dialog of the launcher over the seeded account and shoots each one, for looking through a
/// change and for comparing the Windows launcher's pictures with the Linux one's. In parts, which can run side by side:
/// tour-pages, tour-panels, tour-instance, tour-mods, tour-files, tour-modstore, tour-stores, tour-details, tour-cards,
/// tour-dialogs, and the menus (TourMenusScenario.cs): tour-menus-pages, tour-menus-side, tour-menus-mods, tour-menus-stores. CL_TOUR_LOOK=vanilla or classic runs a part in that look.
/// </summary>
public static partial class TourScenario
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static MainWindow _shell = null!;

    private static FrameworkElement Root => (FrameworkElement)_shell.Content;
    private static Page? Side => ((Frame)_shell.FindName("SideFrame")).Content as Page;
    private static Page? Main => ((Frame)_shell.FindName("MainFrame")).Content as Page;
    private static List<PackSummary> Packs => FakeWorld.Instances.Where(i => i.InMyLibrary).Select(FakeWorld.Summary).ToList();
    private static PackDetail Hearthstone => FakeWorld.Detail(FakeWorld.Instances[0]);

    public static void Run(string part)
    {
        FakeStores.On = true;
        FakeWorld.Rich = true;
        TourSeed.All();
        var look = App.State.Settings.Look;
        switch (Environment.GetEnvironmentVariable("CL_TOUR_LOOK"))
        {
            case "vanilla": look.Skin = LookSettings.VanillaSkin; break;
            case "classic": look.Style = LookSettings.ClassicStyle; break;
        }
        ThemeService.ApplyLook(App.State.Settings);

        _shell = Program.MakeShell(1280, 820);
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(_shell.Dispatcher));
        _shell.Show();
        Program.Pump(2000);
        switch (part)
        {
            case "pages": Pages(); break;
            case "panels": Panels(); break;
            case "instance": Instance(); break;
            case "mods": Mods(); break;
            case "files": Files(); break;
            case "modstore": ModStore(); break;
            case "stores": Stores(); break;
            case "details": Details(); break;
            case "cards": Cards(); break;
            case "dialogs": Dialogs(); break;
            case "menus-pages": PageMenus(); break;
            case "menus-side": SideMenus(); break;
            case "menus-mods": ModMenus(); break;
            case "menus-stores": StoreMenus(); break;
            default: Program.Log("unknown part " + part); break;
        }
        _shell.Hide();
        Program.Pump(200);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static string Slug(object? header) => new(string.Concat((header?.ToString() ?? "tab").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')).Split('-', StringSplitOptions.RemoveEmptyEntries).Aggregate("", (a, b) => a.Length == 0 ? b : a + "-" + b));

    private static void Shot(string name) => Program.Shoot(Root, name, 1);

    /// <summary>One step of the tour; a step that throws is written down and the tour goes on.</summary>
    private static void Step(string name, Action step)
    {
        try { step(); }
        catch (Exception ex) { Program.Log($"STEP {name} FAILED {(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex)}"); }
    }

    /// <summary>Every tab of the page's tab strip, one picture each.</summary>
    private static void Tabs(FrameworkElement? page, string prefix, int wait = 900)
    {
        if (page is null) { Program.Log("no page for " + prefix); return; }
        if (Program.Find<TabControl>(page).FirstOrDefault(t => t.IsVisible) is not { } tabs) { Program.Log("no tabs on " + prefix); return; }
        for (var i = 0; i < tabs.Items.Count; i++)
        {
            if (tabs.Items[i] is not TabItem item || item.Visibility != Visibility.Visible) continue;
            var name = $"{prefix}-{Slug(item.Header)}";
            Step(name, () =>
            {
                tabs.SelectedIndex = i;
                Program.Pump(wait);
                Shot(name);
            });
        }
    }

    /// <summary>What a long page holds past the fold: the content of its largest scroller at its full height.</summary>
    private static void Full(FrameworkElement? page, string name)
    {
        if (page is null) return;
        var scroller = Program.Find<ScrollViewer>(page).Where(s => s.IsVisible && s.Content is FrameworkElement)
            .OrderByDescending(s => ((FrameworkElement)s.Content).ActualHeight).FirstOrDefault();
        if (scroller?.Content is FrameworkElement { ActualHeight: > 0 } all) Program.Shoot(all, name + "-full", 1);
        else Program.Log("nothing to scroll on " + name);
    }

    private static void Close()
    {
        _shell.CloseSidePanel();
        Program.Pump(450);
    }

    // ── the parts ────────────────────────────────────────────────────────────

    private static void Pages()
    {
        (string Name, Action Go)[] pages =
        [
            ("packs", _shell.NavigateToPacks), ("worlds", _shell.NavigateToWorlds), ("mods", _shell.NavigateToMods),
            ("resourcepacks", _shell.NavigateToResourcePacks), ("shaders", _shell.NavigateToShaders), ("servers", _shell.NavigateToServers),
            ("configs", _shell.NavigateToConfigs), ("storage", _shell.NavigateToStorage), ("sharing", _shell.NavigateToSharing),
        ];
        foreach (var (name, go) in pages)
            Step(name, () =>
            {
                go();
                Program.Pump(1800);
                Shot(name);
                if (name is "mods" or "sharing") Tabs(Main, name, 1200);
            });
        Step("sidebar", () =>
        {
            typeof(MainWindow).GetMethod("OnSidebarToggle", F)!.Invoke(_shell, [_shell, null]);
            Program.Pump(900);
            Shot("sidebar-wide");
            typeof(MainWindow).GetMethod("OnSidebarToggle", F)!.Invoke(_shell, [_shell, null]);
            Program.Pump(900);
        });
        Step("login", () => { _shell.NavigateToLogin(); Program.Pump(900); Shot("login"); });
    }

    private static void Panels()
    {
        (string Name, Action Go)[] panels =
        [
            ("settings", _shell.OpenSettings), ("account", _shell.OpenAccount), ("teams", _shell.OpenTeams),
            ("mcaccount", _shell.OpenMcAccount), ("mcdefaults", _shell.OpenMcDefaults),
        ];
        foreach (var (name, go) in panels)
            Step(name, () =>
            {
                go();
                Program.Pump(1800);
                Shot(name);
                Full(Side, name);
                Close();
            });
    }

    private static void Instance()
    {
        _shell.OpenPackDetail(FakeWorld.Hearthstone, "Hearthstone Valley");
        Program.Pump(2500);
        Tabs(Side, "instance", 1300);
        if (Side?.FindName("OptionsTab") is TabItem options)
            Step("options", () => { options.IsSelected = true; Program.Pump(500); Full(Side, "instance-options"); });
        Close();
        Step("friday", () =>
        {
            _shell.OpenPackDetail(FakeWorld.FridaySmp, "Friday Night SMP");
            Program.Pump(1800);
            Shot("instance-readonly");
            Close();
        });
    }

    private static void Mods()
    {
        _shell.OpenModManagementForPack(Hearthstone);
        Program.Pump(3000);
        Tabs(Side, "modmanagement", 2000);
        Close();
    }

    private static void Files()
    {
        _shell.OpenFileManagementForPack(Hearthstone);
        Program.Pump(2500);
        Tabs(Side, "filemanagement", 1600);
        Close();
    }

    /// <summary>A store page: its results, then every tab of the first one.</summary>
    private static void Store(string name, Action open)
    {
        Step(name, () =>
        {
            open();
            Program.Pump(2200);
            Shot(name);
            if (Side?.FindName("ResultsList") is not ListBox { Items.Count: > 0 } results) { Program.Log("no results on " + name); Close(); return; }
            results.SelectedIndex = 0;
            Program.Pump(2200);
            Tabs(Side, name, 900);
            Close();
        });
    }

    private static void ModStore()
    {
        Store("modstore", () => _shell.OpenModExplorerForPack(Hearthstone));
        Store("packstore", () => _shell.OpenPackBrowser());
        Store("resourcepackstore-instance", () => _shell.OpenResourcePackExplorerForPack(Hearthstone));
    }

    private static void Stores()
    {
        Store("worldstore", () => _shell.OpenWorldBrowser());
        Store("resourcepackstore", () => _shell.OpenResourcePackBrowser());
        Store("shaderstore", () => _shell.OpenShaderBrowser(Packs, FakeWorld.Hearthstone));
        Store("datapackstore", () => _shell.OpenDataPackBrowser(Packs, FakeWorld.Hearthstone, null, false));
    }

    private static void Details()
    {
        void One(string name, Action open, bool tabs = true)
        {
            Step(name, () =>
            {
                open();
                Program.Pump(1800);
                if (tabs) Tabs(Side, name, 700);
                else { Shot(name); Full(Side, name); }
                Close();
            });
        }
        var world = App.State.Worlds.ScanPack(FakeWorld.Hearthstone, "Hearthstone Valley").First(w => w.FolderName == "Valley Survival");
        var pack = App.State.ResourcePacks.ScanPack(FakeWorld.Hearthstone, "Hearthstone Valley").First(p => p.Key.Contains("Soft", StringComparison.OrdinalIgnoreCase));
        var shader = App.State.Shaders.ScanPack(FakeWorld.Hearthstone, "Hearthstone Valley").First();
        One("world", () => _shell.OpenWorldDetail(world.Key, world.DisplayName));
        One("hostedworld", () => _shell.OpenHostedWorld(FakeWorld.G(310), "Valley Survival"));
        One("localresourcepack", () => _shell.OpenLocalResourcePackDetail(pack.Key, "Soft Ores 1.4"));
        One("shaderpack", () => _shell.OpenShaderPackDetail(shader.Key, "Dusk"));
        One("hostedmod", () => _shell.OpenModDetail(FakeWorld.G(300), "Lantern Tweaks"), tabs: false);
        One("hostedresourcepack", () => _shell.OpenResourcePackDetail(FakeWorld.G(320), "Soft Ores"), tabs: false);
        One("bundle", () => _shell.OpenBundleDetail(FakeWorld.G(330), "Valley Shaders"), tabs: false);
    }

    /// <summary>Shows one card over the page, shoots the window and closes the card the way Escape does.</summary>
    private static void Card(string name, Func<Task> open, int wait = 900)
    {
        Step(name, () =>
        {
            var layer = (Panel)_shell.FindName("DialogLayer");
            var before = layer.Children.Count;
            var shown = open();
            Program.Pump(wait);
            if (shown.IsFaulted) throw shown.Exception!;
            if (layer.Children.Count == before) { Program.Log($"{name}: no card came up"); return; }
            Shot("card-" + name);
            var top = layer.Children[layer.Children.Count - 1];
            if (top is DialogOverlay overlay) typeof(DialogOverlay).GetMethod("OnCancel", F)!.Invoke(overlay, [overlay, null]);
            else
            {
                var cancel = Program.Find<UserControl>(top).Select(c => (Card: c, Way: Way(c.GetType()))).FirstOrDefault(c => c.Way is not null);
                if (cancel.Way is null) throw new InvalidOperationException("nothing to cancel on " + name);
                cancel.Way.Invoke(cancel.Card, null);
            }
            Program.Pump(300);
            if (layer.Children.Count != before) Program.Log($"{name}: still open");
        });
    }

    /// <summary>A card's own way out: Cancel on most, Close on those that only show.</summary>
    private static MethodInfo? Way(Type card) => card.GetMethod("Cancel", F, Type.EmptyTypes) ?? card.GetMethod("Close", F, Type.EmptyTypes);

    private static Task Plain(UserControl card)
    {
        var type = card.GetType();
        var done = (Task)(type.GetProperty("Result", F) ?? type.GetProperty("Completion", F))!.GetValue(card)!;
        return _shell.ShowCardAsync(card, done, () => Way(type)!.Invoke(card, null));
    }

    private static async Task<List<ModVersion>> StoreVersions() => await App.State.Modrinth.GetVersionsAsync("Fk000001");

    private static void Cards()
    {
        var mods = App.State.ModInventory.LoadAsync(FakeWorld.Hearthstone, true);
        for (var i = 0; i < 100 && !mods.IsCompleted; i++) Program.Pump(50);
        var versions = StoreVersions();
        for (var i = 0; i < 100 && !versions.IsCompleted; i++) Program.Pump(50);
        var hosted = (HostedModDetail)FakeWorld.Answer("GET", "mods/" + FakeWorld.G(300), [])!;
        var file = Path.Combine(App.State.Packs.GameDir(FakeWorld.Hearthstone), "resourcepacks", "Soft Ores 1.4.zip");

        Card("confirm", () => _shell.ShowConfirmAsync("Delete instance?", "Everything in it goes: worlds, screenshots and settings.\n\nThere is no way back.", "Delete", danger: true));
        Card("message", () => _shell.ShowMessageAsync("Nothing to update", "Every mod is on its newest version."));
        Card("prompt", () => _shell.PromptAsync("Rename folder", "Name", "Favourites"));
        Card("colour", () => ColorPickerDialog.ShowAsync(_shell, "Colour for 'Decoration'", "#C8913B", ["#5B9BD5", "#7FB069"]));
        Card("changelog", () => ChangelogDialog.ShowAsync(_shell), 1500);
        Card("versionchangelog", () => VersionChangelogCard.ShowAsync(_shell, "Lantern Paths", versions.Result, 1), 1500);
        Card("versionpicker", () => ModVersionPickerDialog.ShowAsync(_shell, "Lantern Paths", versions.Result, "1.21.1", "neoforge"), 1500);
        Card("modpicker", () => ModPickerDialog.ShowAsync(_shell, "Add dependency", mods.Result));
        Card("downloadoptions", () => ModDownloadOptionsDialog.ShowAsync(_shell, "Lantern Paths", FakeWorld.Hearthstone));
        Card("placeholder", () => ModPlaceholderDialog.ShowAsync(_shell, new ModPlaceholderDialog.Draft { Name = "Quiet Rain", Note = "Wait for the port" }, true, "1.21.1", "neoforge"), 1500);
        Card("import-resourcepack", () => ImportContentCard.ShowAsync(_shell, new ImportRequest(ImportContentKind.ResourcePack, Packs, FakeWorld.Hearthstone, file)), 1500);
        Card("import-modpack", () => ImportContentCard.ShowAsync(_shell, new ImportRequest(ImportContentKind.Modpack, Packs)));
        Card("datapacktarget", () => DataPackTargetCard.ShowAsync(_shell, new DataPackTargetRequest(Packs, FakeWorld.Hearthstone, null, "Lantern Recipes", file, ["1.21.1"])), 1300);
        Card("serverconsole", () => ServerConsoleSetupDialog.ShowAsync(_shell, "Friday Night SMP", "play.example.org", null));
        Card("serveradd", () => ServerEditDialog.AddAsync(_shell, Packs, FakeWorld.Hearthstone));
        Card("shareinstance", () => ShareInstanceDialog.ShowAsync(_shell, new SharingHubService()), 1500);
        Card("uploadbundle", () => UploadBundleVersionDialog.ShowAsync(_shell, BundleKind.ShaderPack, "shaderpacks", "1.0.1", "1.21.1"));
        Card("uploadmod", () => UploadModVersionDialog.ShowAsync(_shell, hosted), 1200);
        Card("export", () => ExportPackDialog.ShowAsync(_shell, Hearthstone), 2500);
        Card("password", () => Plain(new ChangePasswordCard()));
        Card("username", () => Plain(new AccountUsernameCard("mara")));
        Card("deleteaccount", () => Plain(new AccountDeleteCard(true)));
        Card("copyconfigs", () => Plain(new ConfigCopyCard("Hearthstone Valley", ["config/copperrails.json", "config/lanternpaths-client.toml"], Packs.Skip(1).ToList(), _shell)), 1200);
        Card("compareconfigs", () =>
        {
            ConfigHubService.Entry Copy(Guid pack, string name)
            {
                var path = Path.Combine(App.State.Packs.GameDir(pack), "config", "copperrails.json");
                return new ConfigHubService.Entry(pack, name, "config/copperrails.json", path, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path), ConfigHubService.FileKind.Config);
            }
            ConfigHubService.Entry left = Copy(FakeWorld.Hearthstone, "Hearthstone Valley"), right = Copy(FakeWorld.Skyline, "Skyline Engineering");
            return Plain(new ConfigCompareCard([left, right], left, right, _shell));
        }, 1500);
        Card("inviteteam", () => TeamMemberPickerDialog.InviteAsync(_shell, new TeamsApi(App.State.Settings, App.State.Api), "Friday Crew", new HashSet<string> { "tobi" }, true));
    }

    /// <summary>A dialog with a window of its own, shown where nobody sees it.</summary>
    private static void Dialog(string name, Func<Window> make, int wait = 900)
    {
        Step(name, () =>
        {
            var window = make();
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -24000;
            window.Top = -24000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Show();
            Program.Pump(wait);
            Program.Shoot(window, "dialog-" + name, 1);
            window.Close();
            Program.Pump(200);
        });
    }

    private static void Dialogs()
    {
        var root = App.State.Packs.PackRoot(FakeWorld.Hearthstone);
        var game = App.State.Packs.GameDir(FakeWorld.Hearthstone);
        var hosted = (HostedModDetail)FakeWorld.Answer("GET", "mods/" + FakeWorld.G(300), [])!;
        Dialog("createpack", () => new CreatePackDialog(), 1500);
        Dialog("createmod", () => new CreateModDialog(), 1500);
        Dialog("createresourcepack", () => new CreateResourcePackDialog(), 1500);
        Dialog("delete-owner", () => new ConfirmDeleteDialog("Hearthstone Valley", true));
        Dialog("delete-guest", () => new ConfirmDeleteDialog("Friday Night SMP", false));
        Dialog("duplicate", () => new DuplicateInstanceDialog("Hearthstone Valley", true));
        Dialog("mcaccount", () => new MinecraftAccountDialog());
        Dialog("rules", () => new PackRulesDialog(root, "Hearthstone Valley", FakeWorld.Hearthstone, true));
        Dialog("permissions-instance", () => new PermissionsDialog(Hearthstone), 1300);
        Dialog("permissions-mod", () => new PermissionsDialog(hosted), 1300);
        Dialog("input", () => new SimpleInputDialog("New category", "Name", "Decoration"));
        Dialog("update", () => new UpdateDialog(new LauncherReleaseInfo("9.9.0", "CloudLauncher-9.9.0.zip", 48_000_000, new string('0', 64), "- Lanterns sway\n- **Faster** start\n- Fixed a crash", FakeWorld.Now)), 1500);
        Dialog("uploadresourcepack", () => new UploadResourcePackVersionDialog(Path.Combine(game, "resourcepacks", "Soft Ores 1.4.zip"), "1.4.1", "1.21.1"));
        Dialog("worldversion", () => new WorldVersionDialog("Valley Survival, 3.1 MB", "1.13"));
        Dialog("packpicker", () => new PackPickerDialog(Packs));
        Dialog("modexplorer", () => new ModExplorerWindow(Hearthstone), 2500);
        Dialog("fileeditor", () =>
        {
            var window = new FileEditorWindow(FakeWorld.Hearthstone, "Hearthstone Valley");
            typeof(FileEditorWindow).GetMethod("OpenFile", F)!.Invoke(window, [Path.Combine(game, "config", "lanternpaths-client.toml")]);
            return window;
        }, 2000);
        Dialog("screenshot", () => new ScreenshotPreviewWindow(Path.Combine(game, "screenshots", "2026-09-20_21.10.05.png"), "Evening"), 1200);
        Dialog("developer", () => new DevWindow(), 1500);
        Dialog("repair", () => (Window)Activator.CreateInstance(typeof(RepairDialog), F, null, [new List<string> { "Assets/Fonts/PixeloidSans.ttf", "CloudLauncher.Shared.dll" }], null)!);
    }
}
