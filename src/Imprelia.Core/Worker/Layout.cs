using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Imprelia.Printing;

namespace Imprelia.Worker;

/// <summary>
/// Mise en page faite par le serveur, donc identique sur toutes les imprimantes, meme celles dont le pilote ne sait rien faire :
/// plusieurs pages par feuille, livret, affiche, filigrane, numeros, echelle, orientation, ordre, miroir, economie d'encre.
/// Chaque page de ce document est une face terminee.
/// </summary>
public sealed class LayoutDocument : IDocument
{
    readonly IDocument _src; readonly JobOptions _o; readonly bool _photo; readonly string _title, _user; readonly MediaSize _paper; readonly string _cache; readonly List<IPage> _faces = [];

    public LayoutDocument(IDocument src, string format, JobOptions o, bool photo, string title, string user, string folder)
    {
        _src = src; _o = o; _photo = photo; _title = title; _user = user; _paper = Media.Find(o.Media) ?? Media.All[0]; _cache = Path.Combine(folder, "pages-" + Guid.NewGuid().ToString("N")[..8]);
        var keep = PageRanges.Filter(o.PageRanges); var pages = new List<IPage>(); var n = 0;
        // Un flux de telephone ne se lit que dans l'ordre : ses pages sont gardees sur disque pour pouvoir etre rearrangees.
        var stream = format is DocumentFormats.Urf or DocumentFormats.Pwg or "image/tiff";
        foreach (var p in src.Pages()) { n++; if (!keep(n) || o.Parity == Parity.Odd && n % 2 == 0 || o.Parity == Parity.Even && n % 2 == 1) continue; pages.Add(stream ? Save(p, n) : p); }
        if (pages.Count == 0) { Dispose(); throw new DocumentException("Aucune des pages demandées n'existe dans ce document."); }
        Build(pages); if (o.Reverse && !o.Booklet) _faces.Reverse();
    }

    Stored Save(IPage p, int n)
    {
        Directory.CreateDirectory(_cache); var k = Math.Min(300 / 25.4, 5000 / Math.Max(p.WidthMm, p.HeightMm)); int w = Math.Max(1, (int)(p.WidthMm * k)), h = Math.Max(1, (int)(p.HeightMm * k)); if (_photo) { var q = 3000 / Math.Max(p.WidthMm, p.HeightMm); (w, h) = ((int)(p.WidthMm * q), (int)(p.HeightMm * q)); }
        var f = Path.Combine(_cache, n + ".png"); using (var b = p.Render(w, h)) b.Save(f, ImageFormat.Png); return new Stored(f, p.WidthMm, p.HeightMm);
    }
    sealed record Stored(string File, double WidthMm, double HeightMm) : IPage { public Bitmap Render(int w, int h) { using var i = Image.FromFile(File); return Images.Resize(i, w, h); } }

    void Build(List<IPage> l)
    {
        bool wide(IPage p) => p.WidthMm > p.HeightMm; (double w, double h) Paper(bool land) => land ? (_paper.HeightMm, _paper.WidthMm) : (_paper.WidthMm, _paper.HeightMm); var total = l.Count;
        bool Land(bool natural) => _o.Orientation == PageOrientation.Auto ? natural : _o.Orientation == PageOrientation.Landscape;
        if (_o.Booklet)
        {
            // Livret : pages rangees pour que la pile pliee au milieu se lise dans l'ordre.
            var n = (l.Count + 3) / 4 * 4; IPage? At(int i) => i < l.Count ? l[i] : null; var (w, h) = Paper(true);
            for (var s = 0; s < n / 4; s++) { _faces.Add(Face(w, h, 2, 1, [(At(n - 1 - 2 * s), n - 2 * s), (At(2 * s), 2 * s + 1)], total, false)); _faces.Add(Face(w, h, 2, 1, [(At(2 * s + 1), 2 * s + 2), (At(n - 2 - 2 * s), n - 1 - 2 * s)], total, false)); }
            return;
        }
        if (_o.Poster > 1)
        {
            for (var i = 0; i < l.Count; i++) { var p = l[i]; var (w, h) = Paper(Land(wide(p))); for (var y = 0; y < _o.Poster; y++) for (var x = 0; x < _o.Poster; x++) _faces.Add(new Tile(this, p, w, h, _o.Poster, x, y)); }
            return;
        }
        if (_o.PagesPerSheet > 1)
        {
            var k = _o.PagesPerSheet; var tall = !wide(l[0]); var (c, r) = k switch { 2 => tall ? (2, 1) : (1, 2), 4 => (2, 2), 6 => tall ? (3, 2) : (2, 3), 9 => (3, 3), _ => (4, 4) }; var (w, h) = Paper(Land(k is 2 or 6 ? tall : !tall)); if (_o.Orientation != PageOrientation.Auto && k is 2 or 6 && w > h != c > r) (c, r) = (r, c);
            for (var i = 0; i < l.Count; i += k) _faces.Add(Face(w, h, c, r, [.. Enumerable.Range(i, Math.Min(k, l.Count - i)).Select(x => ((IPage?)l[x], x + 1))], total, _o.PageBorder));
            return;
        }
        for (var i = 0; i < l.Count; i++) { var p = l[i]; var (w, h) = Paper(Land(wide(p))); if (_o.Media.Length == 0 && !_photo && _o.Orientation == PageOrientation.Auto && _o.ScalePercent == 0) (w, h) = (p.WidthMm, p.HeightMm); _faces.Add(Face(w, h, 1, 1, [(p, i + 1)], total, false)); }
    }

    FacePage Face(double w, double h, int c, int r, List<(IPage?, int)> cells, int total, bool border) => new(this, w, h, c, r, cells, total, border);
    public int PageCount => _faces.Count;
    public IEnumerable<IPage> Pages() => _faces;
    public void Dispose() { _src.Dispose(); try { if (Directory.Exists(_cache)) Directory.Delete(_cache, true); } catch (IOException) { } }

    static Bitmap Blank(int w, int h) { var b = new Bitmap(w, h, PixelFormat.Format24bppRgb); using var g = Graphics.FromImage(b); g.Clear(Color.White); return b; }

    sealed record FacePage(LayoutDocument D, double WidthMm, double HeightMm, int Cols, int Rows, List<(IPage? page, int number)> Cells, int Total, bool Border) : IPage
    {
        public Bitmap Render(int w, int h)
        {
            var o = D._o; var b = Blank(w, h); var k = w / WidthMm; var one = Cols * Rows == 1; double m = one ? 0 : 5, gap = one || o.Booklet ? 0 : 3; var foot = o.PageNumbers || o.Stamp; if (one && foot) m = 0;
            double cw = (WidthMm - 2 * m - gap * (Cols - 1)) / Cols, ch = (HeightMm - 2 * m - gap * (Rows - 1) - (foot && !one && !o.Booklet ? 4 : 0)) / Rows;
            using (var g = Graphics.FromImage(b))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias; g.SmoothingMode = SmoothingMode.AntiAlias;
                for (var i = 0; i < Cells.Count; i++)
                {
                    if (Cells[i].page is not { } p) continue; double x0 = m + i % Cols * (cw + gap), y0 = m + i / Cols * (ch + gap), pw = p.WidthMm, ph = p.HeightMm; var margin = Math.Max(0, o.MarginMm);
                    double aw = Math.Max(10, cw - 2 * margin), ah = Math.Max(10, ch - 2 * margin), fit = Math.Min(aw / pw, ah / ph), fill = Math.Max(cw / pw, ch / ph);
                    var same = one && !D._photo && Math.Abs(pw - WidthMm) < 4 && Math.Abs(ph - HeightMm) < 4; var s = o.Scaling == Scaling.Fill ? fill : one && !D._photo && (o.Scaling == Scaling.Actual || o.ScalePercent > 0 || same && margin == 0 && o.Scaling == Scaling.Auto) ? 1 : one && margin == 0 ? Math.Min((cw - 8.6) / pw, (ch - 8.6) / ph) : fit; if (o.ScalePercent > 0) s *= o.ScalePercent / 100.0;
                    int dw = Math.Max(1, (int)Math.Round(pw * s * k)), dh = Math.Max(1, (int)Math.Round(ph * s * k)); if (one && s == 1 && same) (dw, dh) = (w, h);
                    var cell = new RectangleF((float)(x0 * k), (float)(y0 * k), (float)(cw * k), (float)(ch * k)); var px = (int)Math.Round(cell.X + (cell.Width - dw) / 2); var py = (int)Math.Round(cell.Y + (cell.Height - dh) / 2);
                    // Au-dela de la feuille, seule la partie visible compte : on borne la taille de l'image calculee.
                    var limit = Math.Max(w, h) * 4; int rw = dw, rh = dh; if (Math.Max(dw, dh) > limit) { var q = (double)limit / Math.Max(dw, dh); rw = Math.Max(1, (int)(dw * q)); rh = Math.Max(1, (int)(dh * q)); }
                    using (var img = p.Render(rw, rh)) { g.SetClip(cell); if (rw == dw && rh == dh) { g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; } else g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(img, new Rectangle(px, py, dw, dh), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel); g.ResetClip(); g.PixelOffsetMode = PixelOffsetMode.Default; }
                    if (Border) { using var pen = new Pen(Color.FromArgb(120, 120, 120), (float)Math.Max(1, 0.2 * k)); g.DrawRectangle(pen, px, py, dw - 1, dh - 1); }
                    if (o.PageNumbers) Text(g, o.Booklet ? $"{Cells[i].number}" : $"{Cells[i].number} / {Total}", k, new RectangleF(cell.X, (float)(cell.Bottom - (one || o.Booklet ? 9 : 0) * k), cell.Width, (float)(5 * k)), StringAlignment.Center);
                }
                if (o.Stamp) Text(g, $"{D._user} · {DateTime.Now:dd/MM/yyyy HH:mm} · {D._title}", k, new RectangleF((float)(8 * k), (float)((HeightMm - (o.PageNumbers && one ? 13 : 9)) * k), (float)((WidthMm - 16) * k), (float)(5 * k)), StringAlignment.Near);
                Watermark(g, o.Watermark, w, h);
            }
            return D.Finish(b);
        }
        static void Text(Graphics g, string t, double k, RectangleF r, StringAlignment a)
        {
            using var f = new Font("Segoe UI", (float)Math.Max(1, 2.9 * k), GraphicsUnit.Pixel); using var sf = new StringFormat { Alignment = a, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            var size = g.MeasureString(t, f, r.Size, sf); var x = a == StringAlignment.Center ? r.X + (r.Width - size.Width) / 2 : r.X; g.FillRectangle(Brushes.White, x, r.Y + (r.Height - size.Height) / 2, size.Width, size.Height); g.DrawString(t, f, Brushes.Black, r, sf);
        }
        static void Watermark(Graphics g, string t, int w, int h)
        {
            if (t.Trim().Length == 0) return; using var fam = new FontFamily("Segoe UI"); using var path = new GraphicsPath(); path.AddString(t.Trim(), fam, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic); var b = path.GetBounds(); if (b.Width < 1) return;
            var diag = Math.Sqrt((double)w * w + (double)h * h); var s = (float)Math.Min(diag * 0.68 / b.Width, Math.Min(w, h) * 0.28 / b.Height); using var mx = new Matrix(); mx.Translate(w / 2f, h / 2f); mx.Rotate(-(float)(Math.Atan2(h, w) * 180 / Math.PI)); mx.Scale(s, s); mx.Translate(-b.X - b.Width / 2, -b.Y - b.Height / 2); path.Transform(mx); using var br = new SolidBrush(Color.FromArgb(46, 70, 70, 70)); g.FillPath(br, path);
        }
    }

    /// <summary>Un morceau d'affiche, avec 8 mm de recouvrement et des reperes pour le collage.</summary>
    sealed record Tile(LayoutDocument D, IPage P, double WidthMm, double HeightMm, int N, int X, int Y) : IPage
    {
        public Bitmap Render(int w, int h)
        {
            const double margin = 5, lap = 8; var k = w / WidthMm; double iw = WidthMm - 2 * margin, ih = HeightMm - 2 * margin, tw = iw * N - lap * (N - 1), th = ih * N - lap * (N - 1), s = Math.Min(tw / P.WidthMm, th / P.HeightMm), pw = P.WidthMm * s, ph = P.HeightMm * s;
            // L'image entiere serait enorme : on la calcule a une taille raisonnable puis on agrandit la partie utile.
            var q = Math.Min(k, 9000 / Math.Max(pw, ph)); var b = Blank(w, h); using var img = P.Render(Math.Max(1, (int)(pw * q)), Math.Max(1, (int)(ph * q))); using var g = Graphics.FromImage(b); double ox = (tw - pw) / 2 - X * (iw - lap), oy = (th - ph) / 2 - Y * (ih - lap);
            g.SetClip(new RectangleF((float)(margin * k), (float)(margin * k), (float)(iw * k), (float)(ih * k))); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(img, new RectangleF((float)((margin + ox) * k), (float)((margin + oy) * k), (float)(pw * k), (float)(ph * k)), new RectangleF(0, 0, img.Width, img.Height), GraphicsUnit.Pixel); g.ResetClip();
            using var pen = new Pen(Color.Gray, (float)Math.Max(1, 0.2 * k)) { DashStyle = DashStyle.Dash }; if (X < N - 1) { var x = (float)((WidthMm - margin - lap) * k); g.DrawLine(pen, x, 0, x, (float)(margin * k)); g.DrawLine(pen, x, h - (float)(margin * k), x, h); } if (Y < N - 1) { var y = (float)((HeightMm - margin - lap) * k); g.DrawLine(pen, 0, y, (float)(margin * k), y); g.DrawLine(pen, w - (float)(margin * k), y, w, y); }
            return D.Finish(b);
        }
    }

    unsafe Bitmap Finish(Bitmap b)
    {
        if (_o.InkSave)
        {
            // Allege les aplats et garde le texte lisible : le noir devient gris fonce, les teintes sont eclaircies.
            var t = new byte[256]; for (var i = 0; i < 256; i++) t[i] = (byte)Math.Min(255, 255 - (255 - i) * (i < 60 ? 0.74 : 0.6)); var d = b.LockBits(new(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            for (var y = 0; y < b.Height; y++) { var p = (byte*)d.Scan0 + (long)d.Stride * y; for (var x = 0; x < b.Width * 3; x++) p[x] = t[p[x]]; } b.UnlockBits(d);
        }
        if (_o.Mirror) b.RotateFlip(RotateFlipType.RotateNoneFlipX); return b;
    }
}
