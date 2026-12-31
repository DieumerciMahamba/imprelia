namespace Imprelia.Printing;

public sealed record Candidate(PrinterConfig Config, PrinterLive Live, int PagesToday, DateTime LastUsed);

public sealed record Choice
{
    public PrinterConfig? Printer { get; init; }
    public string MediaName { get; init; } = "";
    public bool Color { get; init; }
    public Sides Sides { get; init; } = Sides.OneSided;
    public string Text { get; init; } = "";
    /// <summary>Faux si aucune imprimante, meme libre, ne conviendra jamais.</summary>
    public bool Possible { get; init; } = true;
}

/// <summary>
/// Choix de l'imprimante. Fonction pure (memes entrees, meme resultat) : tout est verifie par des tests,
/// et la raison du choix est affichee a la personne.
/// </summary>
public static class Router
{
    public static bool IsUsable(PrinterLive l) => l.Status is PrinterStatus.Ready or PrinterStatus.Printing or PrinterStatus.Warning or PrinterStatus.Unknown;

    static bool IsTicket(Job j) => j.PageWidthMm is > 30 and < 95 && Media.Match(j.PageWidthMm, j.PageHeightMm) is null;

    public static bool HasMedia(PrinterConfig p, string media) =>
        p.Caps.RollWidthMm > 0 || p.Caps.Media.Contains(media) || p.Caps.Media.Count == 0 && media is "iso_a4_210x297mm" or "na_letter_8.5x11in" or "iso_a5_148x210mm";

    public static Choice Choose(Job j, IReadOnlyList<Candidate> all, Settings s, DateTime now)
    {
        var group = j.Target.StartsWith(PrinterGroup.Prefix) ? s.Groups.FirstOrDefault(g => g.Id == j.Target[PrinterGroup.Prefix.Length..]) : null;
        if (group is null && j.Target.StartsWith(PrinterGroup.Prefix)) return new Choice { Possible = false, Text = "Le groupe demandé a été supprimé." };
        var chosen = j.Target.Length > 0 && group is null;
        var wanted = j.Options.Media.Length > 0 ? j.Options.Media : Media.Match(j.PageWidthMm, j.PageHeightMm)?.Pwg ?? s.DefaultMedia;
        var needColor = j.Options.Color != ColorMode.Mono && (j.Options.Color == ColorMode.Color && !s.DetectMono || j.ColorPages > 0);
        var needDuplex = j.Options.Sides is Sides.LongEdge or Sides.ShortEdge && j.Pages > 1;

        List<Candidate> set;
        if (chosen)
        {
            var one = all.FirstOrDefault(c => c.Config.Id == j.Target);
            if (one is null && !s.FailoverForChosenPrinter) return new Choice { Possible = false, Text = "L'imprimante demandée a été retirée du serveur." };
            if (one is not null && (!s.FailoverForChosenPrinter || one.Config.Enabled && Free(one, j, now) is null or "occupée")) set = [one];
            else { set = Pool(all); chosen = false; }
        }
        else set = Pool(all);
        if (group is { Printers.Count: > 0 }) set = all.Where(c => c.Config.Enabled && group.Printers.Contains(c.Config.Id)).ToList();

        if (set.Count == 0 && group is not null) return new Choice { Possible = false, Text = $"Le groupe « {group.Name} » n'a aucune imprimante active." };
        if (set.Count == 0) return new Choice { Possible = false, Text = "Aucune imprimante n'est dans le choix automatique." };

        var notes = new List<string>(); var ticket = IsTicket(j);
        if (!chosen)
        {
            // Tickets : rouleau si possible. Autres documents : jamais sur un rouleau.
            var rolls = set.Where(c => c.Config.Caps.RollWidthMm > 0 && c.Config.Enabled).ToList();
            if (ticket && rolls.Count > 0) set = rolls;
            else
            {
                set = set.Where(c => c.Config.Caps.RollWidthMm == 0).ToList();
                if (set.Count == 0) return new Choice { Possible = false, Text = "Seules des imprimantes de tickets sont disponibles dans le choix automatique." };
            }
        }

        // Criteres : on ne garde que ce qui convient ; on n'assouplit que si AUCUNE imprimante du groupe ne sait le faire.
        List<Candidate> Keep(List<Candidate> l, Func<Candidate, bool> ok) => l.Where(ok).ToList();
        var fit = Keep(set, c => HasMedia(c.Config, wanted));
        if (fit.Count == 0)
        {
            if (HasMediaAnywhere(set, s.DefaultMedia) && wanted != s.DefaultMedia) { notes.Add($"{Media.Label(wanted)} ajusté sur {Media.Label(s.DefaultMedia)}"); wanted = s.DefaultMedia; fit = Keep(set, c => HasMedia(c.Config, wanted)); }
            else if (chosen) { fit = set; wanted = set[0].Config.Caps.DefaultMedia is { Length: > 0 } dm ? dm : s.DefaultMedia; }
            else return new Choice { Possible = false, MediaName = wanted, Text = $"Aucune imprimante n'accepte le format {Media.Label(wanted)}." };
        }
        set = fit;
        if (needColor)
        {
            fit = Keep(set, c => c.Config.CanColor);
            if (fit.Count > 0) set = fit;
            else if (s.AllowColorDowngrade || chosen) { needColor = false; notes.Add("imprimé en noir, faute d'imprimante couleur"); }
            else return new Choice { Possible = false, MediaName = wanted, Text = "Aucune imprimante couleur." };
        }
        if (needDuplex)
        {
            fit = Keep(set, c => c.Config.CanDuplex);
            if (fit.Count > 0) set = fit;
            else if (s.AllowDuplexDowngrade || chosen) { needDuplex = false; notes.Add("recto seul, faute de recto verso"); }
            else return new Choice { Possible = false, MediaName = wanted, Text = "Aucune imprimante recto verso." };
        }

        var states = set.Select(c => (c, why: Free(c, j, now))).ToList();
        var free = states.Where(x => x.why is null).Select(x => x.c).ToList();
        if (free.Count == 0)
        {
            var need = chosen ? $"« {set[0].Config.Name} »" : set.Count == 1 ? $"« {set[0].Config.Name} », la seule qui convient" : $"une des {set.Count} imprimantes qui conviennent";
            var busy = states.Any(x => x.why == "occupée");
            return new Choice { MediaName = wanted, Color = needColor, Text = busy ? $"Attend {need} : occupée" : $"Attend {need} : {string.Join(", ", states.Select(x => x.why).Distinct())}" };
        }

        var best = free.Select(c => (c, score: Score(c, j, needColor, ticket))).OrderByDescending(x => x.score).ThenBy(x => x.c.LastUsed).ThenBy(x => x.c.Config.Id).First().c;
        var why = new List<string>();
        if (chosen) why.Add("choisie par la personne");
        else
        {
            if (group is not null) why.Add($"groupe {group.Name}");
            if (needColor) why.Add("couleur"); else if (!best.Config.CanColor && j.ColorPages == 0) why.Add("noir et blanc, plus économique");
            if (needDuplex) why.Add("recto verso");
            why.Add(wanted == s.DefaultMedia ? "libre" : Media.Label(wanted) + " accepté, libre");
            if (free.Count > 1) why.Add($"meilleure des {free.Count} disponibles");
            else if (states.Count > 1) why.Add("seule disponible en ce moment");
        }
        why.AddRange(notes);
        return new Choice { Printer = best.Config, MediaName = wanted, Color = needColor, Sides = needDuplex ? j.Options.Sides : Sides.OneSided, Text = string.Join(", ", why) };
    }

    static List<Candidate> Pool(IReadOnlyList<Candidate> all) => all.Where(c => c.Config.Enabled && c.Config.InPool).ToList();
    static bool HasMediaAnywhere(List<Candidate> l, string m) => l.Any(c => HasMedia(c.Config, m));

    /// <summary>null si l'imprimante peut prendre le document maintenant, sinon la raison.</summary>
    static string? Free(Candidate c, Job j, DateTime now) =>
        !c.Config.Enabled ? "désactivée"
        : c.Live.Status == PrinterStatus.Offline ? "hors ligne"
        : c.Live.Status == PrinterStatus.Paused ? "en pause"
        : c.Live.Status == PrinterStatus.Error ? c.Live.Message.ToLowerInvariant()
        : j.Excluded.Contains(c.Config.Id) ? "a déjà échoué pour ce document"
        : c.Live.CooldownUntil > now ? "mise au repos après des échecs"
        : c.Live.ActiveJobs > 0 ? "occupée" : null;

    static double Score(Candidate c, Job j, bool needColor, bool ticket)
    {
        var p = c.Config; var v = p.Priority * 10.0;
        v += c.Live.Status switch { PrinterStatus.Ready => 30, PrinterStatus.Printing => 15, PrinterStatus.Warning => 12, _ => 5 };
        if (!needColor && p.CanColor) v -= 12;
        var photo = j.PageWidthMm == 0 && needColor;
        if (p.Role == "photo") v += photo || j.Options.Quality == Quality.High ? 25 : -25;
        if (j.Options.Tray.Length > 0) v += p.Caps.Trays.Any(t => t.Id == j.Options.Tray) ? 30 : -30;
        if (j.Options.Staple) v += p.Caps.Staple ? 30 : 0;
        if (j.Options.MediaType.StartsWith("photo") && p.Role == "photo") v += 30;
        if (p.Role == "brouillon") v += j.Options.Quality == Quality.Draft ? 25 : j.Options.Quality == Quality.High ? -30 : -3;
        if (j.Options.Quality == Quality.High && p.Caps.MaxDpi >= 1200) v += 8;
        v += Math.Min(15, p.Caps.Ppm / 3.0) * (j.Impressions > 10 ? 1.5 : 0.7);
        v -= Math.Min(12, c.PagesToday / 40.0) + c.Live.ForeignJobs * 6 + c.Live.ConsecutiveFailures * 8;
        return v;
    }
}
