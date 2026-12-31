using System.Text.RegularExpressions;
using Imprelia.Ipp;

namespace Imprelia.Printing;

public enum TrackState { Waiting, Printing, Blocked, Done, Canceled, Failed, Gone, Unreachable }
public sealed record Track(TrackState State, int PagesPrinted = 0, string Message = "");

/// <summary>Suivi d'un document une fois remis a l'imprimante.</summary>
public interface IBackend
{
    Task<Track> Follow(PrinterConfig p, Job j, CancellationToken ct);
    /// <summary>Vrai si l'imprimante ne sortira plus rien de ce document.</summary>
    Task<bool> Cancel(PrinterConfig p, Job j, CancellationToken ct);
    /// <summary>Retrouve le travail d'apres sa marque quand son numero n'a pas ete enregistre.</summary>
    Task<int?> Find(PrinterConfig p, string mark, CancellationToken ct);
}

public sealed class WindowsBackend : IBackend
{
    static Task<T> Bg<T>(Func<T> f, CancellationToken ct) => Task.Run(f, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20), ct);

    public async Task<Track> Follow(PrinterConfig p, Job j, CancellationToken ct)
    {
        List<WindowsJob>? jobs;
        try { jobs = await Bg(() => Winspool.Jobs(p.Target), ct); } catch (TimeoutException) { return new Track(TrackState.Unreachable, 0, "Le spouleur Windows ne répond pas"); }
        if (jobs is null) return new Track(TrackState.Unreachable, 0, "Le spouleur Windows est arrêté");
        var w = jobs.FirstOrDefault(x => x.Id == j.SpoolJobId && x.Document.Contains(PrintServer.Mark(j)));
        if (w is null) return new Track(TrackState.Gone, 0);
        var s = w.Status;
        if ((s & 0x80) != 0 || (s & 0x1000) != 0) return new Track(TrackState.Done, w.PagesPrinted);
        if ((s & 0x4) != 0) return new Track(TrackState.Canceled, w.PagesPrinted);
        var msg = (s & 0x40) != 0 ? "Plus de papier" : (s & 0x20) != 0 ? "Hors ligne" : (s & 0x400) != 0 ? "Intervention nécessaire" : (s & 0x2) != 0 ? w.StatusText.Length > 0 ? w.StatusText : "Erreur d'impression" : (s & 0x200) != 0 ? "Pilote bloqué" : (s & 0x1) != 0 ? "En pause dans Windows" : "";
        if (msg.Length > 0) return new Track(TrackState.Blocked, w.PagesPrinted, msg);
        return new Track((s & 0x10) != 0 ? TrackState.Printing : TrackState.Waiting, w.PagesPrinted);
    }

    public async Task<bool> Cancel(PrinterConfig p, Job j, CancellationToken ct)
    {
        try
        {
            return await Bg(() =>
            {
                var jobs = Winspool.Jobs(p.Target); if (jobs is null) return false;
                var w = jobs.FirstOrDefault(x => x.Document.Contains(PrintServer.Mark(j)));
                return w is null || Winspool.DeleteJob(p.Target, w.Id);
            }, ct);
        }
        catch (TimeoutException) { return false; }
    }

    public Task<int?> Find(PrinterConfig p, string mark, CancellationToken ct) => Bg(() => Winspool.Jobs(p.Target)?.FirstOrDefault(x => x.Document.Contains(mark))?.Id, ct);
}

public sealed partial class IppBackend : IBackend
{
    public async Task<Track> Follow(PrinterConfig p, Job j, CancellationToken ct)
    {
        if (j.SpoolJobId <= 0) return new Track(TrackState.Done, 0); // imprimante qui ne donne pas de numero : rien a suivre
        try
        {
            using var c = new IppClient(p.Target, TimeSpan.FromSeconds(8));
            var a = await c.JobAttributes(j.SpoolJobId, ct);
            if (a is null) return new Track(TrackState.Gone);
            var n = a["job-impressions-completed"]?.Int ?? a["job-media-sheets-completed"]?.Int ?? 0;
            var why = a["job-state-reasons"]?.Strings.ToList() ?? [];
            switch (a["job-state"]?.Int ?? 0)
            {
                case 9: return new Track(TrackState.Done, n);
                case 7: return new Track(TrackState.Canceled, n);
                case 8: return new Track(TrackState.Failed, n, a["job-state-message"]?.Str is { Length: > 0 } m ? m : "Interrompu par l'imprimante");
                case 6: return new Track(TrackState.Blocked, n, "Arrêtée");
                case 5:
                    if (why.Contains("printer-stopped") || why.Contains("printer-stopped-partly"))
                        return new Track(TrackState.Blocked, n, IppClient.Live(await c.PrinterAttributes(ct)).Message);
                    return new Track(TrackState.Printing, n);
                default: return new Track(TrackState.Waiting, n);
            }
        }
        catch (Exception e) when (Net(e, ct)) { return new Track(TrackState.Unreachable, 0, "Ne répond plus sur le réseau"); }
    }

    static bool Net(Exception e, CancellationToken ct) => e is HttpRequestException or IppStatusException or IppFormatException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested;

    public async Task<bool> Cancel(PrinterConfig p, Job j, CancellationToken ct)
    {
        try
        {
            using var c = new IppClient(p.Target, TimeSpan.FromSeconds(8));
            var id = j.SpoolJobId > 0 ? j.SpoolJobId : await c.FindJob(PrintServer.Mark(j), ct) ?? 0;
            return id == 0 || await c.Cancel(id, ct);
        }
        catch (Exception e) when (Net(e, ct)) { return false; }
    }

    public async Task<int?> Find(PrinterConfig p, string mark, CancellationToken ct)
    {
        try { using var c = new IppClient(p.Target, TimeSpan.FromSeconds(8)); return await c.FindJob(mark, ct); }
        catch (Exception e) when (Net(e, ct)) { return null; }
    }
}
