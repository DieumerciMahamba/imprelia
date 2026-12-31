using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace Imprelia.Worker;

/// <summary>Une page a imprimer : dimensions en mm, et une fonction qui la dessine a la taille voulue.</summary>
public interface IPage { double WidthMm { get; } double HeightMm { get; } Bitmap Render(int width, int height); }

public interface IDocument : IDisposable
{
    /// <summary>Nombre de pages, ou 0 s'il n'est connu qu'en lisant tout.</summary>
    int PageCount { get; }
    /// <summary>Lecture dans l'ordre. Chaque page doit etre dessinee avant de passer a la suivante.</summary>
    IEnumerable<IPage> Pages();
}

public static class DocumentFormats
{
    public const string Pdf = "application/pdf", Jpeg = "image/jpeg", Png = "image/png", Urf = "image/urf", Pwg = "image/pwg-raster", Text = "text/plain";

    /// <summary>Le format annonce par l'appareil n'est pas fiable : on regarde le contenu.</summary>
    public static string Detect(string path, string declared = "")
    {
        var head = new byte[4096];
        int n;
        using (var f = File.OpenRead(path)) n = f.ReadAtLeast(head, head.Length, false);
        var b = head.AsSpan(0, n);
        if (n == 0) return "";
        if (RasterReader.IsUrf(b)) return Urf;
        if (RasterReader.IsPwg(b)) return Pwg;
        if (b[..Math.Min(n, 1024)].IndexOf("%PDF-"u8) >= 0) return Pdf;
        if (b.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return Jpeg;
        if (b.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return Png;
        if (b.StartsWith("GIF8"u8)) return "image/gif";
        if (b.StartsWith("BM"u8)) return "image/bmp";
        if (b.StartsWith(new byte[] { 0x49, 0x49, 0x2A, 0 }) || b.StartsWith(new byte[] { 0x4D, 0x4D, 0, 0x2A })) return "image/tiff";
        if (b.StartsWith("PK"u8)) return "application/zip";
        if (b.StartsWith("%!PS"u8)) return "application/postscript";
        var utf16 = b.StartsWith(new byte[] { 0xFF, 0xFE }) || b.StartsWith(new byte[] { 0xFE, 0xFF });
        if (!utf16) foreach (var c in b) if (c < 32 && c is not (9 or 10 or 13 or 12 or 27)) return "application/octet-stream";
        return Text;
    }

    public static bool CanPrint(string f) => f is Pdf or Jpeg or Png or Urf or Pwg or Text or "image/gif" or "image/bmp" or "image/tiff";

    public static string WhyNot(string f) => f switch
    {
        "" => "Le document est vide.",
        "application/zip" => "Les fichiers Word, Excel ou PowerPoint doivent d'abord être enregistrés en PDF.",
        "application/postscript" => "Le format PostScript n'est pas accepté. Envoyez un PDF.",
        _ => "Ce type de fichier n'est pas accepté. Envoyez un PDF, une image ou un texte."
    };

    public static IDocument Open(string path, string format) => format switch
    {
        Pdf => new PdfDocument(path),
        Urf or Pwg => new RasterDocument(path),
        Text => new TextDocument(path),
        _ when format.StartsWith("image/") => new ImageDocument(path),
        _ => throw new DocumentException(WhyNot(format))
    };
}

sealed class PdfDocument(string path) : IDocument
{
    readonly PdfReader _r = new(path);
    public int PageCount => _r.PageCount;
    public IEnumerable<IPage> Pages()
    {
        for (var i = 0; i < _r.PageCount; i++) { var (w, h) = _r.PageSize(i); yield return new P(_r, i, w, h); }
    }
    sealed record P(PdfReader R, int I, double WidthMm, double HeightMm) : IPage { public Bitmap Render(int w, int h) => R.Render(I, w, h); }
    public void Dispose() => _r.Dispose();
}

sealed class RasterDocument(string path) : IDocument
{
    readonly RasterReader _r = new(path);
    public int PageCount => 0;
    public IEnumerable<IPage> Pages()
    {
        while (_r.NextHeader() is { } h) yield return new P(_r, h);
    }
    sealed record P(RasterReader R, RasterHeader H) : IPage
    {
        public double WidthMm => H.Width * 25.4 / H.DpiX;
        public double HeightMm => H.Height * 25.4 / H.DpiY;
        public Bitmap Render(int w, int h)
        {
            var src = R.ReadPage(Math.Max(1, Math.Min(H.Width / Math.Max(1, w), H.Height / Math.Max(1, h))));
            if (src.Width == w && src.Height == h) return src;
            using (src) return Images.Resize(src, w, h);
        }
    }
    public void Dispose() => _r.Dispose();
}

sealed class ImageDocument : IDocument
{
    readonly Image _img; readonly FrameDimension _dim;
    public int PageCount { get; }
    public ImageDocument(string path)
    {
        try { _img = Image.FromFile(path); }
        catch (Exception e) when (e is OutOfMemoryException or ArgumentException) { throw new DocumentException("Image illisible ou endommagée."); }
        if ((long)_img.Width * _img.Height > 400_000_000) { _img.Dispose(); throw new DocumentException("Image trop grande."); }
        _dim = new FrameDimension(_img.FrameDimensionsList[0]);
        PageCount = _img.RawFormat.Equals(ImageFormat.Tiff) ? _img.GetFrameCount(_dim) : 1;
    }
    public IEnumerable<IPage> Pages()
    {
        for (var i = 0; i < PageCount; i++)
        {
            if (PageCount > 1) _img.SelectActiveFrame(_dim, i);
            Images.ApplyExif(_img);
            // Une photo n'a pas de "taille papier" : on la declare sans format, elle remplira la feuille.
            yield return new P(_img, _img.Width / 1000.0, _img.Height / 1000.0);
        }
    }
    sealed record P(Image I, double WidthMm, double HeightMm) : IPage { public Bitmap Render(int w, int h) => Images.Resize(I, w, h); }
    public void Dispose() => _img.Dispose();
}

/// <summary>Texte brut mis en page en A4, police a chasse fixe.</summary>
sealed class TextDocument : IDocument
{
    const double W = 210, H = 297, Margin = 15;
    const int Columns = 90, Lines = 66;
    readonly List<string[]> _pages = [];
    public int PageCount => _pages.Count;
    public TextDocument(string path)
    {
        if (new FileInfo(path).Length > 20_000_000) throw new DocumentException("Fichier texte trop long.");
        var bytes = File.ReadAllBytes(path);
        string text;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        else try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); } catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        var page = new List<string>();
        void Flush() { _pages.Add([.. page]); page.Clear(); }
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var parts = raw.Split('\f');
            for (var k = 0; k < parts.Length; k++)
            {
                if (k > 0) Flush();
                var l = Expand(parts[k]);
                do
                {
                    var cut = l.Length <= Columns ? l.Length : l.LastIndexOf(' ', Columns - 1, Columns - 20) is var sp and > 0 ? sp + 1 : Columns;
                    page.Add(l[..cut].TrimEnd()); l = l[cut..];
                    if (page.Count == Lines) Flush();
                } while (l.Length > 0);
            }
        }
        while (page.Count > 0 && page[^1].Length == 0) page.RemoveAt(page.Count - 1);
        if (page.Count > 0 || _pages.Count == 0) Flush();
    }
    static string Expand(string s)
    {
        if (!s.Contains('\t')) return s;
        var b = new StringBuilder();
        foreach (var c in s) if (c == '\t') b.Append(' ', 4 - b.Length % 4); else b.Append(c);
        return b.ToString();
    }
    public IEnumerable<IPage> Pages() => _pages.Select(p => (IPage)new P(p));
    sealed record P(string[] L) : IPage
    {
        public double WidthMm => W; public double HeightMm => H;
        public Bitmap Render(int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(b);
            g.Clear(Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            var k = w / W;
            var lh = (H - 2 * Margin) / Lines * k;
            using var f = new Font("Consolas", (float)(lh * 0.80), GraphicsUnit.Pixel);
            for (var i = 0; i < L.Length; i++) g.DrawString(L[i], f, Brushes.Black, (float)(Margin * k), (float)(Margin * k + i * lh), StringFormat.GenericTypographic);
            return b;
        }
    }
    public void Dispose() { }
}

public static unsafe class Images
{
    public static Bitmap Resize(Image src, int w, int h)
    {
        var b = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(b);
        g.Clear(Color.White);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var a = new ImageAttributes(); a.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, a);
        return b;
    }

    public static Bitmap Crop(Bitmap src, int w, int h)
    {
        var o = new Bitmap(w, h, PixelFormat.Format24bppRgb); var a = src.LockBits(new(0, 0, src.Width, src.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var b = o.LockBits(new(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        for (var y = 0; y < h; y++)
        {
            byte* s = (byte*)a.Scan0 + (long)a.Stride * Math.Min(y, src.Height - 1), t = (byte*)b.Scan0 + (long)b.Stride * y; var n = Math.Min(w, src.Width) * 3; Buffer.MemoryCopy(s, t, n, n);
            for (var x = n; x < w * 3; x++) t[x] = s[n - 3 + x % 3];
        }
        src.UnlockBits(a); o.UnlockBits(b); return o;
    }

    public static void ApplyExif(Image img)
    {
        if (!img.PropertyIdList.Contains(0x0112)) return;
        var v = img.GetPropertyItem(0x0112)?.Value is { Length: > 0 } x ? x[0] : 1;
        var r = v switch { 2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.RotateNoneFlipY, 5 => RotateFlipType.Rotate90FlipX, 6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX, 8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone };
        if (r != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(r);
        img.RemovePropertyItem(0x0112);
    }

    /// <summary>Une page est "en couleur" si plus de 0,05 % de ses points s'ecartent nettement du gris.</summary>
    public static bool HasColor(Bitmap b)
    {
        var d = b.LockBits(new(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        long n = 0;
        for (var y = 0; y < b.Height; y++)
        {
            var p = (byte*)d.Scan0 + (long)d.Stride * y;
            for (var x = 0; x < b.Width; x++, p += 3)
            {
                int max = Math.Max(p[0], Math.Max(p[1], p[2])), min = Math.Min(p[0], Math.Min(p[1], p[2]));
                if (max - min > 24) n++;
            }
        }
        b.UnlockBits(d);
        return n > (long)b.Width * b.Height / 2000;
    }

    public static void ToGray(Bitmap b)
    {
        var d = b.LockBits(new(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        for (var y = 0; y < b.Height; y++)
        {
            var p = (byte*)d.Scan0 + (long)d.Stride * y;
            for (var x = 0; x < b.Width; x++, p += 3) p[0] = p[1] = p[2] = (byte)((p[2] * 77 + p[1] * 150 + p[0] * 29 + 128) >> 8);
        }
        b.UnlockBits(d);
    }

    /// <summary>
    /// Place la page sur la feuille. Auto : taille reelle si le document a deja le bon format, sinon ajuste
    /// a la zone imprimable. La page est tournee si cela remplit mieux la feuille.
    /// </summary>
    public static Bitmap Compose(IPage page, double paperW, double paperH, double marginMm, int dpi, Scaling scaling, bool mono, bool isPhoto)
    {
        int W = (int)Math.Round(paperW / 25.4 * dpi), H = (int)Math.Round(paperH / 25.4 * dpi);
        double pw = page.WidthMm, ph = page.HeightMm;
        var rotate = (pw > ph) != (paperW > paperH) && Math.Abs(pw - ph) > 1e-6;
        double rw = rotate ? ph : pw, rh = rotate ? pw : ph;
        double w, h;
        var sameSize = !isPhoto && Math.Abs(rw - paperW) < 4 && Math.Abs(rh - paperH) < 4;
        if (!isPhoto && (scaling == Scaling.Actual || scaling == Scaling.Auto && sameSize)) { w = rw; h = rh; }
        else
        {
            double aw = paperW - 2 * marginMm, ah = paperH - 2 * marginMm, k = Math.Min(aw / rw, ah / rh);
            w = rw * k; h = rh * k;
        }
        int dw = Math.Max(1, (int)Math.Round(w / 25.4 * dpi)), dh = Math.Max(1, (int)Math.Round(h / 25.4 * dpi));
        var img = rotate ? page.Render(dh, dw) : page.Render(dw, dh);
        if (rotate) img.RotateFlip(RotateFlipType.Rotate270FlipNone);
        if (img.PixelFormat != PixelFormat.Format24bppRgb) { var c = Resize(img, img.Width, img.Height); img.Dispose(); img = c; }
        if (mono) ToGray(img);
        if (img.Width == W && img.Height == H) return img;
        var sheet = new Bitmap(W, H, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(img, new Rectangle((W - img.Width) / 2, (H - img.Height) / 2, img.Width, img.Height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
        }
        img.Dispose();
        return sheet;
    }
}
