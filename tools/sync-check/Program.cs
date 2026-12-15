using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.SyncCheck;

/// <summary>Collects log lines as they are reported (Progress&lt;T&gt; would post them later).</summary>
internal sealed class Lines(List<string> into) : IProgress<string>
{
    public void Report(string value) { lock (into) into.Add(value); }
}

internal static class Program
{
    private static int _failures;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 && !ok ? "  | " + detail : "")}");
    }

    private static async Task<int> Main()
    {
        // Own profile and folders, set before any launcher type is touched (AppSettings fixes its data
        // folder when first used), so the real launcher's settings, secrets and packs are never read.
        var profile = "sync-check-" + Environment.ProcessId;
        Environment.SetEnvironmentVariable("CL_PROFILE", profile);
        var profileDir = Path.Combine(AppSettings.AppDataBasePath, "CloudLauncher", profile);
        var work = Path.Combine(Path.GetTempPath(), "cl-" + profile);
        var packId = Guid.NewGuid();

        using var server = new FakeSyncServer(packId);
        server.Start();
        try
        {
            var settings = new AppSettings
            {
                ServerUrl = server.BaseUrl,
                AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
                PacksRoot = Path.Combine(work, "packs"),
                UserId = Guid.NewGuid(),
            };
            settings.SetSessionTokens("sync-check-access-token", "sync-check-refresh-token");
            var api = new ApiClient(settings);
            var packs = new PackFolderService(settings, api);

            var root = Path.Combine(settings.PacksRoot, "sync-check-pack");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, ".packid"), packId.ToString());
            await RunAsync(server, settings, packs, packId, root);
        }
        catch (Exception ex)
        {
            Check("the run finished", false, ex.ToString());
        }
        finally
        {
            server.Stop();
            foreach (var dir in new[] { work, profileDir })
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* best effort */ }
        }

        if (server.Unexpected.Count > 0)
            Console.WriteLine("Requests the fake server did not know: " + string.Join(", ", server.Unexpected.Distinct()));
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunAsync(FakeSyncServer server, AppSettings settings, PackFolderService packs, Guid packId, string root)
    {
        var game = Path.Combine(root, "game");
        string P(string rel) => Path.Combine(game, rel.Replace('/', Path.DirectorySeparatorChar));
        string Read(string rel) => File.Exists(P(rel)) ? File.ReadAllText(P(rel)) : "(missing)";
        var hashesFile = Path.Combine(root, ".sync-hashes.json");
        var lockFile = Path.Combine(root, ".sync-manifest.json");
        var log = new List<string>();
        async Task<SharedDownloadResult> Download()
        {
            lock (log) log.Clear();
            return await packs.DownloadSharedAsync(packId, new Lines(log));
        }
        static string Describe(SharedDownloadResult r) =>
            $"downloaded {r.Downloaded}, kept [{string.Join(", ", r.KeptHere)}], switched [{string.Join(", ", r.SwitchedHere)}]";
        long HashesVersion() => JsonDocument.Parse(File.ReadAllText(hashesFile)).RootElement.GetProperty("Version").GetInt64();

        // 1. A fresh install brings everything.
        server.Set("config/a.toml", "a = 1");
        server.Set("config/b.json", "{\"b\": 1}");
        server.Set("mods/foo.jar", "FOO-1");
        server.Set("mods/bar.jar", "BAR-1");
        server.Set("kubejs/x.js", "x 1");
        server.Commit();
        var r = await Download();
        Check("1 fresh install downloads every file", r.Downloaded == 5 && r.KeptHere.Count == 0 && Read("config/a.toml") == "a = 1", Describe(r));
        Check("1 the synced hashes are recorded for the version", File.Exists(hashesFile) && HashesVersion() == server.Version
            && settings.PackSyncedVersion[packId] == server.Version);

        // 2. The player changes a setting and switches a mod off; the server has not changed.
        File.WriteAllText(P("config/a.toml"), "a = 2 (player)");
        File.Move(P("mods/foo.jar"), P("mods/foo.jar.disabled"));
        File.WriteAllText(P("options.txt"), "fov:90");
        r = await Download();
        Check("2 a setting changed in game is kept", Read("config/a.toml") == "a = 2 (player)", Describe(r));
        Check("2 ... and reported as kept", r.KeptHere.SequenceEqual(new[] { "config/a.toml" }), Describe(r));
        Check("2 a mod switched off stays off", !File.Exists(P("mods/foo.jar")) && File.Exists(P("mods/foo.jar.disabled"))
            && r.SwitchedHere.SequenceEqual(new[] { "mods/foo.jar" }), Describe(r));
        Check("2 nothing is downloaded", r.Downloaded == 0, Describe(r));
        Check("2 a file the pack does not list is left alone", Read("options.txt") == "fov:90");
        Check("2 the log says what was kept", log.Any(l => l.StartsWith("Kept 1 file(s)") && l.Contains("config/a.toml")),
            string.Join(" / ", log));

        // 3. The owner changes other files: they come down, the player's change stays.
        server.Set("config/b.json", "{\"b\": 2}");
        server.Set("kubejs/x.js", "x 2");
        server.Commit();
        r = await Download();
        Check("3 the owner's changes come down", Read("config/b.json") == "{\"b\": 2}" && Read("kubejs/x.js") == "x 2" && r.Downloaded == 2, Describe(r));
        Check("3 the player's change survives the owner's update", Read("config/a.toml") == "a = 2 (player)");
        Check("3 the switched-off mod survives the owner's update", !File.Exists(P("mods/foo.jar")) && Read("mods/foo.jar.disabled") == "FOO-1");

        // 4. The owner changes the same file: the owner's copy wins.
        server.Set("config/a.toml", "a = 3 (owner)");
        server.Commit();
        r = await Download();
        Check("4 a file changed on both sides takes the owner's copy", Read("config/a.toml") == "a = 3 (owner)" && r.Downloaded == 1, Describe(r));

        // 5. The owner updates the switched-off mod under the same name: new bytes, still off.
        server.Set("mods/foo.jar", "FOO-2");
        server.Commit();
        r = await Download();
        Check("5 an updated mod the player switched off gets the new bytes and stays off",
            !File.Exists(P("mods/foo.jar")) && Read("mods/foo.jar.disabled") == "FOO-2" && r.Downloaded == 1, Describe(r));

        // 6. Deleting a file gets the pack's copy back.
        File.Delete(P("config/b.json"));
        r = await Download();
        Check("6 a deleted file comes back", Read("config/b.json") == "{\"b\": 2}" && r.Downloaded == 1, Describe(r));

        // 7. The last sync was made by an older launcher (no hashes) and the server has not moved.
        File.Delete(hashesFile);
        File.WriteAllText(P("config/b.json"), "{\"b\": \"player\"}");
        r = await Download();
        Check("7 no hashes, same version: the change is kept", Read("config/b.json") == "{\"b\": \"player\"}"
            && r.KeptHere.Contains("config/b.json") && r.Downloaded == 0, Describe(r));
        Check("7 ... and the hashes are recorded again", File.Exists(hashesFile) && HashesVersion() == server.Version);

        // 8. No hashes and the server moved on: a file written after the last sync is the player's.
        File.Delete(hashesFile);
        var now = DateTime.UtcNow;
        File.WriteAllText(P("config/a.toml"), "a = 4 (player)");
        File.SetLastWriteTimeUtc(P("config/a.toml"), now);
        File.SetLastWriteTimeUtc(lockFile, now.AddMinutes(-1));
        File.SetLastWriteTimeUtc(P("kubejs/x.js"), now.AddMinutes(-2));
        server.Set("config/a.toml", "a = 5 (owner)");
        server.Set("kubejs/x.js", "x 5");
        server.Commit();
        r = await Download();
        Check("8 no hashes, server moved on: a file changed here after the last sync is kept", Read("config/a.toml") == "a = 4 (player)", Describe(r));
        Check("8 ... and a file not changed here takes the owner's update", Read("kubejs/x.js") == "x 5" && r.Downloaded == 1, Describe(r));

        // 9. A hashes record from another version than the one synced last is not trusted.
        var good = File.ReadAllText(hashesFile);
        File.WriteAllText(hashesFile, good.Replace($"\"Version\":{server.Version}", "\"Version\":999"));
        File.WriteAllText(P("kubejs/x.js"), "x local");
        File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddMinutes(-5));
        r = await Download();
        Check("9 hashes of another version: falls back to the version check (same version, kept)",
            Read("kubejs/x.js") == "x local" && r.KeptHere.Contains("kubejs/x.js"), Describe(r));
        File.Delete(P("kubejs/x.js"));
        r = await Download();
        Check("9 ... deleting it brings the pack's copy back", Read("kubejs/x.js") == "x 5", Describe(r));

        // 10. The owner switches a mod off: the player follows, and nothing is left behind.
        server.Remove("mods/bar.jar");
        server.Set("mods/bar.jar.disabled", "BAR-1");
        server.Commit();
        r = await Download();
        Check("10 a mod the owner switched off is off here too",
            !File.Exists(P("mods/bar.jar")) && Read("mods/bar.jar.disabled") == "BAR-1"
            && !r.SwitchedHere.Contains("mods/bar.jar.disabled") && r.Downloaded == 1, Describe(r));

        // 11. The player switches that mod back on: it stays on.
        File.Move(P("mods/bar.jar.disabled"), P("mods/bar.jar"));
        r = await Download();
        Check("11 a mod switched back on here stays on", Read("mods/bar.jar") == "BAR-1" && !File.Exists(P("mods/bar.jar.disabled"))
            && r.SwitchedHere.Contains("mods/bar.jar.disabled") && r.Downloaded == 0, Describe(r));

        // 12. The owner switches it back on too: one enabled copy, nothing left behind.
        server.Remove("mods/bar.jar.disabled");
        server.Set("mods/bar.jar", "BAR-1");
        server.Commit();
        r = await Download();
        Check("12 owner and player agree again: one enabled copy", Read("mods/bar.jar") == "BAR-1" && !File.Exists(P("mods/bar.jar.disabled")), Describe(r));

        // 13. An upload records what it sent, so the uploader's later changes are kept as well.
        File.WriteAllText(P("config/c.toml"), "c = 1");
        var shared = new[] { "config/a.toml", "config/b.json", "config/c.toml", "kubejs/x.js", "mods/bar.jar" };
        var newVersion = await packs.UploadSharedAsync(packId, settings.PackSyncedVersion[packId], shared, new Lines(log));
        settings.PackSyncedVersion[packId] = newVersion;   // what the share page does after an upload
        Check("13 an upload records the version it made", newVersion == server.Version && HashesVersion() == newVersion);
        File.WriteAllText(P("config/c.toml"), "c = 2 (after the upload)");
        r = await Download();
        Check("13 a change made after one's own upload is kept", Read("config/c.toml") == "c = 2 (after the upload)"
            && r.KeptHere.SequenceEqual(new[] { "config/c.toml" }), Describe(r));
        Check("13 the switched-off mod the upload left out is still there, off", Read("mods/foo.jar.disabled") == "FOO-2"
            && !File.Exists(P("mods/foo.jar")));
    }
}

/// <summary>A launcher server that knows one pack: its manifest, its blobs, and uploads to it.</summary>
internal sealed class FakeSyncServer(Guid packId) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpListener _listener = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _working = new(StringComparer.Ordinal);
    private List<ManifestEntry> _entries = new();
    private readonly ConcurrentDictionary<string, byte[]> _blobs = new(StringComparer.OrdinalIgnoreCase);
    private Task? _loop;

    public long Version { get; private set; }
    public string BaseUrl { get; private set; } = "";
    public ConcurrentBag<string> Unexpected { get; } = new();

    public void Set(string path, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Hash(bytes);
        _blobs[hash] = bytes;
        lock (_gate) _working[path] = hash;
    }

    public void Remove(string path) { lock (_gate) _working.Remove(path); }

    /// <summary>Publishes the working set as the next version, as an owner's upload would.</summary>
    public void Commit()
    {
        lock (_gate)
        {
            _entries = _working.Select(kv => new ManifestEntry(kv.Key, kv.Value, _blobs[kv.Value].LongLength)).ToList();
            Version++;
        }
    }

    public void Start()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    public void Stop()
    {
        try { _listener.Stop(); } catch { }
        try { _loop?.Wait(2000); } catch { }
    }

    public void Dispose() => _listener.Close();

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private async Task LoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            var path = req.Url!.AbsolutePath.TrimEnd('/');
            var prefix = $"/packs/{packId}";
            byte[] body;
            using (var ms = new MemoryStream()) { await req.InputStream.CopyToAsync(ms); body = ms.ToArray(); }

            if (req.HttpMethod == "GET" && path == prefix + "/sync/manifest")
            {
                PackManifest manifest;
                lock (_gate) manifest = new PackManifest(packId, Version, DateTimeOffset.UtcNow, _entries.ToList());
                await WriteJsonAsync(res, 200, manifest);
            }
            else if (path.StartsWith(prefix + "/sync/blob/", StringComparison.Ordinal))
            {
                var hash = path[(prefix + "/sync/blob/").Length..];
                if (req.HttpMethod == "GET")
                {
                    if (_blobs.TryGetValue(hash, out var bytes)) { res.StatusCode = 200; await res.OutputStream.WriteAsync(bytes); }
                    else res.StatusCode = 404;
                }
                else if (req.HttpMethod == "PUT")
                {
                    if (Hash(body) != hash.ToLowerInvariant()) res.StatusCode = 400;
                    else { _blobs[hash] = body; res.StatusCode = 200; }
                }
                else res.StatusCode = 405;
            }
            else if (req.HttpMethod == "POST" && path == prefix + "/sync/upload/begin")
            {
                var begin = JsonSerializer.Deserialize<BeginUploadRequest>(body, Json)!;
                var missing = begin.Entries.Select(e => e.Hash).Where(h => !_blobs.ContainsKey(h)).Distinct().ToList();
                await WriteJsonAsync(res, 200, new BeginUploadResponse(Guid.NewGuid(), missing));
            }
            else if (req.HttpMethod == "POST" && path == prefix + "/sync/upload/commit")
            {
                var commit = JsonSerializer.Deserialize<BeginUploadRequest>(body, Json)!;
                long newVersion;
                lock (_gate)
                {
                    if (commit.BaseVersion != Version) { newVersion = -1; }
                    else
                    {
                        _working.Clear();
                        foreach (var e in commit.Entries) _working[e.RelativePath] = e.Hash.ToLowerInvariant();
                        _entries = commit.Entries.ToList();
                        Version++;
                        newVersion = Version;
                    }
                }
                if (newVersion < 0) await WriteJsonAsync(res, 409, new { error = "conflict" });
                else await WriteJsonAsync(res, 200, new CommitUploadResponse(newVersion));
            }
            else
            {
                // GET /packs/{id} among them: the download then treats the pack as someone else's.
                Unexpected.Add($"{req.HttpMethod} {path}");
                res.StatusCode = 404;
            }
        }
        catch (Exception ex)
        {
            Unexpected.Add("error: " + ex.Message);
            try { res.StatusCode = 500; } catch { }
        }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), Json);
        res.StatusCode = status;
        res.ContentType = "application/json";
        await res.OutputStream.WriteAsync(bytes);
    }
}
