using System.Drawing;
using Imprelia.Ipp;
using Imprelia.Printing;
using Imprelia.Worker;

namespace Imprelia.Tests;

public static class DocumentTests
{
    [Test("un PDF est lu, mesuré et dessiné")]
    public static void PdfReads()
    {
        var d = Runner.Temp("pdf"); var f = Samples.Pdf(d, 3, 1);
        using var r = new PdfReader(f);
        Check.Equal(3, r.PageCount, "pages");
        var (w, h) = r.PageSize(0);
        Check.True(Math.Abs(w - 210) < 0.6 && Math.Abs(h - 297) < 0.6, $"taille {w:0.0}x{h:0.0}");
        using var b = r.Render(0, 2480, 3508); using var c = r.Render(1, 620, 877);
        Check.Equal(2480, b.Width, "largeur"); Check.True(Images.HasColor(b), "la page 1 a de la couleur"); Check.True(!Images.HasColor(c), "la page 2 est noire");
        // Rectangle noir en bas a gauche (60..260, 60..100 points).
        Check.True(b.GetPixel(2480 * 150 / 595, 3508 - 3508 * 80 / 842).R < 20, "aplat noir à sa place");
        Check.True(b.GetPixel(2400, 100).R > 250, "fond blanc");
    }

    [Test("un PDF abîmé donne une erreur claire")]
    public static void BadPdf()
    {
        var f = Path.Combine(Runner.Temp("pdf"), "x.pdf"); File.WriteAllText(f, "%PDF-1.4\nn'importe quoi");
        try { using var _ = new PdfReader(f); } catch (DocumentException) { return; }
        Check.True(false, "aucune erreur");
    }

    static void RoundTrip(bool urf, bool color)
    {
        var d = Runner.Temp("raster"); var f = Samples.Raster(d, urf, 2, color);
        Check.Equal(urf ? DocumentFormats.Urf : DocumentFormats.Pwg, DocumentFormats.Detect(f), "format reconnu");
        using var r = new RasterReader(f); using var want = Samples.Page((int)(210 / 25.4 * 100), (int)(297 / 25.4 * 100), color);
        var n = 0;
        while (r.NextHeader() is { } h) { n++; Check.Equal(want.Width, h.Width, "largeur"); using var b = r.ReadPage(); Check.True(Samples.SameImage(want, b, color ? 0 : 2), $"page {n} identique"); }
        Check.Equal(2, n, "pages");
    }
    [Test("URF couleur : aller-retour exact")] public static void Urf() => RoundTrip(true, true);
    [Test("PWG couleur : aller-retour exact")] public static void Pwg() => RoundTrip(false, true);
    [Test("PWG gris : aller-retour exact")] public static void PwgGray() => RoundTrip(false, false);

    [Test("un document tronqué est refusé")]
    public static void Truncated()
    {
        var f = Samples.Raster(Runner.Temp("raster"), true, 1, true); var b = File.ReadAllBytes(f); File.WriteAllBytes(f, b[..(b.Length / 2)]);
        using var r = new RasterReader(f); r.NextHeader();
        try { r.ReadPage().Dispose(); } catch (DocumentException) { return; }
        Check.True(false, "accepté");
    }

    [Test("le PDF d'images produit est relisible")]
    public static void ImagePdf()
    {
        var f = Path.Combine(Runner.Temp("ipdf"), "o.pdf");
        using (var s = File.Create(f)) using (var w = new ImagePdfWriter(s)) for (var i = 0; i < 2; i++) using (var b = Samples.Page(826, 1169, true)) w.Page(b, 210, 297);
        using var r = new PdfReader(f); Check.Equal(2, r.PageCount, "pages"); using var o = r.Render(1, 826, 1169); Check.True(Images.HasColor(o), "couleur conservée");
    }

    [Test("un texte long est mis en pages")]
    public static void TextPages()
    {
        var f = Path.Combine(Runner.Temp("txt"), "a.txt"); File.WriteAllLines(f, Enumerable.Range(1, 140).Select(i => $"Ligne {i} é"));
        Check.Equal(DocumentFormats.Text, DocumentFormats.Detect(f), "format");
        using var d = DocumentFormats.Open(f, DocumentFormats.Text); Check.Equal(3, d.PageCount, "pages");
    }

    sealed record Blank(double WidthMm, double HeightMm) : IPage { public Bitmap Render(int w, int h) { Last = (w, h); var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb); return b; } public (int, int) Last; }

    [Test("mise en place sur la feuille : taille réelle, ajustée, tournée")]
    public static void Compose()
    {
        using (var s = Images.Compose(new Blank(210, 297), 210, 297, 5, 100, Scaling.Auto, true, false)) Check.True(s.GetPixel(2, 2).R == 0, "A4 sur A4 : pleine page");
        using (var s = Images.Compose(new Blank(215.9, 355.6), 210, 297, 5, 100, Scaling.Auto, true, false)) { Check.Equal(827, s.Width, "feuille"); Check.True(s.GetPixel(3, 600).R == 255, "Légal sur A4 : réduit"); }
        using (var s = Images.Compose(new Blank(297, 210), 210, 297, 5, 100, Scaling.Auto, true, false)) Check.True(s.GetPixel(400, 3).R == 0 && s.GetPixel(400, 1160).R == 0, "paysage tourné et pleine page");
        using (var s = Images.Compose(new Blank(4, 3), 210, 297, 5, 100, Scaling.Auto, true, true)) Check.True(s.GetPixel(400, 580).R == 0 && s.GetPixel(400, 5).R == 255, "photo ajustée avec marge");
    }

    [Test("plages de pages")]
    public static void Ranges()
    {
        Check.Equal(5, PageRanges.Count("1-3,7,9-", 9), "1-3,7,9-"); Check.True(!PageRanges.IsValid("3-1"), "3-1 refusé"); Check.True(!PageRanges.IsValid("abc"), "abc refusé"); Check.Equal(4, PageRanges.Count("", 4), "tout");
    }

    [Test("messages IPP : écriture puis relecture")]
    public static void IppCodec()
    {
        var m = new IppMessage { Code = 0x000B, RequestId = 42 };
        m.Group(Tag.Operation).Add("attributes-charset", Tag.Charset, "utf-8").Strings("requested-attributes", Tag.Keyword, ["all", "media-col-database"]);
        m.Group(Tag.Printer).Add("printer-info", Tag.Text, "Étage 2").Add("copies-supported", Tag.Range, new IppRange(1, 99)).Add("printer-resolution-default", Tag.Resolution, new IppRes(300, 300))
            .Add("media-col-default", Tag.BeginCollection, new IppCol().Add("media-size", Tag.BeginCollection, new IppCol().Add("x-dimension", Tag.Integer, 21000).Add("y-dimension", Tag.Integer, 29700)).Add("media-type", Tag.Keyword, "stationery"));
        var r = IppMessage.Decode(m.Encode());
        Check.Equal(42, r.RequestId, "identifiant"); Check.Equal("Étage 2", r.Attr("printer-info")!.Str, "accents"); Check.Equal(2, r.Attr("requested-attributes")!.Values.Count, "liste");
        Check.Equal(29700, ((IppCol)((IppCol)r.Attr("media-col-default")!.Values[0])["media-size"]!.Values[0])["y-dimension"]!.Int!.Value, "collection imbriquée");
        Check.True(r.Encode().SequenceEqual(m.Encode()), "octets identiques");
    }

    [Test("IPP malformé : refusé sans planter")]
    public static void IppFuzz()
    {
        var m = new IppMessage(); m.Group(Tag.Operation).Add("a", Tag.Keyword, "b").Add("c", Tag.BeginCollection, new IppCol().Add("d", Tag.Integer, 1)); var good = m.Encode(); var rnd = new Random(7);
        for (var i = 0; i < 3000; i++)
        {
            var b = (byte[])good.Clone(); for (var k = 0; k < 3; k++) b[rnd.Next(8, b.Length)] = (byte)rnd.Next(256);
            try { IppMessage.Decode(b); } catch (IppFormatException) { }
        }
    }
}
