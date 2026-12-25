using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Showcase;

/// <summary>A small fictional Modrinth and CurseForge behind the fake launcher server's proxy, and the pictures their pages show.
/// Off unless a scenario turns it on; without it the stores answer 404, as before.</summary>
public static class FakeStores
{
    public static bool On;

    public sealed record Reply(byte[] Body, string Type, int Status = 200);

    private sealed record Project(int N, string Name, string Author, string Summary, string[] Categories, long Downloads, bool Full = false)
    {
        public string Slug => FakeWorld.Slug(Name);
        public string Id => "Fk" + N.ToString("D6");
        public int Cf => 700000 + N;
    }

    private static readonly Project[] Projects =
    [
        new(1, "Lantern Paths", "mossy", "Hang lanterns on chains, posts and ropes, and let them sway in the wind.", ["Decoration", "World gen"], 4_812_330, true),
        new(2, "Copper Rails", "tobi", "Rails that weather over time. Trains get slower on green ones, so keep them waxed.", ["Transport", "Technology"], 1_204_118),
        new(3, "Quiet Rain", "ivy", "Rain you can sleep to.", ["Audio"], 803_551),
        new(4, "Big Backpacks Reforged and Rebalanced for Large Modpacks", "jun", "Backpacks in nine sizes with upgrades for smelting, sorting and feeding, and a search box that finds what you put away two weeks ago.", ["Storage", "Equipment", "Utility"], 22_910_004),
        new(5, "Field Guide", "sol", "A book that writes itself as you explore.", ["Utility", "Adventure"], 91_330),
        new(6, "Deep Wells", "mara", "Wells reach down to the aquifer and never run dry.", ["World gen"], 45_872),
        new(7, "Mill and Oven", "ivy", "Flour, dough and forty kinds of bread.", ["Food"], 640_218),
        new(8, "Chunk Sense", "jun", "Shows which chunks cost the server time.", ["Performance", "Utility"], 377_120),
        new(9, "Tall Doors", "tobi", "Doors for people who build big.", ["Decoration"], 12_044),
        new(10, "Weather Vane", "mossy", "Tells you when the storm will be here.", ["Technology"], 5_006),
        new(11, "Old Maps", "sol", "Maps that yellow with age.", ["Adventure"], 2_318),
        new(12, "Pocket Garden", "ivy", "A garden that fits in a flower pot.", ["Food", "Decoration"], 960),
    ];

    private static string Pic(string what) => $"http://127.0.0.1:{Program.Port}/pic/{what}";

    public static Reply? Answer(string method, string path, System.Collections.Specialized.NameValueCollection q, string body)
    {
        if (path.StartsWith("pic/", StringComparison.Ordinal)) return Picture(path[4..]);
        if (!On) return null;
        object? answer = path.StartsWith("proxy/modrinth/", StringComparison.Ordinal) ? Modrinth(method, path[15..], q, body)
            : path.StartsWith("proxy/curseforge/", StringComparison.Ordinal) ? CurseForge(method, path[17..], q, body) : null;
        return answer is null ? null : new Reply(JsonSerializer.SerializeToUtf8Bytes(answer, answer.GetType()), "application/json");
    }

    private static IEnumerable<Project> Matching(string? words) => Projects.Where(p => string.IsNullOrWhiteSpace(words)
        || (p.Name + " " + p.Summary).Contains(words, StringComparison.OrdinalIgnoreCase));

    // ── Modrinth ─────────────────────────────────────────────────────────────

    private static object? Modrinth(string method, string path, System.Collections.Specialized.NameValueCollection q, string body)
    {
        if (path == "search")
        {
            var offset = int.TryParse(q["offset"], out var o) ? o : 0;
            return new
            {
                hits = Matching(q["query"]).Skip(offset).Select(p => new
                {
                    project_id = p.Id, slug = p.Slug, title = p.Name, author = p.Author, description = p.Summary, downloads = p.Downloads,
                    icon_url = Pic($"icon-{p.N}.png"), categories = p.Categories.Select(c => c.ToLowerInvariant().Replace(' ', '-'))
                }),
                total_hits = Projects.Length
            };
        }
        if (path == "tag/category")
            return new[] { "adventure", "decoration", "economy", "equipment", "food", "library", "magic", "optimization", "storage", "technology", "transportation", "utility", "worldgen" }
                .SelectMany(n => new[] { "mod", "modpack", "resourcepack", "shader", "datapack" }.Select(t => new { name = n, project_type = t, header = "categories" }));
        if (path == "projects") return Projects.Where(p => (q["ids"] ?? "").Contains(p.Id)).Select(ModrinthProject);
        if (path.StartsWith("version_files", StringComparison.Ordinal)) return new Dictionary<string, object>();
        if (Regex.Match(path, "^version/(Fk[0-9]+)v([0-9]+)$") is { Success: true } one && Find(one.Groups[1].Value) is { } owner)
            return ModrinthVersion(owner, int.Parse(one.Groups[2].Value));
        if (Regex.Match(path, "^project/([^/]+)(/version)?$") is { Success: true } m && Find(m.Groups[1].Value) is { } project)
            return m.Groups[2].Success ? Enumerable.Range(1, 6).Reverse().Select(v => ModrinthVersion(project, v)).ToList() : ModrinthProject(project);
        return null;
    }

    private static Project? Find(string idOrSlug) => Projects.FirstOrDefault(p => p.Id == idOrSlug || p.Slug == idOrSlug || p.Cf.ToString() == idOrSlug);

    private static object ModrinthProject(Project p) => new
    {
        id = p.Id, slug = p.Slug, title = p.Name, description = p.Summary, body = p.Full ? Markdown : $"# {p.Name}\n\n{p.Summary}\n\nWorks on servers and in single player.",
        downloads = p.Downloads, icon_url = Pic($"icon-{p.N}.png"), categories = p.Categories, issues_url = "https://example.org/issues",
        source_url = "https://example.org/source", wiki_url = "https://example.org/wiki", discord_url = (string?)null,
        gallery = Enumerable.Range(1, p.Full ? 5 : 1).Select(i => new { url = Pic($"shot-{p.N * 10 + i}.png"), title = $"Evening {i}", description = "On the way home" })
    };

    private static object ModrinthVersion(Project p, int v) => new
    {
        id = $"{p.Id}v{v}", project_id = p.Id, name = $"{p.Name} 1.{v}.0", version_number = $"1.{v}.0", game_versions = v > 2 ? new[] { "1.21.1", "1.21" } : ["1.20.1"],
        loaders = new[] { "neoforge", "fabric" }, version_type = v == 6 ? "beta" : v == 1 ? "alpha" : "release", date_published = FakeWorld.Now.AddDays(-(7 - v) * 19),
        downloads = 1200 * v, changelog = Changelog(v), dependencies = v == 5 ? new[] { new { project_id = Projects[4].Id, version_id = (string?)null, dependency_type = "required", file_name = (string?)null } } : [],
        files = new[] { new { filename = $"{p.Slug}-1.{v}.0.jar", url = Pic("file.jar"), size = 48_213L * v, primary = true, hashes = new { sha512 = new string((char)('a' + v), 128) } } }
    };

    private static string Changelog(int v) => $"""
        ## 1.{v}.0

        - Lanterns no longer fall through ropes
        - **New:** hang them from *trapdoors*
        - Fixed a crash with `Copper Rails`

        Thanks to everyone who sent a [report](https://example.org/issues).
        """;

    // ── CurseForge ───────────────────────────────────────────────────────────

    private static object? CurseForge(string method, string path, System.Collections.Specialized.NameValueCollection q, string body)
    {
        if (path == "mods/search")
        {
            var index = int.TryParse(q["index"], out var o) ? o : 0;
            var hits = q["slug"] is { Length: > 0 } slug ? Projects.Where(p => p.Slug == slug) : Matching(q["searchFilter"]);
            return new { data = hits.Skip(index).Select(CurseForgeMod), pagination = new { index, pageSize = 30, resultCount = Projects.Length, totalCount = Projects.Length } };
        }
        if (path == "categories")
            return new { data = new[] { "Adventure and RPG", "API and Library", "Armor, Tools, and Weapons", "Cosmetic", "Food", "Map and Information", "Performance", "Storage", "Technology", "World Gen" }.Select((n, i) => new { id = 400 + i, name = n }) };
        if (path == "mods" && method == "POST")
            return new { data = Projects.Where(p => body.Contains(p.Cf.ToString())).Select(CurseForgeMod) };
        if (Regex.Match(path, "^mods/([0-9]+)(?:/(description|files))?(?:/([0-9]+))?(?:/(changelog|download-url))?$") is not { Success: true } m || Find(m.Groups[1].Value) is not { } p) return null;
        var version = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) % 10 : 0;
        return (m.Groups[2].Value, m.Groups[3].Success, m.Groups[4].Value) switch
        {
            ("description", _, _) => new { data = p.Full ? Html : $"<h1>{p.Name}</h1><p>{p.Summary}</p><p>Works on servers and in single player.</p>" },
            ("files", true, "changelog") => new { data = $"<h2>1.{version}.0</h2><ul><li>Lanterns no longer fall through ropes</li><li><strong>New:</strong> hang them from <em>trapdoors</em></li></ul>" },
            ("files", true, "download-url") => new { data = Pic("file.jar") },
            ("files", true, _) => new { data = CurseForgeFile(p, version) },
            ("files", false, _) => new { data = Enumerable.Range(1, 6).Reverse().Select(v => CurseForgeFile(p, v)), pagination = new { index = 0, pageSize = 50, resultCount = 6, totalCount = 6 } },
            _ => new { data = CurseForgeMod(p) }
        };
    }

    private static object CurseForgeMod(Project p) => new
    {
        id = p.Cf, name = p.Name, slug = p.Slug, summary = p.Summary, downloadCount = p.Downloads, classId = 6, allowModDistribution = p.N != 9,
        logo = new { url = Pic($"icon-{p.N}.png"), thumbnailUrl = Pic($"icon-{p.N}.png") }, authors = new[] { new { name = p.Author } },
        categories = p.Categories.Select(c => new { name = c }),
        links = new { websiteUrl = "https://www.curseforge.com/minecraft/mc-mods/" + p.Slug, wikiUrl = "https://example.org/wiki", issuesUrl = "https://example.org/issues", sourceUrl = "https://example.org/source" },
        screenshots = Enumerable.Range(1, p.Full ? 5 : 1).Select(i => new { url = Pic($"shot-{p.N * 10 + i}.png"), thumbnailUrl = Pic($"shot-{p.N * 10 + i}.png"), title = $"Evening {i}", description = "On the way home" }),
        latestFiles = new[] { CurseForgeFile(p, 5) }
    };

    private static object CurseForgeFile(Project p, int v) => new
    {
        id = p.Cf * 10 + v, modId = p.Cf, displayName = $"{p.Name} 1.{v}.0", fileName = $"{p.Slug}-1.{v}.0.jar", fileDate = FakeWorld.Now.AddDays(-(7 - v) * 19), fileLength = 48_213L * v,
        downloadCount = 1200 * v, downloadUrl = Pic("file.jar"), gameVersions = v > 2 ? new[] { "1.21.1", "NeoForge", "Client", "Server" } : ["1.20.1", "Forge"], releaseType = v == 6 ? 2 : v == 1 ? 3 : 1,
        dependencies = v == 5 ? new[] { new { modId = Projects[4].Cf, relationType = 3 } } : [], fileFingerprint = 1000L + p.N, hashes = new[] { new { value = "0", algo = 1 } }
    };

    // ── what an author writes ────────────────────────────────────────────────

    /// <summary>A CurseForge page the way their editor stores one: colours, sizes, a table, a spoiler, a video, pictures in links.</summary>
    private static string Html => $"""
        <p style="text-align: center;"><img src="{Pic("banner-1.png")}" alt="Lantern Paths" width="700" /></p>
        <h1 style="text-align: center;"><span style="color: #f1c40f;">Lantern Paths</span></h1>
        <p style="text-align: center;"><span style="font-size: 18px;">Hang them. Light them. <em>Let them sway.</em></span></p>
        <p style="text-align: center;"><a href="https://example.org/discord"><img src="{Pic("badge-discord-chat-5865F2.svg")}" /></a> <a href="https://example.org/wiki"><img src="{Pic("badge-wiki-read-2ecc71.svg")}" /></a> <img src="{Pic("badge-loader-neoforge-orange.svg")}" /></p>
        <hr />
        <h2>What it adds</h2>
        <p>Every lantern can hang from a <strong>chain</strong>, a <strong>post</strong> or a <strong>rope</strong>, and moves when somebody walks past. <u>Nothing ticks</u> while nobody looks, so a street of <code>400</code> lanterns costs <del>a lot</del> nothing.</p>
        <ul><li>Chains up to 16 blocks long<ul><li>copper ones weather</li><li>iron ones rust in the rain</li></ul></li><li>Posts with one to four arms</li><li>Ropes between any two blocks</li></ul>
        <ol><li>Craft a hook</li><li>Click a block</li><li>Hang a lantern</li></ol>
        <p><img src="{Pic("anim.gif")}" width="64" height="64" /> A lantern in the wind.</p>
        <table style="width: 100%;" border="1" cellpadding="6"><tbody><tr><th>Lantern</th><th>Light</th><th>Made from</th></tr><tr><td>Paper</td><td style="text-align: center;">12</td><td>Paper and a stick</td></tr><tr><td>Copper</td><td style="text-align: center;">14</td><td>Copper and glass</td></tr><tr><td>Soul</td><td style="text-align: center;">10</td><td><span style="color: #3498db;">Soul sand</span></td></tr></tbody></table>
        <h3>Commands</h3>
        <pre><code class="language-text">/lantern sway on
        /lantern wind 0.4</code></pre>
        <blockquote><p>It makes the walk home worth it. <em>ivy</em></p></blockquote>
        <div class="spoiler"><p>The hidden lantern is under the well.</p></div>
        <p><iframe src="https://www.youtube.com/embed/abcdefghijk" width="560" height="315" allowfullscreen="allowfullscreen"></iframe></p>
        <p style="text-align: right;"><span style="font-size: 12px; color: #7f8c8d;">You may use it in any modpack. Ask before you port it: <a href="mailto:mossy@example.org">write to me</a>.</span></p>
        """;

    /// <summary>A Modrinth page in Markdown, with the pieces of HTML authors mix in.</summary>
    private static string Markdown => $$"""
        <center>

        ![Lantern Paths]({{Pic("banner-1.png")}})

        [![Discord]({{Pic("badge-discord-chat-5865F2.svg")}})](https://example.org/discord) ![Loader]({{Pic("badge-loader-neoforge-orange.svg")}})

        </center>

        # Lantern Paths

        Hang lanterns from **chains**, *posts* and ropes, and let them sway. ~~They used to fall.~~

        ## Features

        - Chains up to 16 blocks long
          - copper ones weather
          - iron ones rust
        - Posts with one to four arms
        - [x] Works on servers
        - [ ] Works on the moon

        | Lantern | Light | Made from |
        |:--------|:-----:|----------:|
        | Paper   | 12    | Paper and a stick |
        | Copper  | 14    | Copper and glass |

        > It makes the walk home worth it.

        ```json
        { "sway": true, "wind": 0.4 }
        ```

        <details>
        <summary>Questions</summary>

        **Does it lag?** No.

        </details>

        1. Craft a hook
        2. Click a block

        ---

        Inline `code`, a [link](https://example.org) and a picture ![dot]({{Pic("anim.gif")}}).
        """;

    // ── pictures ─────────────────────────────────────────────────────────────

    private const string Gif = "R0lGODlhQABAAIEAABgYHPC0KFrIeOZaUCH/C05FVFNDQVBFMi4wAwEAAAAh+QQADAAAACwAAAAAQABAAAAIzAABCBxIsKDBgwgTKlzIsKHDhxAjSpxIsaLFiwoFaNSIsSPCjSA5ehwZsuTIjiVTnrSYsuVKii1VvowY0+XMhzVl3myY0+ROnj1B/gQaVOTQhUUFHCXacynTmE4d5oyK0ybVqhuvat3KtavCAGDDih0L1isAsmjFmk3Ldi1btG7fjo0rNyzdugHu1tUrl+9bv2294lUreHDZwoYBp1UMF/Fgs5AjS55MubLly5gza97MubPnz6BDix7teYDp06gHVE7NejVr1K5fm64cEAAh+QQBDAAEACwEAAQAJQA8AIEYGBzwtChayHjmWlAI7QAJCBxIsKDBggASJjzIsKFBhRAXOpyIMGJEihgtasToUKNHjgw9bgRZUaRFkgRPpryIUiDEhi9bElA4kaZMiTUByNzJsydFAQIwAt0JNKjDokSRMixqtCXToQSfNkUptSpTnlar9swqdebIgwHChuWq9CNDsWLJDjQLFu1YqytVtnUbgMDTh18N0g1Lka3evX3zFtxbN6fcv3QDHx4M2DDLuW4VP0Yc2XFMyGglX6ac2bJNzGI1f+Yc2jNO0nxN6zzb2Kfr17Bjy55Nu7bt27hz697Nu7fv38CDxx5AvLjx4caTI09efDnzATsDAgAh+QQBDAAEACwMAAsAHQA1AIEYGBzwtChayHjmWlAIygAJCBxIsOBAAAgRGlzIkEDChwobNoRIUeJCihgtEsTIUaNAjhk1guxoseJGiCITTlRZMuJKACk9uvRIs6bMkAIFCPCok2ROnRZ1CvBJQOhOhkaJGgVKcOlQnEWdShVKNOrUpQ6hWr0qNKvJplyZVv159aDWgWXNfjUYYGmAACfXFnxLl25clAzr1r37sKFeu2rxLvz7li/LwYQNz5yb2Kbjx5AjS55MubLly5gza97MubPnz6BDOx5AurRpyKZTD0CtujTr1qsbBgQAIfkEAQwABAAsFAASABkALgCBGBgc8LQoWsh45lpQCKYACQgcSBCAQYMEEyoceLAhwoULHUqEmFCiRYoCLWrEqPFiQYsBQoocSTKkxpAJS47cCFFlAI8UVU7EKLCkQ5oESd7EWXPlQQECeAL1aRBoUIxGiQIwenQhU6VMgSaMKgAq1atJRTrEelVnQ65UvX4FO1TsWK4yLaJViZQpz7dw48qdS7eu3bt48+rdy7ev37+AA9sdQLiwYbiGEw9ArLgw48aLBwYEACH5BAEMAAQALBgAGAAdACgAgRgYHPC0KFrIeOZaUAi7AAkIJACgoMGCAxMKDMCwIcOEBw8qTOjQIcSIBQNMXFjxoUCMBj0q7OgRZEiRA0lqNHkSJQGVBFkCsEiRpMyMNDl2xKhwZs6XNg1u1KkxZVAAQ40WJeoQYVKjNTs+nQpzalKVAgRYJZA1asWsWp+C9eoQbNiNZsk2NNs1IduzSd/KTWt1rtytXO2yxZtXL9ytfvm6nSt44t7CiBMrXsy4sePHkCNLnkzZ8YDLmDMnzsx5wObOmD+D9kwgIAAh+QQBDAAEACwYABgAJQAoAIEYGBzwtChayHjmWlAIzgAJCBxIUCCAgwgPFiQYoKHDhgsXJkwYUeDDhxUJTkSY8aLDjAM3KqzoESJIAiIBdCx5EqXIlR5bpoR5UeZLkiwLTnS5kSbGkClvRiwZAGjQnjhj8jy6M2lNpjOdYoQqdCFRqlULXm1qFOnQkhQrZmUIdmRGji0jmgW5Nq3bt3DjvhUgIC1duQLp1gWpFy8BvXsjAvYL+C7BwoHjIl48mDBjxH7zPi4cWfLkxJEvVy74eLPgxp5Dix5NurRpkANSq149erXrAa1fq44te0BAADs=";

    private static Reply? Picture(string name)
    {
        if (name == "anim.gif") return new Reply(Convert.FromBase64String(Gif), "image/gif");
        if (name == "file.jar") return new Reply([0x50, 0x4B, 5, 6, .. new byte[18]], "application/java-archive");
        if (Regex.Match(name, "^badge-([^-]+)-([^-]+)-([^.]+)\\.svg$") is { Success: true } b)
        {
            string left = b.Groups[1].Value, right = b.Groups[2].Value, colour = b.Groups[3].Value;
            if (colour.Length == 6 && colour.All(Uri.IsHexDigit)) colour = "#" + colour;
            int lw = left.Length * 7 + 14, rw = right.Length * 7 + 14;
            return new Reply(Encoding.UTF8.GetBytes($"""
                <svg xmlns="http://www.w3.org/2000/svg" width="{lw + rw}" height="20" role="img"><linearGradient id="s" x2="0" y2="100%"><stop offset="0" stop-color="#bbb" stop-opacity=".1"/><stop offset="1" stop-opacity=".1"/></linearGradient><clipPath id="r"><rect width="{lw + rw}" height="20" rx="3" fill="#fff"/></clipPath><g clip-path="url(#r)"><rect width="{lw}" height="20" fill="#555"/><rect x="{lw}" width="{rw}" height="20" fill="{colour}"/><rect width="{lw + rw}" height="20" fill="url(#s)"/></g><g fill="#fff" text-anchor="middle" font-family="Verdana,Geneva,DejaVu Sans,sans-serif" font-size="11"><text x="{lw / 2}" y="14">{left}</text><text x="{lw + rw / 2}" y="14">{right}</text></g></svg>
                """), "image/svg+xml");
        }
        if (Regex.Match(name, "^(icon|shot|banner)-([0-9]+)\\.png$") is not { Success: true } m) return null;
        var (w, h) = m.Groups[1].Value switch { "icon" => (96, 96), "banner" => (1200, 300), _ => (960, 540) };
        return new Reply(Png(w, h, int.Parse(m.Groups[2].Value)), "image/png");
    }

    /// <summary>A landscape of three hills under a sky, in colours that follow from the number.</summary>
    public static byte[] Png(int w, int h, int seed)
    {
        var rng = new Random(seed * 7919);
        double hue = rng.NextDouble() * 6, a = 2 + rng.NextDouble() * 3, b = rng.NextDouble() * 6;
        byte Tone(double phase, double light) => (byte)Math.Clamp((0.5 + 0.5 * Math.Sin(hue + phase)) * 150 * light + 60 * light, 0, 255);
        var raw = new byte[(w * 3 + 1) * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double u = (double)x / w, v = (double)y / h;
                var hill = v > 0.82 + 0.06 * Math.Sin(u * a * 9 + b) ? 0.35 : v > 0.66 + 0.09 * Math.Sin(u * a * 5 + b * 2) ? 0.55 : v > 0.5 + 0.12 * Math.Sin(u * a * 3 + b * 3) ? 0.8 : 1.35 - v * 0.5;
                var at = y * (w * 3 + 1) + 1 + x * 3;
                (raw[at], raw[at + 1], raw[at + 2]) = (Tone(0, hill), Tone(2.1, hill), Tone(4.2, hill));
            }
        using var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, w);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        (head[8], head[9]) = (8, 2);
        Chunk(file, "IHDR", head);
        using (var packed = new MemoryStream())
        {
            using (var z = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);
            Chunk(file, "IDAT", packed.ToArray());
        }
        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    private static void Chunk(Stream to, string type, byte[] data)
    {
        var whole = new byte[data.Length + 4];
        Encoding.ASCII.GetBytes(type, whole);
        data.CopyTo(whole, 4);
        var number = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        to.Write(number);
        to.Write(whole);
        var crc = 0xFFFFFFFFu;
        foreach (var x in whole)
        {
            crc ^= x;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        to.Write(number);
    }
}
