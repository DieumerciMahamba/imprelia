using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Imprelia.Ipp;
using Imprelia.Net;
using Imprelia.Printing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Imprelia.Web;

/// <summary>Ce qui est visible du reseau : les imprimantes (IPP) et la page web d'envoi.</summary>
public sealed class PublicSite(PrintServer server, IppServer ipp)
{
    int _loaded;
    /// <summary>Gestion a distance : (demande, chemin, personne).</summary>
    public Func<HttpContext, string[], Person, Task>? Manage; public int HttpsPort { get; private set; } public string Fingerprint { get; private set; } = ""; public string HttpsProblem { get; private set; } = "";
    WebApplication? _app; readonly SemaphoreSlim _gate = new(1); (int, int, int) _ports; readonly Files _files = new(server.Store);
    sealed record Session(string Person, DateTime Until, bool Encrypted);
    readonly ConcurrentDictionary<string, Session> _sessions = new(); readonly ConcurrentDictionary<string, (int n, DateTime until)> _fails = new(); readonly ConcurrentDictionary<string, DateTime> _codes = new();

    /// <summary>Ouvre les ports. Si 631 est deja pris, un port de secours est utilise et signale.</summary>
    public async Task Apply()
    {
        await _gate.WaitAsync();
        try
        {
            if (Interlocked.Exchange(ref _loaded, 1) == 0) LoadSessions(); var s = server.Settings; if (_app is not null && _ports == (s.IppPort, s.WebPort, s.RemoteManagement ? s.HttpsPort : 0)) return;
            if (_app is not null) { await _app.StopAsync(new CancellationTokenSource(3000).Token); await _app.DisposeAsync(); _app = null; }
            _ports = (s.IppPort, s.WebPort, s.RemoteManagement ? s.HttpsPort : 0); int a = Free(s.IppPort, [8632, 8633, 8634], s.WebPort), b = Free(s.WebPort, [8641, 8642, 8643], a);
            server.PortProblem = a != s.IppPort ? $"Le port {s.IppPort} est utilisé par un autre programme : les imprimantes sont partagées sur le port {a}." : b != s.WebPort ? $"Le port {s.WebPort} est utilisé par un autre programme : la page web est sur le port {b}." : "";
            if (server.PortProblem.Length > 0) server.Log("attention", "réseau", server.PortProblem);
            server.IppPort = a; server.WebPort = b;
            var app = Build(a, b); await app.StartAsync(); _app = app; server.Touch();
        }
        catch { _ports = default; throw; }
        finally { _gate.Release(); }
    }

    static int Free(int wanted, int[] spare, int not)
    {
        foreach (var p in new[] { wanted }.Concat(spare)) { if (p == not) continue; try { using var l = new System.Net.Sockets.TcpListener(IPAddress.IPv6Any, p) { ExclusiveAddressUse = true }; l.Server.DualMode = true; l.Start(); return p; } catch (System.Net.Sockets.SocketException) { } }
        return wanted;
    }

    static bool IsFree(int p) { try { using var l = new System.Net.Sockets.TcpListener(IPAddress.IPv6Any, p) { ExclusiveAddressUse = true }; l.Server.DualMode = true; l.Start(); return true; } catch (System.Net.Sockets.SocketException) { return false; } }

    public async Task Stop() { if (_app is { } a) { _app = null; await a.StopAsync(new CancellationTokenSource(3000).Token); await a.DisposeAsync(); } }

    WebApplication Build(int ippPort, int webPort)
    {
        HttpsPort = 0; HttpsProblem = ""; System.Security.Cryptography.X509Certificates.X509Certificate2? cert = null; var want = server.Settings.HttpsPort;
        if (server.Settings.RemoteManagement && server.Settings.WebEnabled) try { if (want == ippPort || want == webPort || !IsFree(want)) HttpsProblem = $"Le port {want} est utilisé par un autre programme."; else { cert = Certificate.Get(server); Fingerprint = Certificate.Print(cert); HttpsPort = want; } } catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException) { HttpsProblem = "Le chiffrement n'a pas pu être préparé : " + e.Message; }
        if (HttpsProblem.Length > 0) server.Log("attention", "réseau", "Gestion à distance indisponible. " + HttpsProblem);
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory }); b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 2100L * 1048576; k.Limits.MaxConcurrentConnections = 400; k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(20); k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
            // Un telephone en Wi-Fi faible peut envoyer lentement : on tolere, mais pas une connexion morte.
            k.Limits.MinRequestBodyDataRate = new MinDataRate(100, TimeSpan.FromSeconds(60)); k.Limits.Http2.MaxStreamsPerConnection = 20;
            k.ListenAnyIP(ippPort, o => o.Protocols = HttpProtocols.Http1); k.ListenAnyIP(webPort, o => o.Protocols = HttpProtocols.Http1);
            if (cert is not null) k.ListenAnyIP(HttpsPort, o => { o.Protocols = HttpProtocols.Http1; o.UseHttps(cert); });
        });
        var app = b.Build();
        app.Use(async (c, next) =>
        {
            if (server.Settings.LocalNetworkOnly && !Interfaces.IsLocalNetwork(c.Connection.RemoteIpAddress)) { c.Response.StatusCode = 403; return; }
            c.Response.Headers.XContentTypeOptions = "nosniff"; c.Response.Headers.XFrameOptions = "DENY"; c.Response.Headers["Referrer-Policy"] = "no-referrer";
            c.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob: data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
            await next();
        });
        app.Run(Route); return app;
    }

    static readonly Assembly Me = typeof(PublicSite).Assembly;
    static async Task Asset(HttpContext c, string name)
    {
        await using var s = Me.GetManifestResourceStream("site/" + name); if (s is null) { c.Response.StatusCode = 404; return; }
        c.Response.ContentType = Path.GetExtension(name) switch { ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".svg" => "image/svg+xml", ".webmanifest" => "application/manifest+json", _ => "application/octet-stream" };
        c.Response.Headers.CacheControl = name.EndsWith(".png") ? "max-age=86400" : "no-cache"; await s.CopyToAsync(c.Response.Body);
    }

    async Task Route(HttpContext c)
    {
        var path = c.Request.Path.Value ?? "/";
        if (HttpMethods.IsPost(c.Request.Method) && !path.StartsWith("/api/")) { await ipp.Handle(c); return; }
        if (path.StartsWith("/icone-") && path.EndsWith(".png")) { await Asset(c, path[1..]); return; }
        if (!server.Settings.WebEnabled) { c.Response.StatusCode = 404; return; }
        if (path.StartsWith("/api/")) { await Api(c, path[5..].Trim('/')); return; }
        if (!HttpMethods.IsGet(c.Request.Method)) { c.Response.StatusCode = 405; return; }
        if (path == "/" || path.StartsWith("/ipp")) { await Asset(c, "index.html"); return; }
        await Asset(c, path is "/app.js" or "/app.css" or "/gestion.js" or "/reseau.js" or "/manifest.webmanifest" or "/marque.png" ? path[1..] : "?");
    }

    static string Ip(HttpContext c) => (c.Connection.RemoteIpAddress is { } a ? a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a : IPAddress.None).ToString();
    static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    static void Cookie(HttpContext c, string n, string v, TimeSpan life) => c.Response.Cookies.Append(n, v, new CookieOptions { HttpOnly = true, Secure = c.Request.IsHttps && n == "impses", SameSite = SameSiteMode.Strict, Path = "/", MaxAge = life });

    /// <summary>Le nom demande doit etre celui du serveur : empeche une page Internet de se faire passer pour nous.</summary>
    bool KnownHost(string h) => IPAddress.TryParse(h.Trim('[', ']'), out _) || h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || h.Equals(server.Mdns.Host, StringComparison.OrdinalIgnoreCase) || h.Split('.')[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Un compte connecte sans chiffrement ne peut pas gerer : son passage aurait pu etre intercepte.</summary>
    bool CanManage(HttpContext c, Person? p, bool secure) => p is { Role: not Role.User } && server.Settings.RemoteManagement && (server.Settings.AllowPlainManagement || secure && c.Request.Cookies["impses"] is { } t && _sessions.TryGetValue(Key(t), out var s) && s.Encrypted);

    /// <summary>L'appareil autorise, si la demande arrive par le tunnel Internet.</summary>
    Device? Via(HttpContext c)
    {
        var h = c.Request.Headers["X-Imprelia-Tunnel"].ToString(); var n = Tunnel.Token.Length; if (h.Length <= n || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(h[..n]), System.Text.Encoding.UTF8.GetBytes(Tunnel.Token))) return null; return server.Store.Devices().FirstOrDefault(d => d.Id == h[n..]) ?? throw new RefusedException("Cet appareil n'est plus autorisé.", "acces");
    }

    Person? Who(HttpContext c)
    {
        if (c.Request.Cookies["impses"] is not { Length: > 0 } t || !_sessions.TryGetValue(Key(t), out var s)) return null; if (s.Until < DateTime.UtcNow) { _sessions.TryRemove(Key(t), out _); return null; }
        return server.Store.FindPerson(s.Person) is { Blocked: false } p ? p : null;
    }

    // Les connexions survivent a un redemarrage ; seule l'empreinte du jeton est ecrite, jamais le jeton.
    string SessionFile => Path.Combine(server.Store.Folder, "sessions.json"); readonly Lock _sf = new();
    static string Key(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
    void LoadSessions() { try { if (File.Exists(SessionFile)) foreach (var (k, v) in Json.Read<Dictionary<string, Session>>(File.ReadAllText(SessionFile))) if (v.Until > DateTime.UtcNow) _sessions[k] = v; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { } }
    void SaveSessions()
    {
        // Un antivirus peut tenir le fichier un instant : on reessaie, et une connexion n'echoue jamais pour cela.
        lock (_sf) for (var i = 0; i < 5; i++) try { File.WriteAllText(SessionFile + ".tmp", Json.Write(_sessions.ToArray().ToDictionary())); File.Move(SessionFile + ".tmp", SessionFile, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(20 << i); }
    }
    void Close(string person, string? except = null) { foreach (var s in _sessions.Where(s => s.Value.Person.Equals(person, StringComparison.CurrentCultureIgnoreCase) && s.Key != except)) _sessions.TryRemove(s.Key, out _); SaveSessions(); }

    void Throttle(string key) { if (_fails.TryGetValue(key, out var f) && f.n >= 8 && f.until > DateTime.UtcNow) throw new RefusedException("Trop d'essais. Réessayez dans quelques minutes.", "acces"); }
    void Failed(string key) => _fails.AddOrUpdate(key, (1, DateTime.UtcNow.AddMinutes(10)), (_, f) => (f.until < DateTime.UtcNow ? 1 : f.n + 1, DateTime.UtcNow.AddMinutes(10)));

    async Task Api(HttpContext c, string p)
    {
        c.Response.Headers.CacheControl = "no-store"; Task Reply(object v, int code = 200) { c.Response.StatusCode = code; c.Response.ContentType = "application/json; charset=utf-8"; return c.Response.WriteAsync(Json.Write(v)); }
        if (!KnownHost(c.Request.Host.Host)) { await Reply(new ApiResult(false, "Adresse inconnue."), 421); return; }
        var get = HttpMethods.IsGet(c.Request.Method);
        if (!get && c.Request.Headers["X-Imprelia"] != "1") { await Reply(new ApiResult(false, "Demande refusée."), 403); return; }
        try
        {
            var owner = c.Request.Cookies["imp"] ?? ""; if (owner.Length != 48) { owner = NewToken(); Cookie(c, "imp", owner, TimeSpan.FromDays(400)); }
            var via = Via(c); var who = Who(c); var s = server.Settings; var ip = Ip(c); var q = c.Request.Query; var secure = c.Request.IsHttps || via is not null;
            // Par Internet : toujours un compte, et seulement celui pour lequel l'appareil a ete autorise.
            var login = s.WebRequireLogin; var https = HttpsPort; if (via is not null) { ip = $"distance {via.Id[..6]}"; login = true; https = 0; if (who is not null && !who.Name.Equals(via.Person, StringComparison.CurrentCultureIgnoreCase)) who = null; }
            var needCode = via is null && s.WebAccessCodeHash.Length > 0 && who is null && !(c.Request.Cookies["impcode"] is { } ck && _codes.TryGetValue(ck, out var until) && until > DateTime.UtcNow);
            if (p == "code")
            {
                Throttle(ip); if (s.WebAccessCodeHash.Length > 0 && !Secrets.Verify((await Body<Login>(c)).Password ?? "", s.WebAccessCodeHash)) { Failed(ip); throw new RefusedException("Code incorrect.", "acces"); }
                var t = NewToken(); _codes[t] = DateTime.UtcNow.AddDays(30); Cookie(c, "impcode", t, TimeSpan.FromDays(30)); await Reply(new ApiResult(true)); return;
            }
            if (p == "login")
            {
                Throttle(ip); var l = await Body<Login>(c); var u = server.Store.FindPerson((l.Name ?? "").Trim());
                if (via is not null && u is not null && !u.Name.Equals(via.Person, StringComparison.CurrentCultureIgnoreCase)) throw new RefusedException($"Cet appareil est réservé à {via.Person}.", "acces"); if (u is null || u.PasswordHash.Length == 0 || !Secrets.Verify(l.Password ?? "", u.PasswordHash)) { Failed(ip); throw new RefusedException("Nom ou mot de passe incorrect.", "acces"); } if (u.Blocked) throw new RefusedException("Ce compte est bloqué.", "acces");
                foreach (var old in _sessions.Where(x => x.Value.Until < DateTime.UtcNow)) _sessions.TryRemove(old.Key, out _);
                var t = NewToken(); var life = l.Keep ? TimeSpan.FromDays(30) : TimeSpan.FromHours(12); _sessions[Key(t)] = new Session(u.Name, DateTime.UtcNow + life, secure); SaveSessions(); _fails.TryRemove(ip, out _); Cookie(c, "impses", t, life); await Reply(new ApiResult(true)); return;
            }
            if (p == "logout") { if (c.Request.Cookies["impses"] is { } t) { _sessions.TryRemove(Key(t), out _); SaveSessions(); } c.Response.Cookies.Delete("impses"); await Reply(new ApiResult(true)); return; }

            if (p == "password" && !get)
            {
                if (who is null) throw new RefusedException("Connectez-vous d'abord.", "acces"); Throttle(ip); var l = await Body<Login>(c); if (!Secrets.Verify(l.Password ?? "", who.PasswordHash)) { Failed(ip); throw new RefusedException("Le mot de passe actuel est incorrect.", "acces"); } var min = who.Role == Role.User ? 6 : 10; if ((l.New ?? "").Length < min) throw new RefusedException($"Le nouveau mot de passe doit avoir au moins {min} caractères.");
                server.Store.SavePerson(who with { PasswordHash = Secrets.Hash(l.New!) }); Close(who.Name, Key(c.Request.Cookies["impses"]!)); await Reply(new ApiResult(true, "Mot de passe changé. Les autres appareils sont déconnectés.")); return;
            }

            bool Own(Job j) => j.OwnerToken.Length > 0 && j.OwnerToken == owner || who is not null && j.User.Equals(who.Name, StringComparison.CurrentCultureIgnoreCase) && j.Source == "web" || j.Hold == HoldReason.Draft && j.Source == "reseau" && j.SourceAddress == ip; bool Mine(Job j) => Own(j) || j.Source == "reseau" && j.SourceAddress == ip;
            object View(Job j) => new { j.Id, j.Name, j.User, j.State, j.StateText, j.Pages, j.Kind, draft = j.Hold == HoldReason.Draft && !j.Finalized, options = j.Options, copies = j.Options.Copies, j.ColorPages, j.PrinterName, j.ChoiceText, j.PagesPrinted, j.Created, j.Finished, needsPin = j.HasPin, scheduled = j.State == JobState.Queued && j.NotBefore > DateTime.UtcNow, canRelease = j.Hold != HoldReason.Draft && j.State == JobState.Held && j.Hold is HoldReason.Pin or HoldReason.Release, canCancel = !j.Finalized, preview = j.HasPreview && Own(j) && !j.HasPin, impressions = j.Impressions };
            var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (p == "state")
            {
                if (!needCode && login && who is null) { await Reply(new { server = s.ServerName, needLogin = true, secure, httpsPort = https }); return; }
                if (needCode) { await Reply(new { server = s.ServerName, needCode = true, secure, httpsPort = https }); return; }
                var act = server.Active(); var queues = ipp.Queues();
                await Reply(new
                {
                    server = s.ServerName, needCode = false, me = who?.Name, role = CanManage(c, who, secure) ? who!.Role : (Role?)null, hasRole = who is { Role: not Role.User }, secure, httpsPort = https, smart = s.SmartPrinterName, people = server.Store.People().Count > 0, paused = s.ServerPaused, maxMb = s.MaxFileMb,
                    color = queues[0].Color, duplex = queues[0].Duplex, media = queues[0].Media.Select(m => new { id = m, label = Media.Label(m) }), defaultMedia = queues[0].DefaultMedia,
                    presets = s.Presets, trays = server.Printers.All.Where(x => x.Enabled && x.Shared).ToDictionary(x => x.Id, x => new { x.Caps.Trays, x.Caps.MediaTypes, x.Caps.Staple }), staple = queues[0].Behind.Any(x => x.Caps.Staple),
                    groups = s.Groups.Select(g => new { id = PrinterGroup.Prefix + g.Id, name = g.Name, release = g.Release }),
                    printers = server.Printers.All.Where(x => x.Enabled && x.Shared).Select(x => new { x.Id, x.Name, color = x.CanColor, duplex = x.CanDuplex, server.Printers.Live(x.Id).Status, server.Printers.Live(x.Id).Message }),
                    mine = act.Concat(server.RecentDone().TakeLast(30)).Where(Mine).OrderByDescending(j => j.Id).Take(20).Select(View), waiting = s.WebShowQueue ? act.Count(j => j.State is JobState.Queued or JobState.Processing or JobState.Printing) : (int?)null,
                    folders = server.Store.Folders().Select(f => (f, r: Files.RightOf(f, who))).Where(x => x.r != FolderRight.None).Select(x => new { x.f.Id, x.f.Name, right = x.r }), ippUrl = $"ipp://{c.Request.Host.Host}:{server.IppPort}/{IppServer.SmartPath}"
                });
                return;
            }
            if (needCode) throw new RefusedException("Entrez d'abord le code d'accès.", "acces"); if (login && who is null) throw new RefusedException("Connectez-vous d'abord.", "acces");

            if (parts is ["admin", .. var rest])
            {
                if (!CanManage(c, who, secure)) throw new RefusedException(who is { Role: not Role.User } ? "Ouvrez la page chiffrée pour gérer le serveur." : "Réservé aux responsables.", "acces"); await Manage!(c, rest.Select(Uri.UnescapeDataString).ToArray(), who!); return;
            }

            if (p == "print" && !get)
            {
                var o = Json.Read<JobOptions>(q["options"].ToString() is { Length: > 0 } oj ? oj : "{}"); var pin = q["pin"].ToString(); if (pin.Length is > 0 and < 4) throw new RefusedException("Le code doit avoir au moins 4 caractères.");
                var user = who?.Name ?? (q["user"].ToString().Trim() is { Length: > 0 } n && server.Store.FindPerson(n) is null ? n : q["user"].ToString().Trim().Length > 0 ? throw new RefusedException("Ce nom est protégé. Connectez-vous pour l'utiliser.") : $"Appareil {ip}");
                var target = q["target"].ToString(); if (target.Length > 0 && server.Printers.Get(target) is not { Shared: true, Enabled: true } && s.Groups.All(g => PrinterGroup.Prefix + g.Id != target)) throw new RefusedException("Cette imprimante n'est pas partagée.");
                var j = server.Create(q["name"].ToString(), user, "web", ip, target, o, pin, owner, hold: q["draft"] == "1" ? HoldReason.Draft : HoldReason.None, notBefore: DateTime.TryParse(q["at"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null, express: who?.Express == true); await server.Receive(j.Id, c.Request.Body, c.RequestAborted); await Reply(new ApiResult(true, "", j.Id)); return;
            }
            if (parts is ["jobs", var ids, var act2] && long.TryParse(ids, out var id))
            {
                var j = server.Find(id); if (j is null || !Mine(j)) throw new RefusedException("Document introuvable.", "acces");
                switch (act2)
                {
                    case "preview" when get && int.TryParse(q["page"], out var pg): if (!Own(j) || await server.PreviewPage(id, pg, c.RequestAborted) is not { } face) { c.Response.StatusCode = 404; return; } c.Response.ContentType = "image/png"; c.Response.Headers.CacheControl = "private, max-age=600"; await c.Response.Body.WriteAsync(face); return;
                    case "options" or "start" when !get:
                    {
                        if (!Own(j) || act2 == "options" && j.Hold != HoldReason.Draft) throw new RefusedException("Ce document ne peut plus être réglé."); var a = await Body<JobAction>(c); var to = a.PrinterId ?? ""; if (to.Length > 0 && server.Printers.Get(to) is not { Shared: true, Enabled: true } && s.Groups.All(g => PrinterGroup.Prefix + g.Id != to)) throw new RefusedException("Cette imprimante n'est pas partagée."); if (a.Pin is { Length: > 0 and < 4 }) throw new RefusedException("Le code doit avoir au moins 4 caractères.");
                        var name = who is null ? (a.User ?? "").Trim() : null; if (name is { Length: > 0 } && server.Store.FindPerson(name) is not null) throw new RefusedException("Ce nom est protégé. Connectez-vous pour l'utiliser."); server.Act(id, a with { Action = act2, User = name }); await Reply(new ApiResult(true)); return;
                    }
                    case "preview" when get: if (!Own(j) || j.HasPin || server.Preview(id) is not { } png) { c.Response.StatusCode = 404; return; } c.Response.ContentType = "image/png"; await c.Response.Body.WriteAsync(png); return;
                    case "now" when !get: server.Act(id, new JobAction { Action = "now" }); await Reply(new ApiResult(true)); return;
                    case "cancel" when !get: server.Act(id, new JobAction { Action = "cancel" }); await Reply(new ApiResult(true)); return;
                    case "release" when !get: server.ReleaseWithPin(id, (await Body<Login>(c)).Password); await Reply(new ApiResult(true)); return;
                }
            }
            if (parts is ["folders", var fs, var what] && long.TryParse(fs, out var fid))
            {
                var rel = q["path"].ToString();
                switch (what)
                {
                    case "list" when get: await Reply(Files.List(_files.Need(fid, who, FolderRight.Read, FolderRight.Write), rel)); return;
                    case "file" when get:
                    {
                        var file = Files.Resolve(_files.Need(fid, who, FolderRight.Read, FolderRight.Write).Path, rel); if (!File.Exists(file)) throw new RefusedException("Ce fichier n'existe plus.");
                        c.Response.ContentType = "application/octet-stream"; c.Response.Headers.ContentDisposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(Path.GetFileName(file))}"; c.Response.ContentLength = new FileInfo(file).Length; await c.Response.SendFileAsync(file); return;
                    }
                    case "upload" when !get: { var f = _files.Need(fid, who, FolderRight.Write, FolderRight.Deposit); var n = await Files.Save(f, Files.RightOf(f, who) == FolderRight.Deposit ? "" : rel, q["name"].ToString(), c.Request.Body, s.MaxFileMb * 1048576L * 4, c.RequestAborted); server.Log("info", "fichiers", $"{n} déposé dans « {f.Name} » par {who?.Name ?? ip}."); await Reply(new ApiResult(true, n)); return; }
                    case "mkdir" when !get: { var f = _files.Need(fid, who, FolderRight.Write); Directory.CreateDirectory(Files.Resolve(f.Path, rel)); await Reply(new ApiResult(true)); return; }
                    case "delete" when !get:
                    {
                        var f = _files.Need(fid, who, FolderRight.Write); var x = Files.Resolve(f.Path, rel); if (rel.Trim('/', '\\').Length == 0) throw new RefusedException("Impossible.");
                        if (File.Exists(x)) File.Delete(x); else if (Directory.Exists(x)) { if (Directory.EnumerateFileSystemEntries(x).Any()) throw new RefusedException("Ce dossier n'est pas vide."); Directory.Delete(x); }
                        server.Log("info", "fichiers", $"{Path.GetFileName(x)} supprimé de « {f.Name} » par {who?.Name ?? ip}."); await Reply(new ApiResult(true)); return;
                    }
                    case "print" when !get:
                    {
                        var file = Files.Resolve(_files.Need(fid, who, FolderRight.Read, FolderRight.Write).Path, rel); if (!File.Exists(file)) throw new RefusedException("Ce fichier n'existe plus.");
                        await using var fs2 = File.OpenRead(file); var j = server.Create(Path.GetFileNameWithoutExtension(file), who?.Name ?? $"Appareil {ip}", "web", ip, "", new JobOptions(), null, owner); await server.Receive(j.Id, fs2, c.RequestAborted); await Reply(new ApiResult(true, "", j.Id)); return;
                    }
                }
            }
            await Reply(new ApiResult(false, "Demande inconnue."), 404);
        }
        catch (RefusedException e) { if (!c.Response.HasStarted) await Reply(new ApiResult(false, e.Message), e.Kind == "acces" ? 403 : e.Kind == "taille" ? 413 : 400); }
        catch (UnauthorizedAccessException) { if (!c.Response.HasStarted) await Reply(new ApiResult(false, "Le serveur n'a pas accès à ce fichier."), 403); }
        catch (System.Text.Json.JsonException) { if (!c.Response.HasStarted) await Reply(new ApiResult(false, "Demande illisible."), 400); }
        catch (IOException) when (c.RequestAborted.IsCancellationRequested) { }
        catch (IOException e) { if (!c.Response.HasStarted) await Reply(new ApiResult(false, e.Message), 409); }
        catch (OperationCanceledException) { }
    }

    sealed record Login(string? Name, string? Password, bool Keep = false, string? New = null);
    static async Task<T> Body<T>(HttpContext c)
    {
        if (c.Request.ContentLength is null or > 20000) throw new RefusedException("Demande illisible."); using var r = new StreamReader(c.Request.Body); return Json.Read<T>(await r.ReadToEndAsync());
    }
}
