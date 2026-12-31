using System.Net;
using System.Runtime.InteropServices;
using Imprelia.Ipp;
using Imprelia.Net;
using Imprelia.Printing;

namespace Imprelia.Host;

/// <summary>Verification complete, en mots simples, avec la reparation proposee quand elle existe.</summary>
public static class Diagnostics
{
    public static async Task<List<DiagnosticItem>> Run(PrintServer s, CancellationToken ct)
    {
        var l = new List<DiagnosticItem>(); void Add(string key, string title, string level, string detail, string fix = "", string label = "") => l.Add(new DiagnosticItem { Key = key, Title = title, Level = level, Detail = detail, Fix = fix, FixLabel = label });
        var i = s.Info();
        Add("service", "Fonctionnement permanent", s.AsService ? "ok" : "attention", s.AsService ? "Le serveur démarre avec Windows, même sans session ouverte, et se relance seul après un arrêt." : "Le serveur tourne dans une fenêtre : il s'arrêtera avec elle. Installez-le pour qu'il démarre avec Windows.");
        Add("spouleur", "Spouleur Windows", s.Printers.SpoolerUp ? "ok" : "erreur", s.Printers.SpoolerUp ? "Il répond normalement." : "Il est arrêté : les imprimantes USB ne peuvent pas imprimer.", s.Printers.SpoolerUp ? "" : "spooler", "Relancer le spouleur");
        Add("ports", "Ports du réseau", i.PortProblem.Length > 0 ? "attention" : "ok", i.PortProblem.Length > 0 ? i.PortProblem : $"Imprimantes sur le port {i.IppPort}, page web sur le port {i.WebPort}.");

        var used = Interfaces.Used(s.Settings);
        if (s.Settings.InternetAccess) Add("internet", "Impression par Internet", i.InternetReady ? "ok" : "attention", i.InternetReady ? "Le serveur est relié. Seuls les appareils autorisés peuvent imprimer." : i.InternetProblem.Length > 0 ? i.InternetProblem : "Indiquez l'adresse du relais dans les réglages.");
        if (s.Settings.RemoteManagement) Add("gestion", "Gestion à distance", i.ManageUrl.Length > 0 ? "ok" : "attention", i.ManageUrl.Length > 0 ? $"Les responsables se connectent sur {i.ManageUrl}." : s.HttpsInfo?.Invoke().Problem ?? "Indisponible.");
        if (used.Count == 0) Add("reseau", "Connexion au réseau", "erreur", "Ce PC n'est relié à aucun réseau : aucun autre appareil ne peut imprimer.");
        else
        {
            var ip = s.PreferredAddress(); string? err = null;
            try { using var c = new IppClient($"ipp://{ip}:{i.IppPort}/{IppServer.SmartPath}", TimeSpan.FromSeconds(4)); await c.PrinterAttributes(ct); } catch (Exception e) when (!ct.IsCancellationRequested) { err = e.Message; }
            Add("reseau", "Connexion au réseau", err is null ? "ok" : "erreur", err is null ? $"L'imprimante répond sur {string.Join(", ", used.Select(u => $"{u.Address} ({u.Name})"))}." : $"L'imprimante ne répond pas sur {ip} : {err}");
        }
        Add("annonce", "Visible des téléphones", !s.Settings.AnnounceOnNetwork ? "attention" : s.Mdns.Running ? "ok" : "erreur", !s.Settings.AnnounceOnNetwork ? "L'annonce est coupée dans les réglages." : s.Mdns.Running ? "L'imprimante est annoncée aux téléphones et aux PC du même réseau." : "L'annonce n'a pas pu démarrer.");

        var (profile, fw) = await Task.Run(() => (PublicNetworks(), Firewall())).WaitAsync(TimeSpan.FromSeconds(10), ct).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : (null, null), CancellationToken.None);
        if (fw is not null) Add("parefeu", "Pare-feu Windows", fw.Value ? "ok" : "erreur", fw.Value ? "Les autres appareils sont autorisés à joindre le serveur." : "Le pare-feu bloque les autres appareils : ils ne verront pas l'imprimante.", fw.Value ? "" : "firewall", "Autoriser dans le pare-feu");
        if (profile is { Count: > 0 }) Add("profil", "Type de réseau", "info", $"Windows considère « {string.Join(", ", profile)} » comme un réseau public. L'impression y fonctionne, mais le partage de dossiers Windows y est bloqué.", "network", "Ouvrir les réglages réseau");

        var all = s.Printers.All.ToList();
        if (all.Count == 0) Add("imprimantes", "Imprimantes", "attention", "Aucune imprimante n'est encore ajoutée.");
        else
        {
            var bad = all.Where(p => p.Enabled && !Router.IsUsable(s.Printers.Live(p.Id))).ToList(); Add("imprimantes", "Imprimantes", bad.Count == all.Count ? "erreur" : bad.Count > 0 ? "attention" : "ok", bad.Count == 0 ? $"{all.Count} prête(s)." : string.Join("\n", bad.Select(p => $"{p.Name} : {s.Printers.Live(p.Id).Message.ToLowerInvariant()}")));
            if (!all.Any(p => p.Enabled && p.InPool)) Add("groupe", "Choix automatique", "erreur", "Aucune imprimante n'y participe : les documents envoyés à l'imprimante intelligente attendront.");
        }
        Add("disque", "Place sur le disque", i.FreeDiskGb < 0.5 ? "erreur" : i.FreeDiskGb < 2 ? "attention" : "ok", $"{i.FreeDiskGb:0.0} Go libres pour la file d'attente.");
        Add("memoire", "Mémoire utilisée", i.MemoryMb > 800 ? "attention" : "ok", $"{i.MemoryMb} Mo.");
        return l;
    }

    static List<string>? PublicNetworks()
    {
        try
        {
            dynamic m = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!; var l = new List<string>(); foreach (var n in m.GetNetworks(1)) if ((int)n.GetCategory() == 0) l.Add((string)n.GetName());
            return l;
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException) { return null; }
    }

    public const string RuleName = "Imprelia";
    static bool? Firewall()
    {
        try
        {
            dynamic f = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!; try { dynamic r = f.Rules.Item(RuleName); return (bool)r.Enabled; } catch (Exception e) when (e is COMException or FileNotFoundException) { return !(bool)f.FirewallEnabled[(int)f.CurrentProfileTypes & -(int)f.CurrentProfileTypes]; }
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException or FileNotFoundException) { return null; }
    }
}
