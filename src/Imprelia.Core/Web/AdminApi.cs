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
/// Administration. Tout est permis depuis ce PC, par un canal nomme Windows invisible du reseau. Depuis un autre poste,
/// une personne connectee avec un role en recoit une partie : jamais les dossiers du PC, le reseau, ni les roles.
/// </summary>
public sealed class AdminApi(PrintServer server, PublicSite site, Tunnel tunnel)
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
        _app = b.Build(); _app.Run(c => Route(c, (c.Request.Path.Value ?? "").Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray(), null)); await _app.StartAsync();
    }
    public async Task Stop() { if (_app is { } a) { await a.StopAsync(new CancellationTokenSource(1000).Token); await a.DisposeAsync(); } }

    /// <summary>Le dossier choisi est verifie avec les droits de la personne, pas ceux du service.</summary>
    static void AsCaller(HttpContext c, Action f)
    {
        if (c.Features.Get<IConnectionNamedPipeFeature>()?.NamedPipe is not { } pipe) throw new RefusedException("Demande refusée.");
        Exception? err = null; pipe.RunAsClient(() => { try { f(); } catch (Exception e) { err = e; } }); if (err is not null) throw err is RefusedException ? err : new RefusedException("Vous n'avez pas accès à ce dossier.");
    }

    static bool Allowed(Role r, string m, string[] p) => (m, p) switch
    {
        ("GET", ["live"] or ["history"] or ["history.csv"] or ["stats"] or ["log"] or ["jobs", ..]) or ("POST", ["jobs", _] or ["printers", _, "test"]) => true,
        ("GET", ["people"] or ["diagnostics"] or ["devices"]) or ("PUT", ["people"] or ["settings"] or ["printers", _]) or ("DELETE", ["people", _] or ["printers", _] or ["devices", _]) or ("POST", ["printers", ..] or ["discover"] or ["ignore"] or ["devices"]) => r == Role.Manager,
        _ => false
    };

    /// <summary>Ce qu'un poste distant voit : ni empreintes de codes, ni chemins du PC, ni titre des documents proteges par un code.</summary>
    static Job Safe(Job j, bool remote) => j with { PinHash = j.HasPin ? "oui" : "", OwnerToken = "", File = j.File.Length > 0 ? remote ? "oui" : j.File : "", Name = remote && j.HasPin ? "Document confidentiel" : j.Name };

    public async Task Route(HttpContext c, string[] p, Person? remote)
    {
        Task Reply(object v, int code = 200) { c.Response.StatusCode = code; c.Response.ContentType = "application/json"; return c.Response.WriteAsync(Json.Write(v)); }
        async Task<T> Body<T>() { using var r = new StreamReader(c.Request.Body); return Json.Read<T>(await r.ReadToEndAsync()); }
        var m = c.Request.Method; var q = c.Request.Query; var ct = c.RequestAborted; var st = server.Store; ApiResult ok = new(true);
        try
        {
            if (remote is not null)
            {
                if (!Allowed(remote.Role, m, p)) { await Reply(new ApiResult(false, "Votre rôle ne permet pas cette action."), 403); return; }
                if (m is not "GET" && c.Request.ContentLength > 200_000) throw new RefusedException("Demande trop grande."); c.Items["qui"] = remote.Name;
            }
            switch (m, p)
            {
                case ("GET", ["live"]): await server.WaitChange(long.TryParse(q["since"], out var since) ? since : 0, TimeSpan.FromSeconds(10), ct); { var sn = server.Snapshot(); sn.Jobs = sn.Jobs.Select(j => Safe(j, remote is not null)).ToList(); sn.Settings = sn.Settings with { WebAccessCodeHash = sn.Settings.WebAccessCodeHash.Length > 0 ? "oui" : "" }; if (remote is not null) { sn.Server.DataFolder = ""; sn.Settings.WatchFolder = ""; sn.Settings.SnmpCommunity = ""; sn.Settings.RelayKey = ""; if (remote.Role != Role.Manager) sn.Discovered = []; } await Reply(sn); } return;
                case ("PUT", ["settings"]):
                {
                    var s = await Body<Settings>(); var o = server.Settings;
                    if (remote is not null) { s = o with { Groups = s.Groups, Presets = s.Presets, FairQueue = s.FairQueue, Failover = s.Failover, FailoverForChosenPrinter = s.FailoverForChosenPrinter, FailoverDelaySeconds = s.FailoverDelaySeconds, PartialPolicy = s.PartialPolicy, DetectMono = s.DetectMono, AllowColorDowngrade = s.AllowColorDowngrade, AllowDuplexDowngrade = s.AllowDuplexDowngrade, DefaultMedia = s.DefaultMedia, ServerPaused = s.ServerPaused, Currency = s.Currency, CostMono = s.CostMono, CostColor = s.CostColor, WebRequireLogin = s.WebRequireLogin, MonthlyQuota = s.MonthlyQuota, MaxPagesPerJob = s.MaxPagesPerJob, NewWebAccessCode = null }; server.Log("info", "gestion", $"Réglages modifiés par {remote.Name}."); }
                    else if (s.WebAccessCodeHash == "oui") s.WebAccessCodeHash = o.WebAccessCodeHash;
                    if (s.WatchFolderEnabled && s.WatchFolder != server.Settings.WatchFolder) AsCaller(c, () => { if (Files.WhyNotShare(s.WatchFolder) is { } w) throw new RefusedException(w); Directory.EnumerateFileSystemEntries(s.WatchFolder).Any(); });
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
                    if (server.Active().Any(j => j.PrinterId == id && j.State is JobState.Processing or JobState.Printing)) throw new RefusedException("Un document s'imprime sur cette imprimante. Attendez la fin ou annulez-le."); var gone = server.Printers.Get(id); server.Printers.Remove(id); if (gone is not null) server.Log("info", "imprimantes", $"{gone.Name} retirée du serveur{(remote is null ? "" : " par " + remote.Name)}."); Republish(); await Reply(ok); return;
                case ("POST", ["printers", var id, "test"]): await Reply(new ApiResult(true, "Page d'essai envoyée.", server.SubmitTest(id).Id)); return;
                case ("POST", ["printers", var id, "refresh"]): await server.Printers.RefreshCaps(id, ct); Republish(); await Reply(new ApiResult(true, "Possibilités relues.")); return;
                case ("POST", ["discover"]): await server.Discovery.Run(true, ct); await Reply(ok); return;
                case ("POST", ["ignore"]): { var k = q["key"].ToString(); var on = q["on"] != "0"; st.SetIgnored(k, on); if (on) server.Discovery.Ignored.Add(k); else server.Discovery.Ignored.Remove(k); server.Touch(); await Reply(ok); return; }
                case ("POST", ["jobs", var id]):
                {
                    var a = await Body<JobAction>(); var n = long.Parse(id); var j = server.Find(n) ?? throw new RefusedException("Document introuvable.");
                    if (remote is not null) { if (j.HasPin && a.Action is not "cancel" || j.Hold == HoldReason.Draft) throw new RefusedException("Ce document est protégé par un code : seule la personne qui l'a envoyé peut le retirer."); server.Log("info", "gestion", $"Document {n} : {ActionName(a.Action)} par {remote.Name}.", n); }
                    server.Act(n, a); await Reply(ok); return; }
                case ("GET", ["jobs", var id, "preview"]) when int.TryParse(q["page"], out var pg): { if (await server.PreviewPage(long.Parse(id), pg, ct) is not { } face) { c.Response.StatusCode = 404; return; } c.Response.ContentType = "image/png"; await c.Response.Body.WriteAsync(face, ct); return; }
                case ("GET", ["jobs", var id, "preview"]): { var j = server.Find(long.Parse(id)); if (j is null || j.HasPin || server.Preview(j.Id) is not { } png) { c.Response.StatusCode = 404; return; } c.Response.ContentType = "image/png"; await c.Response.Body.WriteAsync(png, ct); return; }
                case ("GET", ["jobs", var id, "log"]): await Reply(st.ReadLog(100, 0, null, long.Parse(id))); return;
                case ("POST", ["submit"]):
                {
                    var name = q["name"].ToString(); var r = Json.Read<SubmitFileRequest>(q["request"].ToString()); var j = server.Create(name, r.User, "pc", "", r.Target, r.Options, r.Pin, hold: r.Draft ? HoldReason.Draft : HoldReason.None); await server.Receive(j.Id, c.Request.Body, ct); await Reply(new ApiResult(true, "Document envoyé.", j.Id)); return;
                }
                case ("GET", ["history"]): await Reply(Hist(st.History(int.TryParse(q["limit"], out var lim) ? lim : 200, long.TryParse(q["before"], out var bf) ? bf : 0, q["search"], Enum.TryParse<JobState>(q["state"], true, out var js) ? js : null), remote is not null)); return;
                case ("GET", ["history.csv"]):
                {
                    c.Response.ContentType = "text/csv; charset=utf-8"; c.Response.Headers.ContentDisposition = "attachment; filename=historique-impressions.csv"; await c.Response.WriteAsync("\uFEFFDate;Heure;Document;Personne;Imprimante;Etat;Pages;Copies;Faces;Pages couleur;Cout\r\n"); long before = 0; 
                    for (var n = 0; n < 200; n++) { var l = st.History(500, before, "", null); if (l.Count == 0) break; before = l[^1].Id; foreach (var j in Hist(l, remote is not null)) { var t = (j.Finished ?? j.Created).ToLocalTime(); await c.Response.WriteAsync(string.Join(';', t.ToString("yyyy-MM-dd"), t.ToString("HH:mm"), Csv(j.Name), Csv(j.User), Csv(j.PrinterName), Csv(j.StateText), j.Pages, j.Options.Copies, j.Impressions, j.ColorPages, j.Cost.ToString("0.####")) + "\r\n", ct); } }
                    return;
                }
                case ("GET", ["stats"]): { var x = st.Stats(); var sv = st.People().ToDictionary(k => k.Name, k => k.Service, StringComparer.CurrentCultureIgnoreCase); x.Services = x.People.GroupBy(k => sv.GetValueOrDefault(k.Name) is { Length: > 0 } g ? g : "Sans service").Select(g => new NamedStat(g.Key, g.Sum(k => k.Pages), g.Sum(k => k.Jobs), g.Sum(k => k.Cost))).OrderByDescending(k => k.Pages).ToList(); await Reply(x); return; }
                case ("GET", ["backup"]): await Reply(new Backup { Settings = server.Settings, Printers = server.Printers.All.ToList(), People = st.People(), Folders = st.Folders() }); return;
                case ("POST", ["restore"]):
                {
                    var b = await Body<Backup>(); if (b is not { App: "Imprelia", Format: 1 }) throw new RefusedException("Ce fichier n'est pas une sauvegarde d'Imprelia.");
                    server.UpdateSettings(b.Settings with { WatchFolderEnabled = false }); foreach (var x in b.Printers.Where(x => x.Id.Length > 0)) server.Printers.Save(x); foreach (var x in b.People) st.SavePerson(x with { Id = st.FindPerson(x.Name)?.Id ?? 0 });
                    var have = st.Folders(); foreach (var f in b.Folders.Where(f => Files.WhyNotShare(f.Path) is null)) st.SaveFolder(f with { Id = have.FirstOrDefault(h => h.Name.Equals(f.Name, StringComparison.CurrentCultureIgnoreCase))?.Id ?? 0, SmbName = "" });
                    await site.Apply(); Republish(); server.Log("ok", "réglages", $"Sauvegarde du {b.At.ToLocalTime():dd/MM/yyyy} reprise."); await Reply(new ApiResult(true, "Réglages repris.")); return;
                }
                case ("GET", ["log"]): await Reply(st.ReadLog(int.TryParse(q["limit"], out var ll) ? ll : 300, 0, q["level"])); return;
                case ("GET", ["devices"]): await Reply(tunnel.List()); return;
                case ("POST", ["devices"]): { var x = await Body<Device>(); if (remote is not null && st.FindPerson(x.Person) is { Role: not Role.User } r && r.Name != remote.Name) throw new RefusedException("L'accès d'un responsable se crée sur le serveur."); await Reply(new ApiResult(true, tunnel.Invite(x.Person))); return; }
                case ("DELETE", ["devices", var dev]): tunnel.Revoke(dev); await Reply(ok); return;
                case ("GET", ["people"]): await Reply(st.People().Select(x => x with { PasswordHash = x.PasswordHash.Length > 0 ? "oui" : "", UsedThisMonth = st.PagesOf(x.Name) })); return;
                case ("PUT", ["people"]):
                {
                    var x = await Body<Person>(); x.Name = x.Name.Trim(); if (x.Name.Length is 0 or > 60) throw new RefusedException("Donnez un nom."); var old = st.People().FirstOrDefault(o => o.Id == x.Id);
                    if (remote is not null)
                    {
                        // Les roles se donnent uniquement sur le serveur, et un responsable ne touche pas au compte d'un autre.
                        if (old is { Role: not Role.User } && !old.Name.Equals(remote.Name, StringComparison.CurrentCultureIgnoreCase)) throw new RefusedException("Ce compte de responsable se modifie sur le serveur."); x.Role = old?.Role ?? Role.User; if (old is { Role: not Role.User }) x.Name = old.Name;
                    }
                    if (x.Role != Role.User && x.NewPassword is null or "" && string.IsNullOrEmpty(old?.PasswordHash)) throw new RefusedException("Un responsable doit avoir un mot de passe.");
                    if (st.FindPerson(x.Name) is { } same && same.Id != x.Id) throw new RefusedException("Ce nom existe déjà.");
                    if (x.NewPassword is { Length: > 0 } pw && pw.Length < (x.Role == Role.User ? 6 : 10)) throw new RefusedException(x.Role == Role.User ? "Le mot de passe doit avoir au moins 6 caractères." : "Le mot de passe d'un responsable doit avoir au moins 10 caractères."); x.PasswordHash = x.NewPassword is { Length: > 0 } np ? Secrets.Hash(np) : old?.PasswordHash ?? "";
                    if (old is not null && old.Name != x.Name) foreach (var f in st.Folders().Where(f => f.Rights.ContainsKey(old.Name))) { f.Rights[x.Name] = f.Rights[old.Name]; f.Rights.Remove(old.Name); st.SaveFolder(f); }
                    await Reply(new ApiResult(true, "", st.SavePerson(x))); return;
                }
                case ("DELETE", ["people", var id]): { var x = st.People().FirstOrDefault(o => o.Id == long.Parse(id)); if (remote is not null && x is { Role: not Role.User }) throw new RefusedException("Ce compte de responsable se retire sur le serveur."); if (x is not null) { foreach (var f in st.Folders().Where(f => f.Rights.Remove(x.Name))) st.SaveFolder(f); st.DeletePerson(x.Id); } await Reply(ok); return; }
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

    static IEnumerable<Job> Hist(IEnumerable<Job> l, bool remote) => l.Select(j => Safe(j, remote));
    static string ActionName(string a) => a switch { "cancel" => "annulé", "hold" => "mis en attente", "release" => "libéré", "priority" => "priorité changée", "move" => "changé d'imprimante", "reprint" => "réimprimé", "retry" => "relancé", "resume-from" => "repris", "finish" => "terminé", "now" => "avancé", _ => "modifié" };
    /// <summary>Un titre de document ne doit pas pouvoir devenir une formule dans le tableur.</summary>
    static string Csv(string s) => "\"" + (s.Length > 0 && "=+-@\t\r".Contains(s[0]) ? "'" + s : s).Replace("\"", "\"\"") + "\"";

    void Republish() => server.RaiseSettingsChanged();

    static string Problem(SharedFolder f)
    {
        try { if (!Directory.Exists(f.Path)) return "Le dossier n'existe plus, ou le serveur n'y a pas accès."; Directory.EnumerateFileSystemEntries(f.Path).Any(); return ""; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return "Le serveur n'a pas accès à ce dossier."; }
    }
}
