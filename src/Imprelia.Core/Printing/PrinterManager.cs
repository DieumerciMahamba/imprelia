using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Imprelia.Ipp;
using Imprelia.Net;
using Imprelia.Storage;
using Imprelia.Worker;
using Microsoft.Win32;

namespace Imprelia.Printing;

/// <summary>Imprimantes du serveur : configuration enregistree et etat releve en continu.</summary>
public sealed class PrinterManager(Store store, Func<Settings> settings, Action<string, string, string> log, Action changed)
{
    readonly ConcurrentDictionary<string, PrinterConfig> _cfg = new(store.LoadPrinters().ToDictionary(p => p.Id));
    readonly ConcurrentDictionary<string, PrinterLive> _live = new();
    readonly ConcurrentDictionary<string, (DateTime at, List<Supply> v)> _supplies = new();
    readonly ConcurrentDictionary<string, (DateTime at, bool up)> _reach = new();
    readonly ConcurrentDictionary<string, DateTime> _netAt = new();
    readonly ConcurrentDictionary<string, DateTime> _used = new();
    Dictionary<string, (int today, int total)> _pages = store.PagesByPrinter();
    public volatile IReadOnlyList<WindowsPrinter> WindowsQueues = [];
    public bool SpoolerUp { get; private set; } = true;

    public IEnumerable<PrinterConfig> All => _cfg.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
    public PrinterConfig? Get(string id) => _cfg.GetValueOrDefault(id);
    public PrinterLive Live(string id) => _live.GetOrAdd(id, _ => new PrinterLive { Message = "Vérification en cours" });

    public List<Candidate> Candidates() => All.Select(p => new Candidate(p, Live(p.Id), _pages.GetValueOrDefault(p.Id).today, _used.GetValueOrDefault(p.Id))).ToList();
    public List<PrinterView> Views(Func<string, string> url) => All.Select(p => new PrinterView { Config = p, Live = Live(p.Id), PagesToday = _pages.GetValueOrDefault(p.Id).today, PagesTotal = _pages.GetValueOrDefault(p.Id).total, IppUrl = url(p.Id) }).ToList();
    public void RefreshCounters() => _pages = store.PagesByPrinter();

    public void Save(PrinterConfig p) { store.SavePrinter(p); _cfg[p.Id] = p; _netAt.TryRemove(p.Id, out _); changed(); }
    public void Remove(string id) { store.DeletePrinter(id); _cfg.TryRemove(id, out _); _live.TryRemove(id, out _); changed(); }

    public void Update(string id, Func<PrinterLive, PrinterLive> f) { _live.AddOrUpdate(id, _ => f(new PrinterLive()), (_, l) => f(l)); changed(); }
    public void Began(string id) { _used[id] = DateTime.UtcNow; Update(id, l => l with { ActiveJobs = l.ActiveJobs + 1 }); }
    public void Ended(string id) => Update(id, l => l with { ActiveJobs = Math.Max(0, l.ActiveJobs - 1) });
    public void Failed(string id)
    {
        Update(id, l =>
        {
            var n = l.ConsecutiveFailures + 1;
            return l with { ConsecutiveFailures = n, CooldownUntil = n >= 2 ? DateTime.UtcNow.AddMinutes(Math.Min(10, n)) : l.CooldownUntil };
        });
    }
    public void Succeeded(string id) => Update(id, l => l with { ConsecutiveFailures = 0, CooldownUntil = null });

    // ------------------------------------------------------------ etat
    int _busy;
    public async Task Poll(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            try { WindowsQueues = await Task.Run(Winspool.Printers, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15), ct); if (!SpoolerUp) log("ok", "imprimantes", "Le spouleur Windows répond de nouveau."); SpoolerUp = true; }
            catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception)
            {
                if (SpoolerUp) log("erreur", "imprimantes", "Le spouleur Windows est arrêté : les imprimantes installées dans Windows sont suspendues."); SpoolerUp = false; WindowsQueues = [];
            }
            await Task.WhenAll(_cfg.Values.Select(p => PollOne(p, ct)));
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    async Task PollOne(PrinterConfig p, CancellationToken ct)
    {
        PrinterLive fresh;
        try
        {
            if (p.Backend == "windows")
            {
                var w = WindowsQueues.FirstOrDefault(x => x.Name == p.Target);
                if (w is null) fresh = new PrinterLive { Status = PrinterStatus.Offline, Source = "windows", Message = SpoolerUp ? "Retirée de Windows" : "Spouleur Windows arrêté", Reasons = ["hors-ligne"] };
                else
                {
                    var (st, msg, why) = Winspool.Describe(w);
                    fresh = new PrinterLive { Status = st, Message = msg, Reasons = why, Source = "windows", ForeignJobs = Math.Max(0, w.Jobs - Live(p.Id).ActiveJobs) };
                    var host = HostOf(w);
                    if (host.Length > 0 && host != p.Host) { p = p with { Host = host }; store.SavePrinter(p); _cfg[p.Id] = p; }
                    if (p.Host.Length > 0 && st is not (PrinterStatus.Offline or PrinterStatus.Paused)) fresh = await Network(p, fresh, RawPort(w.Port), ct);
                }
            }
            else fresh = await Ipp(p, ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { fresh = new PrinterLive { Status = PrinterStatus.Unknown, Message = e.Message }; }

        var old = Live(p.Id);
        if (_supplies.TryGetValue(p.Id, out var sp) && fresh.Supplies.Count == 0) fresh.Supplies = sp.v;
        if (old.Status != fresh.Status && old.Checked != default)
        {
            if (fresh.Status is PrinterStatus.Error or PrinterStatus.Offline) log("attention", "imprimantes", $"{p.Name} : {fresh.Message.ToLowerInvariant()}.");
            else if (old.Status is PrinterStatus.Error or PrinterStatus.Offline && fresh.Status is PrinterStatus.Ready or PrinterStatus.Printing or PrinterStatus.Warning) log("ok", "imprimantes", $"{p.Name} est de nouveau prête.");
        }
        var same = old.Status == fresh.Status && old.Message == fresh.Message && old.ForeignJobs == fresh.ForeignJobs && old.Supplies.SequenceEqual(fresh.Supplies) && old.Checked != default;
        _live.AddOrUpdate(p.Id, fresh with { Checked = DateTime.UtcNow }, (_, l) => l with { Status = fresh.Status, Message = fresh.Message, Reasons = fresh.Reasons, Supplies = fresh.Supplies, Source = fresh.Source, ForeignJobs = fresh.ForeignJobs, Checked = DateTime.UtcNow });
        if (!same) changed();
    }

    /// <summary>Windows croit souvent "prete" une imprimante reseau eteinte : on verifie, et on complete par SNMP.</summary>
    async Task<PrinterLive> Network(PrinterConfig p, PrinterLive basis, int raw, CancellationToken ct)
    {
        if (!IPAddress.TryParse(p.Host, out var ip)) return basis;
        var active = Live(p.Id).ActiveJobs > 0;
        if (_netAt.TryGetValue(p.Id, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(active ? 5 : 20))
        {
            var l = Live(p.Id);
            return l.Checked != default && l.Source == "snmp" ? l : _reach.TryGetValue(p.Id, out var r) && !r.up ? Off(basis) : basis;
        }
        _netAt[p.Id] = DateTime.UtcNow;
        var s = await Snmp.Status(ip, settings().SnmpCommunity, ct);
        if (s is not null)
        {
            _reach[p.Id] = (DateTime.UtcNow, true);
            if (!_supplies.TryGetValue(p.Id, out var sp) || DateTime.UtcNow - sp.at > TimeSpan.FromMinutes(5)) _supplies[p.Id] = (DateTime.UtcNow, await Snmp.Supplies(ip, settings().SnmpCommunity, ct));
            // Une erreur signalee par Windows l'emporte sur un "prete" SNMP.
            return basis.Status == PrinterStatus.Error && s.Status is PrinterStatus.Ready ? basis : s with { ForeignJobs = basis.ForeignJobs };
        }
        int[] ports = raw > 0 ? [raw] : [9100, 631, 515, 80, 443];
        var probe = await Probe(ip, ports, ct);
        if (probe is false) probe = await Probe(ip, ports, ct); // un paquet perdu en Wi-Fi ne suffit pas
        if (probe is true) _accepted[p.Id] = DateTime.UtcNow;
        // Un appareil qui refuse l'impression n'est pas l'imprimante (autre reseau, meme adresse), sauf si elle acceptait juste avant : elle sert alors un autre poste.
        var up = probe ?? (active || _accepted.TryGetValue(p.Id, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(3));
        _reach[p.Id] = (DateTime.UtcNow, up);
        return up ? basis : Off(basis);
        static PrinterLive Off(PrinterLive b) => b with { Status = PrinterStatus.Offline, Message = "Ne répond pas sur le réseau", Reasons = ["hors-ligne"] };
    }

    readonly ConcurrentDictionary<string, int> _misses = new();
    async Task<PrinterLive> Ipp(PrinterConfig p, CancellationToken ct)
    {
        var l = Live(p.Id);
        if (_netAt.TryGetValue(p.Id, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(l.ActiveJobs > 0 ? 2 : l.Status is PrinterStatus.Ready ? 10 : 5) && l.Checked != default) return l;
        _netAt[p.Id] = DateTime.UtcNow;
        try
        {
            using var c = new IppClient(p.Target, TimeSpan.FromSeconds(6));
            var a = await c.PrinterAttributes(ct); _misses[p.Id] = 0;
            var r = IppClient.Live(a);
            if (r.Supplies.Count == 0 && IPAddress.TryParse(p.Host, out var ip) && (!_supplies.TryGetValue(p.Id, out var sp) || DateTime.UtcNow - sp.at > TimeSpan.FromMinutes(10)))
                _supplies[p.Id] = (DateTime.UtcNow, await Snmp.Supplies(ip, settings().SnmpCommunity, ct));
            r.ForeignJobs = Math.Max(0, (a["queued-job-count"]?.Int ?? 0) - l.ActiveJobs);
            return r;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException or IppFormatException or IppStatusException)
        {
            var n = _misses.AddOrUpdate(p.Id, 1, (_, x) => x + 1);
            if (n < 2 && l.Checked != default && l.Status != PrinterStatus.Offline) { _netAt.TryRemove(p.Id, out _); return l; }
            return new PrinterLive { Status = PrinterStatus.Offline, Message = "Ne répond pas sur le réseau", Reasons = ["hors-ligne"], Source = "ipp" };
        }
    }

    readonly ConcurrentDictionary<string, DateTime> _accepted = new();
    /// <summary>Vrai si l'appareil accepte l'impression sur un de ces ports.</summary>
    public static async Task<bool> Reachable(IPAddress ip, int[] ports, CancellationToken ct) => await Probe(ip, ports, ct) is true;

    /// <summary>Vrai : un port accepte. Nul : un appareil est la mais refuse tout. Faux : personne ne repond.</summary>
    public static async Task<bool?> Probe(IPAddress ip, int[] ports, CancellationToken ct)
    {
        using var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(2500);
        var t = ports.Select(async port => { using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); try { await s.ConnectAsync(ip, port, c.Token); return (bool?)true; } catch (SocketException e) { return e.SocketErrorCode == SocketError.ConnectionRefused ? null : false; } catch (OperationCanceledException) { return false; } }).ToList();
        bool? r = false;
        while (t.Count > 0) { var d = await Task.WhenAny(t); var x = await d; if (x is true) return true; if (x is null) r = null; t.Remove(d); }
        return r;
    }

    /// <summary>Port d'une file "TCP/IP standard" de Windows, 0 pour les autres.</summary>
    static int RawPort(string port) { try { using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports\{port}"); return k?.GetValue("PortNumber") is int n and > 0 and < 65536 ? n : 0; } catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return 0; } }

    /// <summary>Adresse IP d'une imprimante reseau installee dans Windows (port TCP/IP ou WSD).</summary>
    public static string HostOf(WindowsPrinter w)
    {
        if (Winspool.ConnectionOf(w.Port) != "Réseau") return "";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports\{w.Port}");
            if ((k?.GetValue("IPAddress") as string is { Length: > 0 } a ? a : k?.GetValue("HostName") as string) is { Length: > 0 } h && IPAddress.TryParse(h, out _)) return h;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (Uri.TryCreate(w.Location, UriKind.Absolute, out var u) && IPAddress.TryParse(u.Host, out _)) return u.Host;
        return IPAddress.TryParse(w.Port.Split(':')[0], out var d) ? d.ToString() : "";
    }

    // ------------------------------------------------------------ ajout
    public static string NewId(string name)
    {
        var slug = new string(name.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Where(c => c < 128 && (char.IsLetterOrDigit(c) || c is ' ' or '-')).ToArray()).Trim().Replace(' ', '-');
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        return (slug.Length > 24 ? slug[..24] : slug).Trim('-') is { Length: > 0 } s ? $"{s}-{Guid.NewGuid().ToString("N")[..4]}" : $"imprimante-{Guid.NewGuid().ToString("N")[..6]}";
    }

    public string UniqueName(string name) { var n = name; for (var i = 2; _cfg.Values.Any(p => p.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)); i++) n = $"{name} ({i})"; return n; }

    public async Task<PrinterConfig> Add(DiscoveredPrinter d, CancellationToken ct)
    {
        if (_cfg.Values.FirstOrDefault(p => p.Backend == d.Backend && p.Target == d.Target) is { } known) return known;
        var name = UniqueName(d.Name);
        var p = new PrinterConfig { Id = NewId(name), Name = name, Backend = d.Backend, Target = d.Target, Host = d.Host, Uuid = d.Uuid, Connection = d.Connection, Caps = await ReadCaps(d.Backend, d.Target, ct) };
        if (p.Caps.RollWidthMm > 0) p.Role = "tickets";
        else if (System.Text.RegularExpressions.Regex.IsMatch(p.Caps.Model + p.Name, @"\b(L8\d{2,3}|L18\d\d|ET-8\d+|XP-\d{3,}|PIXMA PRO|photo)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) p.Role = "photo";
        Save(p);
        log("ok", "imprimantes", $"{p.Name} ajoutée au serveur ({p.Connection}).");
        await PollOne(p, ct);
        return p;
    }

    public async Task<PrinterCaps> ReadCaps(string backend, string target, CancellationToken ct)
    {
        if (backend == "ipp") { using var c = new IppClient(target, TimeSpan.FromSeconds(10)); return IppClient.Caps(await c.PrinterAttributes(ct)); }
        PrinterCaps? caps = null; var dir = Path.Combine(store.JobsFolder, "sonde-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(45));
            var r = await WorkerHost.Run(new WorkerTask { Kind = "probe", Target = target, Folder = dir }, e => { if (e.T == "caps") caps = e.Caps; }, limit.Token);
            return caps ?? throw new IOException(r.Message.Length > 0 ? r.Message : "Le pilote ne donne pas ses possibilités.");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    public async Task RefreshCaps(string id, CancellationToken ct) { if (Get(id) is { } p) Save(p with { Caps = await ReadCaps(p.Backend, p.Target, ct) }); }

    /// <summary>L'adresse d'une imprimante connue a change (box, DHCP) : on suit.</summary>
    public void FollowAddress(DiscoveredPrinter d)
    {
        if (d.Uuid.Length == 0 || d.Backend != "ipp") return;
        foreach (var p in _cfg.Values.Where(p => p.Backend == "ipp" && p.Uuid == d.Uuid && p.Target != d.Target && Live(p.Id).Status == PrinterStatus.Offline).ToList())
        {
            Save(p with { Target = d.Target, Host = d.Host });
            log("info", "imprimantes", $"{p.Name} a changé d'adresse : {d.Host}.");
        }
    }
}
