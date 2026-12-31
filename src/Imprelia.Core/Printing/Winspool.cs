using System.Runtime.InteropServices;
using System.Text;

namespace Imprelia.Printing;

public sealed record WindowsPrinter(string Name, string Driver, string Port, string Location, string Comment, uint Attributes, uint Status, int Jobs)
{
    public bool WorkOffline => (Attributes & 0x400) != 0;
    public bool NetworkConnection => (Attributes & 0x10) != 0;
    public bool SharedByWindows => (Attributes & 0x8) != 0;
}

public sealed record WindowsJob(int Id, string Document, string User, uint Status, string StatusText, int PagesPrinted, int TotalPages, int Position);

/// <summary>Spouleur Windows. Ces appels passent par le service Spouleur et ne chargent pas le pilote ici.</summary>
public static unsafe class Winspool
{
    const string W = "winspool.drv";
    [DllImport(W, CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool OpenPrinterW(string name, out nint h, nint def);
    [DllImport(W, SetLastError = true)] internal static extern bool ClosePrinter(nint h);
    [DllImport(W, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool EnumPrintersW(int flags, string? name, int level, byte* buf, int size, out int needed, out int count);
    [DllImport(W, SetLastError = true)] static extern bool GetPrinterW(nint h, int level, byte* buf, int size, out int needed);
    [DllImport(W, SetLastError = true)] static extern bool EnumJobsW(nint h, int first, int n, int level, byte* buf, int size, out int needed, out int count);
    [DllImport(W, SetLastError = true)] static extern bool SetJobW(nint h, int job, int level, nint data, int command);
    [DllImport(W, CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int DeviceCapabilitiesW(string name, string? port, short cap, byte* outp, nint dm);
    [DllImport(W, CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int DocumentPropertiesW(nint hwnd, nint h, string name, byte* dmOut, byte* dmIn, int mode);

    static string S(byte* p, int off) => *(nint*)(p + off) is var q && q == 0 ? "" : Marshal.PtrToStringUni(q) ?? "";

    public static List<WindowsPrinter> Printers()
    {
        const int local = 2, connections = 4;
        EnumPrintersW(local | connections, null, 2, null, 0, out var need, out _);
        if (need == 0)
        {
            var e = Marshal.GetLastWin32Error();
            if (e is 0 or 122) return [];
            throw new System.ComponentModel.Win32Exception(e);
        }
        var buf = new byte[need + 4096];
        fixed (byte* b = buf)
        {
            if (!EnumPrintersW(local | connections, null, 2, b, buf.Length, out _, out var n)) throw new System.ComponentModel.Win32Exception();
            const int size = 136; // PRINTER_INFO_2W en 64 bits
            var list = new List<WindowsPrinter>();
            for (var i = 0; i < n; i++)
            {
                var p = b + i * size;
                list.Add(new WindowsPrinter(S(p, 8), S(p, 32), S(p, 24), S(p, 48), S(p, 40), *(uint*)(p + 104), *(uint*)(p + 124), *(int*)(p + 128)));
            }
            return list;
        }
    }

    public static List<WindowsJob>? Jobs(string printer)
    {
        if (!OpenPrinterW(printer, out var h, 0)) return null;
        try
        {
            EnumJobsW(h, 0, 200, 1, null, 0, out var need, out _);
            if (need == 0) return Marshal.GetLastWin32Error() is 0 or 122 ? [] : null;
            var buf = new byte[need + 8192];
            fixed (byte* b = buf)
            {
                if (!EnumJobsW(h, 0, 200, 1, b, buf.Length, out _, out var n)) return null;
                const int size = 96; // JOB_INFO_1W en 64 bits
                var list = new List<WindowsJob>();
                for (var i = 0; i < n; i++)
                {
                    var p = b + i * size;
                    list.Add(new WindowsJob(*(int*)p, S(p, 32), S(p, 24), *(uint*)(p + 56), S(p, 48), *(int*)(p + 72), *(int*)(p + 68), *(int*)(p + 64)));
                }
                return list;
            }
        }
        finally { ClosePrinter(h); }
    }

    /// <summary>Retire un travail du spouleur. Vrai s'il n'y est plus.</summary>
    public static bool DeleteJob(string printer, int job)
    {
        if (!OpenPrinterW(printer, out var h, 0)) return false;
        try { return SetJobW(h, job, 0, 0, 5) || SetJobW(h, job, 0, 0, 3) || Marshal.GetLastWin32Error() == 87; }
        finally { ClosePrinter(h); }
    }

    public static bool RestartJob(string printer, int job)
    {
        if (!OpenPrinterW(printer, out var h, 0)) return false;
        try { return SetJobW(h, job, 0, 0, 2); } finally { ClosePrinter(h); }
    }

    /// <summary>Imprimantes fictives (PDF, fax, notes...) : rien n'en sort sur du papier.</summary>
    public static bool IsPhysical(WindowsPrinter p)
    {
        var port = p.Port.ToUpperInvariant();
        if (port is "PORTPROMPT:" or "FILE:" or "NUL:" or "NUL" or "SHRFAX:" or "" || port.StartsWith("FOXIT") || port.StartsWith("TS0") || port.StartsWith("ONENOTE") || port.StartsWith("MICROSOFT.")) return false;
        var t = (p.Driver + " " + p.Name).ToUpperInvariant();
        string[] no = ["PRINT TO PDF", "XPS DOCUMENT WRITER", "ONENOTE", "FAX", "EVERNOTE", "PDF24", "PDFCREATOR", "CUTEPDF", "FOXIT", "ADOBE PDF", "TEAMVIEWER", "ANYDESK", "REMOTE DESKTOP EASY PRINT", "BULLZIP", "DOPDF", "IMPRELIA"];
        return !no.Any(t.Contains);
    }

    public static string ConnectionOf(string port) =>
        port.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || port.StartsWith("ESDPRT", StringComparison.OrdinalIgnoreCase) || port.StartsWith("DOT4", StringComparison.OrdinalIgnoreCase) ? "USB"
        : port.StartsWith("LPT", StringComparison.OrdinalIgnoreCase) || port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ? "Port local"
        : "Réseau";

    public static (PrinterStatus status, string message, List<string> reasons) Describe(WindowsPrinter p)
    {
        var s = p.Status; var r = new List<string>();
        (PrinterStatus, string, List<string>) R(PrinterStatus st, string m, string code) { r.Add(code); return (st, m, r); }
        if (p.WorkOffline || (s & 0x80) != 0) return R(PrinterStatus.Offline, ConnectionOf(p.Port) == "USB" ? "Débranchée ou éteinte" : "Hors ligne", "hors-ligne");
        if ((s & 0x1000) != 0) return R(PrinterStatus.Offline, "Non disponible", "hors-ligne");
        if ((s & 0x8) != 0) return R(PrinterStatus.Error, "Bourrage papier", "bourrage");
        if ((s & 0x10) != 0) return R(PrinterStatus.Error, "Plus de papier", "papier");
        if ((s & 0x40) != 0) return R(PrinterStatus.Error, "Problème de papier", "papier");
        if ((s & 0x40000) != 0) return R(PrinterStatus.Error, "Plus d'encre", "encre");
        if ((s & 0x400000) != 0) return R(PrinterStatus.Error, "Capot ouvert", "capot");
        if ((s & 0x800) != 0) return R(PrinterStatus.Error, "Bac de sortie plein", "intervention");
        if ((s & 0x100000) != 0) return R(PrinterStatus.Error, "Intervention nécessaire", "intervention");
        if ((s & 0x2) != 0) return R(PrinterStatus.Error, "Erreur signalée par l'imprimante", "intervention");
        if ((s & 0x1) != 0) return R(PrinterStatus.Paused, "En pause dans Windows", "pause");
        if ((s & 0x20000) != 0) return R(PrinterStatus.Warning, "Encre bientôt vide", "encre");
        if ((s & (0x400 | 0x200 | 0x4000)) != 0) return (PrinterStatus.Printing, "Imprime", r);
        return (PrinterStatus.Ready, "Prête", r);
    }

    /// <summary>Interroge le pilote. A n'appeler que dans un processus isole : du code du pilote est charge.</summary>
    public static PrinterCaps Probe(string name)
    {
        var info = Printers().FirstOrDefault(p => p.Name == name) ?? throw new IOException("Imprimante introuvable dans Windows.");
        int Cap(short c) => DeviceCapabilitiesW(name, info.Port, c, null, 0);
        var caps = new PrinterCaps { Model = info.Driver, Color = Cap(32) == 1, Duplex = Cap(7) == 1, MaxCopies = Math.Max(1, Cap(18)), Ppm = Math.Max(0, Cap(31)) };
        caps.Trays = List(name, info.Port, 6, 2, 12, 24).Where(x => x.name.Length > 0).Select(x => new Named(x.id.ToString(), x.name)).ToList(); caps.MediaTypes = List(name, info.Port, 35, 4, 34, 64).Where(x => x.name.Length > 0).Select(x => new Named(x.id.ToString(), x.name)).ToList();
        var papers = Papers(name, info.Port);
        foreach (var (_, w, h, _) in papers)
        {
            // Une imprimante de tickets annonce des papiers etroits et tres longs.
            if (Media.Match(w, h, 2) is { } m && !caps.Media.Contains(m.Pwg)) caps.Media.Add(m.Pwg);
        }
        var widest = papers.Count == 0 ? 0 : papers.Max(p => Math.Min(p.w, p.h));
        var isPos = System.Text.RegularExpressions.Regex.IsMatch(info.Driver + " " + name, @"\b(POS|TM-|RECEIPT|THERMAL|XP-?\d|RP-?\d|58MM|80MM)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (papers.Count > 0 && (widest is > 0 and < 100 || isPos && widest < 120)) { caps.RollWidthMm = Math.Round(widest); caps.Media.Clear(); }
        else if (isPos && papers.Count == 0) caps.RollWidthMm = 80;
        var n = Cap(13);
        if (n is > 0 and < 100)
        {
            var b = new byte[n * 8];
            fixed (byte* p = b) if (DeviceCapabilitiesW(name, info.Port, 13, p, 0) > 0)
                for (var i = 0; i < n; i++) if (*(int*)(p + i * 8) is var d and > 0 && !caps.Resolutions.Contains(d)) caps.Resolutions.Add(d);
        }
        caps.MaxDpi = caps.Resolutions.Count > 0 ? caps.Resolutions.Max() : caps.RollWidthMm > 0 ? 203 : 600;
        using var dm = DevMode.Default(name);
        if (dm is not null && dm.PaperSize is var ps && papers.FirstOrDefault(p => p.id == ps) is { w: > 0 } dp && Media.Match(dp.w, dp.h) is { } def) caps.DefaultMedia = def.Pwg;
        return caps;
    }

    static List<(int id, string name)> List(string name, string? port, short ids, int idSize, short names, int chars)
    {
        var n = DeviceCapabilitiesW(name, port, ids, null, 0); var l = new List<(int, string)>(); if (n is <= 0 or > 300) return l; var i = new byte[n * idSize]; var t = new byte[n * chars * 2];
        fixed (byte* a = i, b = t) { if (DeviceCapabilitiesW(name, port, ids, a, 0) <= 0 || DeviceCapabilitiesW(name, port, names, b, 0) <= 0) return l; for (var k = 0; k < n; k++) l.Add((idSize == 2 ? *(short*)(a + k * 2) : *(int*)(a + k * 4), Encoding.Unicode.GetString(t, k * chars * 2, chars * 2).Split('\0')[0].Trim())); }
        return l;
    }

    /// <summary>Nature de papier demandee par un nom reseau ou par le numero du pilote.</summary>
    public static int? DriverMediaType(string printer, string? port, string want)
    {
        var l = List(printer, port, 35, 4, 34, 64); if (int.TryParse(want, out var id)) return l.Any(x => x.id == id) ? id : null;
        string[] words = want switch { "photographic-glossy" => ["glossy", "brillant", "glac"], "photographic" => ["photo"], "cardstock" => ["card", "cart", "épais", "thick"], "labels" => ["label", "étiquette"], "envelope" => ["envelop"], "transparency" => ["transpar"], "stationery" => ["plain", "ordinaire", "normal"], _ => [] };
        return l.Where(x => words.Any(w => x.name.Contains(w, StringComparison.OrdinalIgnoreCase))).Select(x => (int?)x.id).FirstOrDefault();
    }

    public static List<(short id, double w, double h, string name)> Papers(string name, string? port)
    {
        var n = DeviceCapabilitiesW(name, port, 2, null, 0);
        if (n is <= 0 or > 2000) return [];
        var ids = new byte[n * 2]; var sz = new byte[n * 8]; var nm = new byte[n * 128];
        fixed (byte* i = ids, s = sz, t = nm)
        {
            if (DeviceCapabilitiesW(name, port, 2, i, 0) <= 0 || DeviceCapabilitiesW(name, port, 3, s, 0) <= 0) return [];
            DeviceCapabilitiesW(name, port, 16, t, 0);
            var l = new List<(short, double, double, string)>();
            for (var k = 0; k < n; k++)
                l.Add((*(short*)(i + k * 2), *(int*)(s + k * 8) / 10.0, *(int*)(s + k * 8 + 4) / 10.0, Encoding.Unicode.GetString(nm, k * 128, 128).Split('\0')[0]));
            return l;
        }
    }
}

/// <summary>Reglages du pilote (structure DEVMODE).</summary>
public sealed unsafe class DevMode : IDisposable
{
    public byte* P { get; private set; }
    readonly string _name;
    DevMode(byte* p, string name) { P = p; _name = name; }

    public static DevMode? Default(string printer)
    {
        if (!Winspool.OpenPrinterW(printer, out var h, 0)) return null;
        try
        {
            var n = Winspool.DocumentPropertiesW(0, h, printer, null, null, 0);
            if (n <= 0) return null;
            var p = (byte*)NativeMemory.AllocZeroed((nuint)n + 1024);
            if (Winspool.DocumentPropertiesW(0, h, printer, p, null, 2) < 0) { NativeMemory.Free(p); return null; }
            return new DevMode(p, printer);
        }
        finally { Winspool.ClosePrinter(h); }
    }

    ref uint Fields => ref *(uint*)(P + 72);
    public short PaperSize => (Fields & 2) != 0 ? *(short*)(P + 78) : (short)0;
    void Set(int off, short v, uint flag) { *(short*)(P + off) = v; Fields |= flag; }
    public void Portrait() => Set(76, 1, 1);
    public void Paper(short id) { Set(78, id, 2); Fields &= ~(4u | 8u | 0x10000u); }
    public void Tray(short id) => Set(88, id, 0x200);
    public void MediaType(int id) { *(int*)(P + 196) = id; Fields |= 0x02000000; }
    public void Copies(int n) => Set(86, (short)n, 0x100);
    public void Collate() => Set(100, 1, 0x8000);
    public void QualityLevel(short v) => Set(90, v, 0x400);
    public void Color(bool on) => Set(92, (short)(on ? 2 : 1), 0x800);
    public void Duplex(Sides s) => Set(94, (short)(s == Sides.LongEdge ? 2 : s == Sides.ShortEdge ? 3 : 1), 0x1000);

    /// <summary>Fait valider les choix par le pilote (il corrige ce qu'il ne sait pas faire).</summary>
    public void Validate()
    {
        if (!Winspool.OpenPrinterW(_name, out var h, 0)) return;
        try { Winspool.DocumentPropertiesW(0, h, _name, P, P, 8 | 2); } finally { Winspool.ClosePrinter(h); }
    }

    public void Dispose() { if (P != null) NativeMemory.Free(P); P = null; }
}
