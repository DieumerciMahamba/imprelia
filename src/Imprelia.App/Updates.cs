using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace Imprelia.App;

/// <summary>
/// Nouvelles versions, lues sur la page publique du projet. Rien ne s'installe sans un clic.
/// Le fichier doit avoir l'empreinte annoncee et la signature de Mercy Technology.
/// </summary>
public static class Updates
{
    /// <summary>Certificat de signature des versions publiees. Une copie modifiee du projet met le sien ici.</summary>
    public const string Signer = "A393A7E52EC175A98302452A679F49080597284B";
    public static ReleaseFile? Found { get; private set; } static DateTime _at; static bool _told;
    static readonly HttpClient H = new() { Timeout = TimeSpan.FromSeconds(25) };
    const string Key = @"HKEY_CURRENT_USER\Software\Imprelia";
    public static bool Auto { get => Microsoft.Win32.Registry.GetValue(Key, "Nouvelles", 1) is not 0; set => Microsoft.Win32.Registry.SetValue(Key, "Nouvelles", value ? 1 : 0); }

    /// <summary>Regarde au plus deux fois par jour ; tout de suite si la personne le demande.</summary>
    public static async Task Check(bool asked = false)
    {
        if (!asked && (!Auto || DateTime.UtcNow - _at < TimeSpan.FromHours(12))) return; _at = DateTime.UtcNow;
        try
        {
            using var q = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{About.Repo}/releases/latest"); q.Headers.UserAgent.ParseAdd("Imprelia"); using var r = await H.SendAsync(q); if (r.StatusCode == System.Net.HttpStatusCode.NotFound) { if (asked) Main.Toast("Aucune version publiée pour l'instant."); return; } r.EnsureSuccessStatusCode();
            Found = ReleaseFile.Read(await r.Content.ReadAsStringAsync(), Version.Parse(About.Version), About.Home); if (Found is null) { if (asked) Main.Toast($"Vous avez la dernière version ({About.Version})."); return; } if (asked) Main.Toast($"La version {Found.Version} est disponible."); else if (!_told) { _told = true; App.Say("Nouvelle version d'Imprelia", $"La version {Found.Version} est disponible. Ouvrez Imprelia pour l'installer."); } Main.I?.Page?.Redraw();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { if (asked) Main.Toast("Impossible de joindre la page des mises à jour. Vérifiez la connexion Internet.", true); }
    }

    public static FrameworkElement? Banner() => Found is not { } f ? null : U.Card(U.Cols("auto * auto", U.Glyph("\uE896", 26, U.Blue).M(0, 0, 16), U.V(2, U.T($"La version {f.Version} est disponible", 16, true), U.T($"{f.Size / 1048576.0:0} Mo. Vos réglages, vos imprimantes et la file d'attente sont conservés.", 14, false, U.Soft)), U.H(8, U.B("Nouveautés", () => Main.I!.Box($"Version {f.Version}", U.T(f.Notes.Length > 0 ? f.Notes : "Corrections et améliorations.", 14), "Fermer", null, false, 600)), U.B("Installer", () => Install(f), true)).M(12)));

    static async Task Install(ReleaseFile f)
    {
        if (!await Main.Ask($"Installer la version {f.Version} ?", "L'impression s'arrête environ une minute, puis reprend toute seule. Les documents en attente sont gardés.", "Installer")) return; var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Imprelia", "maj"); Directory.CreateDirectory(dir); var file = Path.Combine(dir, $"Imprelia-{f.Version}.msi"); Main.Toast("Téléchargement en cours.");
        try
        {
            using (var r = await H.SendAsync(new HttpRequestMessage(HttpMethod.Get, f.Url), HttpCompletionOption.ResponseHeadersRead)) { r.EnsureSuccessStatusCode(); await using var o = File.Create(file); await using var i = await r.Content.ReadAsStreamAsync(); await i.CopyToAsync(o); }
            if (await Task.Run(() => ReleaseFile.Problem(file, f.Sha, Signer)) is { } bad) { File.Delete(file); throw new ApiException(bad); } Process.Start(new ProcessStartInfo("msiexec.exe") { UseShellExecute = true, ArgumentList = { "/i", file, "/qb", "/norestart", "ROUVRIR=1" } });
        }
        catch (HttpRequestException) { throw new ApiException("Le téléchargement n'a pas abouti. Réessayez dans un instant."); }
        catch (System.ComponentModel.Win32Exception) { throw new ApiException("L'installation a été annulée."); }
    }
}
