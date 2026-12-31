using System.Diagnostics;
using Imprelia.Storage;
namespace Imprelia.Tests;
public static class SimProgram
{
    public static async Task<int> Run(string[] a)
    {
        if (a is ["demo", ..]) return await Demo(a.Length > 1 ? int.Parse(a[1]) : 600);
        if (a is ["bench"])
        {
            Console.WriteLine($"processeurs {Environment.ProcessorCount}");
            foreach (var dir in new[] { Runner.Temp("bench"), Path.Combine(AppContext.BaseDirectory, "bench") })
            {
                Directory.CreateDirectory(dir); using var s = new Store(dir); var w = Stopwatch.StartNew(); var j = new Job { Uuid = Guid.NewGuid().ToString("N") };
                for (var i = 0; i < 100; i++) s.InsertJob(j); var t1 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 100; i++) s.SaveJob(j); var t2 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 100; i++) s.Log("info", "x", "y"); var t3 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 20; i++) await s.Durable(); var t4 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 20; i++) { s.Stats(); s.PagesByPrinter(); } var t5 = w.ElapsedMilliseconds; w.Restart();
                for (var i = 0; i < 20; i++) { using var f = File.Create(Path.Combine(dir, "f" + i)); f.Write(new byte[2000]); f.Flush(true); } Console.WriteLine($"{dir}\n  100 créations {t1} ms, 100 maj {t2} ms, 100 journal {t3} ms, 20 durables {t4} ms, 20 stats {t5} ms, 20 fichiers sûrs {w.ElapsedMilliseconds} ms");
            }
            return 0;
        }
        if (a is ["pdf"])
        {
            var d = Runner.Temp("bench"); var f = Samples.Pdf(d, 5, 1); var w = Stopwatch.StartNew();
            for (var i = 0; i < 6; i++)
            {
                w.Restart(); using var r = new Worker.PdfReader(f); var open = w.ElapsedMilliseconds; var t = new List<long>(); for (var p = 0; p < 5; p++) { w.Restart(); using var b = r.Render(p, p == 0 ? 420 : 140, p == 0 ? 594 : 198); t.Add(w.ElapsedMilliseconds); if (p == 0) { w.Restart(); b.Save(Path.Combine(d, "x.png")); t.Add(-w.ElapsedMilliseconds); } }
                w.Restart(); using var big = r.Render(1, 2480, 3508); Console.WriteLine($"ouverture {open} ms, pages {string.Join(' ', t)}, 300 ppp {w.ElapsedMilliseconds} ms");
            }
            foreach (var k in new[] { "un", "deux", "trois", "quatre" }) { w.Restart(); await Printing.WorkerHost.Run(new Worker.WorkerTask { Kind = "analyze", Document = f, Format = "application/pdf", Folder = Path.Combine(d, k) }, _ => { }, default); Console.WriteLine($"analyse {k} : {w.ElapsedMilliseconds} ms"); }
        }
        return 0;
    }

    /// <summary>Un serveur complet avec cinq imprimantes simulees et une circulation continue : pour regarder l'interface vivre.</summary>
    static async Task<int> Demo(int seconds)
    {
        var data = AppPaths.Data; Directory.CreateDirectory(data); SimPrinter[] sims = [new("Laser accueil", false, true) { PageMs = 1500 }, new("Couleur direction", true, true) { PageMs = 2500, Media = ["iso_a4_210x297mm", "iso_a3_297x420mm"] }, new("Laser secrétariat", false, true) { PageMs = 1300 }, new("Jet salle des profs", true) { PageMs = 3000 }, new("Photo atelier", true) { PageMs = 4000 }];
        using (var st = new Store(data)) st.SaveSettings(new Settings { ServerName = "Institut Lumière", IppPort = 18631, WebPort = 18080, HttpsPort = 18443, AllowPlainManagement = true, AnnounceOnNetwork = false, DiscoverNetwork = false, ScanSubnet = false, Currency = "F", CostMono = 15, CostColor = 60, SetupDone = true, FailoverDelaySeconds = 40 });
        await using var h = new Host.EngineHost(data, false); await h.Start(); var sv = h.Server; var ids = new List<string>();
        for (var i = 0; i < sims.Length; i++) { await sims[i].Start(); await sv.Discovery.TryIpp(sims[i].Uri, sims[i].Name, "", default, true); var d = sv.Discovery.Get("uuid:" + sims[i].Uuid)!; if (i < 4) { var c = await sv.Printers.Add(d, default); ids.Add(c.Id); sv.Printers.Save(sv.Printers.Get(c.Id)! with { Location = new[] { "Rez-de-chaussée", "Bureau du proviseur", "Secrétariat", "Premier étage" }[i] }); } }
        sv.UpdateSettings(sv.Settings with { Groups = [new PrinterGroup { Name = "Brouillons", ForceMono = true, ForceDuplex = true, Printers = [ids[0], ids[2]] }] });
        foreach (var (n, r, s) in new[] { ("Awa Diop", Role.User, "Mathématiques"), ("Paul Mbeki", Role.User, "Secrétariat"), ("Lia Kanza", Role.User, "Histoire"), ("Proviseur", Role.Manager, "Direction") }) if (sv.Store.FindPerson(n) is null) sv.Store.SavePerson(new Person { Name = n, Role = r, Service = s, PasswordHash = Printing.Secrets.Hash("demonstration") });
        var tmp = Runner.Temp("demo"); string[] who = ["Awa Diop", "Paul Mbeki", "Lia Kanza", "Proviseur"], what = ["Interrogation de géométrie", "Convocation parents", "Carte de l'Afrique", "Relevé de notes 4e B", "Emploi du temps", "Facture papeterie", "Affiche journée portes ouvertes", "Procès-verbal conseil"]; var r2 = new Random(5); Console.WriteLine($"démo prête : http://localhost:{sv.WebPort}  https {h.Site.HttpsPort}"); var w = Stopwatch.StartNew(); var k = 0;
        if (Environment.GetEnvironmentVariable("IMPRELIA_RELAIS") is { Length: > 0 } rel) { sv.UpdateSettings(sv.Settings with { InternetAccess = true, RelayUrl = rel }); await Task.Delay(1500); Console.WriteLine(h.Tunnel.Invite("Awa Diop")); }
        while (w.Elapsed.TotalSeconds < seconds)
        {
            if (sv.Active().Count < 7) { var pages = r2.Next(1, 9); var f = Samples.Pdf(tmp, pages, r2.Next(3) == 0 ? pages : 0, name: $"d{k % 4}.pdf"); var j = sv.Create(what[k % what.Length], who[r2.Next(4)], k % 3 == 0 ? "telephone" : "web", $"192.168.1.{20 + k % 30}", k % 9 == 8 ? "groupe:" + sv.Settings.Groups[0].Id : "", new JobOptions { Copies = r2.Next(1, 3), Sides = r2.Next(2) == 0 ? Sides.LongEdge : Sides.OneSided }, k == 5 ? "1234" : null, notBefore: k == 6 ? DateTime.UtcNow.AddHours(5) : null); await using var fs = File.OpenRead(f); await sv.Receive(j.Id, fs, default); k++; }
            if (k == 14) sims[2].Problem = "media-empty-error"; if (k == 30) sims[2].Problem = ""; await Task.Delay(1500);
        }
        foreach (var x in sims) await x.DisposeAsync(); return 0;
    }
}
