using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;

namespace Showcase;

/// <summary>
/// The lists: filing an instance into a folder from its right-click menu (and why the old menu item
/// never opened), the licence a jar names, the instance Mods tab's sorts, header clicks and
/// multi-select bar, Modpack Management's Side and Licence sorts, the instance Shaders tab, and the
/// launcher zoom on Ctrl + / Ctrl - / Ctrl 0 and Ctrl + wheel. Results are PASS/FAIL lines in the log;
/// the last line counts the failures. Run it on a hidden desktop: it opens context menus for real.
/// </summary>
public static class ListsScenario
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
    private static int _fails;

    private static Guid Pack => FakeWorld.Hearthstone;      // NeoForge 1.21.1, opened in the side panel
    private static Guid Bare => FakeWorld.VanillaPlus;      // no shader loader

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _fails++;
        Program.Log($"{(ok ? "PASS" : "FAIL")}  {name} {(ok ? "" : detail)}");
    }

    private static bool WaitFor(Func<bool> done, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) Program.Pump(50);
        return done();
    }

    private static void Await(Task task)
    {
        WaitFor(() => task.IsCompleted, 30000);
        task.GetAwaiter().GetResult();
    }

    /// <summary>The page colour, behind a view rendered on its own, so its see-through bars read as in the app.</summary>
    private static System.Windows.Media.Brush Page() => (System.Windows.Media.Brush)Application.Current.Resources["PageBackgroundBrush"];

    private static string Jar(Guid pack, string fileName, params (string Entry, string Text)[] entries)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(pack), "mods");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries.Prepend(("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n")))
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    private static string Toml(string id, string? licence, string extra = "") =>
        (licence is null ? "" : $"license=\"{licence}\"\n") + "modLoader=\"javafml\"\nloaderVersion=\"[4,)\"\n" + extra
        + $"[[mods]]\nmodId=\"{id}\"\nversion=\"1.0\"\ndisplayName=\"{char.ToUpperInvariant(id[0])}{id[1..]}\"\n";

    public static void Run()
    {
        var shell = Program.MakeShell(1280, 820);
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(shell.Dispatcher));

        // ── seed: jars with every licence shape, shader packs, an Iris jar ──
        var jars = new Dictionary<string, string>
        {
            ["alpha"] = Jar(Pack, "alpha-1.0.jar", ("META-INF/neoforge.mods.toml", Toml("alpha", "MIT"))),
            ["beta"] = Jar(Pack, "beta-2.0.jar", ("fabric.mod.json",
                "{ \"schemaVersion\": 1, \"id\": \"beta\", \"version\": \"2.0\", \"license\": \"LGPL-3.0-only\" }")),
            ["gamma"] = Jar(Pack, "gamma-1.1.jar", ("fabric.mod.json",
                "{ \"schemaVersion\": 1, \"id\": \"gamma\", \"version\": \"1.1\", \"license\": [\"MIT\", \"Apache-2.0\"] }")),
            ["delta"] = Jar(Pack, "delta-0.9.jar", ("quilt.mod.json",
                "{ \"quilt_loader\": { \"id\": \"delta\", \"version\": \"0.9\", \"metadata\": { \"license\": { \"id\": \"MPL-2.0\", \"name\": \"Mozilla Public License 2.0\" } } } }")),
            ["epsilon"] = Jar(Pack, "epsilon-3.0.jar", ("META-INF/mods.toml",
                "license='All rights reserved'\nmodLoader=\"javafml\"\n[[mods]]\nmodId=\"epsilon\"\nversion=\"3.0\"\n")),
            // A licence key inside the [[mods]] block is not the file's: only the top-level one counts.
            ["zeta"] = Jar(Pack, "zeta-1.0.jar", ("META-INF/neoforge.mods.toml",
                "modLoader=\"javafml\"\n[[mods]]\nmodId=\"zeta\"\nversion=\"1.0\"\nlicense=\"NotTheFiles\"\n")),
            ["eta"] = Jar(Pack, "eta-1.0.jar"),
            ["iris"] = Jar(Pack, "iris-neoforge-1.8.1+mc1.21.1.jar", ("META-INF/neoforge.mods.toml", Toml("iris", "LGPL-3.0-only"))),
        };
        // epsilon starts disabled.
        File.Move(jars["epsilon"], jars["epsilon"] + ".disabled");
        jars["epsilon"] += ".disabled";

        Check("licence: NeoForge mods.toml", GlobalPackService.JarLicence(jars["alpha"]) == "MIT", $"{GlobalPackService.JarLicence(jars["alpha"])}");
        Check("licence: Fabric string", GlobalPackService.JarLicence(jars["beta"]) == "LGPL-3.0-only");
        Check("licence: Fabric array, joined", GlobalPackService.JarLicence(jars["gamma"]) == "MIT / Apache-2.0", $"{GlobalPackService.JarLicence(jars["gamma"])}");
        Check("licence: Quilt object, by name", GlobalPackService.JarLicence(jars["delta"]) == "Mozilla Public License 2.0", $"{GlobalPackService.JarLicence(jars["delta"])}");
        Check("licence: single quotes, on a disabled jar", GlobalPackService.JarLicence(jars["epsilon"]) == "All rights reserved", $"{GlobalPackService.JarLicence(jars["epsilon"])}");
        Check("licence: a key inside [[mods]] does not count", GlobalPackService.JarLicence(jars["zeta"]) is null, $"{GlobalPackService.JarLicence(jars["zeta"])}");
        Check("licence: no metadata at all", GlobalPackService.JarLicence(jars["eta"]) is null);

        var shaders = Path.Combine(App.State.Packs.GameDir(Pack), "shaderpacks");
        Directory.CreateDirectory(Path.Combine(shaders, "MakeUp-UltraFast"));
        foreach (var zip in new[] { "ComplementaryReimagined_r5.4.zip", "BSL_v8.2.09.zip" })
            using (var z = ZipFile.Open(Path.Combine(shaders, zip), ZipArchiveMode.Create))
                z.CreateEntry("shaders/final.fsh");
        Directory.CreateDirectory(Path.Combine(App.State.Packs.GameDir(Pack), "config"));
        File.WriteAllText(Path.Combine(App.State.Packs.GameDir(Pack), "config", "iris.properties"),
            "enableShaders=true\nshaderPack=BSL_v8.2.09.zip\n");
        var bareShaders = Path.Combine(App.State.Packs.GameDir(Bare), "shaderpacks");
        Directory.CreateDirectory(bareShaders);
        using (var z = ZipFile.Open(Path.Combine(bareShaders, "BSL_v8.2.09.zip"), ZipArchiveMode.Create))
            z.CreateEntry("shaders/final.fsh");

        shell.Show();
        Program.Pump(2500);

        Folders(shell);
        Zoom(shell);
        ModsTab(shell);
        Hub(shell);
        ShadersTab(shell);

        shell.Hide();
        Program.Pump(300);
        Program.Log($"{_fails} failure(s)");
    }

    // ── instances into folders ───────────────────────────────────────────────

    private static void Folders(MainWindow shell)
    {
        // Enter on a highlighted item, the keyboard twin of a click: MenuItem decides by its role whether
        // that opens a submenu or runs the item as a command.
        static void Enter(MenuItem item) => item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(item), 0, System.Windows.Input.Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });

        // The old shape first: a menu item with no children, as the Instances page had it.
        var oldMenu = new ContextMenu();
        var oldItem = new MenuItem { Header = "Add to folder" };
        var oldOpened = false;
        var oldClicked = false;
        oldItem.SubmenuOpened += (_, _) => oldOpened = true;
        oldItem.Click += (_, _) => oldClicked = true;
        oldMenu.Items.Add(oldItem);
        oldMenu.PlacementTarget = (UIElement)shell.Content;
        oldMenu.IsOpen = true;
        Program.Pump(400);
        Enter(oldItem);
        Program.Pump(300);
        Program.Log($"old shape: role={oldItem.Role} submenuOpened={oldOpened} clicked={oldClicked} menuOpen={oldMenu.IsOpen}");
        Check("(reproduced) with no children the item is a plain command: it runs, and no folder list ever opens",
            oldItem.Role == MenuItemRole.SubmenuItem && oldClicked && !oldOpened,
            $"role={oldItem.Role} opened={oldOpened} clicked={oldClicked}");
        oldMenu.IsOpen = false;

        if (shell.FindName("MainFrame") is not Frame { Content: PackListView page }) { Check("instances page", false); return; }
        App.State.Settings.CreatePackFolder("Favourites");
        App.State.Settings.Save();
        typeof(PackListView).GetMethod("RefreshFolderChips", F)!.Invoke(page, null);
        Program.Pump(500);

        var card = Program.Find<FrameworkElement>(page)
            .FirstOrDefault(fe => fe.ContextMenu is not null && fe.DataContext is PackRow r && r.Source.Id == Pack);
        if (card is null) { Check("a card with the instance menu", false); return; }
        var menu = card.ContextMenu!;
        menu.PlacementTarget = card;
        menu.IsOpen = true;
        Program.Pump(500);
        var add = menu.Items.OfType<MenuItem>().First(m => m.Header as string == "Add to folder");
        Check("the Instances menu's Add to folder is a submenu now", add.HasItems && add.Role == MenuItemRole.SubmenuHeader, $"role={add.Role}");
        Enter(add);
        Program.Pump(600);
        Check("...and Enter on it opens it", add.IsSubmenuOpen && menu.IsOpen);
        var entries = add.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Check("opening it lists the folders and Create new folder", entries.Contains("Favourites") && entries.Contains("Create new folder..."),
            string.Join("|", entries));
        Program.Shoot(menu, "folders-1-menu", 2);
        if (add.Template.FindName("PART_Popup", add) is Popup { Child: FrameworkElement sub })
            Program.Shoot(sub, "folders-2-submenu", 2);

        var fav = add.Items.OfType<MenuItem>().First(m => m.Header as string == "Favourites");
        fav.IsChecked = true;
        fav.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, fav));
        Program.Pump(300);
        Check("ticking Favourites files the instance there", App.State.Settings.PackFolders["Favourites"].Contains(Pack));
        menu.IsOpen = false;
        Program.Pump(300);

        // Opened again, the menu says so.
        menu.IsOpen = true;
        Program.Pump(400);
        Enter(add);
        Program.Pump(600);
        var ticked = add.Items.OfType<MenuItem>().First(m => m.Header as string == "Favourites");
        Check("opened again, Favourites carries a tick", ticked.InputGestureText == "✓" && ticked.IsChecked, $"'{ticked.InputGestureText}'");
        if (add.Template.FindName("PART_Popup", add) is Popup { Child: FrameworkElement again })
            Program.Shoot(again, "folders-2b-submenu-ticked", 2);
        menu.IsOpen = false;

        typeof(PackListView).GetField("_activeFolder", F)!.SetValue(page, "Favourites");
        typeof(PackListView).GetMethod("RefreshFolderChips", F)!.Invoke(page, null);
        typeof(PackListView).GetMethod("ApplyFilter", F)!.Invoke(page, null);
        Program.Pump(1200);
        var shown = Program.Find<FrameworkElement>(page).Where(fe => fe.DataContext is PackRow && fe.ContextMenu is not null)
            .Select(fe => ((PackRow)fe.DataContext).Source.Id).Distinct().ToList();
        Check("the Favourites chip shows that instance and only it", shown.Count == 1 && shown[0] == Pack, string.Join(",", shown));
        Program.Shoot((FrameworkElement)shell.Content, "folders-3-favourites", 1);

        typeof(PackListView).GetField("_activeFolder", F)!.SetValue(page, null);
        typeof(PackListView).GetMethod("RefreshFolderChips", F)!.Invoke(page, null);
        typeof(PackListView).GetMethod("ApplyFilter", F)!.Invoke(page, null);
        Program.Pump(500);
    }

    // ── zoom ─────────────────────────────────────────────────────────────────

    private static void Zoom(MainWindow shell)
    {
        var key = typeof(MainWindow).GetMethod("ZoomShortcut", S)!;
        var wheel = typeof(MainWindow).GetMethod("ZoomWheel", F)!;
        bool Key(Key k, ModifierKeys m) => (bool)key.Invoke(null, [k, m])!;
        bool Wheel(int d, ModifierKeys m, DependencyObject? src) => (bool)wheel.Invoke(shell, [d, m, src])!;
        double Scale() => App.State.Settings.LauncherScale;
        var root = (System.Windows.Media.ScaleTransform)shell.FindName("RootScale");

        var settings = new SettingsPanel(shell);
        var host = new Window
        {
            Left = -24000, Top = -24000, Width = 900, Height = 700, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = settings
        };
        host.Show();
        Program.Pump(800);
        var slider = (Slider)settings.FindName("LauncherScaleSlider");

        Check("Ctrl + zooms in a step", Key(System.Windows.Input.Key.OemPlus, ModifierKeys.Control) && Math.Abs(Scale() - 1.1) < 0.001, $"{Scale()}");
        Check("...the window scales with it", Math.Abs(root.ScaleX - 1.1) < 0.001, $"{root.ScaleX}");
        Check("...and the Settings slider follows", Math.Abs(slider.Value - 1.1) < 0.001, $"{slider.Value}");
        Key(System.Windows.Input.Key.Add, ModifierKeys.Control);
        Check("keypad + too", Math.Abs(Scale() - 1.2) < 0.001, $"{Scale()}");
        Key(System.Windows.Input.Key.Subtract, ModifierKeys.Control);
        Key(System.Windows.Input.Key.OemMinus, ModifierKeys.Control);
        Check("Ctrl - and keypad - zoom out", Math.Abs(Scale() - 1.0) < 0.001, $"{Scale()}");
        Check("AltGr+0 (Ctrl+Alt) is a character, not a reset",
            !Key(System.Windows.Input.Key.D0, ModifierKeys.Control | ModifierKeys.Alt));
        Check("a plain + is typing, not zoom", !Key(System.Windows.Input.Key.OemPlus, ModifierKeys.None));
        for (var i = 0; i < 12; i++) Key(System.Windows.Input.Key.OemPlus, ModifierKeys.Control);
        Check("zoom stops at 160%", Math.Abs(Scale() - UiScale.Max) < 0.001, $"{Scale()}");
        Key(System.Windows.Input.Key.D0, ModifierKeys.Control);
        Check("Ctrl 0 goes back to 100%", Math.Abs(Scale() - 1.0) < 0.001, $"{Scale()}");

        Check("Ctrl + wheel notch up zooms in", Wheel(120, ModifierKeys.Control, (DependencyObject)shell.Content) && Math.Abs(Scale() - 1.1) < 0.001, $"{Scale()}");
        Check("a wheel without Ctrl is left to scroll", !Wheel(120, ModifierKeys.None, (DependencyObject)shell.Content) && Math.Abs(Scale() - 1.1) < 0.001);
        for (var i = 0; i < 3; i++) Wheel(-30, ModifierKeys.Control, (DependencyObject)shell.Content);
        Check("a pinch's small steps wait for a whole notch", Math.Abs(Scale() - 1.1) < 0.001, $"{Scale()}");
        Wheel(-30, ModifierKeys.Control, (DependencyObject)shell.Content);
        Check("...then take one step", Math.Abs(Scale() - 1.0) < 0.001, $"{Scale()}");
        var board = new ModPlanView();
        var inside = new Border();
        board.Content = inside;
        Check("over a planning board the board keeps its own wheel zoom", !Wheel(120, ModifierKeys.Control, inside) && Math.Abs(Scale() - 1.0) < 0.001);

        Key(System.Windows.Input.Key.OemPlus, ModifierKeys.Control);
        Key(System.Windows.Input.Key.OemPlus, ModifierKeys.Control);
        Key(System.Windows.Input.Key.OemPlus, ModifierKeys.Control);
        Program.Pump(900);
        Program.Shoot((FrameworkElement)shell.Content, "zoom-130", 1);
        Key(System.Windows.Input.Key.D0, ModifierKeys.Control);
        Program.Pump(500);
        host.Close();
    }

    // ── the instance Mods tab ────────────────────────────────────────────────

    private static void ModsTab(MainWindow shell)
    {
        var detail = FakeWorld.Detail(FakeWorld.Instances.Single(i => i.Id == Pack));
        var view = new ModListView();
        var host = new Window
        {
            Left = -24000, Top = -24000, Width = 980, Height = 560, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = new Border { Padding = new Thickness(16), Child = view, Background = Page() }
        };
        host.Show();
        view.Load(detail, shell);
        var rows = (System.Collections.ObjectModel.ObservableCollection<PackMod>)typeof(ModListView).GetField("_rows", F)!.GetValue(view)!;
        var grid = (DataGrid)view.FindName("ModGrid");
        var status = (TextBlock)view.FindName("StatusLabel");
        Check("(the tab loads the eight jars)", WaitFor(() => rows.Count == 8, 20000), $"{rows.Count}");
        // Let the identify pass and the update check end, so they do not overwrite what is set below.
        WaitFor(() => status.Text.Contains("checked"), 20000);
        Program.Pump(500);

        PackMod Row(string id) => rows.Single(m => m.FileName.StartsWith(id + "-"));
        var start = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        string[] order = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "iris"];
        for (var i = 0; i < order.Length; i++) Row(order[i]).AddedAt = start.AddDays(i);
        Row("beta").Meta.Side = ModSide.Client;
        Row("zeta").Meta.Side = ModSide.Server;
        Row("gamma").Meta.Side = ModSide.Client;
        ModVersion Newer(string v) => new("v-" + v, v, v, [], [], "release", DateTimeOffset.UtcNow, 0, null, ModSource.Modrinth, [], []);
        Row("gamma").LatestVersion = Newer("1.2");
        Row("eta").LatestVersion = Newer("1.1");

        var box = (ComboBox)view.FindName("SortBox");
        string Order() => string.Join(",", grid.Items.OfType<PackMod>().Select(m => m.FileName.Split('-')[0]));
        void Pick(string tag)
        {
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().Single(i => i.Tag as string == tag);
            Program.Pump(400);
        }

        Check("the tab starts on Priority, the order it always had", (box.SelectedItem as ComboBoxItem)?.Tag as string == "Priority");
        Pick("Name");
        Check("Name: A-Z", Order() == "alpha,beta,delta,epsilon,eta,gamma,iris,zeta", Order());
        Pick("AddDate");
        Check("Add date: newest first", Order() == "iris,eta,zeta,epsilon,delta,gamma,beta,alpha", Order());
        Program.Shoot((FrameworkElement)host.Content, "mods-1-add-date", 1);
        Pick("UpdateDate");
        Check("Updates: the two with an update first", Order().StartsWith("eta,gamma,") || Order().StartsWith("gamma,eta,"), Order());
        Pick("Status");
        Check("Status: the disabled one first", Order().StartsWith("epsilon,"), Order());
        Pick("Side");
        Check("Side: client-only, server-only, then both", Order().StartsWith("beta,gamma,zeta,") || Order().StartsWith("gamma,beta,zeta,"), Order());
        Program.Shoot((FrameworkElement)host.Content, "mods-2-side", 1);
        Pick("Licence");
        WaitFor(() => rows.All(m => m.LicenceIfRead is not null), 10000);
        Program.Pump(500);
        // "All rights reserved" < "LGPL-3.0-only" (beta, iris: a tie, so by name) < "MIT" < "MIT / Apache-2.0"
        // < "Mozilla Public License 2.0", then the two that name none, by name.
        Check("Licence: A-Z, the two that name none last", Order() == "epsilon,beta,iris,alpha,gamma,delta,eta,zeta", Order());
        var column = (DataGridTextColumn)view.FindName("SortValueColumn");
        Check("...with a Licence column showing them", column.Visibility == Visibility.Visible && column.Header as string == "Licence");
        Program.Shoot((FrameworkElement)host.Content, "mods-3-licence", 1);

        var dir = (Button)view.FindName("SortDirButton");
        dir.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, dir));
        Program.Pump(400);
        Check("reversed: Z-A, still with the unnamed last", Order() == "delta,gamma,alpha,beta,iris,epsilon,eta,zeta", Order());
        Check("the sort is kept in settings", App.State.Settings.ModTabSortMode == ModListSortMode.Licence && App.State.Settings.ModTabSortReversed);

        var onSorting = typeof(DataGrid).GetMethod("OnSorting", F)!;
        var version = (DataGridColumn)view.FindName("VersionColumn");
        onSorting.Invoke(grid, [new DataGridSortingEventArgs(version)]);
        Program.Pump(400);
        Check("a Version header click picks Version in the box, natural direction",
            (box.SelectedItem as ComboBoxItem)?.Tag as string == "Version" && version.SortDirection == ListSortDirection.Ascending
            && column.Visibility == Visibility.Collapsed, $"{(box.SelectedItem as ComboBoxItem)?.Tag} {version.SortDirection}");
        onSorting.Invoke(grid, [new DataGridSortingEventArgs(version)]);
        Program.Pump(300);
        Check("...a second click reverses it", version.SortDirection == ListSortDirection.Descending && App.State.Settings.ModTabSortReversed);
        onSorting.Invoke(grid, [new DataGridSortingEventArgs((DataGridColumn)view.FindName("NameColumn"))]);
        Program.Pump(300);
        Check("a Name header click: Name, A-Z", Order() == "alpha,beta,delta,epsilon,eta,gamma,iris,zeta", Order());

        // ── multi-select ──
        var bar = (FrameworkElement)view.FindName("SelectionBar");
        grid.SelectedItems.Clear();
        grid.SelectedItem = Row("alpha");
        Program.Pump(200);
        Check("one selected row: no bulk bar", bar.Visibility == Visibility.Collapsed);
        grid.SelectedItems.Add(Row("eta"));
        grid.SelectedItems.Add(Row("gamma"));
        Program.Pump(300);
        var label = ((TextBlock)view.FindName("SelectionLabel")).Text;
        var update = ((Button)view.FindName("BulkUpdateButton")).Content as string;
        Check("three selected: the bar, with Update counting the two updates", bar.Visibility == Visibility.Visible
            && label == "3 selected" && update == "Update (2)", $"{label} / {update}");
        Check("...Enable is off, every one of them is on", !((Button)view.FindName("BulkEnableButton")).IsEnabled);
        Program.Shoot((FrameworkElement)host.Content, "mods-4-selected", 1);
        var disable = (Button)view.FindName("BulkDisableButton");
        disable.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, disable));
        Program.Pump(1500);
        Check("Disable turns the three off on disk", File.Exists(Path.Combine(App.State.Packs.GameDir(Pack), "mods", "alpha-1.0.jar.disabled"))
            && File.Exists(Path.Combine(App.State.Packs.GameDir(Pack), "mods", "eta-1.0.jar.disabled"))
            && File.Exists(Path.Combine(App.State.Packs.GameDir(Pack), "mods", "gamma-1.1.jar.disabled")));
        var enable = (Button)view.FindName("BulkEnableButton");
        grid.SelectedItems.Clear();
        foreach (var id in new[] { "alpha", "eta", "gamma" }) grid.SelectedItems.Add(Row(id));
        Program.Pump(300);
        enable.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, enable));
        Program.Pump(1500);
        Check("Enable turns them back on", File.Exists(Path.Combine(App.State.Packs.GameDir(Pack), "mods", "alpha-1.0.jar"))
            && File.Exists(Path.Combine(App.State.Packs.GameDir(Pack), "mods", "gamma-1.1.jar")));
        grid.SelectAll();
        Program.Pump(300);
        Check("Select all selects every row", grid.SelectedItems.Count == rows.Count, $"{grid.SelectedItems.Count}");
        host.Width = 440;
        Program.Pump(700);
        var scroller = Program.Find<ScrollViewer>(grid).FirstOrDefault();
        Program.Log($"narrow: grid {grid.ActualWidth:0}, offset {scroller?.HorizontalOffset:0} of {scroller?.ScrollableWidth:0}, columns "
            + string.Join(" | ", grid.Columns.Select(c => $"{c.Header}:{c.Visibility}:{c.ActualWidth:0}")));
        Program.Shoot((FrameworkElement)host.Content, "mods-5-narrow-all", 1);
        grid.UnselectAll();
        host.Close();

        // The real instance page, in the side panel: the Mods tab there.
        shell.OpenPackDetail(Pack, "Hearthstone Valley");
        Program.Pump(3000);
        if (((Frame)shell.FindName("SideFrame")).Content is Page page && page.FindName("DetailTabs") is TabControl tabs)
        {
            foreach (TabItem item in tabs.Items)
                if (item.Header?.ToString() == "Mods") { tabs.SelectedItem = item; break; }
            Program.Pump(5000);
            // The side panel's width: the Licence column shows, Version gives way to it.
            var tab = (ModListView)page.FindName("ModListCtrl");
            var tabBox = (ComboBox)tab.FindName("SortBox");
            tabBox.SelectedItem = tabBox.Items.OfType<ComboBoxItem>().Single(i => i.Tag as string == "Licence");
            Program.Pump(2500);
            Check("in the side panel the Licence column shows and Version gives way",
                ((DataGridColumn)tab.FindName("SortValueColumn")).Visibility == Visibility.Visible
                && ((DataGridColumn)tab.FindName("VersionColumn")).Visibility == Visibility.Collapsed,
                $"grid {((FrameworkElement)tab.FindName("ModGrid")).ActualWidth:0}");
            Program.Shoot((FrameworkElement)shell.Content, "mods-6-instance-page", 1);
        }
        else Check("instance page", false);
    }

    // ── Modpack Management ───────────────────────────────────────────────────

    private static void Hub(MainWindow shell)
    {
        var detail = FakeWorld.Detail(FakeWorld.Instances.Single(i => i.Id == Pack));
        var page = new ModManagementView(shell, detail);
        var host = new Window
        {
            Left = -24000, Top = -24000, Width = 1180, Height = 860, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Content = new Frame { Content = page, NavigationUIVisibility = System.Windows.Navigation.NavigationUIVisibility.Hidden },
        };
        host.Show();
        var rendered = typeof(ModManagementView).GetField("_rendered", F)!;
        IReadOnlyList<PackMod> Shown() => ((IReadOnlyList<object>)rendered.GetValue(page)!).OfType<PackMod>().ToList();
        Check("(Modpack Management loads the mods)", WaitFor(() => Shown().Count == 8, 20000), $"{Shown().Count}");
        Program.Pump(1500);
        var box = (ComboBox)page.FindName("SortBox");
        string Order() => string.Join(",", Shown().Select(m => m.FileName.Split('-')[0]));
        Check("the box words: Updates, then Side and Licence at the end",
            string.Join(",", box.Items.OfType<ComboBoxItem>().Select(i => i.Content)) == "Priority,Name,Add date,Updates,Status,Content size,Category,Side,Licence",
            string.Join(",", box.Items.OfType<ComboBoxItem>().Select(i => i.Content)));
        foreach (var m in Shown())
            m.Meta.Side = m.FileName.StartsWith("beta") || m.FileName.StartsWith("gamma") ? ModSide.Client
                        : m.FileName.StartsWith("zeta") ? ModSide.Server : ModSide.Both;
        box.SelectedIndex = (int)ModListSortMode.Side;
        Program.Pump(600);
        Check("Side: client-only, server-only, then both", Order().StartsWith("beta,gamma,zeta,") || Order().StartsWith("gamma,beta,zeta,"), Order());
        box.SelectedIndex = (int)ModListSortMode.Licence;
        WaitFor(() => Shown().All(m => m.LicenceIfRead is not null), 10000);
        Program.Pump(800);
        Check("Licence: the jars that name none last", Order().EndsWith(",eta,zeta") || Order().EndsWith(",zeta,eta"), Order());
        Check("...and each row's meta line names its licence", Shown().Single(m => m.FileName.StartsWith("alpha")).MetaLine.EndsWith("MIT"),
            Shown().Single(m => m.FileName.StartsWith("alpha")).MetaLine);
        Program.Shoot((FrameworkElement)host.Content, "hub-licence", 1);
        host.Close();
    }

    // ── the instance Shaders tab ─────────────────────────────────────────────

    private static void ShadersTab(MainWindow shell)
    {
        if (((Frame)shell.FindName("SideFrame")).Content is not Page page || page.FindName("DetailTabs") is not TabControl tabs)
        {
            Check("instance page for the Shaders tab", false);
            return;
        }
        Check("the instance page has a Shaders tab", tabs.Items.OfType<TabItem>().Any(t => t.Header?.ToString() == "Shaders"));
        foreach (TabItem item in tabs.Items)
            if (item.Header?.ToString() == "Shaders") { tabs.SelectedItem = item; break; }
        var view = (ShaderPackListView)page.FindName("ShaderPackListCtrl");
        var grid = (DataGrid)view.FindName("ShaderGrid");
        Check("(it lists the three packs)", WaitFor(() => grid.Items.Count == 3, 10000), $"{grid.Items.Count}");
        Program.Pump(800);
        var list = grid.Items.OfType<ShaderPackInfo>().ToList();
        Check("the active one is on, and first", list[0].FileName == "BSL_v8.2.09.zip" && list[0].IsActive && list.Count(s => s.IsActive) == 1);
        Check("Iris is found: no warning bar", ((FrameworkElement)view.FindName("NoLoaderBar")).Visibility == Visibility.Collapsed);
        Program.Shoot((FrameworkElement)shell.Content, "shaders-1-instance-page", 1);

        var set = typeof(ShaderPackListView).GetMethod("SetActiveAsync", F)!;
        var complementary = list.Single(s => s.FileName.StartsWith("Complementary"));
        Await((Task)set.Invoke(view, [complementary, true])!);
        Program.Pump(500);
        var iris = File.ReadAllText(Path.Combine(App.State.Packs.GameDir(Pack), "config", "iris.properties"));
        Check("switching another on points Iris at it", iris.Contains("shaderPack=ComplementaryReimagined_r5.4.zip") && iris.Contains("enableShaders=true"), iris);
        list = grid.Items.OfType<ShaderPackInfo>().ToList();
        Check("...and the one before is off", list.Count(s => s.IsActive) == 1 && list[0].FileName.StartsWith("Complementary"));
        Program.Shoot((FrameworkElement)shell.Content, "shaders-2-switched", 1);
        Await((Task)set.Invoke(view, [list[0], false])!);
        Program.Pump(500);
        iris = File.ReadAllText(Path.Combine(App.State.Packs.GameDir(Pack), "config", "iris.properties"));
        Check("switching the active one off turns shaders off", iris.Contains("enableShaders=false") && grid.Items.OfType<ShaderPackInfo>().All(s => !s.IsActive), iris);

        var bare = new ShaderPackListView();
        var host = new Window
        {
            Left = -24000, Top = -24000, Width = 700, Height = 360, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = new Border { Padding = new Thickness(16), Child = bare, Background = Page() }
        };
        host.Show();
        bare.Load(FakeWorld.Detail(FakeWorld.Instances.Single(i => i.Id == Bare)), shell);
        WaitFor(() => ((DataGrid)bare.FindName("ShaderGrid")).Items.Count == 1, 10000);
        Program.Pump(600);
        Check("an instance without Iris, Oculus or OptiFine gets the warning bar",
            ((FrameworkElement)bare.FindName("NoLoaderBar")).Visibility == Visibility.Visible);
        Program.Shoot((FrameworkElement)host.Content, "shaders-3-no-loader", 2);
        host.Close();
    }
}
