using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Imprelia;

/// <summary>
/// Adresse fixe ou automatique du PC. La passerelle et les DNS sont toujours donnes ensemble, et si Internet repondait avant
/// mais plus apres, l'ancien reglage est remis : la personne ne peut pas se retrouver coupee.
/// </summary>
public static class FixedAddress
{
    public sealed record Plan(int Index, bool Auto, string Address = "", string Mask = "", string Gateway = "", string[]? Dns = null);

    static bool V4(string s, out IPAddress a) => IPAddress.TryParse(s, out a!) && a.AddressFamily == AddressFamily.InterNetwork && s.Count(c => c == '.') == 3;
    static uint U(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }

    /// <summary>null si le plan tient debout, sinon la raison en clair.</summary>
    public static string? Problem(Plan p)
    {
        if (p.Auto) return null; if (!V4(p.Address, out var a)) return "L'adresse est mal écrite. Exemple : 192.168.1.50."; if (!V4(p.Mask, out var m) || (~U(m) & (~U(m) + 1)) != 0 || U(m) == 0) return "Le masque est mal écrit. Exemple : 255.255.255.0.";
        if (!V4(p.Gateway, out var g)) return "Il manque la passerelle (l'adresse de la box) : sans elle, pas d'Internet."; if ((U(a) & U(m)) != (U(g) & U(m))) return "L'adresse et la passerelle ne sont pas dans le même réseau."; if (U(a) == U(g)) return "Cette adresse est celle de la box."; if ((U(a) & ~U(m)) == 0 || (U(a) & ~U(m)) == ~U(m)) return "Cette adresse est réservée par le réseau. Prenez-en une autre.";
        return p.Dns is not { Length: > 0 } || p.Dns.Any(d => !V4(d, out _)) ? "Il manque un serveur DNS valable : sans lui, les sites ne s'ouvrent pas." : null;
    }

    /// <summary>DNS du reseau d'abord, puis deux DNS publics de secours : la panne la plus courante des adresses fixes est evitee.</summary>
    public static string[] DnsFor(IEnumerable<string> current, string gateway) => current.Where(d => V4(d, out _)).DefaultIfEmpty(gateway).Concat(["1.1.1.1", "8.8.8.8"]).Where(d => d.Length > 0).Distinct().Take(3).ToArray();

    public static List<string[]> Commands(Plan p)
    {
        var i = $"name={p.Index}"; if (p.Auto) return [["interface", "ipv4", "set", "address", i, "source=dhcp"], ["interface", "ipv4", "set", "dnsservers", i, "source=dhcp"]];
        var l = new List<string[]> { new[] { "interface", "ipv4", "set", "address", i, "source=static", $"address={p.Address}", $"mask={p.Mask}", $"gateway={p.Gateway}" }, new[] { "interface", "ipv4", "set", "dnsservers", i, "source=static", $"address={p.Dns![0]}", "validate=no" } };
        for (var k = 1; k < p.Dns.Length; k++) l.Add(["interface", "ipv4", "add", "dnsservers", i, $"address={p.Dns[k]}", $"index={k + 1}", "validate=no"]); return l;
    }

    public static Plan? Current(int index)
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            IPInterfaceProperties p; IPv4InterfaceProperties v; try { p = n.GetIPProperties(); v = p.GetIPv4Properties(); } catch (NetworkInformationException) { continue; } if (v is null || v.Index != index) continue;
            var a = p.UnicastAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork); if (v.IsDhcpEnabled || a is null) return new Plan(index, true); return new Plan(index, false, a.Address.ToString(), a.IPv4Mask.ToString(), p.GatewayAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "", p.DnsAddresses.Where(x => x.AddressFamily == AddressFamily.InterNetwork).Select(x => x.ToString()).ToArray());
        }
        return null;
    }

    public static async Task<bool> Internet()
    {
        using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(5) }; try { return (await h.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt")).StartsWith("Microsoft"); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    static async Task<bool> Taken(string ip) { try { using var p = new Ping(); return (await p.SendPingAsync(ip, 1200)).Status == IPStatus.Success; } catch (PingException) { return false; } }
    static string? Netsh(string[] a)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), a) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return p.ExitCode == 0 ? null : o.Trim();
    }

    /// <summary>Applique, verifie, et revient en arriere si Internet a disparu. Rend null si tout va bien.</summary>
    public static async Task<string?> Apply(Plan p, Func<string[], string?>? run = null, Func<Task<bool>>? internet = null, Func<Plan?>? current = null, int waitSeconds = 25)
    {
        run ??= Netsh; internet ??= Internet; if (Problem(p) is { } bad) return bad; var old = (current ?? (() => Current(p.Index)))(); if (old is null) return "Cette carte réseau n'est plus connectée.";
        var mine = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => { try { return n.GetIPProperties().UnicastAddresses.Select(x => x.Address.ToString()); } catch (NetworkInformationException) { return []; } }).Contains(p.Address);
        if (!p.Auto && !mine && run == Netsh && await Taken(p.Address)) return $"L'adresse {p.Address} est déjà utilisée par un autre appareil."; var before = await internet(); string? err = null;
        foreach (var c in Commands(p)) if ((err = run(c)) is not null) break;
        // "Le DHCP est deja active" n'est pas un echec.
        if (p.Auto && old.Auto) err = null;
        if (err is null)
        {
            if (!before) return null; var end = DateTime.UtcNow.AddSeconds(waitSeconds); do { if (await internet()) return null; await Task.Delay(waitSeconds > 5 ? 1500 : 50); } while (DateTime.UtcNow < end); err = "Internet ne répondait plus avec ce réglage.";
        }
        foreach (var c in Commands(old.Auto || Problem(old) is not null ? new Plan(p.Index, true) : old)) run(c); return err + " L'ancien réglage a été remis.";
    }
}
