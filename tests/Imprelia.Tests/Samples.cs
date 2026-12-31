using System.Drawing;
using System.Text;
using Imprelia.Worker;

namespace Imprelia.Tests;

public static class Samples
{
    /// <summary>PDF vectoriel ecrit a la main : pages A4 (ou autre), texte noir, et un aplat rouge sur les pages en couleur.</summary>
    public static string Pdf(string folder, int pages, int colorPages = 0, double w = 595.28, double h = 841.89, string name = "doc.pdf")
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new StringBuilder("%PDF-1.4\n"); var pos = new List<int>();
        void Obj(string s) { pos.Add(sb.Length); sb.Append($"{pos.Count} 0 obj\n{s}\nendobj\n"); }
        Obj("<</Type/Catalog/Pages 2 0 R>>");
        Obj($"<</Type/Pages/Count {pages}/Kids[{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"))}]>>");
        Obj("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>");
        for (var i = 0; i < pages; i++)
        {
            Obj($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {w.ToString(ci)} {h.ToString(ci)}]/Resources<</Font<</F 3 0 R>>>>/Contents {5 + i * 2} 0 R>>");
            var c = $"BT /F 40 Tf 60 {(h - 100).ToString(ci)} Td (Page {i + 1}) Tj ET 0 g 60 60 200 40 re f" + (i < colorPages ? " 1 0 0 rg 60 200 300 200 re f" : "");
            Obj($"<</Length {c.Length}>>stream\n{c}\nendstream");
        }
        var x = sb.Length;
        sb.Append($"xref\n0 {pos.Count + 1}\n0000000000 65535 f \n"); foreach (var p in pos) sb.Append($"{p:D10} 00000 n \n");
        sb.Append($"trailer<</Size {pos.Count + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF\n");
        var f = Path.Combine(folder, name); File.WriteAllText(f, sb.ToString(), Encoding.Latin1); return f;
    }

    public static Bitmap Page(int w, int h, bool color)
    {
        var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(b);
        g.Clear(Color.White); g.FillRectangle(Brushes.Black, w / 10, h / 10, w / 3, h / 20);
        using var f = new Font("Arial", h / 12f, GraphicsUnit.Pixel); g.DrawString("Imprelia", f, color ? Brushes.Blue : Brushes.Black, w / 10f, h / 3f);
        if (color) for (var i = 0; i < w / 2; i++) { using var p = new Pen(Color.FromArgb(i * 255 / (w / 2), 80, 200)); g.DrawLine(p, i, h / 2, i, h / 2 + h / 8); }
        return b;
    }

    public static string Raster(string folder, bool urf, int pages, bool color, int dpi = 100)
    {
        var f = Path.Combine(folder, urf ? "doc.urf" : "doc.pwg");
        using var s = File.Create(f); using var w = new RasterWriter(s, urf, pages);
        for (var i = 0; i < pages; i++) using (var b = Page((int)(210 / 25.4 * dpi), (int)(297 / 25.4 * dpi), color)) w.Page(b, dpi, color, false, false, "iso_a4_210x297mm", 210, 297, pages, 4);
        return f;
    }

    public static bool SameImage(Bitmap a, Bitmap b, int tolerance = 0)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (var y = 0; y < a.Height; y += 3) for (var x = 0; x < a.Width; x += 3)
        {
            Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
            if (Math.Abs(p.R - q.R) > tolerance || Math.Abs(p.G - q.G) > tolerance || Math.Abs(p.B - q.B) > tolerance) return false;
        }
        return true;
    }
}
