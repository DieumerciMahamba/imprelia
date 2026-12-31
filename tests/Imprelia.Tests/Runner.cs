using System.Diagnostics;
using System.Reflection;

namespace Imprelia.Tests;

[AttributeUsage(AttributeTargets.Method)] public sealed class TestAttribute(string name) : Attribute { public string Name { get; } = name; }
public sealed class TestFailed(string m) : Exception(m);

public static class Check
{
    public static void True(bool v, string what) { if (!v) throw new TestFailed(what); }
    public static void Equal<T>(T expected, T actual, string what) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new TestFailed($"{what} : attendu « {expected} », obtenu « {actual} »"); }
    public static async Task Until(Func<bool> f, string what, int seconds = 20)
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { if (sw.Elapsed.TotalSeconds > seconds) throw new TestFailed($"{what} : pas obtenu en {seconds} s"); await Task.Delay(40); }
    }
}

public static class Runner
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["worker", var t]) return Worker.WorkerProgram.Run(t);
        if (args is ["sim", ..]) return await SimProgram.Run(args[1..]);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Contains("--trace")) Printing.WorkerHost.Trace = Console.WriteLine;
        var filter = args.Length > 0 ? args[0] : "";
        var tests = Assembly.GetExecutingAssembly().GetTypes().OrderBy(x => x.Name).SelectMany(x => x.GetMethods(BindingFlags.Static | BindingFlags.Public))
            .Select(m => (m, a: m.GetCustomAttribute<TestAttribute>())).Where(x => x.a is not null)
            .Where(x => filter.Length == 0 || filter.Split(',').Any(f => (x.m.DeclaringType!.Name + "." + x.m.Name).Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
        int ok = 0; var bad = new List<string>(); var total = Stopwatch.StartNew();
        var gate = new SemaphoreSlim(4);
        await Task.WhenAll(tests.Select(async x =>
        {
            await gate.WaitAsync();
            var sw = Stopwatch.StartNew(); var label = $"{x.m.DeclaringType!.Name} : {x.a!.Name}";
            try
            {
                await Task.Run(async () => { if (x.m.Invoke(null, null) is Task r) await r; }).WaitAsync(TimeSpan.FromSeconds(90));
                Interlocked.Increment(ref ok); Console.WriteLine($"  ok    {label} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                if (e is TargetInvocationException { InnerException: { } i }) e = i;
                lock (bad) bad.Add(label);
                Console.WriteLine($"  ECHEC {label}\n        {(e is TestFailed ? e.Message : e.ToString())}");
            }
            finally { gate.Release(); }
        }));
        Console.WriteLine($"\n{ok} réussis, {bad.Count} en échec, {total.Elapsed.TotalSeconds:0.0} s");
        foreach (var b in bad) Console.WriteLine("  - " + b);
        return bad.Count == 0 ? 0 : 1;
    }

    public static string Temp(string name)
    {
        var p = Path.Combine(Path.GetTempPath(), "imprelia-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(p); return p;
    }
}
