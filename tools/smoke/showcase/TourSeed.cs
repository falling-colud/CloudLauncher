using System.IO;
using System.IO.Compression;
using System.Text;
using CloudLauncher;
using CloudLauncher.Services;

namespace Showcase;

/// <summary>What the tour's instances hold on disk: mods, packs, shaders, worlds, screenshots, servers and config files.
/// Dates are set, so two runs of a day show the same words.</summary>
public static class TourSeed
{
    private static readonly List<string> Made = [];

    private static string Game(Guid pack) => App.State.Packs.GameDir(pack);

    private static string Place(Guid pack, string relative)
    {
        var path = Path.Combine(Game(pack), relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Made.Add(path);
        return path;
    }

    private static void Text(Guid pack, string relative, string text) => File.WriteAllText(Place(pack, relative), text.Replace("\r\n", "\n"));

    private static void Zip(string path, params (string Name, byte[] Data)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var to = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
            to.Write(data);
        }
    }

    private static byte[] Utf(string text) => Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"));

    private static void Mod(Guid pack, string id, string name, string version, string about, int size, int icon = 0, string licence = "MIT", string? needs = null, bool off = false)
    {
        var toml = $"modLoader=\"javafml\"\nloaderVersion=\"[4,)\"\nlicense=\"{licence}\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"{version}\"\ndisplayName=\"{name}\"\n"
            + (icon > 0 ? "logoFile=\"logo.png\"\n" : "") + $"authors=\"mossy\"\ndescription='''{about}'''\n"
            + (needs is null ? "" : $"[[dependencies.{id}]]\nmodId=\"{needs}\"\ntype=\"required\"\nversionRange=\"[1,)\"\nside=\"BOTH\"\n");
        var filler = new byte[size * 1024];
        new Random(id.Length * 31 + size).NextBytes(filler);
        var path = Place(pack, $"mods/{id}-neoforge-1.21.1-{version}.jar" + (off ? ".disabled" : ""));
        List<(string, byte[])> files = [("META-INF/MANIFEST.MF", Utf("Manifest-Version: 1.0\n")), ("META-INF/neoforge.mods.toml", Utf(toml)), ("assets/data.bin", filler)];
        if (icon > 0) files.Add(("logo.png", FakeStores.Png(64, 64, icon)));
        Zip(path, [.. files]);
    }

    private static NbtTag Long(string name, long value) => new() { Type = NbtTagType.Long, Name = name, NumericValue = value };

    private static void World(Guid pack, string folder, string name, int mode, int difficulty, bool cheats, TimeSpan played, int icon)
    {
        var data = NbtTag.NewCompound("Data");
        data.Children.Add(NbtTag.NewString("LevelName", name));
        data.Children.Add(NbtTag.NewInt("GameType", mode));
        data.Children.Add(NbtTag.NewByte("Difficulty", difficulty));
        data.Children.Add(NbtTag.NewByte("hardcore", 0));
        data.Children.Add(NbtTag.NewByte("allowCommands", cheats ? 1 : 0));
        data.Children.Add(Long("LastPlayed", new DateTimeOffset(FakeWorld.Now.UtcDateTime.Date.AddHours(12) - played, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        var version = NbtTag.NewCompound("Version");
        version.Children.Add(NbtTag.NewString("Name", "1.21.1"));
        data.Children.Add(version);
        var gen = NbtTag.NewCompound("WorldGenSettings");
        gen.Children.Add(Long("seed", 482_915_377 + icon));
        data.Children.Add(gen);
        var root = NbtTag.NewCompound();
        root.Children.Add(data);
        Nbt.WriteFile(Place(pack, $"saves/{folder}/level.dat"), root, NbtCompression.GZip);
        File.WriteAllBytes(Place(pack, $"saves/{folder}/icon.png"), FakeStores.Png(64, 64, icon));
        File.WriteAllBytes(Place(pack, $"saves/{folder}/region/r.0.0.mca"), new byte[icon * 90_000]);
        Zip(Place(pack, $"saves/{folder}/datapacks/lantern-recipes.zip"), ("pack.mcmeta", Utf("{\"pack\":{\"pack_format\":48,\"description\":\"More ways to make lanterns\"}}")), ("pack.png", FakeStores.Png(64, 64, icon + 40)));
        Zip(Place(pack, $"saves/{folder}/datapacks/one-player-sleep.zip"), ("pack.mcmeta", Utf("{\"pack\":{\"pack_format\":15,\"description\":\"One sleeper is enough\"}}")));
    }

    private static void ResourcePack(Guid pack, string file, int format, string about, int icon) =>
        Zip(Place(pack, "resourcepacks/" + file), ("pack.mcmeta", Utf($"{{\"pack\":{{\"pack_format\":{format},\"description\":\"{about}\"}}}}")),
            ("pack.png", FakeStores.Png(64, 64, icon)), ("assets/minecraft/textures/block/stone.png", FakeStores.Png(16, 16, icon)));

    public static void All()
    {
        Guid h = FakeWorld.Hearthstone, s = FakeWorld.Skyline;
        Mod(h, "lanternpaths", "Lantern Paths", "1.5.0", "Hang lanterns on chains, posts and ropes, and let them sway in the wind.", 48, 1, needs: "ropelib");
        Mod(h, "ropelib", "Rope Library", "2.1.3", "Ropes for other mods.", 22, 0, "LGPL-3.0-only");
        Mod(h, "copperrails", "Copper Rails", "1.4.0", "Rails that weather over time.", 120, 2);
        Mod(h, "quietrain", "Quiet Rain", "0.9.1", "Rain you can sleep to.", 310, 3, "All rights reserved");
        Mod(h, "bigbackpacks", "Big Backpacks Reforged and Rebalanced for Large Modpacks", "3.22.0+mc1.21.1", "Backpacks in nine sizes with upgrades for smelting, sorting and feeding.", 640, 4);
        Mod(h, "fieldguide", "Field Guide", "1.0.0", "A book that writes itself as you explore.", 15, 5, off: true);
        Mod(h, "deepwells", "Deep Wells", "1.2.0", "Wells reach down to the aquifer.", 33, 6, needs: "ropelib");
        Mod(h, "millandoven", "Mill and Oven", "1.3.0", "Flour, dough and forty kinds of bread.", 210, 7);
        Mod(h, "chunksense", "Chunk Sense", "0.4.2", "Shows which chunks cost the server time.", 41, 8, off: true);
        Mod(h, "talldoors", "Tall Doors", "1.1.0", "Doors for people who build big.", 18, 9);
        Mod(h, "iris", "Iris", "1.8.1", "Shaders.", 900, 10, "LGPL-3.0-only");
        Mod(s, "copperrails", "Copper Rails", "1.3.0", "Rails that weather over time.", 118, 2);
        Mod(s, "weathervane", "Weather Vane", "1.0.4", "Tells you when the storm will be here.", 12, 11);

        Text(h, ".cloudlauncher/mods.json", """
            {
              "Version": 2,
              "Mods": {
                "file:lanternpaths-neoforge-1.21.1-1.5.0.jar": { "Categories": ["Decoration"], "Priority": 2, "ContentSize": 2, "Side": 0 },
                "file:ropelib-neoforge-1.21.1-2.1.3.jar": { "Categories": ["Library"], "IsLibrary": true },
                "file:copperrails-neoforge-1.21.1-1.4.0.jar": { "Categories": ["Transport"], "Priority": 1, "ContentSize": 3 },
                "file:quietrain-neoforge-1.21.1-0.9.1.jar": { "Categories": ["Ambience"], "Side": 1, "UpdateLocked": true },
                "file:deepwells-neoforge-1.21.1-1.2.0.jar": { "Categories": ["Decoration", "World"], "IsTesting": true, "ContentSize": 1 }
              },
              "Categories": [ { "Name": "Library", "Builtin": true }, { "Name": "Decoration", "Color": "#C8913B" }, { "Name": "Transport", "Color": "#5B9BD5" }, { "Name": "Ambience", "Color": "#7FB069" }, { "Name": "World" } ],
              "Advanced": { "AutoDownloadDependencies": true, "CascadeDisableDependents": true, "CascadeDisableLibraries": true, "WarnOnUpdateIncompatible": true, "ShowDependencyLines": true, "DefaultClusterMode": 0 },
              "CustomLayout": {}, "CategoryLayout": {}, "CollapsedCategories": [],
              "TagDefs": [ { "Name": "Lite", "Color": "#5B9BD5" }, { "Name": "Cosy", "Color": "#7FB069" } ],
              "Tags": { "lanternpaths": ["Cosy", "Lite"], "quietrain": ["Cosy"] }
            }
            """);

        ResourcePack(h, "Soft Ores 1.4.zip", 34, "Ores you can spot from across a cave", 21);
        ResourcePack(h, "Ivy Leaves.zip", 34, "Bushier leaves", 22);
        ResourcePack(h, "Old Paper.zip", 15, "For an older version", 23);
        ResourcePack(s, "Soft Ores 1.4.zip", 34, "Ores you can spot from across a cave", 21);
        Zip(Place(h, "shaderpacks/Dusk_r5.4.zip"), ("shaders/final.fsh", Utf("void main() {}")));
        Zip(Place(h, "shaderpacks/Meadow v8.2.zip"), ("shaders/final.fsh", Utf("void main() {}")));
        Text(h, "config/iris.properties", "enableShaders=true\nshaderPack=Dusk_r5.4.zip\n");

        World(h, "Valley Survival", "Valley Survival", 0, 2, false, TimeSpan.FromDays(1), 31);
        World(h, "Creative Tests", "Creative Tests", 1, 0, true, TimeSpan.FromDays(3), 32);
        World(s, "Sky Yard", "Sky Yard", 1, 1, true, TimeSpan.FromDays(9), 33);

        for (var i = 0; i < 5; i++) File.WriteAllBytes(Place(h, $"screenshots/2026-09-{20 + i}_21.{10 + i * 7}.05.png"), FakeStores.Png(854, 480, 50 + i));

        Text(h, "options.txt", "version:3955\nfov:0.25\nrenderDistance:14\nguiScale:3\nmaxFps:120\nenableVsync:false\nlang:en_us\nresourcePacks:[\"vanilla\",\"mod_resources\",\"file/Soft Ores 1.4.zip\"]\nincompatibleResourcePacks:[]\nkey_key.forward:key.keyboard.w\nkey_key.jump:key.keyboard.space\nsoundCategory_master:0.6\n");
        Text(h, "config/lanternpaths-client.toml", "#How far lanterns sway, 0 to 1\nsway = 0.4\n#Show the hook\nshowHook = true\n\n[wind]\n\t#Wind strength\n\tstrength = 2\n\tcolours = [\"amber\", \"white\"]\n");
        Text(h, "config/copperrails.json", "{\n  \"weathering\": true,\n  \"ticksPerStage\": 24000,\n  \"stages\": [\"new\", \"exposed\", \"oxidised\"]\n}\n");
        Text(h, "config/quietrain/quietrain.properties", "# Quiet Rain\nvolume=0.35\nthunder=false\n");
        Text(h, "config/millandoven-common.toml", "flourPerWheat = 2\nkinds = 40\n");
        Text(h, "kubejs/server_scripts/recipes.js", "// Bread for everyone\nServerEvents.recipes(event => {\n  event.shapeless('4x millandoven:roll', ['millandoven:dough', '#c:salt'])\n})\n");
        Text(s, "config/copperrails.json", "{\n  \"weathering\": false,\n  \"ticksPerStage\": 48000,\n  \"stages\": [\"new\", \"exposed\", \"oxidised\"]\n}\n");
        Text(s, "config/millandoven-common.toml", "flourPerWheat = 2\nkinds = 40\n");

        var list = NbtTag.NewList("servers", NbtTagType.Compound);
        foreach (var (name, ip) in new[] { ("Friday Night SMP", "127.0.0.1:9"), ("Lantern Festival", "127.0.0.1:9") })
        {
            var one = NbtTag.NewCompound();
            one.Children.Add(NbtTag.NewString("ip", ip));
            one.Children.Add(NbtTag.NewString("name", name));
            one.Children.Add(NbtTag.NewByte("hidden", 0));
            list.Children.Add(one);
        }
        var servers = NbtTag.NewCompound();
        servers.Children.Add(list);
        Nbt.WriteFile(Place(h, "servers.dat"), servers);

        for (var i = 0; i < Made.Count; i++)
        {
            var when = FakeWorld.Now.UtcDateTime.Date.AddDays(-2 - i % 11).AddHours(8 + i % 9);
            File.SetCreationTimeUtc(Made[i], when);
            File.SetLastWriteTimeUtc(Made[i], when);
        }
        foreach (var pack in new[] { h, s }) App.State.ModMetadata.Invalidate(pack);
    }
}
