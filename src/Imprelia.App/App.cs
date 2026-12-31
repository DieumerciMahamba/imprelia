using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Imprelia.App;

public sealed class App : Application
{
    /// <summary>Windows se ferme ou Imprelia se met a jour : les documents en apercu restent, ils se rouvriront.</summary>
    public static bool Ending;
    public static bool Quitting; static Forms.NotifyIcon? _tray; static bool _told; static readonly HashSet<long> Opened = [], Asked = [], Mine = []; static bool _first = true;
    static string Channel => $"Imprelia.App.{Environment.UserName}.{AppPaths.Pipe}";
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--captures", var dir]) return Shots.Run(dir);
        if (args.Contains("--discret") && !SettingsPage.AutoRun) return 0;
        using var one = new Mutex(true, "Local\\" + Channel, out var first);
        if (!first)
        {
            // Deja ouvert : on lui passe la demande.
            try { AllowSetForegroundWindow(-1); using var p = new NamedPipeClientStream(".", Channel, PipeDirection.Out, PipeOptions.CurrentUserOnly); p.Connect(3000); using var w = new StreamWriter(p); w.Write(Json.Write(args)); } catch (Exception e) when (e is TimeoutException or IOException) { } return 0;
        }
        var app = new App(); app.Look(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; app.SessionEnding += (_, _) => Ending = true; app.DispatcherUnhandledException += (_, e) => { try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "imprelia-interface.txt"), $"{DateTime.Now:s}\n{e.Exception}\n\n"); } catch (IOException) { } App.Main2()?.Dispatcher.BeginInvoke(() => Imprelia.App.Main.Toast("Une action a échoué : " + e.Exception.Message, true)); e.Handled = true; };
        var win = new Main(); Tray(); Api.Changed += Watch; _ = Api.Follow(a => app.Dispatcher.BeginInvoke(a)); _ = Listen(a => app.Dispatcher.BeginInvoke(() => Take(a))); if (args.Any(File.Exists)) win.Show(); else if (!args.Contains("--discret")) app.Dispatcher.BeginInvoke(() => Front()); Take(args.Where(a => a != "--discret").ToArray(), false); var day = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) }; day.Tick += (_, _) => { day.Interval = TimeSpan.FromHours(1); _ = Updates.Check(); }; day.Start(); app.Run(); _tray?.Dispose(); return 0;
    }
    static Main? Main2() => Imprelia.App.Main.I;

    public void Look()
    {
        ThemeMode = ThemeMode.System; var dark = Dark(); Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => Colors(Dark())); }; Colors(dark);
    }
    static bool Dark() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
    public void Colors(bool dark)
    {
        void S(string k, string l, string d) => Resources[k] = U.Hex(dark ? d : l); S("ImpPaper", "#EEF2F7", "#0F1623"); S("ImpCard", "#FFFFFF", "#182234"); S("ImpBox", "#FFFFFF", "#182234"); S("ImpLine", "#D8E0EA", "#29364C"); S("ImpTrack", "#D8E0EA", "#2B384E"); S("ImpBlue", "#0B62C1", "#66B6F5"); S("ImpSoft", "#E2EFFB", "#13304F");
        S("AccentButtonBackground", "#0B62C1", "#2A7FD0"); S("AccentButtonBackgroundPointerOver", "#1A73D4", "#3A8FE0"); S("AccentButtonBackgroundPressed", "#09529F", "#2270BA"); S("AccentButtonForeground", "#FFFFFF", "#FFFFFF"); S("AccentButtonForegroundPointerOver", "#FFFFFF", "#FFFFFF"); S("AccentFillColorDefaultBrush", "#0B62C1", "#2A7FD0"); S("AccentFillColorSecondaryBrush", "#1A73D4", "#3A8FE0"); S("AccentFillColorTertiaryBrush", "#09529F", "#2270BA"); S("TextOnAccentFillColorPrimaryBrush", "#FFFFFF", "#FFFFFF");
    }

    static async Task Listen(Action<string[]> got)
    {
        while (!Quitting) try { using var p = new NamedPipeServerStream(Channel, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly); await p.WaitForConnectionAsync(); using var r = new StreamReader(p); var s = await r.ReadToEndAsync(); got(Json.Read<string[]>(s)); } catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { await Task.Delay(500); }
    }
    static void Take(string[] a, bool show = true) { var f = a.Where(File.Exists).ToArray(); if (f.Length > 0) PrintFiles(f); else if (show) Front(); }
    static bool _greeted;
    public static async void Front(string page = "")
    {
        if (Main2() is not { } w) return;
        // L'ecran de lancement s'affiche a la premiere ouverture de la fenetre, pas quand on revient d'une notification.
        if (!_greeted && !w.IsVisible && page.Length == 0) { _greeted = true; await new Splash().Play(); } _greeted = true; w.Show(); if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); if (page.Length > 0) w.Go(page);
    }

    static void Tray()
    {
        var m = new Forms.ContextMenuStrip(); m.Items.Add("Ouvrir Imprelia", null, (_, _) => Front()).Font = new System.Drawing.Font(m.Font, System.Drawing.FontStyle.Bold); m.Items.Add("Imprimer un fichier", null, (_, _) => { Front(); PickFiles(); }); m.Items.Add("File d'attente", null, (_, _) => Front("queue")); var pause = m.Items.Add("Mettre en pause", null, async (_, _) => { try { await Api.Put("settings", Api.Now.Settings with { ServerPaused = !Api.Now.Settings.ServerPaused }); } catch (ApiException e) { Imprelia.App.Main.Toast(e.Message, true); } }); m.Items.Add(new Forms.ToolStripSeparator()); m.Items.Add("À propos et support", null, (_, _) => Front("about")); m.Items.Add("Fermer cette fenêtre (le serveur continue)", null, (_, _) => { Quitting = true; Current.Shutdown(); }); m.Opening += (_, _) => pause.Text = Api.Now.Settings.ServerPaused ? "Reprendre les impressions" : "Mettre en pause";
        _tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(typeof(App).Assembly.GetManifestResourceStream("imprelia.ico")!, Forms.SystemInformation.SmallIconSize), Text = "Imprelia", Visible = true, ContextMenuStrip = m }; _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Front(); }; _tray.BalloonTipClicked += (_, _) => Front("queue");
    }
    public static void Hidden() { if (_told) return; _told = true; Say("Imprelia reste actif", "Le serveur continue d'imprimer. Cliquez sur l'icône près de l'horloge pour le rouvrir."); }
    public static void Say(string t, string x) { try { _tray?.ShowBalloonTip(5000, t, x, Forms.ToolTipIcon.None); } catch (ArgumentException) { } }

    static bool Here(string a) => a is "127.0.0.1" or "::1" || Api.Now.Server.Addresses.Any(x => x.Address == a);
    /// <summary>Documents envoyes a "Imprelia Apercu" depuis ce PC : leur fenetre s'ouvre toute seule. Prévient aussi des pannes.</summary>
    static void Watch()
    {
        var s = Api.Now; if (!Api.Online) return; if (_tray is not null) { var n = s.Jobs.Count(j => !j.Finalized); _tray.Text = n > 0 ? $"Imprelia : {U.Pl(n, "document")} en cours" : "Imprelia"; }
        foreach (var j in s.Jobs) { if (!j.Finalized && j.Hold == HoldReason.Draft && j.State is JobState.Receiving or JobState.Analyzing or JobState.Held && j.Source == "reseau" && j.Hold == HoldReason.Draft && Here(j.SourceAddress) && Opened.Add(j.Id)) new Compose([(j.Id, j.Name)]).Show(); if (j.State == JobState.Attention) { if (Asked.Add(j.Id) && !_first) Say("Une impression attend votre décision", $"{(j.HasPin ? "Document confidentiel" : j.Name)}. {j.StateText}"); } else Asked.Remove(j.Id); if (j.State == JobState.Completed && Mine.Remove(j.Id)) Say("Imprimé", $"{(j.HasPin ? "Votre document" : j.Name)} est sorti sur {j.PrinterName}."); }
        foreach (var p in s.Printers.Where(p => p.Config.Enabled))
        {
            // Une panne ou une encre basse se signale une fois, puis de nouveau seulement si elle revient.
            var bad = p.Live.Status == PrinterStatus.Error; if (bad && Faults.Add(p.Config.Id) && !_first) Say(p.Config.Name, p.Live.Message + "."); else if (!bad && p.Live.Status != PrinterStatus.Unknown) Faults.Remove(p.Config.Id);
            var low = p.Live.Supplies.Where(x => x.Level is >= 0 and <= 10).Select(x => $"{x.Name.ToLowerInvariant()} {x.Level} %").ToList(); if (low.Count > 0 && Faults.Add("encre " + p.Config.Id) && !_first) Say($"{p.Config.Name} : encre bientôt vide", string.Join(", ", low)); else if (low.Count == 0 && p.Live.Supplies.Count > 0) Faults.Remove("encre " + p.Config.Id);
        }
        if (_first && !s.Settings.SetupDone && Main2() is { IsVisible: true } w) { w.Dispatcher.BeginInvoke(() => new Wizard().Run()); } _first = false;
    }
    static readonly HashSet<string> Faults = [];
    public static void Follow(long id) => Mine.Add(id);

    /// <summary>Imprime le contenu du presse-papiers : fichiers, image ou texte.</summary>
    public static void Paste()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) { PrintFiles([.. Clipboard.GetFileDropList().Cast<string>()]); return; } var dir = Path.Combine(Path.GetTempPath(), "imprelia-colle-" + Guid.NewGuid().ToString("N")[..8]); string file;
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img) { Directory.CreateDirectory(dir); file = Path.Combine(dir, "Image copiée.png"); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(img, PixelFormats.Bgr24, null, 0))); using var o = File.Create(file); e.Save(o); }
            else if (Clipboard.ContainsText() && Clipboard.GetText() is { Length: > 0 } t) { Directory.CreateDirectory(dir); file = Path.Combine(dir, "Texte copié.txt"); File.WriteAllText(file, t); }
            else { Imprelia.App.Main.Toast("Rien à imprimer dans ce qui est copié. Copiez une image, un texte ou un fichier.", true); return; } PrintFiles([file], () => Directory.Delete(dir, true));
        }
        catch (Exception e) when (e is COMException or IOException) { Imprelia.App.Main.Toast("Le presse-papiers est occupé. Réessayez.", true); }
    }

    public static void PickFiles() { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Imprimer un document", Filter = "Documents et photos|*.pdf;*.txt;*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|Tous les fichiers|*.*" }; if (d.ShowDialog(Main2()) == true) PrintFiles(d.FileNames); }
    public static async void PrintFiles(string[] files, Action? done = null)
    {
        var l = new List<(long, string)>(); foreach (var f in files)
        {
            var x = Path.GetExtension(f).ToLowerInvariant(); if (x is ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".ods" or ".odp" or ".rtf")
            {
                // Seule l'application d'origine met ces documents en page fidelement : elle les envoie a notre imprimante Apercu.
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true, Verb = "printto", ArgumentList = { Api.Now.Settings.PreviewPrinterName } }); Imprelia.App.Main.Toast($"{Path.GetFileName(f)} s'ouvre dans son application, puis revient ici."); }
                catch (System.ComponentModel.Win32Exception) { Imprelia.App.Main.Toast($"Aucune application ne sait imprimer {Path.GetFileName(f)} sur ce PC. Enregistrez-le en PDF.", true); } continue;
            }
            try { await using var s = File.OpenRead(f); var id = await Api.Submit(s, Path.GetFileName(f), new("", "", new(), null, Environment.UserName, true)); Opened.Add(id); l.Add((id, Path.GetFileName(f))); } catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException) { Imprelia.App.Main.Toast($"{Path.GetFileName(f)} : {e.Message}", true); }
        }
        try { done?.Invoke(); } catch (IOException) { } if (l.Count > 0) { var c = new Compose(l); c.Show(); c.Activate(); }
    }
}
