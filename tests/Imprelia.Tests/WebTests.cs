using System.Net;
using System.Text;
using Imprelia.Printing;
using Imprelia.Web;

namespace Imprelia.Tests;

public static class WebTests
{
    static HttpClient Browser() { var h = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }); h.DefaultRequestHeaders.Add("X-Imprelia", "1"); return h; }
    static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

    [Test("page web : envoi, suivi, isolement entre appareils")]
    public static async Task Send()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P", true)); using var a = Browser(); using var b = Browser(); Check.True((await a.GetStringAsync(l.Web)).Contains("app.js"), "page"); await a.GetStringAsync(l.Web + "/api/state"); await b.GetStringAsync(l.Web + "/api/state");
        var r = await a.PostAsync(l.Web + "/api/print?name=Rapport&user=Awa&pin=4321&options=%7B%22copies%22%3A2%7D", new ByteArrayContent(File.ReadAllBytes(Samples.Pdf(l.Folder, 1)))); var id = Json.Read<ApiResult>(await r.Content.ReadAsStringAsync()).Id; Check.True(r.IsSuccessStatusCode && id > 0, "reçu"); await l.Wait(id, JobState.Held);
        Check.True((await a.GetStringAsync(l.Web + "/api/state")).Contains("Rapport"), "vu par son auteur"); Check.True(!(await b.GetStringAsync(l.Web + "/api/state")).Contains("Rapport"), "caché aux autres"); Check.Equal(HttpStatusCode.Forbidden, (await b.PostAsync($"{l.Web}/api/jobs/{id}/release", J("{\"password\":\"4321\"}"))).StatusCode, "retrait par un autre"); Check.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"{l.Web}/api/jobs/{id}/preview")).StatusCode, "pas d'aperçu d'un document secret");
        Check.True((await a.PostAsync($"{l.Web}/api/jobs/{id}/release", J("{\"password\":\"4321\"}"))).IsSuccessStatusCode, "retiré"); await l.Wait(id, JobState.Completed); Check.Equal(2, l.Sims[0].Jobs.Single().Copies, "copies");
    }

    [Test("page web : demandes d'un autre site refusées")]
    public static async Task Forged()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); using var h = new HttpClient(); Check.Equal(HttpStatusCode.Forbidden, (await h.PostAsync(l.Web + "/api/print?name=x", J("%PDF-"))).StatusCode, "sans entête"); var q = new HttpRequestMessage(HttpMethod.Get, l.Web + "/api/state"); q.Headers.Host = "piege.example.com"; Check.Equal((HttpStatusCode)421, (await h.SendAsync(q)).StatusCode, "nom inconnu");
        l.S.UpdateSettings(l.S.Settings with { NewWebAccessCode = "ouvre" }); using var b = Browser(); Check.True((await b.GetStringAsync(l.Web + "/api/state")).Contains("\"needCode\":true"), "code demandé"); Check.Equal(HttpStatusCode.Forbidden, (await b.PostAsync(l.Web + "/api/print?name=x", J("a"))).StatusCode, "bloqué"); Check.Equal(HttpStatusCode.Forbidden, (await b.PostAsync(l.Web + "/api/code", J("{\"password\":\"non\"}"))).StatusCode, "mauvais code"); Check.True((await b.PostAsync(l.Web + "/api/code", J("{\"password\":\"ouvre\"}"))).IsSuccessStatusCode, "bon code"); Check.True((await b.GetStringAsync(l.Web + "/api/state")).Contains("\"needCode\":false"), "ouvert");
    }

    [Test("fichiers : droits respectés, impossible de sortir du dossier")]
    public static async Task Folders()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); var d = Runner.Temp("partage"); File.WriteAllText(Path.Combine(d, "note.txt"), "bonjour"); File.WriteAllText(Path.Combine(Path.GetDirectoryName(d)!, "secret.txt"), "secret"); var st = l.S.Store; st.SavePerson(new Person { Name = "Awa", PasswordHash = Secrets.Hash("motdepasse") });
        var f = st.SaveFolder(new SharedFolder { Name = "Cours", Path = d, Everyone = FolderRight.Read, Rights = { ["Awa"] = FolderRight.Write } }); var dep = st.SaveFolder(new SharedFolder { Name = "Dépôt", Path = d, Everyone = FolderRight.Deposit }); using var v = Browser(); string U(long id, string w, string p, string more = "") => $"{l.Web}/api/folders/{id}/{w}?path={Uri.EscapeDataString(p)}{more}";
        Check.True((await v.GetStringAsync(U(f, "list", ""))).Contains("note.txt"), "liste"); Check.Equal("bonjour", await v.GetStringAsync(U(f, "file", "note.txt")), "lecture"); Check.Equal(HttpStatusCode.Forbidden, (await v.PostAsync(U(f, "upload", "", "&name=a.txt"), J("x"))).StatusCode, "visiteur en lecture seule"); Check.Equal(HttpStatusCode.Forbidden, (await v.GetAsync(U(dep, "list", ""))).StatusCode, "dépôt sans voir"); Check.True((await v.PostAsync(U(dep, "upload", "../..", "&name=b.txt"), J("x"))).IsSuccessStatusCode && File.Exists(Path.Combine(d, "b.txt")), "dépôt toujours dans le dossier");
        foreach (var bad in new[] { "../secret.txt", "..\\secret.txt", "a/../../secret.txt", "C:\\Windows\\win.ini", "note.txt::$DATA", "CON", "//serveur/x" }) { var r = await v.GetAsync(U(f, "file", bad)); Check.True(!r.IsSuccessStatusCode, "chemin accepté : " + bad); }
        Check.True(!(await v.PostAsync(l.Web + "/api/login", J("{\"name\":\"awa\",\"password\":\"faux\"}"))).IsSuccessStatusCode, "mauvais mot de passe"); Check.True((await v.PostAsync(l.Web + "/api/login", J("{\"name\":\"awa\",\"password\":\"motdepasse\"}"))).IsSuccessStatusCode, "connexion"); Check.True((await v.PostAsync(U(f, "upload", "", "&name=note.txt"), J("neuf"))).IsSuccessStatusCode, "écriture"); Check.Equal("bonjour", File.ReadAllText(Path.Combine(d, "note.txt")), "rien d'écrasé"); Check.True(File.Exists(Path.Combine(d, "note (2).txt")), "copie numérotée");
        Check.True((await v.PostAsync(U(f, "print", "note.txt"), J("{}"))).IsSuccessStatusCode, "imprimer un fichier"); await Check.Until(() => l.Sims[0].Done == 1, "sorti"); Check.True(Files.WhyNotShare(@"C:\Windows\System32") is not null && Files.WhyNotShare(@"C:\") is not null && Files.WhyNotShare(d) is null, "dossiers système refusés");
    }

    [Test("dossier surveillé : un PDF déposé s'imprime")]
    public static async Task Watched() { var w = Runner.Temp("surveille"); await using var l = await Lab.Start(s => { s.WatchFolder = w; s.WatchFolderEnabled = true; }, new SimPrinter("P")); Samples.Pdf(w, 1, name: "facture.pdf"); await Check.Until(() => l.Sims[0].Done == 1, "sorti", 30); Check.True(File.Exists(Path.Combine(w, "Imprimés", "facture.pdf")), "rangé"); }

    [Test("imprimante Aperçu : le document attend ses réglages, l'application croit avoir fini")]
    public static async Task PreviewQueue()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); var id = await l.Send(Samples.Pdf(l.Folder, 3), path: Ipp.IppServer.PreviewPath); await l.Wait(id, JobState.Held); Check.Equal(HoldReason.Draft, l.J(id).Hold, "attend les réglages"); Check.Equal(0, l.Sims[0].Jobs.Count, "rien imprimé");
        using var h = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{l.S.WebPort}/api/") }; h.DefaultRequestHeaders.Add("X-Imprelia", "1"); var st = await h.GetStringAsync("state"); Check.True(st.Contains("\"draft\":true"), "visible sur la page : " + st[..Math.Min(300, st.Length)]);
        Check.True((await h.GetByteArrayAsync($"jobs/{id}/preview?page=2")).Length > 1000, "aperçu"); Check.True((await h.PostAsync($"jobs/{id}/start", J("{\"options\":{\"copies\":2}}"))).IsSuccessStatusCode, "lancé"); await l.Wait(id, JobState.Completed); Check.Equal(2, l.Sims[0].Jobs.Single().Copies, "copies");
    }

    [Test("connexion : reste ouverte après un redémarrage, mot de passe changé, compte exigé")]
    public static async Task Sessions()
    {
        await using var l = await Lab.Start(s => s.WebRequireLogin = true, new SimPrinter("P")); l.S.Store.SavePerson(new Person { Name = "Awa", PasswordHash = Secrets.Hash("ancien-mot") }); var u = new Uri($"http://127.0.0.1:{l.S.WebPort}/api/");
        HttpClient New() { var h = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = u }; h.DefaultRequestHeaders.Add("X-Imprelia", "1"); return h; } var a = New(); var b = New();
        Check.True((await a.GetStringAsync("state")).Contains("\"needLogin\":true"), "compte exigé"); Check.True(!(await a.PostAsync("print?name=x.txt", new StringContent("x"))).IsSuccessStatusCode, "refus sans compte");
        foreach (var h in new[] { a, b }) Check.True((await h.PostAsync("login", J("{\"name\":\"Awa\",\"password\":\"ancien-mot\",\"keep\":true}"))).IsSuccessStatusCode, "connexion"); var file = File.ReadAllText(Path.Combine(l.S.Store.Folder, "sessions.json")); Check.True(file.Contains("Awa"), "connexion gardée");
        Check.True(!(await a.PostAsync("password", J("{\"password\":\"faux\",\"new\":\"nouveau-mot\"}"))).IsSuccessStatusCode, "ancien mot exigé"); Check.True((await a.PostAsync("password", J("{\"password\":\"ancien-mot\",\"new\":\"nouveau-mot\"}"))).IsSuccessStatusCode, "changé"); Check.True((await a.GetStringAsync("state")).Contains("\"me\":\"Awa\""), "cet appareil reste connecté"); Check.True((await b.GetStringAsync("state")).Contains("needLogin"), "les autres sont déconnectés");
    }

    [Test("gestion à distance : chiffrée, limitée au rôle")]
    public static async Task Remote()
    {
        await using var l = await Lab.Start(s => { s.RemoteManagement = true; s.HttpsPort = 25000 + System.Random.Shared.Next(3000); }, new SimPrinter("P", true)); var st = l.S.Store; var id = l.S.Printers.All.First().Id; var info = l.S.Info(); Check.True(info.ManageUrl.StartsWith("https://") && info.Fingerprint.Length > 20, "adresse " + info.ManageUrl);
        void P(string n, Role r) => st.SavePerson(new Person { Name = n, Role = r, Service = "Direction", PasswordHash = Secrets.Hash("motdepasse-long"), Express = r != Role.User }); P("Proviseur", Role.Manager); P("Aide", Role.Operator); P("Awa", Role.User);
        HttpClient Tls() { var h = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri($"https://127.0.0.1:{l.S.Settings.HttpsPort}/api/") }; h.DefaultRequestHeaders.Add("X-Imprelia", "1"); return h; }
        async Task<HttpClient> In(HttpClient h, string n) { Check.True((await h.PostAsync("login", J($"{{\"name\":\"{n}\",\"password\":\"motdepasse-long\"}}"))).IsSuccessStatusCode, "connexion " + n); return h; }
        async Task<HttpStatusCode> Do(HttpClient h, string m, string p, object? b = null) => (await h.SendAsync(new HttpRequestMessage(new HttpMethod(m), "admin/" + p) { Content = m == "GET" ? null : J(Json.Write(b ?? new { })) })).StatusCode;
        using var plain = Browser(); plain.BaseAddress = new Uri(l.Web + "/api/"); await In(plain, "Proviseur"); Check.Equal(HttpStatusCode.Forbidden, await Do(plain, "GET", "live"), "refusé sans chiffrement");
        using var none = Tls(); Check.Equal(HttpStatusCode.Forbidden, await Do(none, "GET", "live"), "sans connexion"); using var awa = await In(Tls(), "Awa"); Check.Equal(HttpStatusCode.Forbidden, await Do(awa, "GET", "live"), "simple utilisateur");
        using var aide = await In(Tls(), "Aide"); Check.Equal(HttpStatusCode.OK, await Do(aide, "GET", "live"), "opérateur voit"); foreach (var (m, p) in new[] { ("PUT", "settings"), ("GET", "people"), ("PUT", "people"), ("DELETE", "printers/" + id), ("GET", "folders"), ("GET", "backup"), ("POST", "restore"), ("POST", "submit") }) Check.Equal(HttpStatusCode.Forbidden, await Do(aide, m, p), $"opérateur {m} {p}");
        using var boss = await In(Tls(), "Proviseur"); foreach (var (m, p) in new[] { ("PUT", "folders"), ("GET", "folders"), ("GET", "backup"), ("POST", "restore"), ("DELETE", "folders/1") }) Check.Equal(HttpStatusCode.Forbidden, await Do(boss, m, p), $"gestionnaire {m} {p}");
        Check.True((await boss.PutAsync("admin/people", J(Json.Write(new Person { Name = "Intrus", Role = Role.Manager, NewPassword = "motdepasse-long" })))).IsSuccessStatusCode && st.FindPerson("Intrus")!.Role == Role.User, "aucun rôle donné à distance"); Check.Equal(HttpStatusCode.BadRequest, await Do(boss, "PUT", "people", st.FindPerson("Aide")! with { NewPassword = "autre-mot-de-passe" }), "compte d'un autre responsable");
        Check.Equal(HttpStatusCode.OK, await Do(boss, "PUT", "settings", l.S.Settings with { MonthlyQuota = 50, WatchFolder = @"C:\", WatchFolderEnabled = true, LocalNetworkOnly = false, Groups = [new PrinterGroup { Name = "Couleur", Printers = [id] }] }), "règles"); var s2 = l.S.Settings; Check.True(s2 is { MonthlyQuota: 50, WatchFolderEnabled: false, LocalNetworkOnly: true, Groups.Count: 1 }, "seules les règles changent");
        var doc = new ByteArrayContent(File.ReadAllBytes(Samples.Pdf(l.Folder, 1))); var pr = Json.Read<ApiResult>(await (await boss.PostAsync("print?name=Examen&pin=9876", doc)).Content.ReadAsStringAsync()).Id; await l.Wait(pr, JobState.Held); Check.Equal(80, l.J(pr).Priority, "priorité du compte"); var live = await aide.GetStringAsync("admin/live"); Check.True(!live.Contains("Examen") && live.Contains("Document confidentiel") && !live.Contains(l.J(pr).PinHash) && !live.Contains("motdepasse"), "rien de confidentiel"); Check.Equal(HttpStatusCode.BadRequest, await Do(aide, "POST", "jobs/" + pr, new JobAction { Action = "release" }), "un opérateur ne libère pas un document à code"); Check.Equal(HttpStatusCode.OK, await Do(aide, "POST", "jobs/" + pr, new JobAction { Action = "cancel" }), "mais peut l'annuler");
        Check.Equal(HttpStatusCode.OK, await Do(boss, "POST", $"printers/{id}/test"), "page d'essai"); await Check.Until(() => l.Sims[0].Done == 1, "essai sorti"); Check.True((await boss.GetStringAsync("admin/history.csv")).Contains("P"), "export"); st.SavePerson(st.FindPerson("Aide")! with { Blocked = true }); Check.Equal(HttpStatusCode.Forbidden, await Do(aide, "GET", "live"), "compte bloqué coupé aussitôt");
    }

    [Test("impression programmée : pas avant l'heure, ou tout de suite sur demande")]
    public static async Task Later()
    {
        await using var l = await Lab.Start(null, new SimPrinter("P")); using var a = Browser(); await a.GetStringAsync(l.Web + "/api/state"); var f = File.ReadAllBytes(Samples.Pdf(l.Folder, 1)); async Task<long> S(DateTime t) => Json.Read<ApiResult>(await (await a.PostAsync($"{l.Web}/api/print?name=x&at={Uri.EscapeDataString(t.ToString("o"))}", new ByteArrayContent(f))).Content.ReadAsStringAsync()).Id;
        var one = await S(DateTime.UtcNow.AddSeconds(6)); var two = await S(DateTime.UtcNow.AddHours(3)); await Task.Delay(3000); Check.Equal(0, l.Sims[0].Done, "trop tôt"); await l.Wait(one, JobState.Completed, 15); Check.Equal(JobState.Queued, l.J(two).State, "attend"); Check.True(l.J(two).StateText.StartsWith("Prévu"), l.J(two).StateText); await a.PostAsync($"{l.Web}/api/jobs/{two}/now", J("{}")); await l.Wait(two, JobState.Completed);
    }
}
