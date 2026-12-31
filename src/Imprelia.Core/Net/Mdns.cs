using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Imprelia.Net;

/// <summary>Un service annonce : ce que les telephones voient dans leur liste d'imprimantes.</summary>
public sealed record MdnsService(string Instance, string Type, string[] Subtypes, int Port, Dictionary<string, string> Txt)
{
    public string FullName => $"{Instance.Replace("\\", "\\\\").Replace(".", "\\.")}.{Type}.local";
}

public sealed record MdnsFound(string Instance, string Type, string Host, int Port, IPAddress Address, Dictionary<string, string> Txt);

/// <summary>
/// DNS multicast (Bonjour) : annonce les imprimantes du serveur et ecoute celles du reseau.
/// Un seul socket, partage le port 5353 avec les autres programmes du PC.
/// </summary>
public sealed class Mdns : IDisposable
{
    static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    static readonly IPEndPoint GroupEp = new(Group, 5353);
    public const string Ipp = "_ipp._tcp", Ipps = "_ipps._tcp", Pdl = "_pdl-datastream._tcp", Lpd = "_printer._tcp", Http = "_http._tcp";
    const ushort A = 1, PTR = 12, TXT = 16, SRV = 33, ANY = 255, NSEC = 47;

    readonly Func<List<NetIf>> _interfaces;
    readonly Action<string> _warn;
    readonly CancellationTokenSource _stop = new();
    readonly Lock _gate = new();
    Socket? _s;
    List<NetIf> _joined = [];
    volatile MdnsService[] _services = [];
    volatile string _host = "imprelia";
    readonly ConcurrentDictionary<string, (string host, int port, DateTime until)> _srv = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (Dictionary<string, string> txt, DateTime until)> _txt = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (IPAddress ip, DateTime until)> _a = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, DateTime> _ptr = new(StringComparer.OrdinalIgnoreCase);

    public bool Running => _s is not null;
    public string Host => _host + ".local";

    public Mdns(Func<List<NetIf>> interfaces, Action<string> warn) { _interfaces = interfaces; _warn = warn; }

    public void Start() => _ = Task.Run(Loop);

    async Task Loop()
    {
        var failed = false; var lastAnnounce = DateTime.MinValue; var burst = 0;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var now = _interfaces();
                if (_s is null || !now.Select(i => (i.Index, i.Address.ToString())).ToHashSet().SetEquals(_joined.Select(i => (i.Index, i.Address.ToString()))))
                {
                    Open(now); burst = 3; failed = false;
                }
                if (_changed) { _changed = false; burst = 3; }
                // Annonce repetee trois fois au depart (paquets perdus en Wi-Fi), puis rappel toutes les 10 minutes.
                if (burst > 0 || DateTime.UtcNow - lastAnnounce > TimeSpan.FromMinutes(10)) { Announce(4500); lastAnnounce = DateTime.UtcNow; if (burst > 0) burst--; }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (!failed) _warn($"Annonce sur le réseau impossible : {e.Message}");
                failed = true; Close();
            }
            try { await Task.Delay(burst > 0 ? 1000 : 5000, _stop.Token); } catch (OperationCanceledException) { }
        }
    }
    volatile bool _changed;

    void Open(List<NetIf> ifs)
    {
        Close();
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
        s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        s.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null); // un envoi refuse ne doit pas fermer la reception
        s.Bind(new IPEndPoint(IPAddress.Any, 5353));
        var ok = new List<NetIf>();
        foreach (var i in ifs)
            try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, i.Address)); ok.Add(i); }
            catch (SocketException) { ok.Add(i); }
        _joined = ok; _s = s;
        _ = Task.Run(() => Receive(s));
    }

    void Close() { var s = _s; _s = null; s?.Dispose(); }

    async Task Receive(Socket s)
    {
        var buf = new byte[9000];
        while (!_stop.IsCancellationRequested && ReferenceEquals(_s, s))
        {
            try
            {
                var r = await s.ReceiveMessageFromAsync(buf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token);
                Handle(buf.AsSpan(0, r.ReceivedBytes).ToArray(), (IPEndPoint)r.RemoteEndPoint, r.PacketInformation.Interface);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { try { await Task.Delay(200, _stop.Token); } catch (OperationCanceledException) { return; } }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException) { /* paquet malforme : ignore */ }
        }
    }

    // ------------------------------------------------------------ publication
    public void Publish(string host, IEnumerable<MdnsService> services)
    {
        var next = services.ToArray();
        lock (_gate)
        {
            var gone = _services.Where(o => next.All(n => n.FullName != o.FullName)).ToArray();
            if (gone.Length > 0) Send(Response(gone, 0, null, 0), null);
            _services = next; _host = host; _changed = true;
        }
    }

    void Announce(int ttl)
    {
        var sv = _services;
        foreach (var chunk in sv.Chunk(3)) foreach (var i in _joined) Send(Response(chunk, ttl, i, 0), i);
        if (sv.Length == 0) return;
    }

    byte[] Response(IEnumerable<MdnsService> list, int ttl, NetIf? i, ushort id)
    {
        var w = new DnsWriter(id, true); var host = Host;
        foreach (var s in list)
        {
            w.Record("_services._dns-sd._udp.local", PTR, false, ttl, x => x.Name($"{s.Type}.local"));
            w.Record($"{s.Type}.local", PTR, false, ttl, x => x.Name(s.FullName));
            foreach (var sub in s.Subtypes) w.Record($"{sub}._sub.{s.Type}.local", PTR, false, ttl, x => x.Name(s.FullName));
            w.Record(s.FullName, SRV, true, Math.Min(ttl, 120), x => { x.U16(0); x.U16(0); x.U16(s.Port); x.Name(host); }, false);
            w.Record(s.FullName, TXT, true, ttl, x => x.Txt(s.Txt), false);
        }
        if (i is not null) w.Record(host, A, true, Math.Min(ttl, 120), x => x.Bytes(i.Address.GetAddressBytes()), true);
        return w.ToArray();
    }

    void Send(byte[] data, NetIf? i, IPEndPoint? to = null)
    {
        lock (_gate)
        {
            if (_s is not { } s) return;
            try
            {
                foreach (var x in i is null ? _joined : [i])
                {
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, x.Address.GetAddressBytes());
                    s.SendTo(data, to ?? GroupEp);
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
    }

    // ------------------------------------------------------------ reception
    void Handle(byte[] d, IPEndPoint from, int ifIndex)
    {
        var r = new DnsReader(d);
        var id = r.U16(); var flags = r.U16(); int qd = r.U16(), an = r.U16(), ns = r.U16(), ar = r.U16();
        if ((flags & 0x8000) == 0)
        {
            var asked = new List<(string name, ushort type)>(); var unicast = false;
            for (var k = 0; k < qd; k++) { var n = r.Name(); var t = r.U16(); var c = r.U16(); unicast |= (c & 0x8000) != 0; asked.Add((n, t)); }
            if (_services.Length > 0 && asked.Count > 0) Answer(asked, id, from, ifIndex, unicast);
            return;
        }
        for (var k = 0; k < qd; k++) { r.Name(); r.U16(); r.U16(); }
        for (var k = 0; k < an + ns + ar; k++)
        {
            var name = r.Name(); var type = r.U16(); r.U16(); var ttl = r.I32(); var len = r.U16(); var end = r.Pos + len;
            var until = ttl <= 0 ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(Math.Clamp(ttl, 1, 7200));
            switch (type)
            {
                case PTR: var target = r.Name(); if (name.EndsWith("._tcp.local", StringComparison.OrdinalIgnoreCase) && !name.Contains("._sub.")) { if (ttl <= 0) _ptr.TryRemove(target, out _); else _ptr[target] = until; } break;
                case SRV: r.U16(); r.U16(); var port = r.U16(); _srv[name] = (r.Name(), port, until); break;
                case TXT: _txt[name] = (r.Txt(end), until); break;
                case A when len == 4: _a[name] = (new IPAddress(d.AsSpan(r.Pos, 4)), until); break;
            }
            r.Pos = end;
        }
        if (_ptr.Count > 2000 || _a.Count > 2000) { _ptr.Clear(); _srv.Clear(); _txt.Clear(); _a.Clear(); }
    }

    void Answer(List<(string name, ushort type)> asked, ushort id, IPEndPoint from, int ifIndex, bool unicast)
    {
        var i = _joined.FirstOrDefault(x => x.Contains(from.Address)) ?? _joined.FirstOrDefault(x => x.Index == ifIndex);
        if (i is null) return;
        bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        var hit = _services.Where(s => asked.Any(q => q.type is PTR or ANY && (Is(q.name, $"{s.Type}.local") || s.Subtypes.Any(u => Is(q.name, $"{u}._sub.{s.Type}.local")) || Is(q.name, "_services._dns-sd._udp.local"))
                                                 || q.type is SRV or TXT or ANY && Is(q.name, s.FullName))).ToArray();
        var hostAsked = asked.Any(q => q.type is A or ANY && Is(q.name, Host));
        if (hit.Length == 0 && !hostAsked) return;
        var legacy = from.Port != 5353;
        foreach (var chunk in hit.Length == 0 ? [[]] : hit.Chunk(3))
        {
            var data = Response(chunk, legacy ? 10 : 4500, i, legacy ? id : (ushort)0);
            if (legacy || unicast) Send(data, i, from);
            if (!legacy) Send(data, i);
        }
    }

    // ------------------------------------------------------------ ecoute du reseau
    public void Query(params string[] types)
    {
        var w = new DnsWriter(0, false);
        foreach (var t in types) w.Question($"{t}.local", PTR);
        Send(w.ToArray(), null);
        foreach (var n in _ptr.Where(p => p.Value > DateTime.UtcNow && !_srv.ContainsKey(p.Key)).Select(p => p.Key).Take(20)) { var q = new DnsWriter(0, false); q.Question(n, ANY); Send(q.ToArray(), null); }
    }

    public List<MdnsFound> Found(params string[] types)
    {
        var now = DateTime.UtcNow; var mine = _services.Select(s => s.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase); var l = new List<MdnsFound>();
        foreach (var (name, until) in _ptr)
        {
            if (until < now) { _ptr.TryRemove(name, out _); continue; }
            var type = types.FirstOrDefault(t => name.EndsWith($".{t}.local", StringComparison.OrdinalIgnoreCase));
            if (type is null || mine.Contains(name) || !_srv.TryGetValue(name, out var s) || !_a.TryGetValue(s.host, out var a)) continue;
            var inst = name[..^(type.Length + 7)].Replace("\\.", ".").Replace("\\\\", "\\");
            l.Add(new MdnsFound(inst, type, s.host, s.port, a.ip, _txt.TryGetValue(name, out var t2) ? t2.txt : []));
        }
        return l;
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        try { var sv = _services; if (sv.Length > 0) foreach (var i in _joined) Send(Response(sv, 0, i, 0), i); } catch { }
        _stop.Cancel(); Close();
    }
}

sealed class DnsWriter
{
    readonly List<byte> _b = []; readonly Dictionary<string, int> _names = new(StringComparer.OrdinalIgnoreCase); int _q, _a, _x;
    public DnsWriter(ushort id, bool response) { U16(id); U16(response ? 0x8400 : 0); for (var i = 0; i < 4; i++) U16(0); }
    public void U16(int v) { _b.Add((byte)(v >> 8)); _b.Add((byte)v); }
    public void Bytes(byte[] b) => _b.AddRange(b);
    public void Name(string n)
    {
        var labels = Labels(n);
        for (var i = 0; i < labels.Count; i++)
        {
            var rest = string.Join('\0', labels.Skip(i));
            if (_names.TryGetValue(rest, out var p)) { U16(0xC000 | p); return; }
            if (_b.Count < 0x3FFF) _names[rest] = _b.Count;
            var b = Encoding.UTF8.GetBytes(labels[i]); if (b.Length > 63) b = b[..63];
            _b.Add((byte)b.Length); _b.AddRange(b);
        }
        _b.Add(0);
    }
    static List<string> Labels(string n)
    {
        var l = new List<string>(); var c = new StringBuilder();
        for (var i = 0; i < n.Length; i++) { if (n[i] == '\\' && i + 1 < n.Length) c.Append(n[++i]); else if (n[i] == '.') { l.Add(c.ToString()); c.Clear(); } else c.Append(n[i]); }
        if (c.Length > 0) l.Add(c.ToString());
        return l;
    }
    public void Question(string n, ushort type) { Name(n); U16(type); U16(1); Set(4, ++_q); }
    public void Record(string n, ushort type, bool flush, int ttl, Action<DnsWriter> data, bool additional = false)
    {
        Name(n); U16(type); U16(flush ? 0x8001 : 1); U16(ttl >> 16); U16(ttl); var at = _b.Count; U16(0); data(this); Set(at, _b.Count - at - 2);
        if (additional) Set(10, ++_x); else Set(6, ++_a);
    }
    void Set(int at, int v) { _b[at] = (byte)(v >> 8); _b[at + 1] = (byte)v; }
    public void Txt(Dictionary<string, string> t)
    {
        if (t.Count == 0) { _b.Add(0); return; }
        foreach (var (k, v) in t) { var b = Encoding.UTF8.GetBytes($"{k}={v}"); if (b.Length > 255) b = b[..255]; _b.Add((byte)b.Length); _b.AddRange(b); }
    }
    public byte[] ToArray() => [.. _b];
}

sealed class DnsReader(byte[] d)
{
    public int Pos;
    public ushort U16() { var v = (ushort)(d[Pos] << 8 | d[Pos + 1]); Pos += 2; return v; }
    public int I32() => U16() << 16 | U16();
    public string Name()
    {
        var sb = new StringBuilder(); int p = Pos, end = -1, hops = 0;
        while (true)
        {
            int l = d[p];
            if (l == 0) { p++; break; }
            if ((l & 0xC0) == 0xC0) { if (end < 0) end = p + 2; p = (l & 0x3F) << 8 | d[p + 1]; if (++hops > 20) throw new FormatException(); continue; }
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(d, p + 1, l).Replace("\\", "\\\\").Replace(".", "\\.")); p += l + 1;
            if (sb.Length > 1024) throw new FormatException();
        }
        Pos = end < 0 ? p : end; return sb.ToString();
    }
    public Dictionary<string, string> Txt(int end)
    {
        var t = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var p = Pos;
        while (p < end) { int l = d[p]; var s = Encoding.UTF8.GetString(d, p + 1, Math.Min(l, end - p - 1)); p += l + 1; var e = s.IndexOf('='); if (e > 0) t.TryAdd(s[..e], s[(e + 1)..]); }
        return t;
    }
}
