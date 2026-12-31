using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Imprelia.Printing;

namespace Imprelia.Web;

/// <summary>
/// Impression depuis Internet. Le serveur appelle lui-meme un relais : rien n'est ouvert sur la box. Entre l'appareil et ce PC,
/// tout est chiffre en AES-256-GCM avec des cles neuves a chaque connexion (ECDH P-256), melangees au secret remis a l'appareil
/// lors de son autorisation. Le relais ne peut ni lire, ni modifier, ni rejouer.
/// </summary>
public sealed class Tunnel(PrintServer server) : IAsyncDisposable
{
    const byte Open = 1, Data = 2, Shut = 3; const int Chunk = 48 * 1024, Window = 16;
    /// <summary>Reconnait, sur la page web, une demande arrivee par le tunnel. Change a chaque demarrage.</summary>
    public static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false, MaxConnectionsPerServer = 64 }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly ConcurrentDictionary<uint, Line> _lines = new(); readonly SemaphoreSlim _gate = new(1), _apply = new(1); CancellationTokenSource? _stop; Task? _run; string _cfg = ""; ClientWebSocket? _ws;
    public bool Connected { get; private set; } public string Problem { get; private set; } = "";

    sealed class Line { public uint Id; public Device? Dev; public bool Paired; public string Pair = ""; public AesGcm In = null!, Out = null!; public ulong NIn, NOut; public byte[] NewSecret = []; public int Step; public readonly SemaphoreSlim Gate = new(1); public readonly ConcurrentDictionary<uint, Call> Calls = new(); public long Seen = Environment.TickCount64; public readonly CancellationTokenSource Stop = new(); }
    sealed class Call { public readonly Channel<byte[]> Body = System.Threading.Channels.Channel.CreateBounded<byte[]>(Window + 2); public readonly SemaphoreSlim Credit = new(Window); public CancellationTokenSource Stop = null!; }
    sealed record Hello(string Id, bool Pair, string E, string N); sealed record Head(string M, string P, long L); sealed record Named(string Name);

    // ------------------------------------------------------------ appareils autorises
    string SecretFile => Path.Combine(server.Store.Folder, "relais.key");
    string Secret() { if (File.Exists(SecretFile) && File.ReadAllText(SecretFile).Trim() is { Length: >= 40 } s) return s; s = B64(RandomNumberGenerator.GetBytes(32)); File.WriteAllText(SecretFile, s); return s; }
    static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static byte[] Un64(string s) { try { s = s.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '=')); } catch (FormatException) { return []; } }
    public string ServerId => B64(SHA256.HashData(Encoding.UTF8.GetBytes("imprelia-serveur" + Secret()))[..16]);

    /// <summary>Lien d'autorisation pour une personne : sert une seule fois, pendant 24 heures.</summary>
    public string Invite(string person)
    {
        var s = server.Settings; if (!s.InternetAccess || s.RelayUrl.Length == 0) throw new RefusedException("Activez d'abord l'accès par Internet."); var p = server.Store.FindPerson(person) ?? throw new RefusedException("Personne introuvable."); if (p.PasswordHash.Length == 0) throw new RefusedException($"Donnez d'abord un mot de passe à {p.Name} : il sera demandé en plus du lien."); if (p.Blocked) throw new RefusedException("Ce compte est bloqué.");
        foreach (var o in server.Store.Devices().Where(d => d.Pair && (d.Until < DateTime.UtcNow || d.Person == p.Name))) server.Store.DeleteDevice(o.Id); var k = RandomNumberGenerator.GetBytes(32); var d = new Device { Id = B64(RandomNumberGenerator.GetBytes(9)), Pair = true, Person = p.Name, Name = "Lien à ouvrir", Secret = B64(k), Created = DateTime.UtcNow, Until = DateTime.UtcNow.AddHours(24) }; server.Store.SaveDevice(d); server.Log("info", "distance", $"Lien d'accès par Internet créé pour {p.Name}.");
        return $"{s.RelayUrl.TrimEnd('/')}/#a={ServerId}.{d.Id}.{d.Secret}";
    }
    public List<Device> List() => server.Store.Devices().Where(d => !d.Pair || d.Until > DateTime.UtcNow).Select(d => d with { Secret = "", Cookies = [], Online = _lines.Values.Any(l => l.Dev?.Id == d.Id) }).OrderBy(d => d.Person).ThenBy(d => d.Created).ToList();
    public void Revoke(string id) { var d = server.Store.Devices().FirstOrDefault(x => x.Id == id); if (d is null) return; server.Store.DeleteDevice(id); foreach (var l in _lines.Values.Where(l => l.Dev?.Id == id)) _ = Drop(l); if (!d.Pair) server.Log("info", "distance", $"{d.Name}, de {d.Person}, n'a plus accès par Internet."); }

    // ------------------------------------------------------------ liaison avec le relais
    public async Task Apply()
    {
        await _apply.WaitAsync(); try { var s = server.Settings; var c = s.InternetAccess && s.RelayUrl.Length > 0 ? s.RelayUrl + "\n" + s.RelayKey : ""; if (c == _cfg) return; await Halt(); _cfg = c; if (c.Length == 0) return; if (Check(s.RelayUrl) is { } e) { Problem = e; server.Touch(); return; } var t = _stop = new(); _run = Task.Run(() => Loop(new Uri(s.RelayUrl), s.RelayKey, t.Token)); } finally { _apply.Release(); }
    }
    /// <summary>Sans chiffrement, une adresse de relais n'est acceptee que pour un essai sur ce PC.</summary>
    public static string? Check(string url) => !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") ? "L'adresse du relais doit commencer par https://" : u.Scheme == "http" && !u.IsLoopback ? "Le relais doit être en https://" : u.PathAndQuery != "/" ? "Donnez seulement l'adresse du relais, sans page." : null;
    async Task Halt() { if (_stop is { } s) { s.Cancel(); _ws?.Abort(); try { await _run!; } catch (OperationCanceledException) { } _stop = null; } foreach (var l in _lines.Values) End(l); _lines.Clear(); Connected = false; Problem = ""; server.Touch(); }
    public async ValueTask DisposeAsync() { await Halt(); _http.Dispose(); }

    async Task Loop(Uri url, string key, CancellationToken ct)
    {
        var wait = 2.0; var told = false;
        while (!ct.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket(); ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20); ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20); ws.Options.SetRequestHeader("X-Imprelia-Secret", Secret()); if (key.Length > 0) ws.Options.SetRequestHeader("X-Imprelia-Cle", key); ws.Options.CollectHttpResponseDetails = true;
            try
            {
                using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct)) { t.CancelAfter(20000); await ws.ConnectAsync(new UriBuilder(url) { Scheme = url.Scheme == "https" ? "wss" : "ws", Path = "/serveur" }.Uri, t.Token); }
                _ws = ws; Connected = true; Problem = ""; wait = 2; server.Touch(); server.Log("ok", "distance", "L'accès par Internet est prêt."); told = false; await Listen(ws, ct);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or HttpRequestException or IOException or ObjectDisposedException) { if (ct.IsCancellationRequested) return; Problem = (int)ws.HttpStatusCode == 403 ? "Le relais refuse ce serveur : vérifiez la clé." : "Le relais ne répond pas. Nouvel essai automatique."; }
            finally { Connected = false; _ws = null; foreach (var l in _lines.Values) End(l); _lines.Clear(); server.Touch(); }
            if (!told) { told = true; server.Log("attention", "distance", "L'accès par Internet est coupé. Imprelia réessaie tout seul."); } try { await Task.Delay(TimeSpan.FromSeconds(wait + Random.Shared.NextDouble()), ct); } catch (OperationCanceledException) { return; } wait = Math.Min(60, wait * 1.8);
        }
    }

    async Task Listen(ClientWebSocket ws, CancellationToken ct)
    {
        var b = new byte[132 * 1024]; using var tidy = new Timer(_ => { foreach (var l in _lines.Values) if (Environment.TickCount64 - l.Seen > (l.Step < 2 ? 20_000 : 600_000) && l.Calls.IsEmpty) _ = Drop(l); }, null, 10000, 10000);
        while (true)
        {
            var n = 0; ValueWebSocketReceiveResult r; do { if (n >= b.Length) return; r = await ws.ReceiveAsync(b.AsMemory(n), ct); if (r.MessageType != WebSocketMessageType.Binary) return; n += r.Count; } while (!r.EndOfMessage); if (n < 5) continue; var id = BinaryPrimitives.ReadUInt32BigEndian(b);
            if (b[4] == Open) { if (_lines.Count < 64) _lines[id] = new Line { Id = id }; continue; } if (!_lines.TryGetValue(id, out var l)) continue; if (b[4] == Shut) { _lines.TryRemove(id, out _); End(l); server.Touch(); continue; }
            // Un message faux, modifie ou rejoue coupe la ligne : aucune seconde chance.
            try { l.Seen = Environment.TickCount64; await Take(l, b.AsMemory(5, n - 5)); } catch (Exception e) when (e is CryptographicException or System.Text.Json.JsonException or InvalidDataException or ArgumentException) { await Drop(l); }
        }
    }

    static void End(Line l) { try { l.Stop.Cancel(); } catch (ObjectDisposedException) { } foreach (var c in l.Calls.Values) c.Body.Writer.TryComplete(new IOException("La liaison a été coupée.")); }
    async Task Drop(Line l) { if (_lines.TryRemove(l.Id, out _)) { End(l); try { await Raw(l.Id, Shut, default); } catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { } server.Touch(); } }
    async Task Raw(uint id, byte kind, ReadOnlyMemory<byte> m)
    {
        var x = new byte[5 + m.Length]; BinaryPrimitives.WriteUInt32BigEndian(x, id); x[4] = kind; m.CopyTo(x.AsMemory(5)); await _gate.WaitAsync(); try { if (_ws is not { State: WebSocketState.Open } ws) throw new IOException("La liaison a été coupée."); using var t = new CancellationTokenSource(30000); await ws.SendAsync(x, WebSocketMessageType.Binary, true, t.Token); } finally { _gate.Release(); }
    }
    static byte[] Nonce(ulong n) { var b = new byte[12]; BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(4), n); return b; }
    async Task Seal(Line l, byte[] m) { await l.Gate.WaitAsync(); try { var o = new byte[m.Length + 16]; l.Out.Encrypt(Nonce(l.NOut++), m, o.AsSpan(0, m.Length), o.AsSpan(m.Length)); await Raw(l.Id, Data, o); } finally { l.Gate.Release(); } }
    static byte[] Unseal(Line l, ReadOnlySpan<byte> m) { if (m.Length < 16) throw new InvalidDataException(); var o = new byte[m.Length - 16]; l.In.Decrypt(Nonce(l.NIn++), m[..^16], m[^16..], o); return o; }

    async Task Take(Line l, ReadOnlyMemory<byte> m)
    {
        if (l.Step == 0) { await Greet(l, m); return; } var x = Unseal(l, m.Span);
        if (l.Step == 1)
        {
            // Ce premier message chiffre prouve que l'appareil possede bien le secret.
            var d = l.Dev!; if (l.Paired) { var name = Json.Read<Named>(Encoding.UTF8.GetString(x)).Name.Trim(); l.Dev = d = new Device { Id = B64(RandomNumberGenerator.GetBytes(12)), Name = name.Length is > 0 and <= 60 ? name : "Appareil", Person = d.Person, Secret = B64(l.NewSecret), Created = DateTime.UtcNow, Seen = DateTime.UtcNow }; await Seal(l, Encoding.UTF8.GetBytes(Json.Write(new { device = d.Id }))); }
            else server.Store.SaveDevice(d with { Seen = DateTime.UtcNow }); l.Step = l.Paired ? 3 : 2; server.Touch(); return;
        }
        if (l.Step == 3)
        {
            // L'appareil a bien garde son secret : le lien ne servira plus.
            var pair = server.Store.Devices().FirstOrDefault(o => o.Pair && o.Id == l.Pair); if (pair is null) { await Drop(l); return; } server.Store.DeleteDevice(pair.Id); server.Store.SaveDevice(l.Dev!); server.Log("ok", "distance", $"{l.Dev!.Name}, de {l.Dev.Person}, peut maintenant imprimer par Internet."); l.Step = 2; server.Touch();
        }
        if (x.Length < 5) throw new InvalidDataException(); var id = BinaryPrimitives.ReadUInt32BigEndian(x.AsSpan(1));
        switch (x[0])
        {
            case 0: return;
            case 1: { var h = Json.Read<Head>(Encoding.UTF8.GetString(x, 5, x.Length - 5)); if (l.Calls.Count >= 16 || h.M is not ("GET" or "POST" or "PUT" or "DELETE") || !h.P.StartsWith("/api/") || h.P.Contains("..")) throw new InvalidDataException(); var c = new Call { Stop = CancellationTokenSource.CreateLinkedTokenSource(l.Stop.Token) }; if (!l.Calls.TryAdd(id, c)) throw new InvalidDataException(); _ = Task.Run(() => Serve(l, id, c, h)); return; }
            case 2: if (l.Calls.TryGetValue(id, out var up) && !up.Body.Writer.TryWrite(x[5..]) && !up.Stop.IsCancellationRequested) throw new InvalidDataException(); return;
            case 3: if (l.Calls.TryGetValue(id, out var end)) end.Body.Writer.TryComplete(); return;
            case 4: if (l.Calls.TryGetValue(id, out var ack) && ack.Credit.CurrentCount < Window) ack.Credit.Release(); return;
            case 5: if (l.Calls.TryGetValue(id, out var no)) { no.Stop.Cancel(); no.Body.Writer.TryComplete(new IOException("L'envoi a été annulé.")); } return;
        }
    }

    async Task Greet(Line l, ReadOnlyMemory<byte> m)
    {
        var h = Json.Read<Hello>(Encoding.UTF8.GetString(m.Span)); var d = server.Store.Devices().FirstOrDefault(x => x.Id == h.Id && x.Pair == h.Pair && (!x.Pair || x.Until > DateTime.UtcNow)); if (d is null || server.Store.FindPerson(d.Person) is not { Blocked: false }) { await Raw(l.Id, Data, Encoding.UTF8.GetBytes("{\"no\":1}")); await Drop(l); return; }
        byte[] pub = Un64(h.E), nc = Un64(h.N); if (pub.Length != 65 || pub[0] != 4 || nc.Length != 32) throw new InvalidDataException(); using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256); using var his = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = pub[1..33], Y = pub[33..] } });
        var q = mine.ExportParameters(false).Q; byte[] me = [4, .. q.X!, .. q.Y!], ns = RandomNumberGenerator.GetBytes(32), z = mine.DeriveRawSecretAgreement(his.PublicKey), t = SHA256.HashData([.. Encoding.UTF8.GetBytes($"imprelia-1|{ServerId}|{h.Id}|"), .. pub, .. nc, .. me, .. ns]);
        var k = HKDF.DeriveKey(HashAlgorithmName.SHA256, Un64(d.Secret), 96, SHA256.HashData([.. z, .. t]), Encoding.UTF8.GetBytes("imprelia canal 1")); CryptographicOperations.ZeroMemory(z); l.In = new AesGcm(k.AsSpan(0, 32), 16); l.Out = new AesGcm(k.AsSpan(32, 32), 16); l.NewSecret = k[64..]; l.Dev = d; l.Paired = d.Pair; l.Pair = d.Id; l.Step = 1;
        await Raw(l.Id, Data, Encoding.UTF8.GetBytes(Json.Write(new { e = B64(me), n = B64(ns) }))); await Seal(l, Encoding.UTF8.GetBytes(Json.Write(new { server = server.Settings.ServerName, person = d.Person })));
    }

    /// <summary>Une demande de l'appareil : rejouee sur notre propre page web, avec les memes droits et les memes controles.</summary>
    async Task Serve(Line l, uint id, Call c, Head h)
    {
        byte[] Msg(byte t, ReadOnlySpan<byte> d) { var b = new byte[5 + d.Length]; b[0] = t; BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), id); d.CopyTo(b.AsSpan(5)); return b; } var ct = c.Stop.Token; var dev = l.Dev!;
        try
        {
            using var q = new HttpRequestMessage(new HttpMethod(h.M), $"http://127.0.0.1:{server.WebPort}{h.P}"); if (h.M != "GET") { q.Content = new StreamContent(new Incoming(c.Body.Reader, () => Seal(l, Msg(20, []))), Chunk); if (h.L >= 0) q.Content.Headers.ContentLength = h.L; } q.Headers.Add("X-Imprelia", "1"); q.Headers.Add("X-Imprelia-Tunnel", Token + dev.Id); Dictionary<string, string> jar; lock (dev.Cookies) jar = new(dev.Cookies); if (jar.Count > 0) q.Headers.Add("Cookie", string.Join("; ", jar.Select(x => $"{x.Key}={x.Value}")));
            using var r = await _http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, ct);
            if (r.Headers.TryGetValues("Set-Cookie", out var set)) { lock (dev.Cookies) foreach (var s in set) { var kv = s.Split(';')[0].Split('=', 2); if (kv.Length == 2) if (kv[1].Length > 0) dev.Cookies[kv[0]] = kv[1]; else dev.Cookies.Remove(kv[0]); } if (server.Store.Devices().Any(x => x.Id == dev.Id)) server.Store.SaveDevice(dev with { Seen = DateTime.UtcNow }); }
            await Seal(l, Msg(17, Encoding.UTF8.GetBytes(Json.Write(new { s = (int)r.StatusCode, t = r.Content.Headers.ContentType?.ToString() ?? "", l = r.Content.Headers.ContentLength ?? -1 })))); await using var body = await r.Content.ReadAsStreamAsync(ct); var b = new byte[Chunk]; int n;
            while ((n = await body.ReadAtLeastAsync(b, Chunk, false, ct)) > 0) { await c.Credit.WaitAsync(ct); await Seal(l, Msg(18, b.AsSpan(0, n))); if (n < Chunk) break; } await Seal(l, Msg(19, []));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or WebSocketException or ObjectDisposedException) { try { if (!l.Stop.IsCancellationRequested) await Seal(l, Msg(21, [])); } catch (Exception x) when (x is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException) { } }
        finally { l.Calls.TryRemove(id, out _); c.Body.Writer.TryComplete(); c.Stop.Dispose(); }
    }

    /// <summary>Le corps envoye par l'appareil. Chaque morceau consomme autorise le suivant.</summary>
    sealed class Incoming(ChannelReader<byte[]> r, Func<Task> took) : Stream
    {
        byte[] _b = []; int _i;
        public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) { while (_i >= _b.Length) { if (!await r.WaitToReadAsync(ct)) return 0; if (!r.TryRead(out var x)) continue; _b = x; _i = 0; await took(); } var n = Math.Min(m.Length, _b.Length - _i); _b.AsSpan(_i, n).CopyTo(m.Span); _i += n; return n; }
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException(); public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}
