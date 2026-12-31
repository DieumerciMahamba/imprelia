using System.Diagnostics;
using Imprelia.Storage;
namespace Imprelia.Tests;
public static class SimProgram
{
    public static async Task<int> Run(string[] a)
    {
        if (a is ["bench"])
        {
            Console.WriteLine($"processeurs {Environment.ProcessorCount}");
            foreach (var dir in new[] { Runner.Temp("bench"), @"E:\LOGICIELS\applic\imprelia\out\bench" })
            {
                Directory.CreateDirectory(dir); using var s = new Store(dir); var w = Stopwatch.StartNew(); var j = new Job { Uuid = Guid.NewGuid().ToString("N") };
                for (var i = 0; i < 100; i++) s.InsertJob(j); var t1 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 100; i++) s.SaveJob(j); var t2 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 100; i++) s.Log("info", "x", "y"); var t3 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 20; i++) await s.Durable(); var t4 = w.ElapsedMilliseconds; w.Restart(); for (var i = 0; i < 20; i++) { s.Stats(); s.PagesByPrinter(); } var t5 = w.ElapsedMilliseconds; w.Restart();
                for (var i = 0; i < 20; i++) { using var f = File.Create(Path.Combine(dir, "f" + i)); f.Write(new byte[2000]); f.Flush(true); } Console.WriteLine($"{dir}\n  100 créations {t1} ms, 100 maj {t2} ms, 100 journal {t3} ms, 20 durables {t4} ms, 20 stats {t5} ms, 20 fichiers sûrs {w.ElapsedMilliseconds} ms");
            }
            return 0;
        }
        if (a is ["pdf"])
        {
            var d = Runner.Temp("bench"); var f = Samples.Pdf(d, 5, 1); var w = Stopwatch.StartNew();
            for (var i = 0; i < 6; i++)
            {
                w.Restart(); using var r = new Worker.PdfReader(f); var open = w.ElapsedMilliseconds; var t = new List<long>(); for (var p = 0; p < 5; p++) { w.Restart(); using var b = r.Render(p, p == 0 ? 420 : 140, p == 0 ? 594 : 198); t.Add(w.ElapsedMilliseconds); if (p == 0) { w.Restart(); b.Save(Path.Combine(d, "x.png")); t.Add(-w.ElapsedMilliseconds); } }
                w.Restart(); using var big = r.Render(1, 2480, 3508); Console.WriteLine($"ouverture {open} ms, pages {string.Join(' ', t)}, 300 ppp {w.ElapsedMilliseconds} ms");
            }
            foreach (var k in new[] { "un", "deux", "trois", "quatre" }) { w.Restart(); await Printing.WorkerHost.Run(new Worker.WorkerTask { Kind = "analyze", Document = f, Format = "application/pdf", Folder = Path.Combine(d, k) }, _ => { }, default); Console.WriteLine($"analyse {k} : {w.ElapsedMilliseconds} ms"); }
        }
        return 0;
    }
}
