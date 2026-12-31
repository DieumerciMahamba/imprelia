using System.Runtime.InteropServices;
using Imprelia.Ipp;
using Imprelia.Printing;
using Imprelia.Web;

namespace Imprelia.Host;

/// <summary>Assemble le moteur : file, imprimantes, reseau, page web, administration.</summary>
public sealed class EngineHost : IAsyncDisposable
{
    public PrintServer Server { get; } public IppServer Ipp { get; } public PublicSite Site { get; } public Tunnel Tunnel { get; } readonly AdminApi _admin; readonly bool _adminOn;

    public EngineHost(string data, bool service, bool admin = true)
    {
        Server = new PrintServer(data) { AsService = service }; Ipp = new IppServer(Server); Site = new PublicSite(Server, Ipp); Tunnel = new Tunnel(Server); _admin = new AdminApi(Server, Site, Tunnel); _adminOn = admin; Site.Manage = (c, p, w) => _admin.Route(c, p, w); Server.HttpsInfo = () => (Site.HttpsPort, Site.Fingerprint, Site.HttpsProblem);
        Server.InternetInfo = () => (Tunnel.Connected, Tunnel.Problem); Server.SettingsChanged += Publish; Server.SettingsChanged += () => _ = Tunnel.Apply(); if (service) Server.SettingsChanged += () => Awake.Set(Server.Settings.KeepAwake);
    }

    public async Task Start()
    {
        ThreadPool.SetMinThreads(32, 32); WorkerHost.Warm(); Server.Start();
        if (_adminOn) await _admin.Start();
        try { await Site.Apply(); } catch (Exception e) { Server.Log("erreur", "réseau", $"Le partage sur le réseau n'a pas démarré : {e.Message}"); _ = Retry(); }
        Server.Mdns.Start(); Publish(); await Tunnel.Apply(); if (Server.AsService) Awake.Set(Server.Settings.KeepAwake);
    }

    async Task Retry() { for (var i = 0; i < 1000; i++) { await Task.Delay(TimeSpan.FromSeconds(20)); try { await Site.Apply(); Publish(); Server.Log("ok", "réseau", "Le partage sur le réseau fonctionne de nouveau."); return; } catch { } } }

    void Publish()
    {
        var host = new string(Server.Settings.ServerName.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Select(c => c < 128 && char.IsLetterOrDigit(c) ? c : c is ' ' or '-' or '_' ? '-' : '\0').Where(c => c != '\0').ToArray()).Trim('-');
        // Ce nom ne doit pas etre celui du PC : Windows l'annonce deja lui-meme.
        Server.Mdns.Publish("imprelia" + (host.Length > 0 ? "-" + host : ""), Server.Settings.AnnounceOnNetwork ? Ipp.Services() : []);
    }

    public async ValueTask DisposeAsync() { await Tunnel.DisposeAsync(); await Site.Stop(); await _admin.Stop(); await Server.DisposeAsync(); }
}

/// <summary>Empeche la mise en veille automatique, comme un lecteur video. L'ecran, lui, peut s'eteindre.</summary>
public static class Awake
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Reason { public uint Version, Flags; [MarshalAs(UnmanagedType.LPWStr)] public string Text; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint PowerCreateRequest(ref Reason r); [DllImport("kernel32.dll")] static extern bool PowerSetRequest(nint h, int type); [DllImport("kernel32.dll")] static extern bool PowerClearRequest(nint h, int type);
    static nint _h; static bool _on; static readonly Lock Gate = new();
    public static void Set(bool on) { lock (Gate) { if (on == _on) return; if (_h == 0) { var r = new Reason { Flags = 1, Text = "Serveur d'impression Imprelia" }; _h = PowerCreateRequest(ref r); if (_h is 0 or -1) { _h = 0; return; } } _on = on ? PowerSetRequest(_h, 1) : !PowerClearRequest(_h, 1); } }
}

/// <summary>Contrat minimal des services Windows, sans bibliotheque.</summary>
public static unsafe class WindowsService
{
    [StructLayout(LayoutKind.Sequential)] struct Entry { public nint Name; public delegate* unmanaged<int, nint*, void> Main; }
    [StructLayout(LayoutKind.Sequential)] struct Status { public int Type, State, Accepts, ExitCode, Specific, CheckPoint, WaitHint; }
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool StartServiceCtrlDispatcherW(Entry* e);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint RegisterServiceCtrlHandlerExW(string n, delegate* unmanaged<int, int, nint, nint, int> h, nint ctx);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetServiceStatus(nint h, Status* s);

    static Func<Task>? _start, _stop; static nint _h; static readonly ManualResetEventSlim Done = new(); static int _exit, _check;

    /// <summary>Faux si le programme n'a pas ete lance par Windows comme service.</summary>
    public static bool Run(Func<Task> start, Func<Task> stop)
    {
        _start = start; _stop = stop; var n = Marshal.StringToHGlobalUni(AppPaths.ServiceName); var e = stackalloc Entry[2]; e[0] = new Entry { Name = n, Main = &Main }; e[1] = default;
        return StartServiceCtrlDispatcherW(e);
    }

    static void Set(int state, int wait = 0) { var s = new Status { Type = 0x10, State = state, Accepts = state == 4 ? 1 | 4 | 0x100 : 0, ExitCode = _exit, WaitHint = wait, CheckPoint = wait > 0 ? ++_check : 0 }; SetServiceStatus(_h, &s); }

    [UnmanagedCallersOnly] static void Main(int argc, nint* argv)
    {
        _h = RegisterServiceCtrlHandlerExW(AppPaths.ServiceName, &Control, 0); Set(2, 30000);
        try { _start!().GetAwaiter().GetResult(); Set(4); Done.Wait(); }
        catch (Exception e) { _exit = 1064; Crash.Write(e); }
        // Un code d'erreur fait relancer le service par Windows.
        Set(1); if (_exit != 0) Environment.Exit(_exit);
    }

    [UnmanagedCallersOnly] static int Control(int c, int type, nint data, nint ctx)
    {
        if (c is 1 or 5 or 0xF) { Set(3, 20000); _ = Task.Run(() => { try { _stop!().Wait(TimeSpan.FromSeconds(12)); } catch { } Done.Set(); }); return 0; }
        return c == 4 ? 0 : 120;
    }
}

public static class Crash
{
    public static void Write(Exception e)
    {
        try { var f = Path.Combine(AppPaths.Data, "plantage.txt"); if (File.Exists(f) && new FileInfo(f).Length > 500_000) File.Delete(f); File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e}\n\n"); } catch { }
    }
}
