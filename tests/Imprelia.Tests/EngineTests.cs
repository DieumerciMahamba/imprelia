using System.Diagnostics;
using System.Net;
using Imprelia.Host;
using Imprelia.Ipp;
using Imprelia.Net;
using Imprelia.Printing;
using Imprelia.Worker;

namespace Imprelia.Tests;

/// <summary>Un serveur complet, avec ses vrais ports et son vrai programme d'impression.</summary>
sealed class Lab : IAsyncDisposable
{
    public string Folder; public EngineHost Host = null!; public List<SimPrinter> Sims = []; public PrintServer S => Host.Server; static int _port = 21000 + Random.Shared.Next(0, 2000) * 2;
    public string Uri(string path = "ipp/print") => $"ipp://127.0.0.1:{S.IppPort}/{path}"; public string Web => $"http://127.0.0.1:{S.WebPort}";
    Lab(string f) => Folder = f;

    public static async Task<Lab> Start(Action<Settings>? set = null, params SimPrinter[] sims)
    {
        var l = new Lab(Runner.Temp("moteur")); var p = Interlocked.Add(ref _port, 2);
        using (var st = new Storage.Store(l.Folder)) { var s = new Settings { ServerName = "Essai", IppPort = p, WebPort = p + 1, AnnounceOnNetwork = false, DiscoverNetwork = false, ScanSubnet = false, FailoverDelaySeconds = 5, RemoteManagement = false }; set?.Invoke(s); st.SaveSettings(s); }
        l.Boot(); await l.Host.Start(); foreach (var x in sims) await l.Add(x); return l;
    }
    void Boot() { Host = new EngineHost(Folder, false, false); Host.Server.FollowEvery = TimeSpan.FromMilliseconds(150); Host.Server.PollEvery = TimeSpan.FromMilliseconds(300); }
    public async Task<PrinterConfig> Add(SimPrinter x)
    {
        if (x.Port == 0) await x.Start(); Sims.Add(x); await S.Discovery.TryIpp(x.Uri, x.Name, "", default, true); var c = await S.Printers.Add(S.Discovery.Get("uuid:" + x.Uuid)!, default);
        await Check.Until(() => S.Printers.Live(c.Id).Status == PrinterStatus.Ready, $"{x.Name} prête"); return S.Printers.Get(c.Id)!;
    }
    /// <summary>Envoie comme le ferait un telephone : protocole IPP, par le reseau.</summary>
    public async Task<int> Send(string file, string format = "application/pdf", string path = "ipp/print", Action<IppGroup>? job = null, string name = "Mon document")
    {
        using var c = new IppClient(Uri(path)); var q = c.Request(Op.PrintJob, "Awa"); q.Group(Tag.Operation).Add("job-name", Tag.Name, name).Add("document-format", Tag.Mime, format); job?.Invoke(q.Group(Tag.Job));
        await using var f = File.OpenRead(file); var r = await c.SendAsync(q, f); if (r.Code >= 0x400) throw new IppStatusException(r.Code, r.Attr("status-message")?.Str ?? ""); return r.Attr("job-id")!.Int!.Value;
    }
    public Job J(long id) => S.Find(id)!;
    public Task Wait(long id, JobState st, int s = 60) => Check.Until(() => J(id).State == st, $"travail {id} {st} (il est {J(id).State} : {J(id).StateText})", s);
    public async ValueTask DisposeAsync() { await Host.DisposeAsync(); foreach (var s in Sims) await s.DisposeAsync(); try { Directory.Delete(Folder, true); } catch { } }
}

public static class EngineTests
{
    [Test("parcours complet : un appareil envoie un PDF, il sort une seule fois")]
    public static async Task FirstPath()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Laser", duplex: true)); var f = Samples.Pdf(l.Folder, 3);
        var id = await l.Send(f, job: g => g.Add("copies", Tag.Integer, 2).Add("sides", Tag.Keyword, "two-sided-long-edge")); await l.Wait(id, JobState.Completed);
        var j = l.Sims[0].Jobs.Single(); Check.Equal(3, j.Pages, "pages"); Check.Equal(2, j.Copies, "copies"); Check.Equal("two-sided-long-edge", j.Sides, "recto verso"); Check.True(j.Data.SequenceEqual(File.ReadAllBytes(f)), "PDF transmis sans perte"); Check.Equal(6, l.J(id).Impressions, "faces comptées");
    }

    [Test("iPhone (URF) et Android (PWG) vers une imprimante sans PDF")]
    public static async Task Phones()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Jet", true) { Formats = ["image/pwg-raster"] });
        var a = await l.Send(Samples.Raster(l.Folder, true, 2, true), "image/urf"); await l.Wait(a, JobState.Completed); var b = await l.Send(Samples.Raster(l.Folder, false, 1, false), "image/pwg-raster"); await l.Wait(b, JobState.Completed);
        Check.Equal(2, l.Sims[0].Jobs[0].Pages, "pages URF"); Check.Equal("color", l.Sims[0].Jobs[0].ColorMode, "couleur"); Check.Equal("image/pwg-raster", l.Sims[0].Jobs[0].Format, "converti"); Check.Equal("monochrome", l.Sims[0].Jobs[1].ColorMode, "noir");
    }

    [Test("couleur vers l'imprimante couleur, noir vers la laser noire")]
    public static async Task Smart()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Laser noire"), new SimPrinter("Jet couleur", true));
        var c = await l.Send(Samples.Pdf(l.Folder, 2, 1, name: "c.pdf")); var n = await l.Send(Samples.Pdf(l.Folder, 2, 0, name: "n.pdf")); await l.Wait(c, JobState.Completed); await l.Wait(n, JobState.Completed);
        Check.Equal("Jet couleur", l.J(c).PrinterName, "couleur"); Check.Equal("Laser noire", l.J(n).PrinterName, "noir"); Check.Equal(1, l.J(c).ColorPages, "pages couleur");
    }

    [Test("panne de papier avant la première page : bascule, rien en double")]
    public static async Task Failover()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Première") { PageMs = 1500 }, new SimPrinter("Seconde")); var one = l.S.Printers.All.First(p => p.Name == "Première"); l.S.Printers.Save(one with { Priority = 5 });
        var id = await l.Send(Samples.Pdf(l.Folder, 2)); await Check.Until(() => l.Sims[0].Jobs.Count == 1 && l.Sims[0].Jobs[0].Data.Length > 0, "reçu par la première"); l.Sims[0].Problem = "media-empty-error";
        await l.Wait(id, JobState.Completed, 40); Check.Equal("Seconde", l.J(id).PrinterName, "bascule"); Check.Equal(7, l.Sims[0].Jobs[0].State, "annulé sur la première"); Check.Equal(1, l.Sims[1].Done, "sorti une fois"); Check.Equal(2, l.J(id).Attempts.Count, "deux essais notés");
    }

    [Test("statistiques par jour")]
    public static async Task Statistics()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Seule")); var id = await l.Send(Samples.Pdf(l.Folder, 3)); await Check.Until(() => l.J(id).State == JobState.Completed, "imprimé");
        var x = l.S.Store.Stats(); Check.Equal(3, x.PagesToday, "faces du jour"); Check.Equal(3, x.Days.Single(d => d.Day == DateTime.Now.ToString("yyyy-MM-dd")).Pages, "graphique du jour"); Check.Equal(3, l.S.Snapshot().PagesMonth, "faces du mois dans l'accueil");
    }

    [Test("imprimante éteinte pendant l'attente : bascule")]
    public static async Task PowerCut()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Première") { PageMs = 4000 }, new SimPrinter("Seconde")); l.S.Printers.Save(l.S.Printers.All.First(p => p.Name == "Première") with { Priority = 5 });
        var id = await l.Send(Samples.Pdf(l.Folder, 1)); await Check.Until(() => l.J(id).State == JobState.Printing, "envoyé"); await l.Sims[0].PowerOff();
        // Le papier est peut-etre sorti juste avant : le serveur demande au lieu de risquer un double.
        await l.Wait(id, JobState.Attention, 40); l.S.Act(id, new JobAction { Action = "retry" }); await l.Wait(id, JobState.Completed, 40); Check.Equal("Seconde", l.J(id).PrinterName, "bascule");
    }

    [Test("imprimante qui refuse tout : bascule immédiate")]
    public static async Task Reject()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Refuse") { RejectAll = true }, new SimPrinter("Accepte")); l.S.Printers.Save(l.S.Printers.All.First(p => p.Name == "Refuse") with { Priority = 5 });
        var id = await l.Send(Samples.Pdf(l.Folder, 1)); await l.Wait(id, JobState.Completed); Check.Equal("Accepte", l.J(id).PrinterName, "bascule");
    }

    [Test("panne au milieu : le serveur demande, puis reprend à la bonne page")]
    public static async Task Partial()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Première") { StopAfterPages = 2 }, new SimPrinter("Seconde") { Formats = ["image/pwg-raster"] }); l.S.Printers.Save(l.S.Printers.All.First(p => p.Name == "Première") with { Priority = 5 });
        var id = await l.Send(Samples.Pdf(l.Folder, 5)); await l.Wait(id, JobState.Attention, 30); Check.Equal(2, l.J(id).PagesPrinted, "pages sorties"); l.S.Act(id, new JobAction { Action = "resume-from", Value = 3 });
        await l.Wait(id, JobState.Completed); Check.Equal("Seconde", l.J(id).PrinterName, "suite ailleurs"); Check.Equal(3, l.Sims[1].Jobs.Single().Pages, "pages 3 à 5");
    }

    [Test("papier remis : l'impression continue seule")]
    public static async Task Refill()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Seule") { StopAfterPages = 1 }); var id = await l.Send(Samples.Pdf(l.Folder, 3)); await l.Wait(id, JobState.Attention); l.Sims[0].Problem = ""; await l.Wait(id, JobState.Completed); Check.Equal(1, l.Sims[0].Jobs.Count, "un seul envoi");
    }

    [Test("aucune imprimante disponible : le document attend, puis sort")]
    public static async Task WaitsForPrinter()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Seule")); await l.Sims[0].PowerOff(); await Check.Until(() => l.S.Printers.Live(l.S.Printers.All.First().Id).Status == PrinterStatus.Offline, "vue hors ligne", 25);
        var id = await l.Send(Samples.Pdf(l.Folder, 1)); await l.Wait(id, JobState.Queued); await Task.Delay(500); Check.True(l.J(id).StateText.Contains("hors ligne"), l.J(id).StateText); await l.Sims[0].PowerOn(); await l.Wait(id, JobState.Completed, 30);
    }

    [Test("plusieurs documents répartis sur les imprimantes libres")]
    public static async Task Balance()
    {
        await using var l = await Lab.Start(null, new SimPrinter("A") { PageMs = 700 }, new SimPrinter("B") { PageMs = 700 }, new SimPrinter("C") { PageMs = 700 }); var f = Samples.Pdf(l.Folder, 2);
        var ids = new List<int>(); for (var i = 0; i < 9; i++) ids.Add(await l.Send(f, name: "Doc " + i)); foreach (var i in ids) await l.Wait(i, JobState.Completed, 60); Check.Equal(9, l.Sims.Sum(s => s.Done), "tous sortis une fois"); Check.True(l.Sims.All(s => s.Done >= 1), "les trois ont servi");
    }

    [Test("copies répétées pour une imprimante qui ne sait pas les faire")]
    public static async Task Copies()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Vieille", duplex: true) { OldStyle = true, Formats = ["image/pwg-raster"] }); var id = await l.Send(Samples.Pdf(l.Folder, 3), job: g => g.Add("copies", Tag.Integer, 2).Add("sides", Tag.Keyword, "two-sided-long-edge")); await l.Wait(id, JobState.Completed); Check.Equal(7, l.Sims[0].Jobs.Single().Pages, "3 + page blanche + 3");
    }

    [Test("retrait sécurisé et code")]
    public static async Task Secure()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); var f = Samples.Pdf(l.Folder, 1); var id = await l.Send(f, path: "ipp/print/retrait"); await l.Wait(id, JobState.Held); await Task.Delay(400); Check.Equal(0, l.Sims[0].Jobs.Count, "rien ne sort"); l.S.ReleaseWithPin(id, null); await l.Wait(id, JobState.Completed);
        var j = l.S.Create("Secret", "Awa", "web", "", "", new JobOptions(), "4812"); await using (var s = File.OpenRead(f)) await l.S.Receive(j.Id, s, default); await l.Wait(j.Id, JobState.Held); try { l.S.ReleaseWithPin(j.Id, "0000"); Check.True(false, "mauvais code accepté"); } catch (RefusedException) { }
        l.S.ReleaseWithPin(j.Id, "4812"); await l.Wait(j.Id, JobState.Completed); await Check.Until(() => !Directory.Exists(l.S.FolderOf(j.Id)), "document secret effacé");
    }

    [Test("quota du mois et prix")]
    public static async Task Quota()
    {
        await using var l = await Lab.Start(s => { s.MonthlyQuota = 5; s.CostMono = 10; s.CostColor = 50; }, new SimPrinter("P", true)); var a = await l.Send(Samples.Pdf(l.Folder, 4, 1)); await l.Wait(a, JobState.Completed); Check.Equal(80m, l.J(a).Cost, "3 x 10 + 1 x 50");
        var b = await l.Send(Samples.Pdf(l.Folder, 4)); await l.Wait(b, JobState.Held); Check.Equal(HoldReason.Quota, l.J(b).Hold, "retenu"); l.S.Act(b, new JobAction { Action = "release" }); await l.Wait(b, JobState.Completed);
    }

    [Test("annulation en cours : arrêté sur l'imprimante")]
    public static async Task Cancel()
    {
        await using var l = await Lab.Start(null, new SimPrinter("Lente") { PageMs = 3000 }); var id = await l.Send(Samples.Pdf(l.Folder, 9)); await l.Wait(id, JobState.Printing); using var c = new IppClient(l.Uri()); Check.True(await c.Cancel(id), "annulé par l'appareil"); await l.Wait(id, JobState.Canceled); Check.Equal(7, l.Sims[0].Jobs[0].State, "imprimante prévenue");
    }

    [Test("documents refusés avec une raison")]
    public static async Task Refuse()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); var z = Path.Combine(l.Folder, "a.docx"); File.WriteAllBytes(z, [0x50, 0x4B, 3, 4, 0, 0]); try { await l.Send(z, "application/octet-stream"); Check.True(false, "accepté"); } catch (IppStatusException e) { Check.True(e.Message.Contains("PDF"), e.Message); }
        var b = Path.Combine(l.Folder, "b.pdf"); File.WriteAllText(b, "%PDF-1.4 cassé"); var id = await l.Send(b); await l.Wait(id, JobState.Failed); Check.Equal(0, l.Sims[0].Jobs.Count, "rien envoyé");
    }

    [Test("réponse conforme pour iPhone, Android et Windows")]
    public static async Task Attributes()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P", true, true) { Media = ["iso_a4_210x297mm", "iso_a3_297x420mm"] }); using var c = new IppClient(l.Uri()); var g = (await c.SendAsync(c.Request(Op.GetPrinterAttributes))).Find(Tag.Printer)!;
        foreach (var n in new[] { "ipp-versions-supported", "operations-supported", "printer-uuid", "urf-supported", "media-col-database", "media-col-ready", "media-size-supported", "pwg-raster-document-resolution-supported", "pwg-raster-document-type-supported", "pwg-raster-document-sheet-back", "print-color-mode-supported", "sides-supported", "printer-device-id", "document-format-supported", "printer-icons", "media-ready", "copies-supported" }) Check.True(g[n] is { Values.Count: > 0 }, n);
        Check.True(g["document-format-supported"]!.Strings.Contains("image/urf") && g["media-supported"]!.Strings.Contains("iso_a3_297x420mm"), "formats"); foreach (var s in l.Host.Ipp.Services()) foreach (var (k, v) in s.Txt) Check.True(System.Text.Encoding.UTF8.GetByteCount($"{k}={v}") < 256, "TXT " + k);
    }

    [Test("arrêt brutal du moteur : tout ressort, une seule fois")]
    public static async Task HardKill()
    {
        var dir = Runner.Temp("coupure"); int p = 26000 + Random.Shared.Next(0, 1000) * 2; await using var a = await new SimPrinter("A") { PageMs = 500 }.Start();
        using (var st = new Storage.Store(dir)) { st.SaveSettings(new Settings { ServerName = "Coupure", IppPort = p, WebPort = p + 1, AnnounceOnNetwork = false, DiscoverNetwork = false, FailoverDelaySeconds = 60 }); using var c = new IppClient(a.Uri); st.SavePrinter(new PrinterConfig { Id = "a", Name = "A", Backend = "ipp", Target = a.Uri, Caps = IppClient.Caps(await c.PrinterAttributes()) }); }
        Process Boot() => Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Imprelia.Engine.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, Environment = { ["IMPRELIA_DATA"] = dir, ["IMPRELIA_PIPE"] = "Imprelia.Test." + p } })!;
        async Task<bool> Up() { try { using var c = new IppClient($"ipp://127.0.0.1:{p}/ipp/print", TimeSpan.FromSeconds(2)); await c.PrinterAttributes(); return true; } catch { return false; } }
        async Task Ready() { for (var i = 0; i < 150; i++) { if (await Up()) return; await Task.Delay(100); } throw new TestFailed("moteur non démarré"); }
        var e = Boot(); await Ready(); var f = Samples.Pdf(dir, 2, name: "source.pdf"); const int n = 8; var sent = 0; var kills = 0;
        while (sent < n || kills < 4)
        {
            if (sent < n) { using var c = new IppClient($"ipp://127.0.0.1:{p}/ipp/print"); var q = c.Request(Op.PrintJob, "Awa"); q.Group(Tag.Operation).Add("job-name", Tag.Name, "Doc " + sent).Add("document-format", Tag.Mime, "application/pdf"); await using var s = File.OpenRead(f); Check.True((await c.SendAsync(q, s)).Code < 0x400, "accepté"); sent++; }
            if (sent % 2 == 0 && kills < 4) { await Task.Delay(Random.Shared.Next(100, 1500)); e.Kill(); e.WaitForExit(); kills++; e = Boot(); await Ready(); }
        }
        try { await Check.Until(() => a.Jobs.ToArray().Count(j => j.State == 9) >= n, $"{n} documents sortis", 60); await Task.Delay(1500); } finally { e.Kill(); e.WaitForExit(); }
        var done = a.Jobs.Where(j => j.State == 9).Select(j => j.Name.Split(" [")[0]).ToList(); Check.Equal(n, done.Distinct().Count(), "tous sortis"); Check.Equal(n, done.Count, "aucun en double"); using var x = new Storage.Store(dir); Check.True(x.ActiveJobs().Count <= 1, "file vidée");
    }

    [Test("un appareil qui refuse l'impression n'est pas pris pour une imprimante")]
    public static async Task Refused()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        Check.True(await PrinterManager.Probe(System.Net.IPAddress.Loopback, [port], default) is true, "port ouvert"); l.Stop();
        Check.True(await PrinterManager.Probe(System.Net.IPAddress.Loopback, [port], default) is null, "refus reconnu"); Check.True(!await PrinterManager.Reachable(System.Net.IPAddress.Loopback, [port], default), "pas prête");
    }

    [Test("imprimante annoncée et trouvée par mDNS")]
    public static async Task Bonjour()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); List<NetIf> If() => Interfaces.All().Where(i => !i.Virtual).ToList(); if (If().Count == 0) return; using var a = new Mdns(If, _ => { }); using var b = new Mdns(If, _ => { }); a.Start(); b.Start(); a.Publish("imprelia-test", l.Host.Ipp.Services()); 
        await Check.Until(() => { b.Query(Mdns.Ipp); Thread.Sleep(300); return b.Found(Mdns.Ipp).Any(f => f.Instance == l.S.Settings.SmartPrinterName && f.Port == l.S.IppPort && f.Host == "imprelia-test.local"); }, "trouvée"); var f = b.Found(Mdns.Ipp).First(f => f.Instance == l.S.Settings.SmartPrinterName && f.Port == l.S.IppPort); Check.Equal("ipp/print", f.Txt["rp"], "chemin"); Check.True(f.Txt["URF"].StartsWith("V1.4"), "URF");
    }

    [Test("pilote Windows : page réellement produite (vers un fichier PDF)")]
    public static async Task Gdi()
    {
        const string q = "Microsoft Print to PDF"; if (Winspool.Printers().All(p => p.Name != q)) return; var d = Runner.Temp("gdi"); var o = Path.Combine(d, "sortie.pdf"); var f = Samples.Pdf(d, 2, 1); PrinterCaps? caps = null; await WorkerHost.Run(new WorkerTask { Kind = "probe", Target = q, Folder = d }, e => caps = e.Caps ?? caps, default); Check.True(caps is { Color: true } && caps.Media.Contains("iso_a4_210x297mm"), "possibilités lues");
        var ev = new List<WorkerEvent>(); var r = await WorkerHost.Run(new WorkerTask { Kind = "print", Backend = "windows", Target = q, Document = f, Format = "application/pdf", Folder = d, Title = "Essai", Caps = caps!, Color = true, Pages = 2, OutputFile = o }, e => { lock (ev) ev.Add(e); }, default); Check.True(r.Ok, r.Message); Check.True(ev.Any(e => e.T == "started" && e.JobId > 0) && ev.Any(e => e.T == "sent" && e.N == 2), "événements");
        await Check.Until(() => { try { using var s = new FileStream(o, FileMode.Open, FileAccess.Read, FileShare.None); return s.Length > 1000; } catch (IOException) { return false; } }, "fichier écrit"); using var p = new PdfReader(o); Check.Equal(2, p.PageCount, "pages"); using var b = p.Render(0, 620, 877); Check.True(Images.HasColor(b), "couleur"); Check.True(b.GetPixel(620 * 150 / 595, 877 - 877 * 80 / 842).R < 60, "contenu bien placé");
    }
}
