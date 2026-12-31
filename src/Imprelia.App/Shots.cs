using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Imprelia.App;

/// <summary>Images des pages (affiche a imprimer, verification de l'interface sans rien montrer a l'ecran).</summary>
public static class Shots
{
    public static byte[] Png(FrameworkElement e, double w, double h, double k = 1)
    {
        e.Measure(new(w, h)); e.Arrange(new(0, 0, w, h)); e.UpdateLayout(); return Save(e, w, h, k);
    }
    static byte[] Save(Visual v, double w, double h, double k) { var r = new RenderTargetBitmap((int)(w * k), (int)(h * k), 96 * k, 96 * k, PixelFormats.Pbgra32); r.Render(v); var m = new MemoryStream(); var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); p.Save(m); return m.ToArray(); }

    public static int Run(string dir)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.Look(); app.DispatcherUnhandledException += (_, e) => { File.AppendAllText(Path.Combine(dir, "erreurs.txt"), e.Exception + "\n"); e.Handled = true; }; Directory.CreateDirectory(dir); var dark = Environment.GetEnvironmentVariable("IMP_SOMBRE") == "1"; app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light; app.Colors(dark);
        Frame.Still = true; var w = new Main { Left = -6000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false }; var size = Environment.GetEnvironmentVariable("IMP_TAILLE")?.Split('x').Select(double.Parse).ToArray(); void Resize(Window x) { if (size is [var a, var b]) { x.Width = a; x.Height = b; } } Resize(w); w.Show(); _ = Api.Follow(a => app.Dispatcher.BeginInvoke(a));
        app.Dispatcher.BeginInvoke(async () =>
        {
            async Task Shot(string n, Window x) { await app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { var c = (FrameworkElement)x.Content; var g = new DrawingVisual(); using (var d = g.RenderOpen()) { d.DrawRectangle((Brush)app.Resources["ImpPaper"], null, new(0, 0, c.ActualWidth, c.ActualHeight)); d.DrawRectangle(new VisualBrush(c) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, c.ActualWidth, c.ActualHeight) }, null, new(0, 0, c.ActualWidth, c.ActualHeight)); } File.WriteAllBytes(Path.Combine(dir, n + ".png"), Save(g, c.ActualWidth, c.ActualHeight, 1)); }); }
            try
            {
                for (var i = 0; i < 60 && !Api.Online; i++) await Task.Delay(100); var only = Environment.GetEnvironmentVariable("IMP_PAGES")?.Split(',');
                foreach (var p in new[] { "home", "queue", "printers", "history", "files", "people", "connect", "health", "settings", "settings:net", "settings:groups", "settings:access", "about" }) { if (only is not null && !only.Contains(p)) continue; var k = p.Split(':'); w.Go(k[0], k.ElementAtOrDefault(1) ?? ""); await Task.Delay(p == "home" ? 2600 : 1100); await Shot(p.Replace(':', '-'), w); }
                if (only is null || only.Contains("splash")) { var x = new Splash { Left = -6000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false }; x.Show(); x.Still(); await Task.Delay(500); await Shot("splash", x); x.Close(); }
                if (only is null || only.Contains("boites"))
                {
                    static IEnumerable<System.Windows.Controls.Button> Buttons(DependencyObject o) { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is System.Windows.Controls.Button b) yield return b; foreach (var x in Buttons(c)) yield return x; } }
                    async Task Press(string page, string name, string file) { w.Go(page); await Task.Delay(900); if (Buttons(w).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == name) is not { } b) { File.AppendAllText(Path.Combine(dir, "erreurs.txt"), $"bouton introuvable : {name}\n"); return; } b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(900); await Shot(file, w); }
                    await Press("people", "Régler", "boite-personne"); await Press("printers", "Régler cette imprimante", "boite-imprimante"); await Press("files", "Partager un dossier", "boite-dossier"); w.Go("home"); _ = new Wizard().Run(true); await Task.Delay(900); await Shot("boite-bienvenue", w);
                }
                if (only is null || only.Contains("compose")) { var t = Path.Combine(dir, "Compte rendu.txt"); File.WriteAllText(t, string.Join("\n", Enumerable.Range(1, 190).Select(i => $"Ligne {i} : décisions de la réunion et suites à donner."))); var id = await Api.Submit(File.OpenRead(t), "Compte rendu.txt", new("", "", new(), null, "Essai", true)); var c = new Compose([(id, "Compte rendu.txt")]) { Left = -6000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false }; Resize(c); c.Show(); for (var i = 0; i < 60 && Api.Now.Jobs.FirstOrDefault(j => j.Id == id)?.State != JobState.Held; i++) await Task.Delay(100); await Task.Delay(1500); await Shot("compose", c); c.Close(); await Task.Delay(300); }
            }
            catch (Exception e) { File.AppendAllText(Path.Combine(dir, "erreurs.txt"), e + "\n"); }
            App.Quitting = true; app.Shutdown();
        }); app.Run(); return 0;
    }
}
