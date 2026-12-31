using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Imprelia.Ipp;
using Imprelia.Printing;

namespace Imprelia.Net;

/// <summary>Recherche continue de nouvelles imprimantes : files Windows (USB), annonces du reseau, puis balayage prudent.</summary>
public sealed class Discovery(PrinterManager printers, Mdns mdns, Func<Settings> settings, HashSet<string> ignored, Action<string, string, string> log, Action changed)
{
    readonly ConcurrentDictionary<string, DiscoveredPrinter> _found = new();
    readonly ConcurrentDictionary<string, DateTime> _tried = new();
    DateTime _lastScan = DateTime.MinValue; int _busy;
    public bool Scanning { get; private set; }
    public HashSet<string> Ignored => ignored;

    public List<DiscoveredPrinter> List()
    {
        var known = printers.All.ToList();
        var hosts = known.Where(p => p.Host.Length > 0).Select(p => p.Host).ToHashSet(); var ipp = _found.Values.Where(f => f.Backend == "ipp" && f.Online).Select(f => f.Host).ToHashSet();
        return _found.Values.Where(f => !known.Any(p => p.Backend == f.Backend && p.Target == f.Target || f.Uuid.Length > 0 && p.Uuid == f.Uuid))
            .Where(f => f.Host.Length == 0 || !hosts.Contains(f.Host))
            .Where(f => !(f.Backend != "ipp" && f.Host.Length > 0 && ipp.Contains(f.Host))) // la meme, vue directement : sans pilote
            .Select(f => f with { Ignored = ignored.Contains(f.Key) }).OrderByDescending(f => f.Online).ThenBy(f => f.Name).ToList();
    }

    public DiscoveredPrinter? Get(string key) => _found.GetValueOrDefault(key);

    void Seen(DiscoveredPrinter d)
    {
        var isNew = !_found.TryGetValue(d.Key, out var old);
        if (old is not null) d.FirstSeen = old.FirstSeen;
        _found[d.Key] = d;
        printers.FollowAddress(d);
        if (isNew && d.Online && !ignored.Contains(d.Key) && List().Any(x => x.Key == d.Key)) log("info", "détection", $"Nouvelle imprimante : {d.Name} ({d.Connection}{(d.Host.Length > 0 ? ", " + d.Host : "")}).");
        if (isNew || old!.Online != d.Online || old.Name != d.Name) changed();
    }

    /// <summary>Files Windows : immediat, a chaque releve.</summary>
    public void FromWindows()
    {
        var list = printers.WindowsQueues.Where(Winspool.IsPhysical).ToList();
        foreach (var w in list)
        {
            var twin = list.FirstOrDefault(x => x != w && x.Port == w.Port && x.Name.Length < w.Name.Length);
            var c = Winspool.ConnectionOf(w.Port); var host = PrinterManager.HostOf(w);
            Seen(new DiscoveredPrinter
            {
                Key = "win:" + w.Name, Name = w.Name, Model = w.Driver, Backend = "windows", Target = w.Name, Connection = c, Host = host, Online = !w.WorkOffline && (host.Length == 0 || _up.GetValueOrDefault(host, true)),
                Note = twin is not null ? $"Même imprimante que « {twin.Name} »" : c == "USB" && w.WorkOffline ? "Débranchée ou éteinte" : ""
            });
        }
        foreach (var gone in _found.Values.Where(f => f.Backend == "windows" && list.All(w => "win:" + w.Name != f.Key)).ToList()) { _found.TryRemove(gone.Key, out _); changed(); }
    }
    readonly ConcurrentDictionary<string, bool> _up = new();

    public async Task Run(bool force, CancellationToken ct)
    {
        var s = settings();
        if (!s.DiscoverNetwork && !force) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            mdns.Query(Mdns.Ipp, Mdns.Ipps, Mdns.Pdl, Mdns.Lpd);
            await Task.Delay(1500, ct);
            await FromMdns(ct);
            foreach (var h in printers.WindowsQueues.Where(Winspool.IsPhysical).Select(PrinterManager.HostOf).Where(h => h.Length > 0).Distinct())
                _up[h] = await PrinterManager.Reachable(IPAddress.Parse(h), [9100, 631, 80], ct);
            if (force || s.ScanSubnet && DateTime.UtcNow - _lastScan > TimeSpan.FromMinutes(Math.Max(2, s.ScanMinutes)))
            {
                _lastScan = DateTime.UtcNow; Scanning = true; changed();
                try { await Scan(s, ct); } finally { Scanning = false; changed(); }
            }
            foreach (var f in _found.Values.Where(f => f.Backend != "windows" && DateTime.UtcNow - f.LastSeen > TimeSpan.FromMinutes(Math.Max(25, s.ScanMinutes * 2.5))).ToList()) { _found.TryRemove(f.Key, out _); changed(); }
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    async Task FromMdns(CancellationToken ct)
    {
        var mine = Interfaces.All().Select(i => i.Address.ToString()).ToHashSet();
        var all = mdns.Found(Mdns.Ipp, Mdns.Ipps, Mdns.Pdl, Mdns.Lpd);
        foreach (var g in all.GroupBy(f => (f.Address.ToString(), f.Type is Mdns.Ipp or Mdns.Ipps ? f.Txt.GetValueOrDefault("rp", "") : "")))
        {
            var f = g.OrderBy(x => x.Type switch { Mdns.Ipp => 0, Mdns.Ipps => 1, _ => 2 }).First();
            if (f.Type is Mdns.Ipp or Mdns.Ipps)
            {
                var uri = $"{(f.Type == Mdns.Ipp ? "ipp" : "ipps")}://{f.Address}:{f.Port}/{f.Txt.GetValueOrDefault("rp", "ipp/print").TrimStart('/')}";
                if (mine.Contains(f.Address.ToString()) && f.Txt.GetValueOrDefault("product", "").Contains("Imprelia")) continue;
                if (f.Txt.GetValueOrDefault("product", "").Contains("Imprelia")) continue; // un autre serveur Imprelia : pas de boucle
                await TryIpp(uri, f.Instance, f.Txt.GetValueOrDefault("UUID", ""), ct);
            }
            else if (!all.Any(x => x.Address.Equals(f.Address) && x.Type is Mdns.Ipp or Mdns.Ipps)) NeedsDriver(f.Address, f.Txt.GetValueOrDefault("ty", f.Instance));
        }
    }

    void NeedsDriver(IPAddress ip, string name) => Seen(new DiscoveredPrinter
    {
        Key = $"tcp:{ip}", Name = name.Length > 0 ? name : $"Imprimante {ip}", Model = name, Backend = "driver", Target = ip.ToString(), Host = ip.ToString(), Connection = "Réseau", Addable = false,
        Note = "Trouvée sur le réseau, mais elle a besoin d'un pilote : ajoutez-la d'abord dans Windows."
    });

    public async Task<bool> TryIpp(string uri, string name, string uuid, CancellationToken ct, bool always = false)
    {
        if (!always && _tried.TryGetValue(uri, out var t) && DateTime.UtcNow - t < TimeSpan.FromMinutes(2)) { return _found.ContainsKey("ipp:" + uri) || _found.Values.Any(f => f.Target == uri); }
        _tried[uri] = DateTime.UtcNow;
        try
        {
            using var c = new IppClient(uri, TimeSpan.FromSeconds(5));
            var a = await c.PrinterAttributes(ct); var caps = IppClient.Caps(a);
            if (caps.Model.Contains("Imprelia")) return false;
            var id = (a["printer-uuid"]?.Str ?? uuid).Replace("urn:uuid:", "").ToLowerInvariant();
            var usable = caps.Formats.Any(f => f is "application/pdf" or "image/pwg-raster" or "image/urf" or "image/jpeg");
            var host = new Uri(uri).Host;
            Seen(new DiscoveredPrinter
            {
                Key = id.Length > 0 ? "uuid:" + id : "ipp:" + uri, Uuid = id, Name = name.Length > 0 ? name : a["printer-info"]?.Str is { Length: > 0 } i ? i : caps.Model.Length > 0 ? caps.Model : host,
                Model = caps.Model, Backend = usable ? "ipp" : "driver", Target = uri, Host = host, Connection = "Réseau", Addable = usable, Color = caps.Color, Duplex = caps.Duplex, Note = usable ? "" : "Elle a besoin d'un pilote : ajoutez-la d'abord dans Windows."
            });
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException or IppFormatException or IppStatusException or UriFormatException) { return false; }
    }

    static readonly string[] Paths = ["/ipp/print", "/ipp/printer", "/ipp", "/"];

    public async Task<bool> TryHost(IPAddress ip, CancellationToken ct, bool always = false)
    {
        foreach (var path in Paths) if (await TryIpp($"ipp://{ip}:631{path}", "", "", ct, always)) return true;
        return false;
    }

    async Task Scan(Settings s, CancellationToken ct)
    {
        var mine = Interfaces.All().Select(i => i.Address.ToString()).ToHashSet(); var gate = new SemaphoreSlim(48); var seen = _found.Values.Where(f => f.Backend == "ipp").Select(f => f.Host).ToHashSet();
        foreach (var i in Interfaces.Used(s))
        {
            var m = BitConverter.ToUInt32(i.Mask.GetAddressBytes().Reverse().ToArray()); var a = BitConverter.ToUInt32(i.Address.GetAddressBytes().Reverse().ToArray());
            // Grand reseau : seulement le voisinage /24, pour rester rapide et discret.
            if (~m > 255) m = 0xFFFFFF00;
            var hosts = Enumerable.Range(1, (int)(~m) - 1).Select(k => new IPAddress(BitConverter.GetBytes((a & m) + (uint)k).Reverse().ToArray())).Where(x => !mine.Contains(x.ToString()) && !seen.Contains(x.ToString()));
            await Task.WhenAll(hosts.Select(async ip =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var ipp = await Open(ip, 631, ct); if (ipp && await TryHost(ip, ct)) return;
                    // Certains routeurs repondent a la place des absents : une imprimante doit se nommer pour etre retenue.
                    if ((ipp || await Open(ip, 9100, ct)) && await Snmp.PrinterModel(ip, s.SnmpCommunity, ct) is { } model) NeedsDriver(ip, model);
                }
                finally { gate.Release(); }
            }));
        }
    }

    static async Task<bool> Open(IPAddress ip, int port, CancellationToken ct)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); using var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(600);
        try { await s.ConnectAsync(ip, port, c.Token); return true; } catch (SocketException) { return false; } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    public void Forget(string key) { _found.TryRemove(key, out _); changed(); }
}
