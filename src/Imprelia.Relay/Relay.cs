using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Imprelia.Relay;

public static class Program
{
    public static async Task Main() { string? e(string n) => Environment.GetEnvironmentVariable(n); var app = Relay.Build(e("IMPRELIA_ADRESSE") ?? "http://127.0.0.1:8650", e("IMPRELIA_CLE") ?? "", e("IMPRELIA_DERRIERE_PROXY") == "1"); Console.WriteLine("Relais Imprelia prêt."); await app.RunAsync(); }
}

/// <summary>
/// Met en relation un serveur d'impression et un appareil autorise. Il ne voit passer que des octets deja chiffres d'un bout
/// a l'autre : il ne possede aucune cle, n'ecrit rien sur disque et ne garde aucun document.
/// </summary>
public sealed class Relay
{
    const int Max = 128 * 1024; const byte Open = 1, Data = 2, Shut = 3;
    readonly ConcurrentDictionary<string, Server> _servers = new(); readonly ConcurrentDictionary<string, (int n, long minute)> _rate = new(); readonly ConcurrentDictionary<string, int> _open = new(); readonly string _key; readonly bool _proxy; CancellationToken _quit;
    Relay(string key, bool proxy) { _key = key; _proxy = proxy; }

    sealed class Server(WebSocket s) { public readonly WebSocket S = s; public readonly SemaphoreSlim Gate = new(1); public readonly ConcurrentDictionary<uint, Client> Clients = new(); public uint Next; }
    sealed class Client(WebSocket s) { public readonly WebSocket S = s; public readonly Channel<byte[]> Out = Channel.CreateBounded<byte[]>(96); public readonly CancellationTokenSource Stop = new(); }

    public static WebApplication Build(string url, string key = "", bool proxy = false)
    {
        var r = new Relay(key, proxy); var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory }); b.Logging.SetMinimumLevel(LogLevel.Warning); b.WebHost.UseUrls(url); b.WebHost.ConfigureKestrel(k => { k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 1024; k.Limits.MaxConcurrentUpgradedConnections = 5000; });
        var app = b.Build(); app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) }); r._quit = app.Lifetime.ApplicationStopping; app.Run(r.Route); return app;
    }

    string Ip(HttpContext c) => _proxy && c.Request.Headers["X-Forwarded-For"].ToString().Split(',')[^1].Trim() is { Length: > 0 } f ? f : c.Connection.RemoteIpAddress?.ToString() ?? "";
    bool TooMany(string ip) { var m = Environment.TickCount64 / 60000; if (_rate.Count > 20000) foreach (var x in _rate.Where(x => x.Value.minute < m)) _rate.TryRemove(x.Key, out _); return _rate.AddOrUpdate(ip, (1, m), (_, v) => v.minute == m ? (v.n + 1, m) : (1, m)).n > 90; }

    async Task Route(HttpContext c)
    {
        var p = c.Request.Path.Value ?? "/";
        if (c.WebSockets.IsWebSocketRequest)
        {
            var ip = Ip(c); if (TooMany(ip)) { c.Response.StatusCode = 429; return; } if (_open.AddOrUpdate(ip, 1, (_, n) => n + 1) > 60) { Leave(ip); c.Response.StatusCode = 429; return; }
            try { if (p == "/serveur") await ServerSide(c); else if (p == "/appareil") await ClientSide(c); else c.Response.StatusCode = 404; } finally { Leave(ip); } return;
        }
        if (!HttpMethods.IsGet(c.Request.Method)) { c.Response.StatusCode = 405; return; }
        await Asset(c, p == "/" ? "index.html" : p[1..]);
    }
    void Leave(string ip) { if (_open.AddOrUpdate(ip, 0, (_, n) => n - 1) <= 0) _open.TryRemove(new(ip, 0)); }

    static async Task Asset(HttpContext c, string n)
    {
        var h = c.Response.Headers; h.XContentTypeOptions = "nosniff"; h.XFrameOptions = "DENY"; h["Referrer-Policy"] = "no-referrer"; h.CacheControl = "no-cache"; h.StrictTransportSecurity = "max-age=31536000";
        h.ContentSecurityPolicy = $"default-src 'self'; connect-src 'self' ws{(c.Request.Host.Host is "localhost" or "127.0.0.1" ? "" : "s")}://{c.Request.Host.Value}; img-src 'self' blob: data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        await using var s = n.Contains('/') ? null : typeof(Relay).Assembly.GetManifestResourceStream("site/" + n); if (s is null) { c.Response.StatusCode = 404; return; }
        c.Response.ContentType = Path.GetExtension(n) switch { ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".webmanifest" => "application/manifest+json", _ => "application/octet-stream" };
        if (n != "index.html") { await s.CopyToAsync(c.Response.Body); return; } using var r = new StreamReader(s); await c.Response.WriteAsync((await r.ReadToEndAsync()).Replace("<script src=\"/app.js\">", "<script src=\"/tunnel.js\"></script><script src=\"/app.js\">"));
    }

    /// <summary>Un message complet, ou null si l'autre cote est parti ou envoie trop.</summary>
    static async Task<int> Read(WebSocket s, byte[] b, int at, CancellationToken ct) { var n = at; while (true) { if (n >= b.Length) return -1; var r = await s.ReceiveAsync(b.AsMemory(n), ct); if (r.MessageType != WebSocketMessageType.Binary) return -1; n += r.Count; if (r.EndOfMessage) return n; } }
    static async Task Close(WebSocket s, int code, string why) { try { using var t = new CancellationTokenSource(3000); if (s.State is WebSocketState.Open or WebSocketState.CloseReceived) await s.CloseOutputAsync((WebSocketCloseStatus)code, why, t.Token); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { } }
    static async Task<bool> Tell(Server v, ReadOnlyMemory<byte> m, CancellationToken ct) { await v.Gate.WaitAsync(ct); try { using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter(20000); await v.S.SendAsync(m, WebSocketMessageType.Binary, true, t.Token); return true; } catch (WebSocketException) { return false; } finally { v.Gate.Release(); } }
    static byte[] Note(uint ch, byte kind) { var b = new byte[5]; BinaryPrimitives.WriteUInt32BigEndian(b, ch); b[4] = kind; return b; }

    /// <summary>L'identifiant est l'empreinte du secret du serveur : personne d'autre ne peut prendre sa place.</summary>
    async Task ServerSide(HttpContext c)
    {
        var secret = c.Request.Headers["X-Imprelia-Secret"].ToString(); if (_key.Length > 0 && !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(c.Request.Headers["X-Imprelia-Cle"].ToString()), Encoding.UTF8.GetBytes(_key))) { c.Response.StatusCode = 403; return; } if (secret.Length is < 40 or > 100) { c.Response.StatusCode = 400; return; }
        var id = Id(secret); using var ws = await c.WebSockets.AcceptWebSocketAsync(); var me = new Server(ws); if (_servers.TryGetValue(id, out var old)) old.S.Abort(); _servers[id] = me; var b = new byte[Max + 64]; using var both = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, _quit); var ct = both.Token;
        try
        {
            while (true)
            {
                var n = await Read(ws, b, 0, ct); if (n < 5) break; var ch = BinaryPrimitives.ReadUInt32BigEndian(b); if (!me.Clients.TryGetValue(ch, out var x)) { if (b[4] == Data) await Tell(me, Note(ch, Shut), ct); continue; }
                // Un appareil qui ne lit plus est coupe : il ne doit pas retarder les autres.
                if (b[4] == Shut) x.Out.Writer.TryComplete(); else if (b[4] == Data && !x.Out.Writer.TryWrite(b[5..n])) x.Stop.Cancel();
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        finally { _servers.TryRemove(new(id, me)); foreach (var x in me.Clients.Values) x.Stop.Cancel(); }
    }
    public static string Id(string secret) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("imprelia-serveur" + secret))[..16]).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    async Task ClientSide(HttpContext c)
    {
        // Une page d'un autre site ne peut pas se servir du relais.
        if (c.Request.Headers.Origin.ToString() is { Length: > 0 } o && (!Uri.TryCreate(o, UriKind.Absolute, out var u) || !u.Authority.Equals(c.Request.Host.Value, StringComparison.OrdinalIgnoreCase))) { c.Response.StatusCode = 403; return; }
        using var ws = await c.WebSockets.AcceptWebSocketAsync(); if (!_servers.TryGetValue(c.Request.Query["s"].ToString(), out var v)) { await Close(ws, 4004, "absent"); return; } if (v.Clients.Count >= 64) { await Close(ws, 4008, "plein"); return; }
        var me = new Client(ws); var ch = Interlocked.Increment(ref v.Next); v.Clients[ch] = me; using var all = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, _quit, me.Stop.Token); var ct = all.Token;
        // En fin de liaison, l'appareil a trois secondes pour lire le dernier message : couper net le lui ferait perdre.
        var push = Task.Run(async () => { try { await foreach (var m in me.Out.Reader.ReadAllAsync(ct)) { using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter(30000); await ws.SendAsync(m, WebSocketMessageType.Binary, true, t.Token); } await Close(ws, 4001, "fin"); me.Stop.CancelAfter(3000); return; } catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { } me.Stop.Cancel(); });
        try { await Tell(v, Note(ch, Open), ct); var b = new byte[Max + 64]; BinaryPrimitives.WriteUInt32BigEndian(b, ch); b[4] = Data; while (true) { var n = await Read(ws, b, 5, ct); if (n < 5 || !await Tell(v, b.AsMemory(0, n), ct)) break; } }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        finally { v.Clients.TryRemove(ch, out _); me.Out.Writer.TryComplete(); me.Stop.Cancel(); try { await Tell(v, Note(ch, Shut), default); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { } await push; await Close(ws, 4005, "coupé"); }
    }
}
