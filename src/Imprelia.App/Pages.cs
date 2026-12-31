using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Imprelia.App;

/// <summary>Accueil : la salle d'impression, l'avancement, et ce qui demande une action.</summary>
public sealed class HomePage : PageView
{
    readonly Scene _scene = new(); readonly StackPanel _runs = new(), _todo = new(); readonly Flow _kpi = new() { Min = 150 }; readonly Dictionary<long, (TextBlock n, TextBlock st, Border bar)> _live = []; string _k = "";
    public override UIElement Tools() => U.H(10, U.B("Coller", App.Paste, false, "\uE77F").Tip("Imprimer ce qui est copié : image, texte ou fichiers (Ctrl + V)"), U.B("Imprimer un fichier", App.PickFiles, true, "\uE749"));
    public HomePage() { Add(_scene, _runs, _kpi, _todo); }
    /// <summary>La scene laisse toujours voir la suite de la page.</summary>
    public void Room(double w, double h) => _scene.Height = Math.Clamp(Math.Min(h * .42, w * .5), 170, 340);
    protected override void Draw(Snapshot s) { }
    public override void Update(Snapshot s, bool force = false)
    {
        _scene.Show(s); var l = s.Jobs.Where(j => !j.Finalized && j.State is not JobState.Held).OrderByDescending(j => j.State is JobState.Printing or JobState.Processing).ThenByDescending(j => j.State == JobState.Attention).ThenBy(j => j.Id).Take(5).ToList();
        var key = string.Join(',', l.Select(j => $"{j.Id}{j.State}")); if (key != _k || force) { _k = key; _live.Clear(); _runs.Children.Clear(); foreach (var j in l) _runs.Children.Add(Run(j).M(0, _runs.Children.Count > 0 ? 10 : 0)); if (l.Count == 0) _runs.Children.Add(Idle(s)); }
        foreach (var j in l) if (_live.TryGetValue(j.Id, out var r)) { var t = Math.Max(1, j.Impressions); r.n.Text = $"{U.N(Math.Min(t, j.PagesPrinted))} sur {U.N(t)}"; r.st.Text = j.StateText; U.Slide(r.bar, (double)j.PagesPrinted / t); }
        _kpi.Children.Clear(); foreach (var (v, t) in new[] { (U.N(s.PagesToday), "faces aujourd'hui"), (U.N(s.PagesMonth), "faces ce mois"), (U.N(s.Jobs.Count(j => j.State == JobState.Queued)), "documents en attente"), ($"{s.Printers.Count(p => p.Config.Enabled && p.Live.Status is PrinterStatus.Ready or PrinterStatus.Printing or PrinterStatus.Warning)} / {s.Printers.Count(p => p.Config.Enabled)}", "imprimantes prêtes") }) _kpi.Children.Add(U.Card(U.V(0, U.T(v, 26, true).One(), U.T(t, 13, false, U.Soft)))); if (s.CostMonth > 0) _kpi.Children.Add(U.Card(U.V(0, U.T($"{s.CostMonth:#,0.##} {s.Settings.Currency}", 26, true).One(), U.T("coût du mois", 13, false, U.Soft)))); Todo(s);
    }
    static FrameworkElement Idle(Snapshot s) => U.Card(U.Cols("auto * auto", U.Glyph("\uE8A5", 30, U.Blue).M(2, 0, 16), U.V(2, U.T(s.Printers.Count == 0 ? "Ajoutez votre première imprimante" : "Aucune impression en cours", 16, true), U.T(s.Printers.Count == 0 ? "Imprelia cherche celles qui sont branchées ou présentes sur le réseau." : "Déposez un document ici, ou imprimez depuis n'importe quelle application en choisissant Imprelia.", 14, false, U.Soft)), s.Printers.Count == 0 ? U.B("Voir les imprimantes", () => Main.I!.Go("printers"), true).M(14) : null));
    FrameworkElement Run(Job j)
    {
        var n = U.T("", 24, true).One(); var st = U.T(j.StateText, 14, false, U.StateBrush(j.State)); var bar = U.Bar(0); _live[j.Id] = (n, st, bar); var work = j.State is JobState.Printing or JobState.Processing; return U.Card(U.Cols("auto * auto auto", U.Kind(j.Kind, 46).M(0, 0, 16), U.V(3, U.T(j.HasPin ? "Document confidentiel" : j.Name, 16, true).One(), U.H(6, U.T(j.User, 13, false, U.Soft), U.T("·", 13, false, U.Soft), st), bar.M(0, 6)), U.V(0, n, U.T(work ? "pages" : "", 12.5, false, U.Soft).With(t => t.HorizontalAlignment = HorizontalAlignment.Right)).M(22, 0, 14), U.B("", () => QueuePage.Cancel(j), false, "\uE711").Tip("Annuler cette impression")));
    }
    void Todo(Snapshot s)
    {
        _todo.Children.Clear(); if (Updates.Banner() is { } up) _todo.Children.Add(up); void Line(string glyph, string brush, string t, string b, Action go) => _todo.Children.Add(U.Card(U.Cols("auto * auto", U.Glyph(glyph, 20, brush).M(0, 0, 14), U.T(t), U.B(b, go).M(12))).M(0, _todo.Children.Count > 0 ? 8 : 0));
        foreach (var j in s.Jobs.Where(j => j.State == JobState.Attention).Take(3)) Line("\uE7BA", U.Bad, $"{(j.HasPin ? "Un document confidentiel" : j.Name)} attend votre décision. {j.StateText}", "Décider", () => Main.I!.Go("queue")); foreach (var p in s.Printers.Where(p => p.Config.Enabled && p.Live.Status is PrinterStatus.Error or PrinterStatus.Offline).Take(4)) Line("\uE7BA", U.Warn, $"{p.Config.Name} : {p.Live.Message.ToLowerInvariant()}", "Voir", () => Main.I!.Go("printers"));
        foreach (var p in s.Printers) if (p.Live.Supplies.Where(x => x.Level is >= 0 and <= 10).ToList() is { Count: > 0 } low) Line("\uE7BA", U.Warn, $"{p.Config.Name} : {string.Join(", ", low.Select(x => $"{x.Name.ToLowerInvariant()} {x.Level} %"))}", "Voir", () => Main.I!.Go("printers")); var add = s.Discovered.Count(d => d.Addable && !d.Ignored); if (add > 0) Line("\uE710", U.Blue, add == 1 ? "1 imprimante trouvée peut être ajoutée." : $"{add} imprimantes trouvées peuvent être ajoutées.", "Ajouter", () => Main.I!.Go("printers")); if (s.Server.PortProblem.Length > 0) Line("\uE7BA", U.Warn, s.Server.PortProblem, "Diagnostic", () => Main.I!.Go("health"));
    }
}

/// <summary>File d'attente : tout ce qui est en cours, en attente ou vient de finir.</summary>
public sealed class QueuePage : PageView
{
    readonly Dictionary<long, (TextBlock n, TextBlock st, Border bar)> _live = [];
    public override UIElement Tools() => U.H(10, U.B(Api.Now.Settings.ServerPaused ? "Reprendre" : "Mettre en pause", async () => { await Api.Put("settings", Api.Now.Settings with { ServerPaused = !Api.Now.Settings.ServerPaused }); await Task.Delay(300); Main.I!.Go("queue"); }, false, Api.Now.Settings.ServerPaused ? "\uE768" : "\uE769"), U.B("Imprimer un fichier", App.PickFiles, true, "\uE749"));
    protected override object Key(Snapshot s) => s.Jobs.Select(j => new { j.Id, j.State, j.PrinterId, j.Target, j.Priority, a = j.PagesPrinted > 0 }).ToList();
    public override void Update(Snapshot s, bool force = false) { base.Update(s, force); foreach (var j in s.Jobs) if (_live.TryGetValue(j.Id, out var r)) { var t = Math.Max(1, j.Impressions); r.n.Text = j.State is JobState.Printing or JobState.Processing or JobState.Attention ? $"{Math.Min(t, j.PagesPrinted)} sur {t}" : j.Pages > 0 ? U.Pl(j.Impressions, "face") : ""; r.st.Text = j.StateText; U.Slide(r.bar, (double)j.PagesPrinted / t); } }
    protected override void Draw(Snapshot s)
    {
        _live.Clear(); var live = s.Jobs.Where(j => !j.Finalized).OrderByDescending(j => j.State is JobState.Printing or JobState.Processing).ThenByDescending(j => j.Priority).ThenBy(j => j.Id).ToList(); var done = s.Jobs.Where(j => j.Finalized).OrderByDescending(j => j.Finished).ToList();
        if (live.Count == 0) Add(U.Empty("\uE8FD", "La file est vide", "Les documents envoyés depuis les ordinateurs et les téléphones apparaîtront ici.", U.B("Imprimer un fichier", App.PickFiles, true))); foreach (var j in live) Add(Row(j, s).M(0, Children.Count > 0 ? 10 : 0)); if (done.Count > 0) { Add(U.T("Terminés récemment", 17, true).M(0, 26, 0, 0)); foreach (var j in done) Add(Row(j, s).M(0, 10)); }
    }
    static Task Act(Job j, JobAction a) => Api.Post($"jobs/{j.Id}", a); static Task Act(Job j, string a, int? v = null) => Act(j, new JobAction { Action = a, Value = v });
    public static async Task Cancel(Job j) { if (await Main.Ask("Annuler cette impression ?", $"{(j.HasPin ? "Document confidentiel" : j.Name)}, de {j.User}. {(j.PagesPrinted > 0 ? $"{U.Pl(j.PagesPrinted, "page")} déjà sortie{(j.PagesPrinted > 1 ? "s" : "")}." : "Rien n'est encore sorti.")}", "Annuler l'impression", true)) await Act(j, "cancel"); }
    FrameworkElement Row(Job j, Snapshot s)
    {
        var n = U.T("", 15, true).One(); var st = U.T(j.StateText, 14, false, U.StateBrush(j.State)); var bar = U.Bar(0); _live[j.Id] = (n, st, bar); var run = j.State is JobState.Printing or JobState.Processing; bar.Visibility = run ? Visibility.Visible : Visibility.Collapsed; var where = j.PrinterName.Length > 0 ? j.PrinterName : j.Target.Length == 0 ? "Choix automatique" : s.Printers.FirstOrDefault(p => p.Config.Id == j.Target)?.Config.Name ?? s.Settings.Groups.FirstOrDefault(g => PrinterGroup.Prefix + g.Id == j.Target)?.Name ?? "";
        var b = new List<UIElement?>(); if (j.State == JobState.Attention) { if (j.Pages > 0 && j.PagesPrinted > 0 && j.PagesPrinted < j.Pages) b.Add(U.B($"Reprendre à la page {j.PagesPrinted + 1}", () => Act(j, "resume-from", j.PagesPrinted + 1), true)); b.Add(U.B("Tout réimprimer", () => Act(j, "retry"))); b.Add(U.B("C'est bien sorti", () => Act(j, "finish"))); } if (j.State == JobState.Held && j.Hold == HoldReason.Draft) b.Add(U.B("Aperçu et réglages", () => new Compose([(j.Id, j.Name)]).Show(), true)); else if (j.State == JobState.Held && !j.HasPin) b.Add(U.B("Imprimer", () => Act(j, "release"), true)); if (j.State == JobState.Queued && j.NotBefore > DateTime.UtcNow) b.Add(U.B("Maintenant", () => Act(j, "now")));
        var m = new ContextMenu(); void I(string t, Func<Task> f) { var i = new MenuItem { Header = t }; i.Click += async (_, _) => { try { await f(); } catch (ApiException e) { Main.Toast(e.Message, true); } }; m.Items.Add(i); }
        if (j.State == JobState.Queued) { I(j.Priority > 50 ? "Remettre à son tour" : "Faire passer en premier", () => Act(j, "priority", j.Priority > 50 ? 50 : 90)); I("Mettre en attente", () => Act(j, "hold")); } if (!j.Finalized && j.Hold != HoldReason.Draft) { var to = new MenuItem { Header = "Envoyer vers" }; foreach (var (id, t) in s.Settings.Groups.Select(g => (PrinterGroup.Prefix + g.Id, g.Name)).Concat(s.Printers.Where(p => p.Config.Enabled).Select(p => (p.Config.Id, p.Config.Name))).Prepend(("", "Choix automatique"))) { var i = new MenuItem { Header = t, IsChecked = j.Target == id }; i.Click += async (_, _) => { try { await Act(j, new JobAction { Action = "move", PrinterId = id }); } catch (ApiException e) { Main.Toast(e.Message, true); } }; to.Items.Add(i); } m.Items.Add(to); } if (j.Finalized && j.File.Length > 0 && !j.HasPin) I("Imprimer de nouveau", () => Act(j, "reprint")); I("Détails", () => Details(j)); if (!j.Finalized) I("Annuler", () => Cancel(j)); var more = U.B("", () => { }, false, "\uE712").Tip("Autres actions"); more.Click += (_, _) => { m.PlacementTarget = more; m.IsOpen = true; };
        return U.Card(U.Cols("auto * auto auto", U.Kind(j.Kind, 42).M(0, 0, 16), U.V(3, U.T(j.HasPin ? "Document confidentiel" : j.Name, 15, true).One(), st, U.T(string.Join("  ·  ", new[] { j.User, where, U.When(j.Created), j.Priority > 50 ? "prioritaire" : "" }.Where(x => x.Length > 0)), 13, false, U.Soft).One(), bar.M(0, 6)), n.M(16, 0, 14), U.H(8, [.. b, more])));
    }
    static async Task Details(Job j)
    {
        var log = await Api.Get<List<LogEntry>>($"jobs/{j.Id}/log"); var pic = j.HasPreview && !j.HasPin ? await Api.Picture($"jobs/{j.Id}/preview") : null; var o = j.Options; var l = new List<string> { $"{U.Pl(j.Pages, "page")}, {U.Pl(j.Options.Copies, "copie")}, {(j.ColorPages > 0 && o.Color != ColorMode.Mono ? "couleur" : "noir et blanc")}" }; if (o.Media.Length > 0) l.Add("Papier " + Names.Paper(o.Media)); if (j.ChoiceText.Length > 0) l.Add(j.ChoiceText); if (j.Cost > 0) l.Add($"Coût : {j.Cost:#,0.##} {Api.Now.Settings.Currency}"); foreach (var a in j.Attempts) l.Add($"{U.When(a.At)} : {a.PrinterName}{(a.Result.Length > 0 ? ", " + a.Result : "")}{(a.Why.Length > 0 ? $" ({a.Why})" : "")}");
        await Main.I!.Box(j.HasPin ? "Document confidentiel" : j.Name, U.V(14, pic is null ? null : new Border { Child = new Image { Source = pic, MaxHeight = 260 }, BorderBrush = U.Hex("#C3CEDD"), BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Left }, U.V(4, [.. l.Select(x => (UIElement)U.T(x))]), log.Count > 0 ? U.V(4, [U.T("Journal", 15, true), .. log.Select(x => (UIElement)U.T($"{U.When(x.At)}  {x.Message}", 13, false, U.Soft))]) : null), "Fermer", null, false, 580);
    }
}

/// <summary>Imprimantes : trouvees automatiquement, ajoutees en un clic.</summary>
public sealed class PrintersPage : PageView
{
    public override UIElement Tools() => U.H(10, U.B("Par adresse", async () => { var a = ""; await Main.I!.Box("Ajouter par adresse", U.V(12, U.T("L'adresse est affichée dans le menu réseau de l'imprimante.", 14, false, U.Soft), U.F("Adresse, par exemple 192.168.1.50", U.Box("", v => a = v))), "Ajouter", async () => Main.Toast((await Api.Post("printers/address", new AddByAddressRequest(a, null))).Message)); }), U.B("Chercher", async () => { await Api.Post("discover"); Main.Toast("Recherche terminée."); }, false, "\uE72C"));
    protected override object Key(Snapshot s) => new { p = s.Printers.Select(p => new { p.Config, p.Live.Status, p.Live.Message, p.Live.Supplies, p.PagesToday }), s.Discovered.Count, d = s.Discovered.Select(d => new { d.Key, d.Addable, d.Ignored, d.Note }), s.Scanning };
    protected override void Draw(Snapshot s)
    {
        var fresh = s.Discovered.Where(d => !d.Ignored).ToList(); var can = fresh.Where(d => d.Addable).ToList(); if (fresh.Count > 0 || s.Scanning) Add(U.Card(U.V(6, [U.Cols("* auto", U.T(can.Count == 0 ? "Imprimantes trouvées" : can.Count == 1 ? "1 imprimante prête à être ajoutée" : $"{can.Count} imprimantes prêtes à être ajoutées", 17, true), can.Count > 1 ? U.B("Tout ajouter", () => Join(can), true) : null), s.Scanning ? new ProgressBar { IsIndeterminate = true, Height = 3 } : null, .. fresh.Select(Found)])));
        if (s.Printers.Count == 0 && fresh.Count == 0) Add(U.Empty("\uE749", "Aucune imprimante pour l'instant", "Branchez une imprimante en USB, ou allumez une imprimante du réseau : elle apparaîtra ici toute seule.", U.B("Chercher maintenant", async () => await Api.Post("discover"), true))); var f = new Flow { Min = 380, Gap = 16 }; foreach (var p in s.Printers) f.Children.Add(Card(p)); if (s.Printers.Count > 0) Add(f);
    }
    static async Task Join(List<DiscoveredPrinter> l) { Main.Toast("Lecture des possibilités de l'imprimante."); Main.Toast((await Api.Post("printers/add", new AddPrinterRequest(l.Select(d => d.Key).ToList()))).Message); }
    static UIElement Found(DiscoveredPrinter d) => U.Cols("auto * auto", U.Glyph(d.Connection.Contains("USB") ? "\uE88E" : "\uE968", 20, U.Blue).M(0, 0, 14), U.V(1, U.T(d.Name, 15, true), U.T(d.Addable ? string.Join(", ", new[] { d.Connection, d.Color ? "couleur" : "", d.Duplex ? "recto verso" : "" }.Where(x => x.Length > 0)) : d.Note, 13, false, U.Soft)), U.H(8, U.B("", async () => { await Api.Post($"ignore?key={Uri.EscapeDataString(d.Key)}&on=1"); }, false, "\uE711").Tip("Ne plus proposer"), d.Addable ? U.B("Ajouter", () => Join([d]), true) : null)).M(0, 10);
    static UIElement Card(PrinterView p)
    {
        var c = p.Config; var b = U.StatusBrush(p.Live.Status); var ink = p.Live.Supplies.Select(x => (UIElement)U.Cols("120 * 46", U.T(x.Name, 13, false, U.Soft).One(), U.Bar(Math.Max(0, x.Level) / 100.0, Ink(x)).M(8, 0, 8), U.T(x.Level < 0 ? "?" : $"{x.Level} %", 13).With(t => t.HorizontalAlignment = HorizontalAlignment.Right))); async Task Put(PrinterConfig n) => await Api.Put($"printers/{c.Id}", n);
        return U.Card(U.V(12, [U.Cols("auto * auto", U.Dot(b, 12).M(0, 0, 12), U.V(1, U.T(c.Name, 17, true).One(), U.T(p.Live.Message, 14, false, b == U.Ok ? U.Soft : b)), U.B("", () => Edit(p), false, "\uE713").Tip("Régler cette imprimante")), U.T(string.Join("  ·  ", new[] { c.Connection, c.Location, c.CanColor ? "couleur" : "noir et blanc", c.CanDuplex ? "recto verso" : "", $"{U.N(p.PagesToday)} aujourd'hui" }.Where(x => x.Length > 0)), 13, false, U.Soft), p.Live.Supplies.Count > 0 ? U.V(6, [.. ink]) : null, U.Wrap(U.Chk("En service", c.Enabled, v => Try(() => Put(c with { Enabled = v }))).With(x => x.MinWidth = 110), U.Chk("Choix automatique", c.InPool, v => Try(() => Put(c with { InPool = v }))).With(x => x.MinWidth = 150), U.Chk("Visible par son nom", c.Shared, v => Try(() => Put(c with { Shared = v })))), U.H(8, U.B("Page d'essai", async () => { await Api.Post($"printers/{c.Id}/test"); Main.Toast("Page d'essai envoyée."); }))]));
    }
    static async void Try(Func<Task> f) { try { await f(); } catch (ApiException e) { Main.Toast(e.Message, true); } }
    static Brush? Ink(Supply x) { try { return x.Color.Length > 1 && ((SolidColorBrush)U.Hex(x.Color)).Color is { } c ? c.R + c.G + c.B < 200 ? U.Hex("#66728A") : U.Hex(x.Color) : null; } catch (FormatException) { return null; } }
    static async Task Edit(PrinterView p)
    {
        var c = p.Config with { }; var ok = await Main.I!.Box(c.Name, U.V(16, U.Fields(U.F("Nom", U.Box(c.Name, v => c.Name = v)), U.F("Emplacement", U.Box(c.Location, v => c.Location = v)), U.F("Ordre de préférence", U.Pick([(5, "En premier"), (4, "Haute"), (3, "Normale"), (2, "Basse"), (1, "En dernier")], c.Priority, v => c.Priority = v)), U.F("Usage", U.Pick([("standard", "Tous les documents"), ("brouillon", "Surtout les brouillons"), ("photo", "Surtout les photos"), ("tickets", "Tickets")], c.Role, v => c.Role = v)), U.F("Couleur", U.Pick([((bool?)null, p.Config.Caps.Color ? "Détectée : oui" : "Détectée : non"), (true, "Oui"), (false, "Non, toujours en noir")], c.ColorOverride, v => c.ColorOverride = v)), U.F("Recto verso", U.Pick([((bool?)null, p.Config.Caps.Duplex ? "Détecté : oui" : "Détecté : non"), (true, "Oui"), (false, "Non")], c.DuplexOverride, v => c.DuplexOverride = v)), U.F("Coût d'une face noire", U.Num(c.CostMono, v => c.CostMono = v)), U.F("Coût d'une face couleur", U.Num(c.CostColor, v => c.CostColor = v))), U.T($"Modèle : {c.Caps.Model}\nAdresse pour les autres appareils : {p.IppUrl}\nTotal imprimé : {U.N(p.PagesTotal)} faces", 13, false, U.Soft), U.Wrap(U.B("Relire ses possibilités", async () => Main.Toast((await Api.Post($"printers/{c.Id}/refresh")).Message)), U.B("Retirer du serveur", async () => { if (await Main.Ask($"Retirer {p.Config.Name} ?", "Elle restera installée dans Windows. Vous pourrez l'ajouter de nouveau.", "Retirer", true)) await Api.Delete($"printers/{c.Id}"); }))), "Enregistrer", () => Api.Put($"printers/{c.Id}", c), false, 640); if (ok) Main.Toast("Enregistré.");
    }
}

/// <summary>Historique, statistiques et journal.</summary>
public sealed class HistoryPage : PageView
{
    string _part = "stats", _find = "";
    public override UIElement Tools() => U.B("Exporter pour Excel", async () => { var d = new Microsoft.Win32.SaveFileDialog { FileName = $"historique-{DateTime.Today:yyyy-MM-dd}.csv", Filter = "Tableau CSV|*.csv" }; if (d.ShowDialog() == true) { await Api.Save("history.csv", d.FileName); Main.Toast("Historique enregistré."); } }, false, "\uE74E");
    public override void Open(string p) => _part = p;
    protected override async void Draw(Snapshot s)
    {
        Add(Tabs([("stats", "Statistiques"), ("list", "Documents"), ("log", "Journal")], _part, k => { _part = k; Redraw(); })); var box = new StackPanel(); Add(box); var part = _part;
        try
        {
            if (part == "stats") { var x = await Api.Get<Stats>("stats"); if (part != _part) return; Stat(box, x, s); }
            else if (part == "log") { var l = await Api.Get<List<LogEntry>>("log?limit=400"); box.Children.Add(U.Card(U.V(0, [.. l.Select(x => (UIElement)U.Cols("96 auto *", U.T(U.When(x.At), 13, false, U.Soft), U.Dot(x.Level switch { "ok" => U.Ok, "attention" => U.Warn, "erreur" => U.Bad, _ => U.Faint }, 8).M(0, 0, 12), U.T(x.Message)).M(0, 5, 0, 5))]))); }
            else
            {
                var list = new StackPanel(); var q = new TextBox { Text = _find, Padding = new(10, 8, 10, 8) }; System.Windows.Automation.AutomationProperties.SetName(q, "Rechercher"); async Task Load() { var l = await Api.Get<List<Job>>($"history?limit=200&search={Uri.EscapeDataString(_find)}"); list.Children.Clear(); foreach (var j in l) list.Children.Add(U.Cols("auto 2* * * auto", U.Kind(j.Kind, 26).M(0, 0, 12), U.V(0, U.T(j.HasPin ? "Document confidentiel" : j.Name).One(), U.T(U.When(j.Finished ?? j.Created), 12.5, false, U.Soft)), U.T(j.User, 14, false, U.Soft).One(), U.T(j.State == JobState.Completed ? j.PrinterName : j.StateText, 14, false, U.StateBrush(j.State)).One(), U.T(U.Pl(j.Impressions, "face"), 14).M(12)).M(0, 7, 0, 7)); if (l.Count == 0) list.Children.Add(U.T("Aucun document ne correspond.", 14, false, U.Soft)); }
                q.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { _find = q.Text; try { await Load(); } catch (ApiException x) { Main.Toast(x.Message, true); } } }; box.Children.Add(U.Card(U.V(14, U.Cols("* auto", q, U.B("Rechercher", async () => { _find = q.Text; await Load(); }).M(10)), list))); await Load();
            }
        }
        catch (ApiException e) { box.Children.Add(U.T(e.Message)); }
    }
    public static Border Tabs((string k, string t)[] l, string cur, Action<string> go) { var p = new WrapPanel(); foreach (var (k, t) in l) { var b = new Button { Content = new TextBlock { Text = t, FontWeight = k == cur ? FontWeights.SemiBold : FontWeights.Normal }, Padding = new(16, 8, 16, 8), Margin = new(0, 0, 4, 0), BorderThickness = new(0) }; if (k == cur) b.SetResourceReference(BackgroundProperty, "ImpSoft"); else b.Background = Brushes.Transparent; b.Click += (_, _) => go(k); p.Children.Add(b); } return new Border { Child = p, HorizontalAlignment = HorizontalAlignment.Left, Padding = new(4), CornerRadius = new(10), BorderThickness = new(1) }.With(b => { b.SetResourceReference(Border.BackgroundProperty, "ImpCard"); b.SetResourceReference(Border.BorderBrushProperty, "ImpLine"); }); }
    static void Stat(StackPanel box, Stats x, Snapshot s)
    {
        string Money(decimal v) => v > 0 ? $"{v:#,0.##} {s.Settings.Currency}" : ""; var k = new Flow { Min = 150 }; foreach (var (v, t) in new[] { (U.N(x.PagesMonth), "faces ce mois"), (U.N(x.JobsMonth), "documents ce mois"), (U.N(x.Rerouted), "sauvés par une autre imprimante"), (U.N(x.FailedMonth), "échecs ce mois"), (Money(x.CostMonth), "coût du mois") }) if (v.Length > 0) k.Children.Add(U.Card(U.V(0, U.T(v, 26, true).One(), U.T(t, 13, false, U.Soft)))); box.Children.Add(k);
        var days = Enumerable.Range(0, 30).Select(i => DateTime.Today.AddDays(i - 29)).Select(d => (d, v: x.Days.FirstOrDefault(y => y.Day == d.ToString("yyyy-MM-dd")))).ToList(); var top = Math.Max(1, days.Max(d => d.v?.Pages ?? 0)); var g = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Height = 150 }; foreach (var (d, v) in days) { var bar = new Border { Height = Math.Max(2, 145.0 * (v?.Pages ?? 0) / top), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(2, 0, 2, 0), CornerRadius = new(3, 3, 0, 0), ToolTip = $"{d:dddd d MMMM} : {U.Pl(v?.Pages ?? 0, "face")}, dont {U.N(v?.Color ?? 0)} en couleur" }; bar.SetResourceReference(Border.BackgroundProperty, v is { Pages: > 0 } ? U.Blue : "ImpTrack"); g.Children.Add(new Border { Child = bar, Background = Brushes.Transparent, ToolTip = bar.ToolTip }); }
        box.Children.Add(U.Card(U.V(12, U.T("Faces imprimées, 30 derniers jours", 17, true), g, U.Cols("* auto", U.T(days[0].d.ToString("d MMMM"), 12.5, false, U.Soft), U.T("aujourd'hui", 12.5, false, U.Soft)))).M(0, 16)); var f = new Flow { Min = 320, Gap = 16, Margin = new(0, 16, 0, 0) }; foreach (var (t, l) in new[] { ("Par personne", x.People), ("Par service", x.Services), ("Par imprimante", x.Printers) }) if (l.Count > 0) f.Children.Add(U.Card(U.V(8, [U.T(t, 17, true), .. l.Take(10).Select(n => (UIElement)U.V(3, U.Cols("* auto", U.T(n.Name.Length > 0 ? n.Name : "Sans nom").One(), U.T($"{U.N(n.Pages)}{(n.Cost > 0 ? $"  ({Money(n.Cost)})" : "")}", 14, true)), U.Bar((double)n.Pages / Math.Max(1, l[0].Pages), null, 5)))]))); box.Children.Add(f);
    }
}

/// <summary>Diagnostic : chaque point verifie, avec le bouton qui repare.</summary>
public sealed class HealthPage : PageView
{
    public override UIElement Tools() => U.B("Vérifier de nouveau", () => Redraw(), true, "\uE72C");
    protected override async void Draw(Snapshot s)
    {
        var wait = new ProgressBar { IsIndeterminate = true, Height = 4 }; Add(wait); List<DiagnosticItem> l; try { l = await Api.Get<List<DiagnosticItem>>("diagnostics"); } catch (ApiException e) { Children.Clear(); Add(U.Empty("\uE783", "Vérification impossible", e.Message)); return; } Children.Clear();
        var bad = l.Count(x => x.Level is "erreur" or "attention"); Add(U.Card(U.Cols("auto *", U.Glyph(bad == 0 ? "\uE73E" : "\uE7BA", 30, bad == 0 ? U.Ok : U.Warn).M(0, 0, 16), U.V(2, U.T(bad == 0 ? "Tout fonctionne" : bad == 1 ? "1 point à regarder" : $"{bad} points à regarder", 18, true), U.T($"Version {s.Server.Version}, démarré {U.When(s.Server.Started)}, {s.Server.MemoryMb} Mo de mémoire.", 14, false, U.Soft)))));
        Add(U.Card(U.V(0, [.. l.OrderBy(x => x.Level switch { "erreur" => 0, "attention" => 1, _ => 2 }).Select(x => (UIElement)U.Cols("auto * auto", U.Glyph(x.Level switch { "ok" => "\uE73E", "info" => "\uE946", _ => "\uE7BA" }, 18, x.Level switch { "ok" => U.Ok, "attention" => U.Warn, "erreur" => U.Bad, _ => U.Blue }).M(0, 0, 14), U.V(1, U.T(x.Title, 15, true), U.T(x.Detail, 14, false, U.Soft)), x.Fix.Length > 0 ? U.B(x.FixLabel, () => Fix(x.Fix)).M(12) : null).M(0, 10, 0, 10))])));
    }
    async Task Fix(string f) { if (f == "network") { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); return; } if (await Api.Admin(f) is { } e) Main.Toast(e, true); else { Main.Toast("Réparé."); await Task.Delay(1500); Redraw(); } }
}
