using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Showcase;

/// <summary>Answers the launcher's requests from <see cref="FakeWorld"/>, on 127.0.0.1 only. Used by this harness and by the Linux
/// launcher's (tools/linux-shots).</summary>
public static class FakeServer
{
    public static void Start(int port, Action<string> log)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { return; }
                _ = Task.Run(async () =>
                {
                    var path = ctx.Request.Url!.AbsolutePath.Trim('/');
                    await Task.Delay(60);
                    object? answer = null;
                    FakeStores.Reply? store = null;
                    var status = 0;
                    try
                    {
                        if (path.StartsWith("packs/") && path.EndsWith("/plans"))
                        {
                            using var reader = new StreamReader(ctx.Request.InputStream);
                            (status, answer) = FakeWorld.Plans(ctx.Request.HttpMethod, path, ctx.Request.QueryString,
                                await reader.ReadToEndAsync());
                            if (status == 204 && ctx.Request.QueryString["wait"] is { } wait && wait != "0"
                                && long.TryParse(ctx.Request.QueryString["after"], out var after))
                            {
                                // As the real server does, a store landing meanwhile ends the wait with it.
                                for (var waited = 0; waited < 2000 && FakeWorld.PlanRevision(path) == after; waited += 25)
                                    await Task.Delay(25);
                                if (FakeWorld.PlanRevision(path) != after)
                                    (status, answer) = FakeWorld.Plans("GET", path, ctx.Request.QueryString, "");
                            }
                        }
                        else if (path.StartsWith("pic/") || path.StartsWith("proxy/"))
                        {
                            using var reader = new StreamReader(ctx.Request.InputStream);
                            store = FakeStores.Answer(ctx.Request.HttpMethod, path, ctx.Request.QueryString, await reader.ReadToEndAsync());
                        }
                        else answer = FakeWorld.Answer(ctx.Request.HttpMethod, path, ctx.Request.QueryString);
                    }
                    catch (Exception ex) { log("server threw on /" + path + ": " + ex.Message); }
                    if (status == 0) status = answer is null && store is null ? 404 : 200;
                    var body = answer is not null ? JsonSerializer.Serialize(answer, answer.GetType(), FakeWorld.Json)
                        : status == 404 ? "{\"error\":\"not found\"}" : "";
                    var bytes = store?.Body ?? Encoding.UTF8.GetBytes(body);
                    ctx.Response.StatusCode = status;
                    ctx.Response.ContentType = store?.Type ?? "application/json";
                    ctx.Response.ContentLength64 = bytes.Length;
                    try
                    {
                        // Counted once it has gone out whole: a launcher that gave up on the request
                        // (its own store made the answer pointless) has closed the connection by then.
                        if (status == 200 && path.EndsWith("/plans") && ctx.Request.HttpMethod == "GET") await Task.Delay(150);
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                        if (status == 200 && path.EndsWith("/plans") && ctx.Request.HttpMethod == "GET") FakeWorld.NotePlansDelivered(bytes.Length);
                    }
                    catch { }
                    log($"server {ctx.Request.HttpMethod} /{path}{ctx.Request.Url.Query} -> {status}");
                });
            }
        });
    }
}
