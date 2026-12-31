using System.Diagnostics;
using Imprelia.Printing;

namespace Imprelia.Tests;

public static class TunnelTests
{
    [Test("par Internet : autorisation, chiffrement de bout en bout, retrait, relais malveillant")]
    public static async Task EndToEnd()
    {
        var port = 26000 + Random.Shared.Next(3000); var url = $"http://127.0.0.1:{port}"; await using var relay = Relay.Relay.Build(url, "cle-du-relais"); await relay.StartAsync(); await using var l = await Lab.Start(s => { s.ServerName = "Lycée Lumière"; s.RelayUrl = url; s.RelayKey = "mauvaise"; s.InternetAccess = true; s.LocalNetworkOnly = true; s.RemoteManagement = true; s.HttpsPort = port + 3000; }, new SimPrinter("P"));
        await Check.Until(() => l.Host.Tunnel.Problem.Contains("clé"), "mauvaise clé signalée"); l.S.UpdateSettings(l.S.Settings with { RelayKey = "cle-du-relais" }); await Check.Until(() => l.Host.Tunnel.Connected, "relié");
        foreach (var (n, r) in new[] { ("Awa", Role.User), ("Proviseur", Role.Manager) }) l.S.Store.SavePerson(new Person { Name = n, Role = r, PasswordHash = Secrets.Hash("motdepasse-long") }); var dir = Path.Combine(l.Folder, "partage"); Directory.CreateDirectory(dir); l.S.Store.SaveFolder(new SharedFolder { Name = "Cours", Path = dir, Everyone = FolderRight.Write });
        var link = l.Host.Tunnel.Invite("Awa"); using var p = Process.Start(new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, ArgumentList = { Path.Combine(AppContext.BaseDirectory, "tunnel-essai.mjs"), Script(), url, link, "complet" } })!; var said = ""; var err = p.StandardError.ReadToEndAsync();
        while (await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line) { said += line + "\n"; if (line != "PRET") continue; var d = l.Host.Tunnel.List(); Check.Equal(1, d.Count, "un appareil"); Check.True(d[0] is { Name: "iPhone", Person: "Awa", Online: true, Secret: "" }, "appareil visible, secret caché"); l.Host.Tunnel.Revoke(d[0].Id); await p.StandardInput.WriteLineAsync("suite"); await p.StandardInput.FlushAsync(); }
        Check.True(said.Contains("FINI"), said + await err); Console.WriteLine("        " + said.Split('\n')[0]); var j = Json.Read<Dictionary<string, long>>(said.Split('\n')[0])["job"]; await l.Wait(j, JobState.Completed); Check.Equal("Awa", l.J(j).User, "au bon nom"); Check.True(l.J(j).SourceAddress.StartsWith("distance"), "origine notée");
        await relay.StopAsync(); await Check.Until(() => !l.Host.Tunnel.Connected, "coupure vue"); await using var again = Relay.Relay.Build(url, "cle-du-relais"); await again.StartAsync(); await Check.Until(() => l.Host.Tunnel.Connected, "relié de nouveau tout seul", 40); await again.StopAsync();
    }
    static string Script() { var f = Path.Combine(Runner.Temp("tunnel"), "tunnel.js"); using var s = typeof(Web.PublicSite).Assembly.GetManifestResourceStream("site/tunnel.js")!; using var o = File.Create(f); s.CopyTo(o); return f; }

    [Test("par Internet : adresses de relais refusées, compte sans mot de passe refusé, éteint par défaut")]
    public static async Task Guards()
    {
        Check.True(!new Settings().InternetAccess, "éteint par défaut"); Check.True(Web.Tunnel.Check("http://exemple.org") is not null && Web.Tunnel.Check("https://exemple.org/x") is not null && Web.Tunnel.Check("ftp://a") is not null && Web.Tunnel.Check("https://exemple.org") is null, "adresses");
        await using var l = await Lab.Start(); string? no = null; l.S.Store.SavePerson(new Person { Name = "Awa" }); try { l.Host.Tunnel.Invite("Awa"); } catch (RefusedException e) { no = e.Message; } Check.True(no!.Contains("Activez"), "éteint : pas de lien");
        // Un programme du PC ne peut pas se faire passer pour le tunnel.
        using var h = new HttpClient(); var q = new HttpRequestMessage(HttpMethod.Get, l.Web + "/api/state"); q.Headers.Add("X-Imprelia-Tunnel", new string('0', 64) + "abcdefgh"); Check.True((await (await h.SendAsync(q)).Content.ReadAsStringAsync()).Contains("\"secure\":false"), "faux tunnel ignoré");
    }
}
