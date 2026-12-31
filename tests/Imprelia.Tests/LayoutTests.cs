using System.Drawing;
using System.Drawing.Imaging;
using Imprelia.Worker;

namespace Imprelia.Tests;

public static class LayoutTests
{
    /// <summary>Document dont chaque page est d'un gris different : on sait ainsi quelle page est ou.</summary>
    sealed class Fake(int n, double w = 210, double h = 297) : IDocument
    {
        sealed record P(int I, double WidthMm, double HeightMm) : IPage { public Bitmap Render(int w, int h) { var b = new Bitmap(w, h, PixelFormat.Format24bppRgb); using var g = Graphics.FromImage(b); g.Clear(Color.FromArgb(I * 10, I * 10, I * 10)); return b; } }
        public int PageCount => n; public IEnumerable<IPage> Pages() => Enumerable.Range(1, n).Select(i => (IPage)new P(i, w, h)); public void Dispose() { }
    }
    static LayoutDocument L(int n, JobOptions o, double w = 210, double h = 297) { o.Clean(); return new LayoutDocument(new Fake(n, w, h), DocumentFormats.Pdf, o, false, "Devoir", "Awa", Runner.Temp("page")); }
    static int At(IPage p, double x, double y) { using var b = p.Render((int)(p.WidthMm * 2), (int)(p.HeightMm * 2)); return b.GetPixel((int)(b.Width * x), (int)(b.Height * y)).R / 10; }
    static bool Close(double a, double b) => Math.Abs(a - b) < 0.5;

    [Test("plusieurs pages par feuille, dans l'ordre")]
    public static void Grid()
    {
        using var a = L(5, new() { PagesPerSheet = 2 }); var f = a.Pages().ToList(); Check.Equal(3, f.Count, "faces"); Check.True(Close(f[0].WidthMm, 297), "face couchée"); Check.Equal("1,2,5", $"{At(f[0], .25, .5)},{At(f[0], .75, .5)},{At(f[2], .25, .5)}", "ordre"); Check.Equal(25, At(f[2], .75, .5), "case vide blanche");
        using var b = L(4, new() { PagesPerSheet = 4 }); Check.Equal("1,2,3,4", string.Join(',', new[] { (.25, .25), (.75, .25), (.25, .75), (.75, .75) }.Select(p => At(b.Pages().Single(), p.Item1, p.Item2))), "quatre"); using var c = L(16, new() { PagesPerSheet = 16 }); Check.Equal(16, At(c.Pages().Single(), .87, .87), "seize"); using var d = L(6, new() { PagesPerSheet = 6 }, 297, 210); var s = d.Pages().Single(); Check.True(s.WidthMm < s.HeightMm, "six couchées sur une feuille droite"); Check.Equal(2, At(s, .75, .17), "sens de lecture");
    }

    [Test("livret : la pile pliée se lit dans l'ordre")]
    public static void Booklet()
    {
        using var a = L(8, new() { Booklet = true }); Check.Equal("8-1 2-7 6-3 4-5", string.Join(' ', a.Pages().Select(p => $"{At(p, .25, .5)}-{At(p, .75, .5)}")), "8 pages"); using var b = L(5, new() { Booklet = true }); Check.Equal("25-1 2-25 25-3 4-5", string.Join(' ', b.Pages().Select(p => $"{At(p, .25, .5)}-{At(p, .75, .5)}")), "5 pages, blanches à la fin");
        var o = new JobOptions { Booklet = true, PagesPerSheet = 4 }; o.Clean(); Check.True(o is { Sides: Sides.ShortEdge, PagesPerSheet: 1 }, "bord court forcé");
    }

    [Test("ordre, parité, pages choisies, affiche, orientation, échelle")]
    public static void Rest()
    {
        string Seq(int n, JobOptions o) { using var d = L(n, o); return string.Join(',', d.Pages().Select(p => At(p, .5, .5))); }
        Check.Equal("3,2,1", Seq(3, new() { Reverse = true }), "inversé"); Check.Equal("1,3,5", Seq(5, new() { Parity = Parity.Odd }), "impaires"); Check.Equal("2,4", Seq(5, new() { Parity = Parity.Even }), "paires"); Check.Equal("5,3", Seq(6, new() { PageRanges = "2-5", Parity = Parity.Odd, Reverse = true }), "combinés");
        using var p = L(1, new() { Poster = 3 }); Check.Equal(9, p.PageCount, "affiche 3 x 3"); Check.Equal(1, At(p.Pages().ElementAt(4), .5, .5), "centre"); using var l = L(1, new() { Orientation = PageOrientation.Landscape }); var f = l.Pages().Single(); Check.True(f.WidthMm > f.HeightMm, "couchée"); Check.Equal(25, At(f, .05, .5), "côtés blancs"); Check.Equal(1, At(f, .5, .5), "contenu");
        using var s = L(1, new() { ScalePercent = 50 }); Check.Equal("25,1", $"{At(s.Pages().Single(), .2, .5)},{At(s.Pages().Single(), .3, .5)}", "moitié"); using var m = L(1, new() { MarginMm = 30 }); Check.Equal("25,1", $"{At(m.Pages().Single(), .1, .5)},{At(m.Pages().Single(), .2, .5)}", "marge");
        try { L(2, new() { PageRanges = "9" }); Check.True(false, "accepté"); } catch (DocumentException) { }
    }

    [Test("filigrane, numéros, bandeau, économie d'encre, miroir")]
    public static void Extras()
    {
        var src = Samples.Pdf(Runner.Temp("page"), 2); Bitmap R(JobOptions o) { o.Clean(); using var d = new LayoutDocument(DocumentFormats.Open(src, DocumentFormats.Pdf), DocumentFormats.Pdf, o, false, "Devoir", "Awa", Runner.Temp("page")); return d.Pages().First().Render(630, 891); }
        double Ink(Bitmap b, double y0, double y1) { long s = 0; int n = 0; for (var y = (int)(y0 * b.Height); y < (int)(y1 * b.Height); y += 2) for (var x = 0; x < b.Width; x += 2) { s += 255 - b.GetPixel(x, y).R; n++; } return (double)s / n; }
        using var plain = R(new() { Reverse = false, PageBorder = true, MarginMm = 1 }); using var w = R(new() { Watermark = "COPIE" }); using var num = R(new() { PageNumbers = true }); using var st = R(new() { Stamp = true }); using var eco = R(new() { InkSave = true }); using var mir = R(new() { Mirror = true });
        Check.True(Ink(w, .4, .6) > Ink(plain, .4, .6) + 3, "filigrane visible"); Check.True(Ink(num, .965, .985) > 0.1 && Ink(plain, .965, .985) < 0.05, "numéro"); Check.True(Ink(st, .965, .985) > 0.5, "bandeau"); Check.True(Ink(eco, .8, .95) < Ink(plain, .8, .95) * 0.85 && Ink(eco, .8, .95) > 1, "encre allégée"); int x0 = 630 * 160 / 595, y0 = 891 * (842 - 80) / 842; Check.True(mir.GetPixel(630 - x0, y0).R < 60 && mir.GetPixel(x0 / 4, y0).R > 200, "miroir");
    }

    [Test("parcours réel : livret et 2 pages par feuille jusqu'à l'imprimante, pages comptées")]
    public static async Task Through()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P", true, true) { Formats = ["image/pwg-raster"] }); var f = Samples.Pdf(l.Folder, 5);
        async Task<Job> Go(JobOptions o) { var j = l.S.Create("Cours.docx", "Awa", "web", "", "", o, null); await using (var s = File.OpenRead(f)) await l.S.Receive(j.Id, s, default); await l.Wait(j.Id, JobState.Completed); return l.J(j.Id); }
        var a = await Go(new() { PagesPerSheet = 2 }); Check.Equal(3, a.Impressions, "faces comptées"); Check.Equal("word", a.Kind, "type"); Check.Equal(3, l.Sims[0].Jobs[0].Pages, "faces sorties"); var b = await Go(new() { Booklet = true }); Check.Equal(4, l.Sims[0].Jobs[1].Pages, "livret"); Check.Equal("two-sided-short-edge", l.Sims[0].Jobs[1].Sides, "bord court"); await Go(new() { Copies = 2, Collate = false }); Check.Equal(10, l.Sims[0].Jobs[2].Pages, "copies non assemblées");
    }

    [Test("préparer un document avec son aperçu, changer d'avis, puis lancer")]
    public static async Task Draft()
    {
        await using var l = await Lab.Start(s => s.MonthlyQuota = 3, new SimPrinter("P")); var j = l.S.Create("Devoir.pdf", "Awa", "web", "", "", new(), null, hold: HoldReason.Draft); await using (var s = File.OpenRead(Samples.Pdf(l.Folder, 4, 1))) await l.S.Receive(j.Id, s, default); await l.Wait(j.Id, JobState.Held); Check.Equal(4, l.J(j.Id).Pages, "pages");
        var one = await l.S.PreviewPage(j.Id, 4, default); Check.True(one is { Length: > 1000 }, "aperçu page 4"); Check.True(await l.S.PreviewPage(j.Id, 5, default) is null, "page 5 n'existe pas"); l.S.Act(j.Id, new JobAction { Action = "options", Options = new() { PagesPerSheet = 2 } }); await Check.Until(() => l.J(j.Id) is { State: JobState.Held, Pages: 2 }, "recompté"); var two = await l.S.PreviewPage(j.Id, 1, default); using (var i = Image.FromStream(new MemoryStream(two!))) Check.True(i.Width > i.Height, "aperçu mis en page"); await Task.Delay(500); Check.Equal(0, l.Sims[0].Jobs.Count, "rien n'est parti");
        l.S.Act(j.Id, new JobAction { Action = "start" }); await l.Wait(j.Id, JobState.Completed); var k = l.S.Create("b", "Awa", "web", "", "", new(), null, hold: HoldReason.Draft); await using (var s = File.OpenRead(Samples.Pdf(l.Folder, 2))) await l.S.Receive(k.Id, s, default); await l.Wait(k.Id, JobState.Held); l.S.Act(k.Id, new JobAction { Action = "start" }); await Task.Delay(300); Check.Equal(HoldReason.Quota, l.J(k.Id).Hold, "le quota s'applique au lancement"); l.S.Act(k.Id, new JobAction { Action = "cancel" });
    }

    [Test("adresse fixe : réglage complet, ou retour en arrière")]
    public static async Task Address()
    {
        FixedAddress.Plan P(string a, string m = "255.255.255.0", string g = "192.168.1.1", params string[] d) => new(7, false, a, m, g, d.Length == 0 ? ["192.168.1.1"] : d); foreach (var bad in new[] { P("192.168.1"), P("192.168.1.5", "255.0.255.0"), P("192.168.2.5"), P("192.168.1.1"), P("192.168.1.255"), P("192.168.1.0"), P("192.168.1.5", g: ""), P("192.168.1.5", d: "zzz") }) Check.True(FixedAddress.Problem(bad) is not null, "accepté : " + bad.Address); Check.True(FixedAddress.Problem(P("192.168.1.50")) is null, "bon");
        Check.Equal("192.168.1.1,1.1.1.1,8.8.8.8", string.Join(',', FixedAddress.DnsFor(["192.168.1.1"], "192.168.1.1")), "DNS complétés"); Check.Equal("10.0.0.1,1.1.1.1,8.8.8.8", string.Join(',', FixedAddress.DnsFor([], "10.0.0.1")), "DNS manquants");
        var log = new List<string>(); string? Run(string[] c) { log.Add(string.Join(' ', c)); return null; } var auto = new FixedAddress.Plan(7, true); Check.True(await FixedAddress.Apply(P("192.168.1.50"), Run, () => Task.FromResult(true), () => auto, 1) is null, "réussi"); Check.True(log[0].Contains("gateway=192.168.1.1") && log[1].Contains("dnsservers"), "passerelle et DNS ensemble");
        log.Clear(); var n = 0; var err = await FixedAddress.Apply(P("192.168.1.50"), Run, () => Task.FromResult(n++ == 0), () => auto, 1); Check.True(err!.Contains("remis") && log[^2].Contains("source=dhcp"), "remis en automatique : " + err); log.Clear(); n = 0; err = await FixedAddress.Apply(auto, Run, () => Task.FromResult(n++ == 0), () => P("192.168.1.9"), 1); Check.True(log.Any(x => x.Contains("address=192.168.1.9")), "ancienne adresse fixe remise");
    }
}
