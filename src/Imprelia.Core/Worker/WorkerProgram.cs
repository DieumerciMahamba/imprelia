using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using Imprelia.Printing;

namespace Imprelia.Worker;

/// <summary>
/// Processus separe, un par document. Un pilote ou un PDF defectueux ne peut donc arreter que ce processus :
/// le moteur le constate et passe a une autre imprimante.
/// </summary>
public static class WorkerProgram
{
    static StreamWriter _out = null!;
    static FileStream? _trace;
    static readonly Lock Gate = new();

    public static void Emit(WorkerEvent e)
    {
        var line = Json.Write(e);
        lock (Gate)
        {
            // La trace survit a une coupure : elle dit au redemarrage si l'imprimante avait deja recu quelque chose.
            if (_trace is not null && e.T is "started" or "sent" or "page")
            {
                _trace!.Write(Encoding.UTF8.GetBytes(line + "\n"));
                if (e.T != "page") _trace.Flush(true); else _trace.Flush();
            }
            _out.WriteLine(line); _out.Flush();
        }
    }

    public static int Run(string taskFile)
    {
        _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        if (taskFile == "-")
        {
            // Pret d'avance : on charge ce qui est lent, puis on attend un document. Fin si le moteur disparait.
            try { using (var b = new Bitmap(8, 8, PixelFormat.Format24bppRgb)) using (var g = Graphics.FromImage(b)) g.Clear(Color.White); Json.Read<WorkerTask>("{}"); Json.Write(new WorkerEvent()); WarmUp(); } catch { }
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            for (var n = 1; input.ReadLine() is { Length: > 0 } next; n++) { One(next); Emit(new WorkerEvent { T = "end", N = n }); }
            return 0;
        }
        return One(taskFile);
    }

    static void WarmUp()
    {
        var f = Path.Combine(Path.GetTempPath(), $"imprelia-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var s = File.Create(f)) using (var w = new ImagePdfWriter(s)) using (var b = new Bitmap(40, 56, PixelFormat.Format24bppRgb)) w.Page(b, 210, 297);
            using var d = DocumentFormats.Open(f, DocumentFormats.Pdf); foreach (var p in d.Pages()) using (var b = p.Render(140, 198)) Images.HasColor(b);
        }
        finally { try { File.Delete(f); } catch (IOException) { } }
    }

    static int One(string taskFile)
    {
        try
        {
            var task = Json.Read<WorkerTask>(File.ReadAllText(taskFile));
            if (task.Kind == "print") _trace = new FileStream(Path.Combine(task.Folder, "trace.jsonl"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            switch (task.Kind)
            {
                case "probe": Emit(new WorkerEvent { T = "caps", Caps = Winspool.Probe(task.Target) }); break;
                case "analyze": Analyze(task); break;
                case "preview": Preview(task); break;
                case "print": Print(task); break;
                default: throw new ArgumentException(task.Kind);
            }
            return 0;
        }
        catch (DocumentException e) { Emit(new WorkerEvent { T = "fail", Kind = "document", Msg = e.Message }); return 2; }
        catch (PrinterException e) { Emit(new WorkerEvent { T = "fail", Kind = e.Kind, Msg = e.Message }); return 3; }
        catch (Exception e) { Emit(new WorkerEvent { T = "fail", Kind = "printer", Msg = Friendly(e) }); return 4; }
        finally { _trace?.Dispose(); _trace = null; }
    }

    static string Friendly(Exception e) => e switch
    {
        HttpRequestException => "L'imprimante ne répond pas sur le réseau.",
        TaskCanceledException => "L'imprimante met trop de temps à répondre.",
        OutOfMemoryException => "Mémoire insuffisante pour ce document.",
        IOException io => io.Message,
        _ => $"{e.GetType().Name} : {e.Message}"
    };

    // ---------------------------------------------------------------- analyse
    static void Analyze(WorkerTask t)
    {
        using var doc = Open(t);
        int n = 0, color = 0; double w = 0, h = 0; var preview = false;
        var mono = t.Options.Color == ColorMode.Mono;
        foreach (var p in doc.Pages())
        {
            n++;
            var k = Math.Min(420 / p.WidthMm, 594 / p.HeightMm);
            if (n == 1)
            {
                (w, h) = (p.WidthMm, p.HeightMm);
                using var b = p.Render(Math.Max(1, (int)(p.WidthMm * k)), Math.Max(1, (int)(p.HeightMm * k)));
                if (Images.HasColor(b)) color++;
                b.Save(Path.Combine(t.Folder, "apercu.png"), ImageFormat.Png); preview = true;
            }
            else if (!mono && n <= 300)
            {
                using var b = p.Render(Math.Max(1, (int)(p.WidthMm * k / 3)), Math.Max(1, (int)(p.HeightMm * k / 3)));
                if (Images.HasColor(b)) color++;
            }
            if (n % 10 == 0) Emit(new WorkerEvent { T = "alive", N = n });
            if (n > 20000) throw new DocumentException("Document trop long.");
        }
        if (n == 0) throw new DocumentException("Le document ne contient aucune page.");
        if (n > 300 && color > 0 && !mono) color = Math.Max(color, (int)((long)color * n / 300));
        if (IsPhoto(t.Format) && !t.Options.NeedsLayout) (w, h) = (0, 0);
        Emit(new WorkerEvent { T = "info", Pages = n, ColorPages = color, W = w, H = h, Preview = preview });
    }

    static void Preview(WorkerTask t)
    {
        using var doc = Open(t); var keep = PageRanges.Filter(t.Options.NeedsLayout ? "" : t.Options.PageRanges); int n = 0, kept = 0;
        foreach (var p in doc.Pages())
        {
            if (!keep(++n) || ++kept < t.StartPage) continue; Bitmap b;
            if (IsPhoto(t.Format) && !t.Options.NeedsLayout) { var m = Media.Find(t.Options.Media) ?? Media.All[0]; b = Images.Compose(p, m.WidthMm, m.HeightMm, 4.3, 96, t.Options.Scaling, !t.Color, true); }
            else { var k = 1100 / Math.Max(p.WidthMm, p.HeightMm); b = p.Render(Math.Max(1, (int)(p.WidthMm * k)), Math.Max(1, (int)(p.HeightMm * k))); if (!t.Color) Images.ToGray(b); }
            using (b) b.Save(t.OutputFile + ".tmp", ImageFormat.Png); File.Move(t.OutputFile + ".tmp", t.OutputFile, true); return;
        }
    }

    static bool IsPhoto(string f) => f.StartsWith("image/") && f is not (DocumentFormats.Urf or DocumentFormats.Pwg);
    static IDocument Open(WorkerTask t)
    {
        if (t.Format == TestPage.Format) return new TestPage(t.Document); var d = DocumentFormats.Open(t.Document, t.Format); if (!t.Options.NeedsLayout || t.Caps.RollWidthMm > 0) return d;
        var o = t.Options with { }; if (o.Media.Length == 0 && t.Kind == "print" && (o.PagesPerSheet > 1 || o.Booklet || o.Poster > 1)) o.Media = t.MediaName; return new LayoutDocument(d, t.Format, o, IsPhoto(t.Format), t.Title.Split(" [IMP-")[0], t.User, t.Folder);
    }

    // ---------------------------------------------------------------- impression
    static void Print(WorkerTask t)
    {
        if (t.Backend == "windows") GdiPrinter.Print(t);
        else IppPrinter.Print(t).GetAwaiter().GetResult();
    }

    /// <summary>Copies non assemblees : chaque feuille est repetee avant de passer a la suivante.</summary>
    static IEnumerable<Bitmap> Loose(IEnumerable<Bitmap> faces, int repeat, bool duplex)
    {
        var sheet = new List<Bitmap>(); var per = duplex ? 2 : 1;
        IEnumerable<Bitmap> Out() { if (duplex && sheet.Count == 1) { var b = new Bitmap(sheet[0].Width, sheet[0].Height, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(b)) g.Clear(Color.White); sheet.Add(b); } for (var c = 0; c < repeat; c++) foreach (var f in sheet) yield return c == repeat - 1 ? f : (Bitmap)f.Clone(); sheet.Clear(); }
        foreach (var f in faces) { sheet.Add(f); if (sheet.Count == per) foreach (var x in Out()) yield return x; }
        if (sheet.Count > 0) foreach (var x in Out()) yield return x;
    }

    /// <summary>Feuilles composees, dans l'ordre, avec copies repetees si l'imprimante ne sait pas le faire.</summary>
    internal static IEnumerable<Bitmap> Sheets(WorkerTask t, double paperW, double paperH, double margin, int dpi, int repeat, bool duplex)
    {
        var keep = PageRanges.Filter(t.Options.NeedsLayout && t.Caps.RollWidthMm == 0 ? "" : t.Options.PageRanges); var loose = repeat > 1 && !t.Options.Collate;
        if (loose)
        {
            foreach (var s in Loose(Sheets(t, paperW, paperH, margin, dpi, 1, duplex), repeat, duplex)) yield return s;
            yield break;
        }
        for (var c = 0; c < repeat; c++)
        {
            using var doc = Open(t);
            int n = 0, produced = 0, kept = 0;
            foreach (var p in doc.Pages())
            {
                n++;
                if (!keep(n)) continue;
                if (++kept < t.StartPage) continue;
                produced++;
                yield return Images.Compose(p, paperW, paperH, margin, dpi, t.Options.NeedsLayout && t.Options.Scaling == Scaling.Fill ? Scaling.Actual : t.Options.NeedsLayout && t.Options.ScalePercent > 0 ? Scaling.Actual : t.Options.Scaling, !t.Color, IsPhoto(t.Format) && !t.Options.NeedsLayout);
            }
            if (produced == 0) throw new DocumentException("Aucune des pages demandées n'existe dans ce document.");
            // Recto verso : la copie suivante commence sur une feuille neuve.
            if (duplex && produced % 2 == 1 && c < repeat - 1)
            {
                var blank = new Bitmap((int)Math.Round(paperW / 25.4 * dpi), (int)Math.Round(paperH / 25.4 * dpi), PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(blank)) g.Clear(Color.White);
                yield return blank;
            }
        }
    }
}

/// <summary>Page d'essai : nom de l'imprimante, reperes de marge, aplats et finesse.</summary>
public sealed class TestPage(string file) : IDocument
{
    public const string Format = "application/x-imprelia-test";
    readonly string[] _l = File.ReadAllLines(file);
    public int PageCount => 1;
    public IEnumerable<IPage> Pages() { yield return new P(_l); }
    sealed record P(string[] L) : IPage
    {
        public double WidthMm => 210; public double HeightMm => 297;
        public Bitmap Render(int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(b);
            g.Clear(Color.White); g.ScaleTransform(w / 210f, h / 297f);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using var big = new Font("Segoe UI Semibold", 13, GraphicsUnit.World);
            using var mid = new Font("Segoe UI", 4.6f, GraphicsUnit.World); using var small = new Font("Segoe UI", 3.4f, GraphicsUnit.World);
            using var pen = new Pen(Color.Black, 0.25f);
            g.DrawRectangle(pen, 8, 8, 194, 281);
            foreach (var (x, y) in new[] { (8f, 8f), (202f, 8f), (8f, 289f), (202f, 289f) }) { g.DrawLine(pen, x - 4, y, x + 4, y); g.DrawLine(pen, x, y - 4, x, y + 4); }
            g.DrawString("Page d'essai", big, Brushes.Black, 18, 22);
            for (var i = 0; i < L.Length; i++) g.DrawString(L[i], mid, Brushes.Black, 19, 44 + i * 8);
            var top = 48f + L.Length * 8;
            Color[] cs = [Color.FromArgb(0, 158, 206), Color.FromArgb(214, 0, 110), Color.FromArgb(255, 212, 0), Color.Black, Color.FromArgb(214, 40, 40), Color.FromArgb(0, 140, 80), Color.FromArgb(40, 70, 170)];
            for (var i = 0; i < cs.Length; i++) { using var br = new SolidBrush(cs[i]); g.FillRectangle(br, 19 + i * 24.5f, top, 22, 24); }
            for (var i = 0; i <= 20; i++) { var v = 255 - i * 255 / 20; using var br = new SolidBrush(Color.FromArgb(v, v, v)); g.FillRectangle(br, 19 + i * 8.05f, top + 32, 8.1f, 12); }
            g.DrawString("Le cadre doit être entier, les couleurs unies et le dégradé régulier.", small, Brushes.Black, 19, top + 48);
            for (var i = 0; i < 40; i++) g.DrawLine(pen, 19 + i * 1.5f + i * i * 0.04f, top + 60, 19 + i * 1.5f + i * i * 0.04f, top + 80);
            for (var i = 0; i < 8; i++) { using var f = new Font("Segoe UI", 1.8f + i * 0.5f, GraphicsUnit.World); g.DrawString($"Lecture {1.8 + i * 0.5:0.0} mm  abcdefghijklm 0123456789", f, Brushes.Black, 19, top + 86 + i * 6.2f); }
            return b;
        }
    }
    public void Dispose() { }
}
