using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Imprelia.Net;
using Imprelia.Printing;
using Imprelia.Worker;
using Microsoft.AspNetCore.Http;

namespace Imprelia.Ipp;

/// <summary>
/// Le serveur vu comme une ou plusieurs imprimantes reseau. Compatible avec l'impression integree des iPhone,
/// d'Android, de Windows, de macOS et de Linux (IPP Everywhere).
/// </summary>
public sealed class IppServer(PrintServer server)
{
    public const string SmartPath = "ipp/print", SecurePath = "ipp/print/retrait", PreviewPath = "ipp/print/apercu";
    readonly DateTime _up = DateTime.UtcNow;

    public sealed record Queue(string Path, string Name, string Location, bool Color, bool Duplex, List<string> Media, string DefaultMedia, string Target, bool Secure, List<PrinterConfig> Behind, Guid Uuid, int Ppm, int MaxDpi) { public bool Preview => Path == PreviewPath; }

    static Guid UuidOf(string s) => new(MD5.HashData(Encoding.UTF8.GetBytes("imprelia:" + s)));

    public List<Queue> Queues()
    {
        var s = server.Settings; var all = server.Printers.All.Where(p => p.Enabled).ToList(); var pool = all.Where(p => p.InPool && p.Caps.RollWidthMm == 0).ToList(); if (pool.Count == 0) pool = all.Where(p => p.InPool).ToList();
        var l = new List<Queue>();
        Queue Make(string path, string name, string loc, List<PrinterConfig> b, string target, bool secure)
        {
            var media = b.SelectMany(p => p.Caps.Media.Count > 0 ? p.Caps.Media : p.Caps.RollWidthMm > 0 ? [$"custom_rouleau_{p.Caps.RollWidthMm:0}x200mm", s.DefaultMedia] : ["iso_a4_210x297mm", "na_letter_8.5x11in", "iso_a5_148x210mm"]).Distinct().ToList();
            if (media.Count == 0) media = ["iso_a4_210x297mm", "na_letter_8.5x11in", "iso_a5_148x210mm"];
            var def = media.Contains(s.DefaultMedia) ? s.DefaultMedia : media[0];
            return new Queue(path, name, loc, b.Count == 0 || b.Any(p => p.CanColor), b.Any(p => p.CanDuplex), media.OrderBy(m => m == def ? 0 : 1).ToList(), def, target, secure, b, UuidOf(s.ServerName + Environment.MachineName + path), b.Count == 0 ? 10 : Math.Max(1, b.Max(p => p.Caps.Ppm)), b.Count == 0 ? 600 : b.Max(p => p.Caps.MaxDpi));
        }
        l.Add(Make(SmartPath, s.SmartPrinterName, s.ServerName, pool, "", false));
        if (s.EnableSecurePrinter) l.Add(Make(SecurePath, s.SecurePrinterName, s.ServerName, pool, "", true));
        if (s.EnablePreviewPrinter) l.Add(Make(PreviewPath, s.PreviewPrinterName, s.ServerName, pool, "", false));
        foreach (var gr in s.Groups)
        {
            var b = gr.Printers.Count == 0 ? pool : all.Where(p => gr.Printers.Contains(p.Id)).ToList(); var made = Make($"{SmartPath}/g-{gr.Id}", gr.Name, s.ServerName, b, PrinterGroup.Prefix + gr.Id, false);
            l.Add(gr.ForceMono ? made with { Color = false } : made);
        }
        if (s.SharePhysicalPrinters) foreach (var p in all.Where(p => p.Shared)) l.Add(Make($"{SmartPath}/{p.Id}", $"{p.Name} ({s.ServerName})", p.Location, [p], p.Id, false));
        return l;
    }

    public Queue? Find(string path)
    {
        path = path.Trim('/'); if (path is "ipp" or "ipp/printer" or "printers/imprelia" or "") path = SmartPath;
        return Queues().FirstOrDefault(q => q.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    static readonly string[] Formats = [DocumentFormats.Pdf, DocumentFormats.Urf, DocumentFormats.Pwg, DocumentFormats.Jpeg, DocumentFormats.Png, DocumentFormats.Text, "application/octet-stream"];

    static string Urf(Queue q) => $"V1.4,CP99,W8{(q.Color ? ",SRGB24" : "")}{(q.Duplex ? ",DM1" : "")},IS1,MT1-5,OB10,PQ3-4-5,RS{(q.MaxDpi >= 600 ? "300-600" : "300")}";

    public IEnumerable<MdnsService> Services()
    {
        foreach (var q in Queues().Where(q => !q.Preview || server.Settings.SharePreviewPrinter))
        {
            var big = q.Media.Any(m => m.Contains("a3") || m.Contains("ledger"));
            yield return new MdnsService(q.Name, Mdns.Ipp, ["_universal", "_print"], server.IppPort, new Dictionary<string, string>
            {
                ["txtvers"] = "1", ["qtotal"] = "1", ["rp"] = q.Path, ["ty"] = q.Name, ["product"] = "(Imprelia)", ["note"] = q.Location, ["priority"] = q.Path == SmartPath ? "0" : "50", ["pdl"] = string.Join(',', Formats[..5]), ["UUID"] = q.Uuid.ToString(),
                ["URF"] = Urf(q), ["Color"] = q.Color ? "T" : "F", ["Duplex"] = q.Duplex ? "T" : "F", ["Copies"] = "T", ["Collate"] = "T", ["PaperMax"] = big ? "tabloid-A3" : "legal-A4", ["kind"] = "document,photo", ["air"] = "none", ["Scan"] = "F", ["Fax"] = "F", ["adminurl"] = $"http://{server.Mdns.Host}:{server.WebPort}/",
            });
        }
        if (server.Settings.WebEnabled) yield return new MdnsService(server.Settings.SmartPrinterName, Mdns.Http, [], server.WebPort, new Dictionary<string, string> { ["path"] = "/" });
    }

    // ================================================================= requetes
    public async Task Handle(HttpContext ctx)
    {
        if (ctx.Request.ContentType?.StartsWith("application/ipp", StringComparison.OrdinalIgnoreCase) != true) { ctx.Response.StatusCode = 415; return; }
        IppMessage q; var r = new IppMessage(); var body = ctx.Request.Body;
        try { q = await IppMessage.ReadAsync(body, ctx.RequestAborted); }
        catch (Exception e) when (e is IppFormatException or IOException) { ctx.Response.StatusCode = 400; return; }
        r.Major = q.Major is 1 or 2 ? q.Major : (byte)2; r.Minor = q.Major == 1 ? (byte)1 : (byte)0; r.RequestId = q.RequestId;
        var op = r.Group(Tag.Operation).Add("attributes-charset", Tag.Charset, "utf-8").Add("attributes-natural-language", Tag.Language, "fr");
        void Fail(int code, string msg) { r.Code = code; r.Groups.RemoveAll(g => g.GroupTag != Tag.Operation); op.Add("status-message", Tag.Text, msg); }
        try
        {
            if (q.Major is not (1 or 2)) Fail(St.VersionNotSupported, "Version non acceptée");
            else if (q.RequestId <= 0 || q.Groups.Count == 0 || q.Groups[0].GroupTag != Tag.Operation || q.Groups[0].Count < 2 || q.Groups[0][0].Name != "attributes-charset") Fail(St.BadRequest, "Requête incomplète");
            else if (!q.Groups[0][0].Str.Equals("utf-8", StringComparison.OrdinalIgnoreCase) && !q.Groups[0][0].Str.Equals("us-ascii", StringComparison.OrdinalIgnoreCase)) Fail(St.CharsetNotSupported, "Jeu de caractères non accepté");
            else if (Find(ctx.Request.Path.Value ?? "") is not { } queue) Fail(St.NotFound, "Imprimante inconnue");
            else await Run(ctx, q, r, queue, body, Fail);
        }
        catch (RefusedException e) { Fail(e.Kind switch { "taille" => St.TooLarge, "format" => St.FormatNotSupported, "vide" => St.BadRequest, "plein" or "disque" or "arret" => St.Busy, _ => St.NotPossible }, e.Message); }
        catch (InvalidDataException) { Fail(St.CompressionError, "Compression illisible"); }
        catch (OperationCanceledException) { return; }
        catch (IOException) { return; } // l'appareil a coupe : le document partiel a deja ete retire
        // Un document refuse en cours d'envoi : on lit la suite pour que l'appareil recoive bien la reponse.
        if (r.Code >= 0x400) try { using var c = new CancellationTokenSource(5000); var junk = new byte[65536]; long n = 0; int k; while ((k = await body.ReadAsync(junk, c.Token)) > 0 && (n += k) < 50_000_000) { } } catch { }
        var bytes = r.Encode(); ctx.Response.ContentType = "application/ipp"; ctx.Response.ContentLength = bytes.Length; await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
    }

    async Task Run(HttpContext ctx, IppMessage q, IppMessage r, Queue queue, Stream body, Action<int, string> fail)
    {
        var o = q.Groups[0]; var addr = (ctx.Connection.RemoteIpAddress is { } a ? a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a : IPAddress.None).ToString();
        switch (q.Code)
        {
            case Op.GetPrinterAttributes: Printer(ctx, q, r, queue); return;
            case Op.ValidateJob: CheckFormat(o); Options(q); server.EnsureAccepting(); return;
            case Op.PrintJob:
            {
                CheckFormat(o); var j = Create(q, queue, addr); await server.Receive(j.Id, Body(o, body), ctx.RequestAborted); JobGroup(ctx, r, queue, server.Find(j.Id)!, null); return;
            }
            case Op.CreateJob: { var j = Create(q, queue, addr); JobGroup(ctx, r, queue, j, null); return; }
            case Op.SendDocument:
            {
                CheckFormat(o); var j = Mine(q, addr); if (j is null) { fail(St.NotFound, "Travail inconnu"); return; }
                if (j.State != JobState.Receiving) { if (o["last-document"]?.Values is [true]) { JobGroup(ctx, r, queue, j, null); return; } fail(St.NotPossible, "Un seul document par envoi"); return; }
                await server.Receive(j.Id, Body(o, body), ctx.RequestAborted); JobGroup(ctx, r, queue, server.Find(j.Id)!, null); return;
            }
            case Op.CloseJob: { if (Mine(q, addr) is { } j) JobGroup(ctx, r, queue, j, null); else fail(St.NotFound, "Travail inconnu"); return; }
            case Op.CancelJob:
            {
                var j = Mine(q, addr); if (j is null) { fail(St.NotFound, "Travail inconnu"); return; } if (j.Finalized) { fail(St.NotPossible, "Déjà terminé"); return; }
                if (j.State == JobState.Receiving) server.Drop(j.Id); else server.Act(j.Id, new JobAction { Action = "cancel" }); return;
            }
            case Op.CancelMyJobs: foreach (var j in server.Active().Where(j => j.SourceAddress == addr)) server.Act(j.Id, new JobAction { Action = "cancel" }); return;
            case Op.GetJobAttributes: { if (Mine(q, addr) is { } j) JobGroup(ctx, r, queue, j, Wanted(o)); else fail(St.NotFound, "Travail inconnu"); return; }
            case Op.GetJobs:
            {
                var done = o["which-jobs"]?.Str == "completed"; var limit = Math.Clamp(o["limit"]?.Int ?? 50, 1, 200); var w = Wanted(o) ?? ["job-id", "job-uri"];
                foreach (var j in (done ? server.RecentDone().AsEnumerable().Reverse() : server.Active()).Where(j => j.SourceAddress == addr && j.Target == queue.Target).Take(limit)) JobGroup(ctx, r, queue, j, w); return;
            }
            case Op.IdentifyPrinter: server.Log("info", "réseau", $"Un appareil ({addr}) cherche « {queue.Name} »."); return;
            default: fail(St.OpNotSupported, "Opération non prise en charge"); return;
        }
    }

    static HashSet<string>? Wanted(IppGroup o) => o["requested-attributes"] is { } a ? a.Strings.ToHashSet() is var s && s.Contains("all") ? null : s : null;

    static void CheckFormat(IppGroup o)
    {
        var f = o["document-format"]?.Str.ToLowerInvariant() ?? ""; if (f.Length > 0 && !Formats.Contains(f)) throw new RefusedException("Format de document non accepté", "format");
        if (o["compression"]?.Str is { } c && c is not ("none" or "gzip" or "deflate")) throw new InvalidDataException();
    }

    static Stream Body(IppGroup o, Stream b) => o["compression"]?.Str switch { "gzip" => new GZipStream(b, CompressionMode.Decompress), "deflate" => new DeflateStream(b, CompressionMode.Decompress), _ => b };

    /// <summary>Un appareil ne voit et n'annule que ses propres documents.</summary>
    Job? Mine(IppMessage q, string addr)
    {
        var o = q.Groups[0]; long? id = o["job-id"]?.Int; if (id is null && o["job-uri"]?.Str is { } u && long.TryParse(u[(u.LastIndexOf('/') + 1)..], out var n)) id = n;
        return id is { } i && server.Find(i) is { } j && j.SourceAddress == addr ? j : null;
    }

    Job Create(IppMessage q, Queue queue, string addr)
    {
        var o = q.Groups[0]; var user = o["requesting-user-name"]?.Str.Trim() ?? ""; var opt = Options(q);
        // Les telephones envoient un nom generique : l'adresse aide a savoir de qui il s'agit.
        if (user.ToLowerInvariant() is "" or "mobile" or "anonymous" or "android" or "guest" or "nobody" or "unknown") user = $"Appareil {addr}";
        string? pin = null; if (q.Attr("job-password")?.Values is [byte[] { Length: > 0 } pw] && (q.Attr("job-password-encryption")?.Str ?? "none") == "none") pin = Encoding.UTF8.GetString(pw);
        var name = o["job-name"]?.Str ?? ""; if (name.Length == 0) name = o["document-name"]?.Str ?? "Document";
        return server.Create(name, user, "reseau", addr, queue.Target, opt, pin, "", queue.Secure ? HoldReason.Release : queue.Preview ? HoldReason.Draft : HoldReason.None);
    }

    static JobOptions Options(IppMessage q)
    {
        var g = q.Find(Tag.Job) ?? new IppGroup(Tag.Job); IppAttr? A(string n) => g[n] ?? q.Attr(n);
        var o = new JobOptions { Copies = Math.Clamp(A("copies")?.Int ?? 1, 1, 99) };
        o.Sides = A("sides")?.Str switch { "two-sided-long-edge" => Sides.LongEdge, "two-sided-short-edge" => Sides.ShortEdge, "one-sided" => Sides.OneSided, _ => Sides.Auto };
        o.Color = (A("print-color-mode") ?? A("output-mode"))?.Str switch { "monochrome" or "bi-level" or "process-monochrome" => ColorMode.Mono, "color" => ColorMode.Color, _ => ColorMode.Auto };
        o.Quality = A("print-quality")?.Int switch { 3 => Quality.Draft, 5 => Quality.High, _ => Quality.Normal };
        o.Scaling = A("print-scaling")?.Str switch { "none" => Scaling.Actual, "fit" or "auto-fit" => Scaling.Fit, _ => Scaling.Auto };
        o.Media = A("media")?.Str ?? "";
        if (o.Media.Length == 0 && A("media-col")?.Values is [IppCol c, ..])
        {
            if (c["media-size"]?.Values is [IppCol z, ..] && z["x-dimension"]?.Int is { } x && z["y-dimension"]?.Int is { } y) o.Media = Media.Match(x / 100.0, y / 100.0)?.Pwg ?? $"custom_{x / 100.0:0}x{y / 100.0:0}mm";
            else if (c["media-size-name"]?.Str is { Length: > 0 } mn) o.Media = mn;
        }
        if (A("media-col")?.Values is [IppCol mc, ..]) { if (mc["media-type"]?.Str is { Length: > 0 } mt && mt is not ("auto" or "stationery")) o.MediaType = mt; if (mc["media-source"]?.Str is { Length: > 0 } ms && ms != "auto") o.Tray = ms; }
        if (o.Scaling == Scaling.Auto && A("print-scaling")?.Str == "fill") o.Scaling = Scaling.Fill; if (A("number-up")?.Int is { } nu) o.PagesPerSheet = nu; if (A("finishings")?.Values.OfType<int>().Any(f => f == 4 || f is >= 20 and <= 35) == true) o.Staple = true;
        if (A("multiple-document-handling")?.Str == "separate-documents-uncollated-copies") o.Collate = false;
        if (A("page-ranges")?.Values is { Count: > 0 } pr) o.PageRanges = string.Join(',', pr.OfType<IppRange>().Where(p => p.Low >= 1 && p.High >= p.Low && !(p.Low == 1 && p.High == int.MaxValue)).Select(p => p.High == int.MaxValue ? $"{p.Low}-" : $"{p.Low}-{p.High}"));
        return o;
    }

    static (int state, string reason) StateOf(Job j) => j.State switch
    {
        JobState.Receiving => (3, "job-incoming"), JobState.Analyzing => (3, "job-interpreting"), JobState.Queued => (3, "job-queued"),
        // Vu de l'application, un document en cours de reglage est deja sorti : sinon Windows bloquerait les suivants.
        JobState.Held when j.Hold == HoldReason.Draft => (9, "job-completed-successfully"), JobState.Held => (4, j.Hold is HoldReason.Pin or HoldReason.Release ? "job-held-until-specified" : "job-held-by-service"),
        JobState.Processing or JobState.Printing => (5, "job-printing"), JobState.Attention => (6, "printer-stopped"), JobState.Completed => (9, "job-completed-successfully"), JobState.Canceled => (7, "job-canceled-by-user"), _ => (8, "aborted-by-system")
    };

    string Base(HttpContext c) => $"{c.Request.Host.Host}:{c.Connection.LocalPort}";
    int UpTime(DateTime t) => Math.Max(1, (int)(t - _up).TotalSeconds + 1);

    void JobGroup(HttpContext c, IppMessage r, Queue q, Job j, HashSet<string>? wanted)
    {
        var g = new IppGroup(Tag.Job); r.Groups.Add(g); var (st, why) = StateOf(j); var uri = $"ipp://{Base(c)}/{q.Path}"; var all = wanted is null || wanted.Contains("job-description") || wanted.Contains("job-template");
        void Add(string n, byte t, params object[] v) { if (all || wanted!.Contains(n)) g.Add(n, t, v); }
        Add("job-id", Tag.Integer, (int)j.Id); Add("job-uri", Tag.Uri, $"{uri}/{j.Id}"); Add("job-state", Tag.Enum, st); Add("job-state-reasons", Tag.Keyword, why); Add("job-state-message", Tag.Text, j.StateText); Add("job-printer-uri", Tag.Uri, uri); Add("job-name", Tag.Name, j.Name); Add("job-originating-user-name", Tag.Name, j.User);
        Add("job-uuid", Tag.Uri, $"urn:uuid:{Guid.Parse(j.Uuid)}"); Add("job-k-octets", Tag.Integer, (int)(j.Size / 1024)); Add("job-impressions", Tag.Integer, j.Impressions); Add("job-impressions-completed", Tag.Integer, Math.Min(j.PagesPrinted, j.Impressions)); Add("job-media-sheets-completed", Tag.Integer, Math.Min(j.PagesPrinted, j.Impressions));
        Add("job-printer-up-time", Tag.Integer, UpTime(DateTime.UtcNow)); Add("time-at-creation", Tag.Integer, UpTime(j.Created)); if (j.Started is { } s) Add("time-at-processing", Tag.Integer, UpTime(s)); else Add("time-at-processing", Tag.NoValue, ""); if (j.Finished is { } f) Add("time-at-completed", Tag.Integer, UpTime(f)); else Add("time-at-completed", Tag.NoValue, "");
        Add("copies", Tag.Integer, j.Options.Copies); Add("date-time-at-creation", Tag.DateTime, j.Created);
    }

    void Printer(HttpContext ctx, IppMessage q, IppMessage r, Queue u)
    {
        var w = Wanted(q.Groups[0]); if (w is not null && (w.Contains("printer-description") || w.Contains("job-template"))) w = w.Contains("media-col-database") ? null : [.. w, "*"];
        var everything = w is null || w.Contains("*"); var g = new IppGroup(Tag.Printer); r.Groups.Add(g); var s = server.Settings; var host = Base(ctx); var uri = $"ipp://{host}/{u.Path}"; var web = $"http://{ctx.Request.Host.Host}:{server.WebPort}";
        void Add(string n, byte t, params object[] v) { if (everything || w!.Contains(n)) g.Add(n, t, v); }
        void Many(string n, byte t, IEnumerable<string> v) => Add(n, t, [.. v]);
        var lives = u.Behind.Select(p => server.Printers.Live(p.Id)).ToList(); var usable = lives.Count(Router.IsUsable); var active = server.Active().Where(j => u.Target.Length == 0 || j.Target == u.Target).ToList();
        var why = new List<string>();
        if (s.ServerPaused) why.Add("paused");
        if (usable == 0) { var rs = lives.SelectMany(l => l.Reasons).ToHashSet(); if (rs.Contains("papier")) why.Add("media-empty-error"); if (rs.Contains("bourrage")) why.Add("media-jam-error"); if (rs.Contains("encre")) why.Add("marker-supply-empty-error"); if (rs.Contains("capot")) why.Add("cover-open-error"); if (why.Count == 0) why.Add("offline-report"); }
        // Meme si tout est en panne, on accepte : le document attendra dans la file au lieu d'etre perdu.
        Add("printer-uri-supported", Tag.Uri, uri); Add("uri-security-supported", Tag.Keyword, "none"); Add("uri-authentication-supported", Tag.Keyword, "requesting-user-name");
        Add("printer-name", Tag.Name, u.Name); Add("printer-info", Tag.Text, u.Name); Add("printer-dns-sd-name", Tag.Name, u.Name); Add("printer-location", Tag.Text, u.Location); Add("printer-make-and-model", Tag.Text, "Imprelia"); Add("printer-more-info", Tag.Uri, web + "/"); Add("printer-supply-info-uri", Tag.Uri, web + "/"); Add("printer-organization", Tag.Text, ""); Add("printer-organizational-unit", Tag.Text, ""); Add("printer-geo-location", Tag.Unknown, "");
        Add("printer-uuid", Tag.Uri, $"urn:uuid:{u.Uuid}"); Add("device-uuid", Tag.Uri, $"urn:uuid:{u.Uuid}"); Add("printer-device-id", Tag.Text, "MFG:Imprelia;MDL:Imprelia;CMD:PDF,JPEG,PWGRaster,URF;"); Many("printer-icons", Tag.Uri, [$"http://{host}/icone-48.png", $"http://{host}/icone-128.png", $"http://{host}/icone-512.png"]);
        Many("printer-kind", Tag.Keyword, ["document", "photo"]);
        Add("printer-state", Tag.Enum, s.ServerPaused ? 5 : active.Any(j => j.State is JobState.Processing or JobState.Printing) ? 4 : 3); Many("printer-state-reasons", Tag.Keyword, why.Count > 0 ? why : ["none"]); Add("printer-state-message", Tag.Text, s.ServerPaused ? "En pause" : usable == 0 ? "Les documents attendront dans la file" : "Prête"); Add("printer-is-accepting-jobs", Tag.Boolean, true); Add("queued-job-count", Tag.Integer, active.Count);
        Add("printer-up-time", Tag.Integer, UpTime(DateTime.UtcNow)); Add("printer-current-time", Tag.DateTime, DateTime.UtcNow); Add("printer-state-change-time", Tag.Integer, 1); Add("printer-config-change-time", Tag.Integer, 1);
        Many("ipp-versions-supported", Tag.Keyword, ["1.0", "1.1", "2.0"]); Add("ipp-features-supported", Tag.Keyword, "ipp-everywhere");
        Add("operations-supported", Tag.Enum, [.. new[] { Op.PrintJob, Op.ValidateJob, Op.CreateJob, Op.SendDocument, Op.CancelJob, Op.GetJobAttributes, Op.GetJobs, Op.GetPrinterAttributes, Op.CancelMyJobs, Op.CloseJob, Op.IdentifyPrinter }.Cast<object>()]);
        Add("charset-configured", Tag.Charset, "utf-8"); Many("charset-supported", Tag.Charset, ["utf-8", "us-ascii"]); Add("natural-language-configured", Tag.Language, "fr"); Add("generated-natural-language-supported", Tag.Language, "fr");
        Add("document-format-default", Tag.Mime, "application/octet-stream"); Many("document-format-supported", Tag.Mime, Formats); Many("compression-supported", Tag.Keyword, ["none", "gzip", "deflate"]); Add("pdl-override-supported", Tag.Keyword, "attempted"); Many("pdf-versions-supported", Tag.Keyword, ["adobe-1.4", "adobe-1.5", "adobe-1.6", "adobe-1.7", "iso-32000-1_2008"]);
        Add("job-ids-supported", Tag.Boolean, true); Add("multiple-document-jobs-supported", Tag.Boolean, false); Add("multiple-operation-time-out", Tag.Integer, 120); Add("multiple-operation-time-out-action", Tag.Keyword, "abort-job"); Add("preferred-attributes-supported", Tag.Boolean, false); Many("which-jobs-supported", Tag.Keyword, ["completed", "not-completed"]); Add("job-k-octets-supported", Tag.Range, new IppRange(0, s.MaxFileMb * 1024));
        Add("identify-actions-default", Tag.Keyword, "display"); Add("identify-actions-supported", Tag.Keyword, "display"); Many("printer-get-attributes-supported", Tag.Keyword, ["document-format"]);
        Many("job-creation-attributes-supported", Tag.Keyword, ["copies", "finishings", "number-up", "media", "media-col", "orientation-requested", "output-bin", "page-ranges", "print-color-mode", "print-quality", "print-scaling", "printer-resolution", "sides", "job-password", "job-password-encryption", "ipp-attribute-fidelity", "job-name"]);
        Add("job-password-supported", Tag.Integer, 32); Add("job-password-encryption-supported", Tag.Keyword, "none"); Add("job-password-repertoire-configured", Tag.Keyword, "iana_utf-8_any"); Add("job-password-repertoire-supported", Tag.Keyword, "iana_utf-8_any");
        Add("copies-default", Tag.Integer, 1); Add("copies-supported", Tag.Range, new IppRange(1, 99)); Add("page-ranges-supported", Tag.Boolean, true); Add("finishings-default", Tag.Enum, 3); Add("finishings-supported", Tag.Enum, 3); Add("orientation-requested-default", Tag.NoValue, ""); Add("orientation-requested-supported", Tag.Enum, 3, 4, 5, 6); Add("output-bin-default", Tag.Keyword, "face-down"); Add("output-bin-supported", Tag.Keyword, "face-down");
        Add("sides-default", Tag.Keyword, "one-sided"); Many("sides-supported", Tag.Keyword, u.Duplex ? ["one-sided", "two-sided-long-edge", "two-sided-short-edge"] : ["one-sided"]);
        Add("color-supported", Tag.Boolean, u.Color); Many("print-color-mode-supported", Tag.Keyword, u.Color ? ["auto", "color", "monochrome"] : ["auto", "monochrome"]); Add("print-color-mode-default", Tag.Keyword, "auto");
        Add("number-up-default", Tag.Integer, 1); Add("number-up-supported", Tag.Integer, 1, 2, 4, 6, 9, 16);
        Add("print-quality-default", Tag.Enum, 4); Add("print-quality-supported", Tag.Enum, 3, 4, 5); Add("print-content-optimize-default", Tag.Keyword, "auto"); Add("print-content-optimize-supported", Tag.Keyword, "auto"); Add("print-rendering-intent-default", Tag.Keyword, "auto"); Add("print-rendering-intent-supported", Tag.Keyword, "auto"); Add("print-scaling-default", Tag.Keyword, "auto"); Many("print-scaling-supported", Tag.Keyword, ["auto", "auto-fit", "fit", "none"]);
        object[] res = u.MaxDpi >= 600 ? [new IppRes(300, 300), new IppRes(600, 600)] : [new IppRes(300, 300)]; Add("printer-resolution-default", Tag.Resolution, new IppRes(300, 300)); Add("printer-resolution-supported", Tag.Resolution, res);
        Add("pwg-raster-document-resolution-supported", Tag.Resolution, res); Many("pwg-raster-document-type-supported", Tag.Keyword, u.Color ? ["sgray_8", "srgb_8"] : ["sgray_8"]); Add("pwg-raster-document-sheet-back", Tag.Keyword, "normal"); Many("urf-supported", Tag.Keyword, Urf(u).Split(','));
        Add("jpeg-k-octets-supported", Tag.Range, new IppRange(0, s.MaxFileMb * 1024)); Add("jpeg-x-dimension-supported", Tag.Range, new IppRange(0, 20000)); Add("jpeg-y-dimension-supported", Tag.Range, new IppRange(1, 20000)); Add("pdf-k-octets-supported", Tag.Range, new IppRange(0, s.MaxFileMb * 1024)); Add("pages-per-minute", Tag.Integer, u.Ppm); if (u.Color) Add("pages-per-minute-color", Tag.Integer, u.Ppm);
        Add("media-default", Tag.Keyword, u.DefaultMedia); Many("media-supported", Tag.Keyword, u.Media); Many("media-ready", Tag.Keyword, u.Media.Take(4)); Add("media-type-supported", Tag.Keyword, "stationery", "photographic", "auto"); Add("media-source-supported", Tag.Keyword, "auto"); foreach (var m in new[] { "bottom", "left", "right", "top" }) Add($"media-{m}-margin-supported", Tag.Integer, 423);
        Many("media-col-supported", Tag.Keyword, ["media-size", "media-bottom-margin", "media-left-margin", "media-right-margin", "media-top-margin", "media-source", "media-type"]);
        static IppCol Size(MediaSize m) => new IppCol().Add("x-dimension", Tag.Integer, (int)Math.Round(m.WidthMm * 100)).Add("y-dimension", Tag.Integer, (int)Math.Round(m.HeightMm * 100));
        static IppCol Col(MediaSize m) => new IppCol().Add("media-size", Tag.BeginCollection, Size(m)).Add("media-bottom-margin", Tag.Integer, 423).Add("media-left-margin", Tag.Integer, 423).Add("media-right-margin", Tag.Integer, 423).Add("media-top-margin", Tag.Integer, 423).Add("media-source", Tag.Keyword, "auto").Add("media-type", Tag.Keyword, "stationery");
        var sizes = u.Media.Select(Media.Find).OfType<MediaSize>().ToList(); Add("media-col-default", Tag.BeginCollection, Col(Media.Find(u.DefaultMedia)!)); Add("media-col-ready", Tag.BeginCollection, [.. sizes.Take(4).Select(Col)]); Add("media-size-supported", Tag.BeginCollection, [.. sizes.Select(Size)]);
        if (w is not null && w.Contains("media-col-database") || w is null) Add("media-col-database", Tag.BeginCollection, [.. sizes.Select(Col)]);
        var ink = u.Behind.Count == 1 ? lives[0].Supplies : [];
        if (ink.Count > 0) { Many("marker-names", Tag.Name, ink.Select(i => i.Name)); Many("marker-colors", Tag.Name, ink.Select(i => i.Color.Length > 0 ? i.Color : "none")); Many("marker-types", Tag.Keyword, ink.Select(_ => "ink")); Add("marker-levels", Tag.Integer, [.. ink.Select(i => (object)i.Level)]); Add("marker-low-levels", Tag.Integer, [.. ink.Select(_ => (object)10)]); Add("marker-high-levels", Tag.Integer, [.. ink.Select(_ => (object)100)]); }
    }
}
