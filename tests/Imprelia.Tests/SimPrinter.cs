using Imprelia.Ipp;
using Imprelia.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Imprelia.Tests;

public sealed class SimJob { public int Id; public string Name = ""; public int State = 3; public int Pages; public int Printed; public int Copies = 1; public string Format = "", Media = "", Sides = "", ColorMode = ""; public byte[] Data = []; }

/// <summary>Une vraie imprimante reseau IPP, mais en logiciel : elle "sort" des pages, tombe en panne, s'eteint.</summary>
public sealed class SimPrinter : IAsyncDisposable
{
    public string Name; public bool Color, Duplex; public string[] Media = ["iso_a4_210x297mm", "iso_a5_148x210mm"]; public string[] Formats = ["application/pdf", "image/pwg-raster"]; public int Ppm = 20;
    public double PageMs = 60; public volatile string Problem = ""; public int StopAfterPages = -1; public volatile bool RejectAll; public bool OldStyle;
    public readonly List<SimJob> Jobs = []; public int Port { get; private set; } public string Uuid = Guid.NewGuid().ToString(); WebApplication? _app; readonly CancellationTokenSource _stop = new(); int _next = 1; public bool Lan;
    public string Uri => $"ipp://127.0.0.1:{Port}/ipp/print";
    public int Done => Jobs.ToArray().Count(j => j.State == 9);
    public SimPrinter(string name, bool color = false, bool duplex = false) { Name = name; Color = color; Duplex = duplex; }

    public async Task<SimPrinter> Start(int port = 0)
    {
        var b = WebApplication.CreateSlimBuilder(); b.Logging.ClearProviders(); b.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = null; if (Lan) k.ListenAnyIP(port); else k.Listen(System.Net.IPAddress.Loopback, port); });
        _app = b.Build(); _app.Run(Handle); await _app.StartAsync(); Port = new Uri(_app.Urls.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1")).Port; if (_loop is null) _loop = Task.Run(Print); return this;
    }
    Task? _loop;
    public async Task PowerOff() { if (_app is { } a) { _app = null; await a.StopAsync(new CancellationToken(true)); await a.DisposeAsync(); } }
    public Task PowerOn() => Start(Port);

    async Task Print()
    {
        while (!_stop.IsCancellationRequested)
        {
            await Task.Delay(10); if (_app is null || Problem.Length > 0) continue; SimJob? j; lock (Jobs) j = Jobs.FirstOrDefault(x => x.State is 3 or 5 && x.Data.Length > 0); if (j is null) continue;
            j.State = 5; await Task.Delay((int)PageMs); if (_app is null || Problem.Length > 0 || j.State != 5) continue; j.Printed++;
            if (StopAfterPages > 0 && j.Printed >= StopAfterPages && j.Printed < j.Pages * j.Copies) { StopAfterPages = -1; Problem = "media-empty-error"; }
            if (j.Printed >= j.Pages * j.Copies) j.State = 9;
        }
    }

    async Task Handle(HttpContext c)
    {
        var q = await IppMessage.ReadAsync(c.Request.Body, c.RequestAborted); var r = new IppMessage { Major = 1, Minor = 1, RequestId = q.RequestId }; r.Group(Tag.Operation).Add("attributes-charset", Tag.Charset, "utf-8").Add("attributes-natural-language", Tag.Language, "fr"); var o = q.Groups[0];
        async Task Load(SimJob j) { var m = new MemoryStream(); await c.Request.Body.CopyToAsync(m); var f = Path.GetTempFileName(); File.WriteAllBytes(f, m.ToArray()); j.Format = DocumentFormats.Detect(f); try { using var d = DocumentFormats.Open(f, j.Format); j.Pages = j.Format == DocumentFormats.Pdf ? d.PageCount : d.Pages().Count(); } catch { j.Pages = 1; } File.Delete(f); j.Data = m.ToArray(); }
        SimJob New() { var g = q.Find(Tag.Job); var j = new SimJob { Name = o["job-name"]?.Str ?? "", Copies = g?["copies"]?.Int ?? 1, Media = g?["media"]?.Str ?? "", Sides = g?["sides"]?.Str ?? "", ColorMode = g?["print-color-mode"]?.Str ?? "" }; lock (Jobs) { j.Id = _next++; Jobs.Add(j); } return j; }
        void Desc(SimJob j) { var g = new IppGroup(Tag.Job); r.Groups.Add(g); g.Add("job-id", Tag.Integer, j.Id).Add("job-uri", Tag.Uri, $"{Uri}/{j.Id}").Add("job-state", Tag.Enum, j.State).Add("job-name", Tag.Name, j.Name).Add("job-impressions-completed", Tag.Integer, j.Printed).Add("job-state-reasons", Tag.Keyword, Problem.Length > 0 && j.State is 3 or 5 && Problem.Length > 0 ? "printer-stopped" : "none"); if (Problem.Length > 0 && j.State == 3) { g.RemoveAll(a => a.Name == "job-state"); g.Add("job-state", Tag.Enum, 5); } }
        SimJob? Get() { lock (Jobs) return Jobs.FirstOrDefault(j => j.Id == o["job-id"]?.Int); }
        switch (q.Code)
        {
            case Op.GetPrinterAttributes:
                var p = r.Group(Tag.Printer).Add("printer-name", Tag.Name, Name).Add("printer-info", Tag.Text, Name).Add("printer-make-and-model", Tag.Text, "Simulateur " + Name).Add("printer-uuid", Tag.Uri, "urn:uuid:" + Uuid).Add("printer-state", Tag.Enum, Problem.Length > 0 ? 5 : Jobs.ToArray().Any(j => j.State == 5) ? 4 : 3).Add("printer-state-reasons", Tag.Keyword, Problem.Length > 0 ? Problem : "none").Add("color-supported", Tag.Boolean, Color).Add("pages-per-minute", Tag.Integer, Ppm).Add("copies-supported", Tag.Range, new IppRange(1, OldStyle ? 1 : 99))
                    .Strings("sides-supported", Tag.Keyword, Duplex ? ["one-sided", "two-sided-long-edge", "two-sided-short-edge"] : ["one-sided"]).Strings("media-supported", Tag.Keyword, Media).Add("media-default", Tag.Keyword, Media[0]).Strings("document-format-supported", Tag.Mime, Formats).Add("pwg-raster-document-resolution-supported", Tag.Resolution, new IppRes(300, 300)).Add("operations-supported", Tag.Enum, OldStyle ? [2, 4, 8, 9, 10, 11] : [2, 4, 5, 6, 8, 9, 10, 11]);
                p.Strings("marker-names", Tag.Name, Color ? ["Cyan", "Magenta", "Jaune", "Noir"] : ["Noir"]).Strings("marker-colors", Tag.Name, Color ? ["#00A0D2", "#D6006E", "#F2C200", "#1B1F24"] : ["#1B1F24"]).Ints("marker-levels", Tag.Integer, Color ? [72, 41, 88, 63] : [57]); break;
            case Op.CreateJob: if (RejectAll) { r.Code = St.Internal; break; } Desc(New()); break;
            case Op.SendDocument: if (Get() is { } s) { await Load(s); Desc(s); } else r.Code = St.NotFound; break;
            case Op.PrintJob: if (RejectAll) { r.Code = St.Internal; break; } var n = New(); await Load(n); Desc(n); break;
            case Op.GetJobAttributes: if (Get() is { } g) Desc(g); else r.Code = St.NotFound; break;
            case Op.GetJobs: SimJob[] all; lock (Jobs) all = [.. Jobs]; foreach (var j in all.Where(j => (o["which-jobs"]?.Str == "completed") == j.State >= 7)) Desc(j); break;
            case Op.CancelJob: if (Get() is { } x) { if (x.State < 7) x.State = 7; } else r.Code = St.NotFound; break;
        }
        c.Response.ContentType = "application/ipp"; await c.Response.Body.WriteAsync(r.Encode());
    }

    public async ValueTask DisposeAsync() { _stop.Cancel(); await PowerOff(); }
}
