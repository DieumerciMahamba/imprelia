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
}
