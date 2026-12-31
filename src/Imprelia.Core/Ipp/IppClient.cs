using System.Net.Http.Headers;
using Imprelia.Printing;

namespace Imprelia.Ipp;

public sealed class IppStatusException(int code, string m) : Exception(m) { public int Code { get; } = code; }

/// <summary>Dialogue avec les imprimantes reseau qui parlent IPP (presque toutes depuis 2012).</summary>
public sealed class IppClient(string uri, TimeSpan? timeout = null) : IDisposable
{
    readonly HttpClient _http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5), UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        // Les imprimantes ont toutes des certificats auto-signes.
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }
    }) { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
    static int _id;
    public string Uri { get; } = uri;

    public static string ToHttp(string uri)
    {
        var u = new Uri(uri);
        var tls = u.Scheme is "ipps" or "https";
        var port = u.Port > 0 ? u.Port : u.Scheme is "ipps" or "ipp" ? 631 : tls ? 443 : 80;
        return $"{(tls ? "https" : "http")}://{(u.HostNameType == UriHostNameType.IPv6 ? $"[{u.Host.Trim('[', ']')}]" : u.Host)}:{port}{u.PathAndQuery}";
    }

    public IppMessage Request(int op, string? user = null)
    {
        var m = new IppMessage { Major = 1, Minor = 1, Code = op, RequestId = Interlocked.Increment(ref _id) };
        m.Group(Tag.Operation).Add("attributes-charset", Tag.Charset, "utf-8").Add("attributes-natural-language", Tag.Language, "fr")
            .Add("printer-uri", Tag.Uri, Uri).Add("requesting-user-name", Tag.Name, user ?? "Imprelia");
        return m;
    }

    public async Task<IppMessage> SendAsync(IppMessage m, Stream? doc = null, CancellationToken ct = default)
    {
        Stream body = new MemoryStream(m.Encode());
        if (doc is not null) body = new Joined(body, doc);
        using var c = new StreamContent(body, 1 << 16);
        c.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        using var q = new HttpRequestMessage(HttpMethod.Post, ToHttp(Uri)) { Content = c };
        if (doc is not null) { q.Headers.TransferEncodingChunked = true; q.Headers.ExpectContinue = false; }
        using var r = await _http.SendAsync(q, HttpCompletionOption.ResponseContentRead, ct);
        if (!r.IsSuccessStatusCode) throw new IppStatusException(-(int)r.StatusCode, $"L'imprimante a répondu « {(int)r.StatusCode} ».");
        return IppMessage.Decode(await r.Content.ReadAsByteArrayAsync(ct));
    }

    static readonly string[] Wanted = ["printer-name", "printer-info", "printer-make-and-model", "printer-location", "printer-state", "printer-state-reasons", "printer-state-message", "printer-uuid",
        "document-format-supported", "color-supported", "print-color-mode-supported", "sides-supported", "media-supported", "media-default", "media-ready", "copies-supported", "pages-per-minute",
        "printer-resolution-supported", "pwg-raster-document-resolution-supported", "pwg-raster-document-type-supported", "pwg-raster-document-sheet-back", "urf-supported", "operations-supported",
        "marker-names", "marker-colors", "marker-levels", "marker-types", "printer-is-accepting-jobs", "queued-job-count"];

    public async Task<IppGroup> PrinterAttributes(CancellationToken ct = default)
    {
        var q = Request(Op.GetPrinterAttributes);
        q.Group(Tag.Operation).Strings("requested-attributes", Tag.Keyword, Wanted);
        var r = await SendAsync(q, null, ct);
        // Quelques imprimantes refusent la liste ou la version : on redemande tout, en 2.0.
        if (r.Code >= 0x400 || r.Find(Tag.Printer) is null)
        {
            q = Request(Op.GetPrinterAttributes); q.Major = 2; q.Minor = 0;
            r = await SendAsync(q, null, ct);
        }
        if (r.Code >= 0x400) throw new IppStatusException(r.Code, "L'imprimante refuse la connexion.");
        return r.Find(Tag.Printer) ?? throw new IppStatusException(r.Code, "Réponse inattendue de l'imprimante.");
    }

    public static PrinterCaps Caps(IppGroup g)
    {
        var c = new PrinterCaps { Model = g["printer-make-and-model"]?.Str ?? "" };
        c.Color = g["color-supported"]?.Values is [bool b, ..] ? b : g["print-color-mode-supported"]?.Strings.Contains("color") ?? false;
        c.Duplex = g["sides-supported"]?.Strings.Any(s => s.StartsWith("two-sided")) ?? false;
        c.Media = g["media-supported"]?.Strings.Where(m => !m.StartsWith("custom_") && Media.Find(m) is not null).Distinct().ToList() ?? [];
        c.DefaultMedia = g["media-ready"]?.Str is { Length: > 0 } rd && Media.Find(rd) is not null ? rd : g["media-default"]?.Str ?? "";
        c.Formats = g["document-format-supported"]?.Strings.Select(s => s.ToLowerInvariant()).ToList() ?? [];
        c.Ppm = g["pages-per-minute"]?.Int ?? 0;
        c.MaxCopies = g["copies-supported"]?.Values is [IppRange r, ..] ? r.High : 1;
        var res = (g["pwg-raster-document-resolution-supported"] ?? g["printer-resolution-supported"])?.Values.OfType<IppRes>().Where(x => x.X == x.Y).Select(x => x.X).Distinct().ToList() ?? [];
        if (res.Count == 0 && g["urf-supported"]?.Strings.FirstOrDefault(s => s.StartsWith("RS")) is { } rs) res = rs[2..].Split('-').Select(s => int.TryParse(s, out var v) ? v : 0).Where(v => v > 0).ToList();
        c.Resolutions = res; c.MaxDpi = res.Count > 0 ? res.Max() : 300;
        c.RasterBack = g["pwg-raster-document-sheet-back"]?.Str is { Length: > 0 } sb ? sb : "normal";
        static string Nice(string k) => k switch { "auto" => "Automatique", "main" => "Bac principal", "manual" => "Alimentation manuelle", "top" => "Bac du haut", "bottom" => "Bac du bas", "rear" => "Bac arrière", "by-pass-tray" => "Bac multifonction", "photo" => "Bac photo", "envelope" => "Enveloppes", "stationery" => "Papier ordinaire", "photographic" => "Papier photo", "photographic-glossy" => "Papier photo brillant", "photographic-matte" => "Papier photo mat", "photographic-semi-gloss" => "Papier photo satiné", "photographic-high-gloss" => "Papier photo ultra brillant", "cardstock" => "Papier épais", "labels" => "Étiquettes", "transparency" => "Transparent", "stationery-lightweight" => "Papier fin", "stationery-heavyweight" => "Papier lourd", "stationery-letterhead" => "Papier à en-tête", _ when k.StartsWith("tray-") => "Bac " + k[5..], _ => k };
        c.Trays = g["media-source-supported"]?.Strings.Where(x => x != "auto").Distinct().Select(x => new Named(x, Nice(x))).ToList() ?? []; c.MediaTypes = g["media-type-supported"]?.Strings.Where(x => x != "auto").Distinct().Select(x => new Named(x, Nice(x))).ToList() ?? []; c.Staple = g["finishings-supported"]?.Values.OfType<int>().Any(x => x == 4 || x is >= 20 and <= 35) ?? false;
        c.SupportsCreateJob = g["operations-supported"]?.Values.OfType<int>().ToHashSet() is { } ops && ops.Contains(Op.CreateJob) && ops.Contains(Op.SendDocument);
        return c;
    }

    public static PrinterLive Live(IppGroup g)
    {
        var l = new PrinterLive { Source = "ipp", Checked = DateTime.UtcNow };
        var reasons = g["printer-state-reasons"]?.Strings.Where(s => s != "none").ToList() ?? [];
        var st = g["printer-state"]?.Int ?? 3;
        (string key, string code, string text, bool blocks)[] map =
        [
            ("media-jam", "bourrage", "Bourrage papier", true), ("media-empty", "papier", "Plus de papier", true), ("media-needed", "papier", "Papier à mettre", true), ("input-tray-missing", "papier", "Bac à papier absent", true),
            ("marker-supply-empty", "encre", "Plus d'encre", true), ("toner-empty", "encre", "Plus de toner", true), ("cover-open", "capot", "Capot ouvert", true), ("door-open", "capot", "Capot ouvert", true),
            ("interlock-open", "capot", "Capot ouvert", true), ("output-area-full", "intervention", "Bac de sortie plein", true), ("shutdown", "hors-ligne", "Arrêtée", true), ("offline", "hors-ligne", "Hors ligne", true),
            ("paused", "pause", "En pause", true), ("marker-supply-low", "encre", "Encre bientôt vide", false), ("toner-low", "encre", "Toner bientôt vide", false), ("media-low", "papier", "Bientôt plus de papier", false),
        ];
        var texts = new List<string>(); var blocked = false;
        foreach (var (key, code, text, blocks) in map)
            if (reasons.Any(r => r.StartsWith(key) && !(r.EndsWith("-warning") && blocks) && !r.EndsWith("-report")))
            { if (!l.Reasons.Contains(code)) { l.Reasons.Add(code); texts.Add(text); } blocked |= blocks; }
        l.Status = blocked ? l.Reasons.Contains("hors-ligne") ? PrinterStatus.Offline : l.Reasons.Contains("pause") ? PrinterStatus.Paused : PrinterStatus.Error
            : st == 5 ? PrinterStatus.Error : l.Reasons.Count > 0 ? PrinterStatus.Warning : st == 4 ? PrinterStatus.Printing : PrinterStatus.Ready;
        l.Message = texts.Count > 0 ? string.Join(", ", texts.Take(2)) : l.Status switch
        {
            PrinterStatus.Error => g["printer-state-message"]?.Str is { Length: > 0 } m ? m : "Intervention nécessaire",
            PrinterStatus.Printing => "Imprime", _ => "Prête"
        };
        if (g["marker-levels"]?.Values.OfType<int>().ToList() is { } lv)
        {
            var names = g["marker-names"]?.Strings.ToList() ?? []; var cols = g["marker-colors"]?.Strings.ToList() ?? [];
            for (var i = 0; i < lv.Count; i++)
                if (lv[i] >= 0) l.Supplies.Add(new Supply(i < names.Count ? names[i] : "Encre", i < cols.Count ? cols[i].Split('#', StringSplitOptions.RemoveEmptyEntries).Select(x => "#" + x).FirstOrDefault() ?? "" : "", Math.Min(100, lv[i])));
        }
        return l;
    }

    public async Task<IppGroup?> JobAttributes(int jobId, CancellationToken ct = default)
    {
        var q = Request(Op.GetJobAttributes); q.Group(Tag.Operation).Add("job-id", Tag.Integer, jobId);
        var r = await SendAsync(q, null, ct);
        return r.Code == St.NotFound ? null : r.Code >= 0x400 ? throw new IppStatusException(r.Code, "État du travail indisponible.") : r.Find(Tag.Job);
    }

    /// <summary>Retrouve un travail par son nom (reprise apres coupure).</summary>
    public async Task<int?> FindJob(string token, CancellationToken ct = default)
    {
        foreach (var which in new[] { "not-completed", "completed" })
        {
            var q = Request(Op.GetJobs);
            q.Group(Tag.Operation).Add("which-jobs", Tag.Keyword, which).Strings("requested-attributes", Tag.Keyword, ["job-id", "job-name"]);
            var r = await SendAsync(q, null, ct);
            foreach (var g in r.Groups.Where(g => g.GroupTag == Tag.Job))
                if (g["job-name"]?.Str.Contains(token) == true) return g["job-id"]?.Int;
        }
        return null;
    }

    public async Task<bool> Cancel(int jobId, CancellationToken ct = default)
    {
        var q = Request(Op.CancelJob); q.Group(Tag.Operation).Add("job-id", Tag.Integer, jobId);
        var r = await SendAsync(q, null, ct);
        return r.Code < 0x400 || r.Code == St.NotFound;
    }

    public void Dispose() => _http.Dispose();

    sealed class Joined(Stream a, Stream b) : Stream
    {
        bool _first = true;
        public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default)
        {
            if (_first) { var n = await a.ReadAsync(m, ct); if (n > 0) return n; _first = false; }
            return await b.ReadAsync(m, ct);
        }
        public override Task<int> ReadAsync(byte[] x, int o, int c, CancellationToken ct) => ReadAsync(x.AsMemory(o, c), ct).AsTask();
        public override int Read(byte[] x, int o, int c) { if (_first) { var n = a.Read(x, o, c); if (n > 0) return n; _first = false; } return b.Read(x, o, c); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin r) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] x, int o, int c) => throw new NotSupportedException();
    }
}
