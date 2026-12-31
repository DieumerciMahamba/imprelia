using Imprelia.Printing;

namespace Imprelia.Tests;

public static class RouterTests
{
    static readonly DateTime Now = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);
    static Candidate P(string id, bool color = false, bool duplex = false, PrinterStatus st = PrinterStatus.Ready, int active = 0, string[]? media = null, int prio = 3, string role = "standard", double roll = 0, bool pool = true, int today = 0) =>
        new(new PrinterConfig { Id = id, Name = id, Priority = prio, Role = role, InPool = pool, Caps = new PrinterCaps { Color = color, Duplex = duplex, Media = [.. media ?? ["iso_a4_210x297mm"]], RollWidthMm = roll } }, new PrinterLive { Status = st, ActiveJobs = active, Message = "Plus de papier" }, today, default);
    static Job J(int pages = 1, int color = 0, Action<Job>? f = null) { var j = new Job { Pages = pages, ColorPages = color, PageWidthMm = 210, PageHeightMm = 297 }; f?.Invoke(j); return j; }
    static Choice C(Job j, Settings? s, params Candidate[] p) => Router.Choose(j, p, s ?? new Settings(), Now);

    [Test("noir et blanc : évite la couleur ; couleur : l'exige")]
    public static void Color() { var a = P("noire"); var b = P("couleur", true); Check.Equal("noire", C(J(), null, b, a).Printer!.Id, "noir"); Check.Equal("couleur", C(J(2, 1), null, a, b).Printer!.Id, "couleur"); Check.Equal("noire", C(J(1, 1, j => j.Options.Color = ColorMode.Mono), null, b, a).Printer!.Id, "forcé noir"); }

    [Test("couleur occupée : attend, ne sort pas en noir")]
    public static void WaitsForColor() { var c = C(J(1, 1), null, P("noire"), P("couleur", true, active: 1)); Check.True(c.Printer is null && c.Possible, "attend"); Check.True(c.Text.Contains("occupée"), c.Text); }

    [Test("aucune couleur dans le parc : noir si autorisé, sinon refus expliqué")]
    public static void Downgrade() { var c = C(J(1, 1), null, P("noire")); Check.True(c.Printer is not null && !c.Color && c.Text.Contains("faute"), c.Text); var d = C(J(1, 1), new Settings { AllowColorDowngrade = false }, P("noire")); Check.True(d.Printer is null && !d.Possible, "refus"); }

    [Test("recto verso et format A3")]
    public static void DuplexA3() { var a = P("simple"); var b = P("rv", duplex: true); var c = P("a3", media: ["iso_a4_210x297mm", "iso_a3_297x420mm"]); Check.Equal("rv", C(J(4, 0, j => j.Options.Sides = Sides.LongEdge), null, a, b, c).Printer!.Id, "recto verso"); Check.Equal("a3", C(J(1, 0, j => { j.PageWidthMm = 420; j.PageHeightMm = 297; }), null, a, b, c).Printer!.Id, "A3 paysage"); Check.Equal("iso_a4_210x297mm", C(J(1, 0, j => { j.PageWidthMm = 297; j.PageHeightMm = 420; }), null, a).MediaName, "A3 réduit en A4"); }

    [Test("hors ligne, en panne, déjà essayée, au repos : écartées")]
    public static void Unusable()
    {
        var ok = P("bonne", prio: 1); foreach (var st in new[] { PrinterStatus.Offline, PrinterStatus.Error, PrinterStatus.Paused }) Check.Equal("bonne", C(J(), null, P("x", st: st, prio: 5), ok).Printer!.Id, st.ToString());
        Check.Equal("bonne", C(J(1, 0, j => j.Excluded.Add("x")), null, P("x", prio: 5), ok).Printer!.Id, "exclue"); var rest = P("x", prio: 5); rest.Live.CooldownUntil = Now.AddMinutes(1); Check.Equal("bonne", C(J(), null, rest, ok).Printer!.Id, "au repos"); Check.True(C(J(), null, P("x", st: PrinterStatus.Error)).Text.Contains("plus de papier"), "raison dite");
    }

    [Test("tickets sur le rouleau, documents jamais")]
    public static void Rolls() { var r = P("rouleau", roll: 80, media: [], prio: 5); var a = P("a4"); Check.Equal("rouleau", C(J(1, 0, j => { j.PageWidthMm = 72; j.PageHeightMm = 180; }), null, r, a).Printer!.Id, "ticket"); Check.Equal("a4", C(J(), null, r, a).Printer!.Id, "document"); Check.True(!C(J(), null, r).Possible, "jamais d'A4 sur rouleau"); Check.Equal("rouleau", C(J(1, 0, j => j.Target = "rouleau"), null, r, a).Printer!.Id, "demandé exprès"); }

    [Test("priorité, charge du jour, usage photo et brouillon")]
    public static void Scores() { Check.Equal("b", C(J(), null, P("a"), P("b", prio: 5)).Printer!.Id, "priorité"); Check.Equal("b", C(J(), null, P("a", today: 400), P("b")).Printer!.Id, "charge"); var ph = P("photo", true, role: "photo"); var st = P("std", true); Check.Equal("std", C(J(1, 1), null, ph, st).Printer!.Id, "document"); Check.Equal("photo", C(J(1, 1, j => { j.PageWidthMm = j.PageHeightMm = 0; }), null, ph, st).Printer!.Id, "photo"); Check.Equal("br", C(J(1, 0, j => j.Options.Quality = Quality.Draft), null, P("a"), P("br", role: "brouillon")).Printer!.Id, "brouillon"); }

    [Test("imprimante choisie : respectée, ou remplacée si autorisé")]
    public static void Chosen() { var j = J(1, 0, x => x.Target = "a"); Check.True(C(j, null, P("a", st: PrinterStatus.Offline), P("b")).Printer is null, "attend la choisie"); Check.Equal("b", C(j, new Settings { FailoverForChosenPrinter = true }, P("a", st: PrinterStatus.Offline), P("b")).Printer!.Id, "remplacée"); Check.Equal("a", C(j, null, P("a", pool: false), P("b")).Printer!.Id, "hors du choix automatique mais demandée"); }

    [Test("groupe : seulement ses imprimantes")]
    public static void Groups() { var s = new Settings { Groups = [new PrinterGroup { Id = "g", Name = "Secrétariat", Printers = ["b"] }] }; var j = J(1, 0, x => x.Target = "groupe:g"); Check.Equal("b", C(j, s, P("a", prio: 5), P("b", pool: false)).Printer!.Id, "membre"); Check.True(C(j, s, P("a"), P("b", st: PrinterStatus.Offline)).Printer is null, "n'en sort pas"); Check.True(!C(j, new Settings(), P("a")).Possible, "groupe supprimé"); }

    [Test("file équitable : chacun son tour, priorité d'abord")]
    public static void Fair()
    {
        Job Q(long id, string u, int p = 50, JobState st = JobState.Queued) => new() { Id = id, User = u, Priority = p, State = st }; var l = new List<Job> { Q(1, "Awa"), Q(2, "Awa"), Q(3, "Awa"), Q(4, "Paul"), Q(5, "Lia"), Q(6, "Paul"), Q(7, "Directeur", 90) };
        Check.Equal("7,1,4,5,2,6,3", string.Join(',', PrintServer.Order(l, Now, true).Select(j => j.Id)), "équitable"); Check.Equal("7,1,2,3,4,5,6", string.Join(',', PrintServer.Order(l, Now, false).Select(j => j.Id)), "simple"); l.Add(Q(8, "Awa", 50, JobState.Printing)); Check.Equal("7,4,5,1,6,2,3", string.Join(',', PrintServer.Order(l, Now, true).Select(j => j.Id)), "tient compte de ce qui s'imprime");
    }

    [Test("dix mille tirages au hasard : jamais un choix interdit")]
    public static void Random()
    {
        var r = new System.Random(3); string[] med = ["iso_a4_210x297mm", "iso_a3_297x420mm", "iso_a5_148x210mm"];
        for (var n = 0; n < 10000; n++)
        {
            var ps = Enumerable.Range(0, r.Next(0, 7)).Select(i => P("p" + i, r.Next(2) == 0, r.Next(2) == 0, (PrinterStatus)r.Next(7), r.Next(3) == 0 ? 1 : 0, med.Where(_ => r.Next(2) == 0).ToArray(), r.Next(1, 6), "standard", r.Next(6) == 0 ? 80 : 0, r.Next(5) > 0)).ToArray();
            var j = J(r.Next(1, 20), r.Next(3), x => { x.Options.Sides = (Sides)r.Next(4); x.Options.Color = (ColorMode)r.Next(3); x.Options.Media = r.Next(3) == 0 ? med[r.Next(3)] : ""; }); var c = C(j, null, ps);
            if (c.Printer is null) { Check.True(c.Text.Length > 0, "raison absente"); continue; } var k = ps.Single(x => x.Config.Id == c.Printer.Id); Check.True(Router.IsUsable(k.Live) && k.Live.ActiveJobs == 0 && k.Config.InPool && k.Config.Caps.RollWidthMm == 0, "imprimante interdite"); Check.True(!c.Color || k.Config.CanColor, "couleur impossible"); Check.True(c.Sides == Sides.OneSided || k.Config.CanDuplex, "recto verso impossible"); Check.True(Router.HasMedia(k.Config, c.MediaName), "papier impossible");
        }
    }
}
