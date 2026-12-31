using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using Imprelia.Ipp;
using Imprelia.Printing;

namespace Imprelia.Worker;

/// <summary>Impression directe sur une imprimante reseau, sans pilote.</summary>
static class IppPrinter
{
    public static async Task Print(WorkerTask t)
    {
        using var client = new IppClient(t.Target, TimeSpan.FromHours(2));
        var f = t.Caps.Formats;
        var duplex = t.Sides is Sides.LongEdge or Sides.ShortEdge;
        var nativeCopies = t.StartPage == 1 && t.Caps.MaxCopies >= t.Options.Copies && (t.Options.Collate || t.Options.Copies == 1);
        var plain = t.StartPage == 1 && t.Options.PageRanges.Trim().Length == 0 && t.Options.Scaling == Scaling.Auto && !t.Options.NeedsLayout && nativeCopies;
        string format, file; var sent = t.Pages; var temp = false;
        if (plain && t.Format == DocumentFormats.Pdf && f.Contains(DocumentFormats.Pdf)) (format, file) = (t.Format, t.Document);
        else
        {
            format = f.Contains(DocumentFormats.Pwg) ? DocumentFormats.Pwg : f.Contains(DocumentFormats.Urf) ? DocumentFormats.Urf : f.Contains(DocumentFormats.Pdf) ? DocumentFormats.Pdf : DocumentFormats.Jpeg;
            if (format == DocumentFormats.Jpeg && !f.Contains(format)) throw new PrinterException("Cette imprimante réseau a besoin d'un pilote Windows.");
            file = Path.Combine(t.Folder, "envoi.bin"); temp = true;
            sent = Render(t, format, file, duplex, nativeCopies ? 1 : t.Options.Copies);
        }
        try { await Send(client, t, format, file, duplex, nativeCopies ? t.Options.Copies : 1, sent); }
        finally { if (temp) try { File.Delete(file); } catch { } }
    }

    static int Render(WorkerTask t, string format, string file, bool duplex, int repeat)
    {
        var media = Media.Find(t.MediaName) ?? Media.All[0];
        var want = t.Options.Quality switch { Quality.Draft => 200, Quality.High => 600, _ => 300 };
        var dpi = format == DocumentFormats.Pdf || format == DocumentFormats.Jpeg || t.Caps.Resolutions.Count == 0 ? Math.Min(want, 300) : t.Caps.Resolutions.OrderBy(r => Math.Abs(r - want)).First();
        var quality = t.Options.Quality switch { Quality.Draft => 3, Quality.High => 5, _ => 4 };
        var n = 0; var total = (t.Pages - t.StartPage + 1) * repeat;
        var pages = WorkerProgram.Sheets(t, media.WidthMm, media.HeightMm, 4.3, dpi, repeat, duplex);
        using var s = new BufferedStream(File.Create(file), 1 << 18);
        if (format is DocumentFormats.Pwg or DocumentFormats.Urf)
        {
            using var w = new RasterWriter(s, format == DocumentFormats.Urf, Math.Max(0, total));
            foreach (var p in pages)
                using (p)
                {
                    int cf = 1, fd = 1;
                    if (duplex && n % 2 == 1 && format == DocumentFormats.Pwg)
                    {
                        var tumble = t.Sides == Sides.ShortEdge;
                        (cf, fd) = t.Caps.RasterBack switch { "flipped" => tumble ? (-1, 1) : (1, -1), "rotated" => tumble ? (1, 1) : (-1, -1), "manual-tumble" => tumble ? (-1, -1) : (1, 1), _ => (1, 1) };
                        var r = (cf, fd) switch { (-1, 1) => RotateFlipType.RotateNoneFlipX, (1, -1) => RotateFlipType.RotateNoneFlipY, (-1, -1) => RotateFlipType.Rotate180FlipNone, _ => RotateFlipType.RotateNoneFlipNone };
                        if (r != RotateFlipType.RotateNoneFlipNone) p.RotateFlip(r);
                    }
                    w.Page(p, dpi, t.Color, duplex, t.Sides == Sides.ShortEdge, media.Pwg, media.WidthMm, media.HeightMm, Math.Max(0, total), quality, cf, fd);
                    n++; WorkerProgram.Emit(new WorkerEvent { T = "alive", N = n });
                }
        }
        else if (format == DocumentFormats.Pdf)
        {
            using var w = new ImagePdfWriter(s);
            foreach (var p in pages) using (p) { w.Page(p, media.WidthMm, media.HeightMm); n++; WorkerProgram.Emit(new WorkerEvent { T = "alive", N = n }); }
        }
        else
        {
            foreach (var p in pages) using (p) { if (n++ > 0) throw new PrinterException("Cette imprimante réseau n'accepte qu'une page à la fois."); p.Save(s, ImageFormat.Jpeg); }
        }
        return n;
    }

    static async Task Send(IppClient c, WorkerTask t, string format, string file, bool duplex, int copies, int pages)
    {
        void JobAttrs(IppMessage m)
        {
            var g = m.Group(Tag.Job);
            if (copies > 1) g.Add("copies", Tag.Integer, copies);
            g.Add("sides", Tag.Keyword, !duplex ? "one-sided" : t.Sides == Sides.ShortEdge ? "two-sided-short-edge" : "two-sided-long-edge");
            var tray = t.Options.Tray.Length > 0 && t.Caps.Trays.Any(x => x.Id == t.Options.Tray) ? t.Options.Tray : ""; var kind = t.Options.MediaType.Length > 0 && t.Caps.MediaTypes.Any(x => x.Id == t.Options.MediaType) ? t.Options.MediaType : "";
            if ((tray.Length > 0 || kind.Length > 0) && Media.Find(t.MediaName) is { } sz)
            {
                var col = new IppCol().Add("media-size", Tag.BeginCollection, new IppCol().Add("x-dimension", Tag.Integer, (int)Math.Round(sz.WidthMm * 100)).Add("y-dimension", Tag.Integer, (int)Math.Round(sz.HeightMm * 100)));
                if (tray.Length > 0) col.Add("media-source", Tag.Keyword, tray); if (kind.Length > 0) col.Add("media-type", Tag.Keyword, kind); g.Add("media-col", Tag.BeginCollection, col);
            }
            else g.Add("media", Tag.Keyword, t.MediaName);
            if (t.Options.Staple && t.Caps.Staple) g.Add("finishings", Tag.Enum, 4);
            g.Add("print-color-mode", Tag.Keyword, t.Color ? "color" : "monochrome");
            g.Add("print-quality", Tag.Enum, t.Options.Quality switch { Quality.Draft => 3, Quality.High => 5, _ => 4 });
        }
        static string Why(IppMessage r) => r.Attr("status-message")?.Str is { Length: > 0 } s ? s : $"code 0x{r.Code:X4}";

        using var raw = File.OpenRead(file);
        using var doc = new Watched(raw);
        int id; string uri;
        if (t.Caps.SupportsCreateJob)
        {
            var q = c.Request(Op.CreateJob, t.User); q.Group(Tag.Operation).Add("job-name", Tag.Name, t.Title); JobAttrs(q);
            var r = await c.SendAsync(q);
            Check(r);
            id = r.Attr("job-id")?.Int ?? throw new PrinterException("L'imprimante n'a pas créé le travail.");
            uri = r.Attr("job-uri")?.Str ?? "";
            WorkerProgram.Emit(new WorkerEvent { T = "started", JobId = id, Uri = uri });
            q = c.Request(Op.SendDocument, t.User);
            q.Group(Tag.Operation).Add("job-id", Tag.Integer, id).Add("document-name", Tag.Name, t.Title).Add("document-format", Tag.Mime, format).Add("last-document", Tag.Boolean, true);
            try { r = await c.SendAsync(q, doc); Check(r); }
            catch { try { await c.Cancel(id); } catch { } throw; }
        }
        else
        {
            WorkerProgram.Emit(new WorkerEvent { T = "started" });
            var q = c.Request(Op.PrintJob, t.User);
            q.Group(Tag.Operation).Add("job-name", Tag.Name, t.Title).Add("document-format", Tag.Mime, format); JobAttrs(q);
            var r = await c.SendAsync(q, doc);
            Check(r);
            id = r.Attr("job-id")?.Int ?? 0; uri = r.Attr("job-uri")?.Str ?? "";
        }
        WorkerProgram.Emit(new WorkerEvent { T = "sent", JobId = id, Uri = uri, N = pages });

        static void Check(IppMessage r)
        {
            if (r.Code < 0x400) return;
            if (r.Code is St.Busy or St.ServiceUnavailable or St.NotAccepting) throw new PrinterException("L'imprimante est occupée.", "busy");
            throw new PrinterException($"L'imprimante refuse le document ({Why(r)}).");
        }
    }

    /// <summary>Signale que l'envoi avance, pour distinguer "lent" de "bloque".</summary>
    sealed class Watched(FileStream f) : Stream
    {
        long _next;
        void Tick() { var now = Environment.TickCount64; if (now < _next) return; _next = now + 2000; WorkerProgram.Emit(new WorkerEvent { T = "alive", N = (int)(f.Position * 100 / Math.Max(1, f.Length)) }); }
        public override int Read(byte[] b, int o, int c) { Tick(); return f.Read(b, o, c); }
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) { Tick(); return f.ReadAsync(b, ct); }
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) { Tick(); return f.ReadAsync(b, o, c, ct); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => f.Length;
        public override long Position { get => f.Position; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin r) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

/// <summary>PDF minimal fait d'images, pour les imprimantes qui n'acceptent que ce format.</summary>
public sealed class ImagePdfWriter : IDisposable
{
    readonly Stream _s; long _pos; readonly List<long> _obj = [0, 0, 0]; readonly List<int> _pages = [];
    public ImagePdfWriter(Stream s) { _s = s; W("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n"); }
    void W(string v) => W(Encoding.Latin1.GetBytes(v));
    void W(byte[] b) { _s.Write(b); _pos += b.Length; }
    int Obj() { _obj.Add(_pos); W($"{_obj.Count - 1} 0 obj\n"); return _obj.Count - 1; }
    static string F(double d) => d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public void Page(Bitmap b, double wMm, double hMm)
    {
        using var j = new MemoryStream();
        using (var p = new EncoderParameters(1))
        {
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            b.Save(j, ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid), p);
        }
        double w = wMm / 25.4 * 72, h = hMm / 25.4 * 72;
        var img = Obj(); W($"<</Type/XObject/Subtype/Image/Width {b.Width}/Height {b.Height}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length {j.Length}>>stream\n"); W(j.ToArray()); W("\nendstream endobj\n");
        var c = $"q {F(w)} 0 0 {F(h)} 0 0 cm /I Do Q";
        var con = Obj(); W($"<</Length {c.Length}>>stream\n{c}\nendstream endobj\n");
        _pages.Add(Obj()); W($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {F(w)} {F(h)}]/Resources<</XObject<</I {img} 0 R>>>>/Contents {con} 0 R>>endobj\n");
    }

    public void Dispose()
    {
        _obj[1] = _pos; W("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>endobj\n");
        _obj[2] = _pos; W($"2 0 obj\n<</Type/Pages/Count {_pages.Count}/Kids[{string.Join(' ', _pages.Select(p => $"{p} 0 R"))}]>>endobj\n");
        var x = _pos; W($"xref\n0 {_obj.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < _obj.Count; i++) W($"{_obj[i]:D10} 00000 n \n");
        W($"trailer<</Size {_obj.Count}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF\n"); _s.Flush();
    }
}
