using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Windows.Media.Imaging;

namespace Imprelia.App;

public sealed class ApiException(string m) : Exception(m);

/// <summary>Liaison avec le moteur, par un canal interne de Windows : rien ne passe par le reseau.</summary>
public static class Api
{
    static readonly HttpClient H = new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var p = new NamedPipeClientStream(".", AppPaths.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
            try { await p.ConnectAsync(2500, ct); return p; } catch (Exception e) when (e is TimeoutException or UnauthorizedAccessException) { p.Dispose(); throw new IOException("Le moteur ne répond pas."); }
        }
    }) { BaseAddress = new Uri("http://imprelia/"), Timeout = Timeout.InfiniteTimeSpan };

    public static Snapshot Now { get; private set; } = new();
    public static bool Online { get; private set; }
    /// <summary>Appele dans le fil de l'interface a chaque changement.</summary>
    public static event Action? Changed;

    public static async Task Follow(Action<Action> ui, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            try { var s = await Get<Snapshot>($"live?since={(Online ? Now.Revision : 0)}"); ui(() => { Now = s; Online = true; Changed?.Invoke(); }); await Task.Delay(120, ct); }
            catch (Exception e) when (e is HttpRequestException or IOException or ApiException or System.Text.Json.JsonException) { if (Online || Now.Revision == 0) ui(() => { Online = false; Changed?.Invoke(); }); await Task.Delay(1500, ct); }
        }
    }

    static async Task<HttpResponseMessage> Send(HttpMethod m, string p, HttpContent? c)
    {
        HttpResponseMessage r; try { r = await H.SendAsync(new HttpRequestMessage(m, p) { Content = c }, HttpCompletionOption.ResponseHeadersRead); }
        catch (HttpRequestException) { throw new ApiException("Le moteur d'impression ne répond pas."); }
        if (!r.IsSuccessStatusCode) { string? why = null; try { why = Json.Read<ApiResult>(await r.Content.ReadAsStringAsync()).Message; } catch (System.Text.Json.JsonException) { } r.Dispose(); throw new ApiException(why is { Length: > 0 } ? why : "Demande refusée."); }
        return r;
    }
    public static async Task<T> Get<T>(string p) { using var r = await Send(HttpMethod.Get, p, null); return Json.Read<T>(await r.Content.ReadAsStringAsync()); }
    public static async Task Save(string p, string file) { using var r = await Send(HttpMethod.Get, p, null); await using var f = File.Create(file); await r.Content.CopyToAsync(f); }
    static async Task<ApiResult> Do(HttpMethod m, string p, object? b) { using var r = await Send(m, p, new StringContent(b is string s ? s : Json.Write(b ?? new { }))); var x = Json.Read<ApiResult>(await r.Content.ReadAsStringAsync()); return x.Ok ? x : throw new ApiException(x.Message); }
    public static Task<ApiResult> Post(string p, object? b = null) => Do(HttpMethod.Post, p, b);
    public static Task<ApiResult> Put(string p, object b) => Do(HttpMethod.Put, p, b);
    public static Task<ApiResult> Delete(string p) => Do(HttpMethod.Delete, p, null);

    public static async Task<long> Submit(Stream s, string name, SubmitFileRequest q)
    {
        using var r = await Send(HttpMethod.Post, $"submit?name={Uri.EscapeDataString(name)}&request={Uri.EscapeDataString(Json.Write(q))}", new StreamContent(s, 1 << 16)); return Json.Read<ApiResult>(await r.Content.ReadAsStringAsync()).Id;
    }

    public static async Task<BitmapImage?> Picture(string p)
    {
        try { using var r = await Send(HttpMethod.Get, p, null); var m = new MemoryStream(await r.Content.ReadAsByteArrayAsync()); var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = m; b.EndInit(); b.Freeze(); return b; }
        catch (Exception e) when (e is ApiException or NotSupportedException or IOException) { return null; }
    }

    static string Engine => Path.Combine(AppContext.BaseDirectory, "Imprelia.Engine.exe");
    /// <summary>Action qui demande la confirmation de Windows. Rend null si elle a reussi.</summary>
    public static async Task<string?> Admin(params string[] a)
    {
        var why = Path.Combine(Path.GetTempPath(), $"imprelia-{Guid.NewGuid():N}.txt");
        try
        {
            var i = new ProcessStartInfo(Engine) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }; i.ArgumentList.Add("admin"); i.ArgumentList.Add("--rapport=" + why); foreach (var x in a) i.ArgumentList.Add(x);
            using var p = Process.Start(i)!; await p.WaitForExitAsync(); return p.ExitCode == 0 ? null : File.Exists(why) && File.ReadAllText(why).Trim() is { Length: > 0 } t ? t : "L'action n'a pas abouti.";
        }
        catch (System.ComponentModel.Win32Exception e) { return e.NativeErrorCode == 1223 ? "Action annulée." : e.Message; }
        finally { try { File.Delete(why); } catch (IOException) { } }
    }
}
