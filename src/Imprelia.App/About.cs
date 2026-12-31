using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Imprelia.App;

/// <summary>Qui a concu Imprelia, comment obtenir de l'aide, et comment soutenir le projet.</summary>
public static class About
{
    public const string Maker = "Mercy Technology", Mail = "mercytechcorp@gmail.com", Phone = "+243 895 999 082", Chat = "https://wa.me/243895999082", Repo = "DieumerciMahamba/imprelia", Home = "https://github.com/" + Repo;
    public static string Version => typeof(About).Assembly.GetName().Version is { } v ? v.ToString(3) : "";
    public static void Open(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { Main.Toast("Aucune application ne peut ouvrir ce lien sur ce PC.", true); } }
    public static string Ask(string text) => $"{Chat}?text={Uri.EscapeDataString(text)}";

    /// <summary>Informations utiles au support : ni nom, ni adresse, ni document.</summary>
    public static async Task<string> Facts()
    {
        var s = Api.Now; var l = new List<string> { $"Imprelia {Version}, moteur {(Api.Online ? s.Server.Version : "arrêté")}", $"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitOperatingSystem ? "64" : "32")} bits", $"Imprimantes : {s.Printers.Count}, prêtes : {s.Printers.Count(p => p.Live.Status is PrinterStatus.Ready or PrinterStatus.Printing)}" }; foreach (var p in s.Printers) l.Add($"  {p.Config.Caps.Model} ({p.Config.Connection}) : {p.Live.Message}");
        try { foreach (var d in await Api.Get<List<DiagnosticItem>>("diagnostics")) if (d.Level is "erreur" or "attention" && d.Key != "imprimantes") l.Add($"{d.Title} : {d.Level}"); } catch (ApiException) { } return string.Join(Environment.NewLine, l);
    }
}

public sealed class AboutPage : PageView
{
    public override UIElement Tools() => U.B("Vérifier les mises à jour", () => Updates.Check(true), false, "\uE72C");
    protected override object Key(Snapshot s) => new { Api.Online, v = Updates.Found?.Version };
    protected override void Draw(Snapshot s)
    {
        var hero = new Border { CornerRadius = new(14), Padding = new(28, 24, 28, 24), Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#1B63B4"), (Color)ColorConverter.ConvertFromString("#081B3E"), 20) }; TextBlock W(string t, double z, bool b = false, string c = "#FFFFFF") => U.T(t, z, b).With(x => x.Foreground = U.Hex(c));
        hero.Child = U.Cols("auto *", new Image { Source = U.Pic("logo.png"), Width = 92, Height = 92, VerticalAlignment = VerticalAlignment.Top }, U.V(4, W("Imprelia", 32, true), W("Le serveur d'impression libre pour les entreprises, les écoles et les bureaux.", 15, false, "#D5E5F7"), W($"Version {About.Version}  ·  © 2026 {About.Maker}  ·  licence MIT", 13, false, "#A9C4E4").M(0, 6))).With(g => ((FrameworkElement)g.Children[1]).Margin = new(24, 0, 0, 0)); Add(hero); if (Updates.Banner() is { } up) Add(up);

        FrameworkElement Card(string g, string t, string x, params UIElement?[] k) => U.Card(U.V(10, U.H(12, U.Glyph(g, 22, U.Blue), U.T(t, 17, true)), U.T(x, 14, false, U.Soft), U.Wrap(k).M(0, 14))); UIElement Link(string t, string url, bool main = false, string g = "") => U.B(t, () => About.Open(url), main, g);
        var f = new Flow { Min = 340, Gap = 16 }; f.Children.Add(Card("\uE77B", "Concepteurs", "Imprelia est conçu et développé par Mercy Technology, sous la direction de Dieumerci Mahamba. Nous créons des logiciels pour les écoles, les commerces et les réseaux Wi-Fi.", Link("Edu Manage Pro", "https://www.edurdc.com/"), Link("JPCloud, zones Wi-Fi", "https://jpbusiness.online/store.php"), Link("Atlas pour Windows", "https://github.com/DieumerciMahamba/atlas-mercy-technology")));
        f.Children.Add(Card("\uE8F2", "Support technique", $"WhatsApp : {About.Phone}\nE-mail : {About.Mail}\nJoignez les informations techniques : elles ne contiennent ni vos documents, ni vos adresses.", U.B("WhatsApp", () => About.Open(About.Ask($"Bonjour, j'ai besoin d'aide avec Imprelia {About.Version}.")), true, "\uE8BD"), U.B("E-mail", () => About.Open($"mailto:{About.Mail}?subject={Uri.EscapeDataString("Imprelia " + About.Version)}"), false, "\uE715"), U.B("Copier les informations techniques", async () => { var t = await About.Facts(); try { Clipboard.SetText(t); Main.Toast("Informations copiées : collez-les dans votre message."); } catch (System.Runtime.InteropServices.COMException) { Main.Toast("Le presse-papiers est occupé.", true); } }, false, "\uE8C8")));
        f.Children.Add(Card("\uEB51", "Soutenir le projet", "Imprelia est gratuit. Vous pouvez aider en finançant une fonction, en l'installant chez vous avec notre accompagnement, ou simplement en le faisant connaître.", U.B("Proposer un soutien", () => About.Open(About.Ask("Bonjour, je souhaite soutenir le projet Imprelia.")), true, "\uEB51"), Link("Donner une étoile", About.Home, false, "\uE734")));
        f.Children.Add(Card("\uE943", "Participer", "Le code est ouvert à tous : corrigez, traduisez, proposez une fonction, ou signalez un défaut.", Link("Voir le code", About.Home, true, "\uE943"), Link("Signaler un défaut", About.Home + "/issues/new/choose"), Link("Proposer une idée", About.Home + "/issues/new/choose"))); Add(f);

        UIElement K(string k, string t) => U.Cols("150 *", new Border { CornerRadius = new(6), Padding = new(9, 4, 9, 4), HorizontalAlignment = HorizontalAlignment.Left, Child = U.T(k, 13, true) }.With(b => b.SetResourceReference(Border.BackgroundProperty, "ImpSoft")), U.T(t, 14)); var keys = new Flow { Min = 330, Gap = 10 }; foreach (var (k, t) in new[] { ("Ctrl + O", "Imprimer un fichier"), ("Ctrl + V", "Imprimer ce qui est copié"), ("Ctrl + 1 à 9", "Changer de page"), ("F1", "Cette page"), ("F11", "Plein écran"), ("Ctrl + et Ctrl -", "Agrandir ou réduire le texte"), ("Ctrl + 0", "Taille normale"), ("Échap", "Fermer une boîte") }) keys.Children.Add(K(k, t)); Add(U.Card(U.Sec("Raccourcis", "", keys)));
        Add(U.Card(U.Sec("Droits d'auteur", $"© 2026 {About.Maker}. Imprelia est distribué sous licence MIT : vous pouvez l'utiliser, le modifier et le partager gratuitement, y compris dans une entreprise, en conservant cette mention. Il est fourni sans garantie. Il contient le runtime .NET de Microsoft, sous licence MIT. Windows, Word, Excel, AirPrint, Android et les marques d'imprimantes appartiennent à leurs propriétaires.", U.H(0, U.B("Lire la licence", async () => { using var r = new StreamReader(typeof(About).Assembly.GetManifestResourceStream("LICENSE")!); await Main.I!.Box("Licence MIT", U.T(await r.ReadToEndAsync(), 13), "Fermer", null, false, 640); })))));
    }
}
