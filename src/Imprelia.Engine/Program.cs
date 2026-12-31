using System.Security.AccessControl;
using System.Security.Principal;
using Imprelia;
using Imprelia.Host;
using Imprelia.Worker;

if (args is ["worker", var task]) return WorkerProgram.Run(task);
if (args is ["admin", ..]) return AdminTool.Run(args[1..]);

AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Crash.Write(x); };
TaskScheduler.UnobservedTaskException += (_, e) => { Crash.Write(e.Exception); e.SetObserved(); };

EngineHost? host = null;
async Task Start(bool service) { host = new EngineHost(AppPaths.Data, service); await host.Start(); }
async Task Stop() { if (host is { } h) { host = null; await h.DisposeAsync(); } }

if (args is ["service"]) return WindowsService.Run(() => Start(true), Stop) ? 0 : 1;

// Mode console : pour essayer sans installer.
using var one = new Mutex(true, "Local\\Imprelia.Engine." + AppPaths.Pipe, out var first);
if (!first) { Console.Error.WriteLine("Le moteur tourne déjà."); return 1; }
await Start(false);
Console.WriteLine($"Imprelia : imprimantes sur le port {host!.Server.IppPort}, page web sur http://localhost:{host.Server.WebPort}");
var end = new TaskCompletionSource(); Console.CancelKeyPress += (_, e) => { e.Cancel = true; end.TrySetResult(); };
await end.Task; await Stop();
return 0;
