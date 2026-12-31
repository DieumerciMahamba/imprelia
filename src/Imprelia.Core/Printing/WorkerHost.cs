using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Imprelia.Worker;

namespace Imprelia.Printing;

public sealed record WorkerResult(bool Ok, string Kind, string Message, WorkerEvent? Last);

/// <summary>Lance et surveille les processus d'impression. Ils meurent avec le moteur : jamais deux envois du meme document.</summary>
public static class WorkerHost
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint CreateJobObjectW(nint a, string? n);
    [DllImport("kernel32.dll")] static extern unsafe bool SetInformationJobObject(nint j, int c, void* i, int n);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(nint j, nint p);
    static readonly nint Fence = Create();
    static unsafe nint Create()
    {
        var j = CreateJobObjectW(0, null);
        var info = stackalloc byte[144]; new Span<byte>(info, 144).Clear();
        *(uint*)(info + 16) = 0x2000 | 0x400; // fermer avec le moteur ; pas de boite "a cesse de fonctionner"
        SetInformationJobObject(j, 9, info, 144);
        return j;
    }

    public static string Executable { get; set; } = Environment.ProcessPath!;
    public static TimeSpan Silence { get; set; } = TimeSpan.FromMinutes(3);

    public static async Task<WorkerResult> Run(WorkerTask task, Action<WorkerEvent> on, CancellationToken ct)
    {
        Directory.CreateDirectory(task.Folder);
        var file = Path.Combine(task.Folder, $"tache-{task.Kind}.json");
        await File.WriteAllTextAsync(file, Json.Write(task), ct);
        Child p0;
        try { p0 = await Take(file); } catch (Exception e) { return new WorkerResult(false, "printer", $"Lancement impossible : {e.Message}", null); }
        var child = p0; var p = child.P; Trace?.Invoke($"{DateTime.Now:ss.fff} {p.Id} recoit {task.Kind}"); var reuse = false;
        WorkerEvent? last = null, fail = null, end = null;
        try
        {
            while (true)
            {
                using var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(Silence);
                string? line;
                try { line = await child.Lines.Reader.WaitToReadAsync(c.Token) && child.Lines.Reader.TryRead(out var got) ? got : null; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Kill(child); return new WorkerResult(false, "printer", "L'imprimante ou son pilote ne répond plus.", last); }
                if (line is null) { try { await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct); } catch (TimeoutException) { Kill(child); } break; }
                WorkerEvent e;
                try { e = Json.Read<WorkerEvent>(line); } catch (System.Text.Json.JsonException) { continue; } // texte ecrit par un pilote
                if (e is null) continue;
                if (e.T == "end") { end = e; break; }
                Trace?.Invoke($"{DateTime.Now:ss.fff} {p.Id} {task.Kind} {line[..Math.Min(line.Length, 90)]}");
                last = e; if (e.T == "fail") fail = e; else on(e);
            }
            // Un processus qui a charge un pilote est jete : les pilotes laissent souvent des restes en memoire.
            reuse = end is { N: < 60 } && !(task.Kind is "print" or "probe" && task.Backend != "ipp");
            if (end is not null && !reuse) try { p.StandardInput.Close(); } catch (IOException) { }
        }
        catch { Kill(child); throw; }
        finally { if (reuse) Ready.Push(child); }
        if (fail is not null) return new WorkerResult(false, fail.Kind, fail.Msg, last);
        return end is not null ? new WorkerResult(true, "", "", last) : new WorkerResult(false, "crash", "Le programme d'impression s'est arrêté brutalement (pilote ou document défectueux).", last);
    }

    sealed record Child(Process P, System.Threading.Channels.Channel<string> Lines);
    static readonly System.Collections.Concurrent.ConcurrentStack<Child> Ready = new(); static int _warming, _alive;
    /// <summary>Processus gardes prets d'avance : un document part sans attendre le lancement d'un programme.</summary>
    public static int Spares { get; set; } = 2;

    /// <summary>Tests : suit la vie des processus.</summary>
    public static Action<string>? Trace;
    static Child Launch()
    {
        var p = new Process { StartInfo = new ProcessStartInfo(Executable, ["worker", "-"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = AppContext.BaseDirectory } };
        p.Start(); Interlocked.Increment(ref _alive); AssignProcessToJobObject(Fence, p.Handle); // Priorite normale : en dessous, un PC charge laissait un document attendre plus de 30 secondes.
        // Windows lit ces canaux de facon bloquante : un fil dedie par processus, jamais ceux qui servent le reseau.
        var c = new Child(p, System.Threading.Channels.Channel.CreateUnbounded<string>());
        new Thread(() => { try { while (p.StandardOutput.ReadLine() is { } l) c.Lines.Writer.TryWrite(l); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } c.Lines.Writer.TryComplete(); Interlocked.Decrement(ref _alive); try { p.WaitForExit(5000); } catch { } if (Trace is { } tr) try { tr($"{DateTime.Now:ss.fff} fin {p.Id} code {(p.HasExited ? p.ExitCode.ToString("X") : "?")}"); } catch { } }, 256 * 1024) { IsBackground = true, Name = "Impression" }.Start();
        return c;
    }

    static async Task<Child> Take(string file)
    {
        Child? got = null; Volatile.Write(ref _busyAt, Environment.TickCount64); GC.KeepAlive(Trim);
        while (Ready.TryPop(out var rc)) {
            var r = rc.P;
            if (Ready.Count > 12) { try { r.StandardInput.Close(); } catch (IOException) { } continue; }
            if (!r.HasExited) { try { await r.StandardInput.WriteLineAsync(file); await r.StandardInput.FlushAsync(); got = rc; break; } catch (IOException) { } } }
        Warm(); if (got is not null) return got;
        var p = Launch(); await p.P.StandardInput.WriteLineAsync(file); await p.P.StandardInput.FlushAsync(); return p;
    }

    public static void Warm()
    {
        if (Interlocked.Exchange(ref _warming, 1) == 1) return;
        _ = Task.Run(() => { try { while (Ready.Count < Spares && Volatile.Read(ref _alive) < 8) Ready.Push(Launch()); } catch { } finally { Interlocked.Exchange(ref _warming, 0); } });
    }

    /// <summary>Apres un moment calme, ne garde que les processus utiles : la memoire est rendue au PC.</summary>
    static readonly Timer Trim = new(_ => { while (Ready.Count > Spares && Environment.TickCount64 - Volatile.Read(ref _busyAt) > 30_000 && Ready.TryPop(out var c)) try { c.P.StandardInput.Close(); } catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { } }, null, 15_000, 15_000);
    static long _busyAt;

    static void Kill(Child c) { try { c.P.Kill(true); c.P.WaitForExit(3000); } catch { } }
}
