using System.IO.Pipes;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using Imprelia.Net;
using Imprelia.Printing;
using Imprelia.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Imprelia.Web;

/// <summary>
/// Administration, uniquement depuis ce PC : un canal nomme Windows, invisible du reseau, reserve a la personne
/// qui a ouvert une session ici et aux administrateurs.
/// </summary>
public sealed class AdminApi(PrintServer server, PublicSite site)
{
    WebApplication? _app;

    public async Task Start()
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory }); b.Logging.ClearProviders();
        b.WebHost.UseNamedPipes(o =>
        {
            var s = new PipeSecurity(); void Allow(IdentityReference id, PipeAccessRights r) => s.AddAccessRule(new PipeAccessRule(id, r, AccessControlType.Allow));
            s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            Allow(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl); Allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl); Allow(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite);
            o.CurrentUserOnly = false; o.PipeSecurity = s;
        });
        b.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 100_000_000; k.ListenNamedPipe(AppPaths.Pipe); });
        _app = b.Build(); _app.Run(Route); await _app.StartAsync();
    }
    public async Task Stop() { if (_app is { } a) { await a.StopAsync(new CancellationTokenSource(1000).Token); await a.DisposeAsync(); } }

    /// <summary>Le dossier choisi est verifie avec les droits de la personne, pas ceux du service.</summary>
    static void AsCaller(HttpContext c, Action f)
    {
        if (c.Features.Get<IConnectionNamedPipeFeature>()?.NamedPipe is not { } pipe) throw new RefusedException("Demande refusée.");
        Exception? err = null; pipe.RunAsClient(() => { try { f(); } catch (Exception e) { err = e; } }); if (err is not null) throw err is RefusedException ? err : new RefusedException("Vous n'avez pas accès à ce dossier.");
    }

    async Task Route(HttpContext c)
    {
        Task Reply(object v, int code = 200) { c.Response.StatusCode = code; c.Response.ContentType = "application/json"; return c.Response.WriteAsync(Json.Write(v)); }
        async Task<T> Body<T>() { using var r = new StreamReader(c.Request.Body); return Json.Read<T>(await r.ReadToEndAsync()); }
        var m = c.Request.Method; var p = (c.Request.Path.Value ?? "").Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray(); var q = c.Request.Query; var ct = c.RequestAborted; var st = server.Store; ApiResult ok = new(true);
        try
        {
            switch (m, p)
            {
                case ("GET", ["live"]): await server.WaitChange(long.TryParse(q["since"], out var since) ? since : 0, TimeSpan.FromSeconds(10), ct); await Reply(server.Snapshot()); return;
                case ("PUT", ["settings"]):
                {
                    var s = await Body<Settings>(); if (s.WatchFolderEnabled && s.WatchFolder != server.Settings.WatchFolder) AsCaller(c, () => { if (Files.WhyNotShare(s.WatchFolder) is { } w) throw new RefusedException(w); Directory.EnumerateFileSystemEntries(s.WatchFolder).Any(); });
                    server.UpdateSettings(s); await site.Apply(); await Reply(ok); return;
                }
                case ("POST", ["printers", "add"]):
                {
                    var bad = new List<string>(); var n = 0;
                    foreach (var k in (await Body<AddPrinterRequest>()).Keys) if (server.Discovery.Get(k) is { } d) try { await server.Printers.Add(d, ct); n++; } catch (Exception e) when (e is IOException or HttpRequestException or Ipp.IppStatusException) { bad.Add($"{d.Name} : {e.Message}"); }
                    Republish(); await Reply(new ApiResult(bad.Count == 0, bad.Count == 0 ? n == 1 ? "Imprimante ajoutée et partagée." : $"{n} imprimantes ajoutées et partagées." : string.Join("\n", bad))); return;
                }
                case ("POST", ["printers", "address"]):
                {
                    var a = await Body<AddByAddressRequest>(); var t = a.Address.Trim(); var known = server.Discovery.List().Select(d => d.Key).ToHashSet(); bool found;
                    if (t.Contains("://")) { t = t.Replace("http://", "ipp://"); found = await server.Discovery.TryIpp(t, a.Name ?? "", "", ct, true); }
                    else { if (!IPAddress.TryParse(t, out var ip)) try { ip = (await Dns.GetHostAddressesAsync(t, System.Net.Sockets.AddressFamily.InterNetwork, ct)).FirstOrDefault(); } catch (System.Net.Sockets.SocketException) { } if (ip is null) throw new RefusedException("Adresse introuvable."); t = ip.ToString(); found = await server.Discovery.TryHost(ip, ct, true); }
                    if (!found) throw new RefusedException("Aucune imprimante sans pilote ne répond à cette adresse. Si elle existe, ajoutez-la d'abord dans Windows.");
                    var d2 = server.Discovery.List().FirstOrDefault(d => d.Target.Contains(t)) ?? throw new RefusedException("Cette imprimante est déjà ajoutée."); if (!d2.Addable) throw new RefusedException(d2.Note);
                    await server.Printers.Add(d2, ct); Republish(); await Reply(new ApiResult(true, $"{d2.Name} ajoutée et partagée.")); return;
                }
                case ("PUT", ["printers", var id]):
                {
                    var n = await Body<PrinterConfig>(); var old = server.Printers.Get(id) ?? throw new RefusedException("Imprimante inconnue."); if (n.Name.Trim().Length is 0 or > 60) throw new RefusedException("Donnez un nom à l'imprimante (60 caractères au plus)."); if (server.Printers.All.Any(x => x.Id != id && x.Name.Equals(n.Name.Trim(), StringComparison.CurrentCultureIgnoreCase))) throw new RefusedException("Une autre imprimante porte déjà ce nom.");
                    server.Printers.Save(old with { Name = n.Name.Trim(), Location = n.Location.Trim(), Enabled = n.Enabled, Shared = n.Shared, InPool = n.InPool, Priority = Math.Clamp(n.Priority, 1, 5), Role = n.Role, ColorOverride = n.ColorOverride, DuplexOverride = n.DuplexOverride, CostMono = Math.Max(0, n.CostMono), CostColor = Math.Max(0, n.CostColor) }); Republish(); await Reply(ok); return;
                }
                case ("DELETE", ["printers", var id]):
                    if (server.Active().Any(j => j.PrinterId == id && j.State is JobState.Processing or JobState.Printing)) throw new RefusedException("Un document s'imprime sur cette imprimante. Attendez la fin ou annulez-le."); var gone = server.Printers.Get(id); server.Printers.Remove(id); if (gone is not null) server.Log("info", "imprimantes", $"{gone.Name} retirée du serveur."); Republish(); await Reply(ok); return;
                case ("POST", ["printers", var id, "test"]): await Reply(new ApiResult(true, "Page d'essai envoyée.", server.SubmitTest(id).Id)); return;
                case ("POST", ["printers", var id, "refresh"]): await server.Printers.RefreshCaps(id, ct); Republish(); await Reply(new ApiResult(true, "Possibilités relues.")); return;
                case ("POST", ["discover"]): await server.Discovery.Run(true, ct); await Reply(ok); return;
                case ("POST", ["ignore"]): { var k = q["key"].ToString(); var on = q["on"] != "0"; st.SetIgnored(k, on); if (on) server.Discovery.Ignored.Add(k); else server.Discovery.Ignored.Remove(k); server.Touch(); await Reply(ok); return; }
                case ("POST", ["jobs", var id]): server.Act(long.Parse(id), await Body<JobAction>()); await Reply(ok); return;
                case ("GET", ["jobs", var id, "preview"]): { var j = server.Find(long.Parse(id)); if (j is null || j.HasPin || server.Preview(j.Id) is not { } png) { c.Response.StatusCode = 404; return; } c.Response.ContentType = "image/png"; await c.Response.Body.WriteAsync(png, ct); return; }
                case ("GET", ["jobs", var id, "log"]): await Reply(st.ReadLog(100, 0, null, long.Parse(id))); return;
                case ("POST", ["submit"]):
                {
                    var name = q["name"].ToString(); var r = Json.Read<SubmitFileRequest>(q["request"].ToString()); var j = server.Create(name, r.User, "pc", "", r.Target, r.Options, r.Pin); await server.Receive(j.Id, c.Request.Body, ct); await Reply(new ApiResult(true, "Document envoyé.", j.Id)); return;
                }
                case ("GET", ["history"]): await Reply(st.History(int.TryParse(q["limit"], out var lim) ? lim : 200, long.TryParse(q["before"], out var bf) ? bf : 0, q["search"], Enum.TryParse<JobState>(q["state"], true, out var js) ? js : null)); return;
                case ("GET", ["stats"]): await Reply(st.Stats()); return;
                case ("GET", ["log"]): await Reply(st.ReadLog(int.TryParse(q["limit"], out var ll) ? ll : 300, 0, q["level"])); return;
                case ("GET", ["people"]): await Reply(st.People().Select(x => x with { PasswordHash = x.PasswordHash.Length > 0 ? "oui" : "", UsedThisMonth = st.PagesOf(x.Name) })); return;
                case ("PUT", ["people"]):
                {
                    var x = await Body<Person>(); x.Name = x.Name.Trim(); if (x.Name.Length is 0 or > 60) throw new RefusedException("Donnez un nom."); var old = st.People().FirstOrDefault(o => o.Id == x.Id); if (st.FindPerson(x.Name) is { } same && same.Id != x.Id) throw new RefusedException("Ce nom existe déjà.");
                    if (x.NewPassword is { Length: > 0 and < 6 }) throw new RefusedException("Le mot de passe doit avoir au moins 6 caractères."); x.PasswordHash = x.NewPassword is { Length: > 0 } np ? Secrets.Hash(np) : old?.PasswordHash ?? "";
                    if (old is not null && old.Name != x.Name) foreach (var f in st.Folders().Where(f => f.Rights.ContainsKey(old.Name))) { f.Rights[x.Name] = f.Rights[old.Name]; f.Rights.Remove(old.Name); st.SaveFolder(f); }
                    await Reply(new ApiResult(true, "", st.SavePerson(x))); return;
                }
                case ("DELETE", ["people", var id]): { var x = st.People().FirstOrDefault(o => o.Id == long.Parse(id)); if (x is not null) { foreach (var f in st.Folders().Where(f => f.Rights.Remove(x.Name))) st.SaveFolder(f); st.DeletePerson(x.Id); } await Reply(ok); return; }
                case ("GET", ["folders"]): await Reply(st.Folders().Select(f => f with { Problem = Problem(f) })); return;
                case ("PUT", ["folders"]):
                {
                    var f = await Body<SharedFolder>(); f.Name = f.Name.Trim(); if (!Files.SafeName(f.Name) || f.Name.Length > 60) throw new RefusedException("Donnez un nom simple au dossier partagé.");
                    if (Files.WhyNotShare(f.Path) is { } w) throw new RefusedException(w); AsCaller(c, () => Directory.EnumerateFileSystemEntries(f.Path).Any()); f.Path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Path)); if (st.Folders().Any(x => x.Id != f.Id && x.Name.Equals(f.Name, StringComparison.CurrentCultureIgnoreCase))) throw new RefusedException("Ce nom existe déjà.");
                    var id = st.SaveFolder(f); server.Log("ok", "fichiers", $"Dossier « {f.Name} » partagé."); await Reply(new ApiResult(true, Problem(f), id)); return;
                }
                case ("DELETE", ["folders", var id]): st.DeleteFolder(long.Parse(id)); await Reply(ok); return;
                case ("GET", ["diagnostics"]): await Reply(await Diagnostics.Run(server, ct)); return;
            }
            await Reply(new ApiResult(false, "Demande inconnue."), 404);
        }
        catch (RefusedException e) { await Reply(new ApiResult(false, e.Message), 400); }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!c.Response.HasStarted) await Reply(new ApiResult(false, e.Message), 500); }
    }

    void Republish() => server.RaiseSettingsChanged();

    static string Problem(SharedFolder f)
    {
        try { if (!Directory.Exists(f.Path)) return "Le dossier n'existe plus, ou le serveur n'y a pas accès."; Directory.EnumerateFileSystemEntries(f.Path).Any(); return ""; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return "Le serveur n'a pas accès à ce dossier."; }
    }
}
