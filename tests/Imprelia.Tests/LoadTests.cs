using System.Diagnostics;
using Imprelia.Ipp;

namespace Imprelia.Tests;

public static class LoadTests
{
    [Test("30 ordinateurs envoient ensemble 60 documents vers 10 imprimantes")]
    public static async Task Crowd()
    {
        var sims = Enumerable.Range(1, 10).Select(i => new SimPrinter($"Salle {i}", i % 3 == 0, i % 2 == 0) { PageMs = 40 }).ToArray(); await using var l = await Lab.Start(null, sims); var f = Samples.Pdf(l.Folder, 2); var c = Samples.Pdf(l.Folder, 1, 1, name: "c.pdf"); var sw = Stopwatch.StartNew(); var worst = 0L;
        var ids = (await Task.WhenAll(Enumerable.Range(0, 30).Select(async i => { var r = new List<int>(); for (var k = 0; k < 2; k++) { var t = Stopwatch.StartNew(); r.Add(await l.Send(k == 1 && i % 5 == 0 ? c : f, name: $"PC {i} doc {k}")); InterlockedMax(ref worst, t.ElapsedMilliseconds); } return r; }))).SelectMany(x => x).ToList();
        var accepted = sw.Elapsed.TotalSeconds; await Check.Until(() => ids.All(i => l.J(i).Finalized), "tous finis", 75); Check.True(ids.All(i => l.J(i).State == JobState.Completed), "tous réussis"); Check.Equal(60, sims.Sum(s => s.Done), "aucune perte, aucun double"); Check.Equal(60, ids.Distinct().Count(), "numéros uniques"); Check.True(sims.Count(s => s.Done > 0) >= 8, "charge répartie");
        var js = ids.Select(i => l.J(i)).OrderBy(j => j.Started).ToList(); Console.WriteLine("        " + string.Join(" ", js.Where((_, i) => i % 6 == 0).Select(j => $"[{(j.Started!.Value - j.Created).TotalSeconds:0.0}+{(j.Finished!.Value - j.Started.Value).TotalSeconds:0.0}]")));
        Console.WriteLine($"        reçus en {accepted:0.0} s (plus lent {worst} ms), tout imprimé en {sw.Elapsed.TotalSeconds:0.0} s, répartition {string.Join(' ', sims.Select(s => s.Done))}");
    }
    static void InterlockedMax(ref long t, long v) { long o; while (v > (o = Interlocked.Read(ref t)) && Interlocked.CompareExchange(ref t, v, o) != o) { } }
}
