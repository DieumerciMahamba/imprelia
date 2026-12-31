using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Imprelia.Net;

/// <summary>SNMP v1 minimal : etat et niveaux d'encre des imprimantes reseau (Printer-MIB, Host-Resources-MIB).</summary>
public static class Snmp
{
    static int _id = Random.Shared.Next(1, 100000);

    static byte[] Tlv(byte tag, params byte[][] parts)
    {
        var n = parts.Sum(p => p.Length); var m = new MemoryStream(); m.WriteByte(tag);
        if (n < 128) m.WriteByte((byte)n); else if (n < 256) m.Write([0x81, (byte)n]); else m.Write([0x82, (byte)(n >> 8), (byte)n]);
        foreach (var p in parts) m.Write(p);
        return m.ToArray();
    }
    static byte[] Int(int v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); var i = 0; while (i < 3 && (b[i] == 0 && b[i + 1] < 128)) i++; return Tlv(2, b[i..]); }
    static byte[] Oid(string o)
    {
        var p = o.Split('.').Select(uint.Parse).ToArray(); var l = new List<byte> { (byte)(p[0] * 40 + p[1]) };
        foreach (var v in p.Skip(2)) { var t = new Stack<byte>(); t.Push((byte)(v & 127)); for (var x = v >> 7; x > 0; x >>= 7) t.Push((byte)(x & 127 | 128)); l.AddRange(t); }
        return Tlv(6, [.. l]);
    }

    static async Task<List<(string oid, object? value)>?> Ask(IPAddress ip, string community, byte pdu, string[] oids, int timeout, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _id) & 0x7FFFFF;
        var msg = Tlv(0x30, Int(0), Tlv(4, Encoding.ASCII.GetBytes(community)), Tlv(pdu, Int(id), Int(0), Int(0), Tlv(0x30, oids.Select(o => Tlv(0x30, Oid(o), Tlv(5))).ToArray())));
        using var u = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            u.Connect(ip, 161);
            for (var t = 0; t < 2; t++)
            {
                await u.SendAsync(msg, ct);
                using var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(timeout);
                try { while (true) { var r = await u.ReceiveAsync(c.Token); if (Parse(r.Buffer, id) is { } v) return v; } }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (Exception e) when (e is SocketException or IndexOutOfRangeException or ArgumentException) { }
        return null;
    }

    static List<(string, object?)>? Parse(byte[] d, int id)
    {
        var p = 0;
        (byte tag, int start, int end) Next() { var t = d[p++]; int l = d[p++]; if (l > 127) { var n = l & 127; l = 0; while (n-- > 0) l = l << 8 | d[p++]; } if (l < 0 || p + l > d.Length) throw new ArgumentException(); return (t, p, p + l); }
        long I((byte, int s, int e) t) { long v = d[t.s] > 127 ? -1 : 0; for (var i = t.s; i < t.e; i++) v = v << 8 | d[i]; p = t.e; return v; }
        Next(); I(Next()); var c = Next(); p = c.end; Next();
        if (I(Next()) != id) return null;
        var err = I(Next()); I(Next()); var list = Next(); var r = new List<(string, object?)>();
        if (err != 0) return r;
        while (p < list.end)
        {
            Next(); var o = Next(); var sb = new StringBuilder($"{d[o.start] / 40}.{d[o.start] % 40}"); ulong v = 0;
            for (var i = o.start + 1; i < o.end; i++) { v = v << 7 | (uint)(d[i] & 127); if (d[i] < 128) { sb.Append('.').Append(v); v = 0; } }
            p = o.end; var x = Next();
            r.Add((sb.ToString(), x.tag switch { 2 or 0x41 or 0x42 or 0x43 => I(x), 4 => d[x.start..x.end], _ => null })); p = x.end;
        }
        return r;
    }

    static async Task<List<(string oid, object? value)>> Walk(IPAddress ip, string com, string root, int max, CancellationToken ct)
    {
        var l = new List<(string, object?)>(); var o = root;
        while (l.Count < max)
        {
            var r = await Ask(ip, com, 0xA1, [o], 900, ct);
            if (r is not { Count: > 0 } || !r[0].oid.StartsWith(root + ".") || r[0].oid == o) break;
            l.Add(r[0]); o = r[0].oid;
        }
        return l;
    }

    static string S(object? v) => v is byte[] b ? Encoding.UTF8.GetString(b).TrimEnd('\0', ' ') : v?.ToString() ?? "";

    /// <summary>Description si l'appareil est une imprimante (il connait l'etat d'impression), sinon null.</summary>
    public static async Task<string?> PrinterModel(IPAddress ip, string community, CancellationToken ct)
    {
        var r = await Ask(ip, community, 0xA0, ["1.3.6.1.2.1.25.3.5.1.1.1", "1.3.6.1.2.1.25.3.2.1.3.1"], 900, ct);
        return r is [(_, long), var m] ? S(m.value) : null;
    }

    public static async Task<PrinterLive?> Status(IPAddress ip, string community, CancellationToken ct)
    {
        var r = await Ask(ip, community, 0xA0, ["1.3.6.1.2.1.25.3.5.1.1.1", "1.3.6.1.2.1.25.3.5.1.2.1"], 1200, ct);
        if (r is not { Count: 2 } || r[0].value is not long st) return null;
        var l = new PrinterLive { Source = "snmp", Checked = DateTime.UtcNow };
        var e = r[1].value is byte[] { Length: > 0 } b ? b[0] | (b.Length > 1 ? b[1] << 8 : 0) : 0;
        var texts = new List<string>(); var stop = false;
        void Bit(int bit, string code, string text, bool blocks) { if ((e & bit) == 0) return; if (!l.Reasons.Contains(code)) l.Reasons.Add(code); texts.Add(text); stop |= blocks; }
        Bit(0x04, "bourrage", "Bourrage papier", true); Bit(0x40, "papier", "Plus de papier", true); Bit(0x10, "encre", "Plus d'encre", true); Bit(0x08, "capot", "Capot ouvert", true);
        Bit(0x02, "hors-ligne", "Hors ligne", true); Bit(0x01, "intervention", "Intervention nécessaire", true); Bit(0x80, "papier", "Bientôt plus de papier", false); Bit(0x20, "encre", "Encre bientôt vide", false);
        l.Status = stop ? (e & 0x02) != 0 && (e & 0x5D) == 0 ? PrinterStatus.Offline : PrinterStatus.Error : texts.Count > 0 ? PrinterStatus.Warning : st == 4 ? PrinterStatus.Printing : PrinterStatus.Ready;
        l.Message = texts.Count > 0 ? string.Join(", ", texts.Take(2)) : l.Status == PrinterStatus.Printing ? "Imprime" : "Prête";
        return l;
    }

    public static async Task<List<Supply>> Supplies(IPAddress ip, string community, CancellationToken ct)
    {
        const string t = "1.3.6.1.2.1.43.11.1.1.";
        var names = await Walk(ip, community, t + "6", 16, ct); var l = new List<Supply>();
        if (names.Count == 0) return l;
        foreach (var (oid, name) in names)
        {
            var k = oid[(t.Length + 1)..];
            var v = await Ask(ip, community, 0xA0, [t + "8" + k, t + "9" + k], 900, ct);
            if (v is not [(_, long max), (_, long lvl)]) continue;
            var pct = max > 0 && lvl >= 0 ? (int)Math.Min(100, lvl * 100 / max) : -1;
            if (pct < 0) continue;
            var n = S(name); l.Add(new Supply(n, ColorOf(n), pct));
        }
        return l;
    }

    public static string ColorOf(string n)
    {
        n = n.ToLowerInvariant();
        return n.Contains("cyan") ? "#00A0D2" : n.Contains("magenta") ? "#D6006E" : n.Contains("yellow") || n.Contains("jaune") ? "#F2C200" : n.Contains("black") || n.Contains("noir") || n.Contains("schwarz") ? "#1B1F24" : "";
    }
}
