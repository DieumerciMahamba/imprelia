using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Imprelia.App;

/// <summary>
/// Ecran de lancement : une imprimante sort la feuille de presentation, et les lignes se remplissent avec l'etat reel du serveur.
/// Un clic ou une touche le ferme. Il n'attend jamais plus de quelques secondes.
/// </summary>
public sealed class Splash : Window
{
    const double W = 430, SheetW = 344, SheetH = 372; readonly TranslateTransform _y = new(0, -SheetH); readonly StackPanel _lines = new(); readonly System.Windows.Shapes.Ellipse _led = new() { Width = 9, Height = 9, Fill = U.Hex("#5AD08A") }; readonly Border _head; readonly TranslateTransform _pass = new(0, 0); readonly TaskCompletionSource _end = new(); readonly Border _sheet;

    public Splash()
    {
        Title = "Imprelia"; Icon = U.Pic("logo.png"); WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.CenterScreen; Width = W; Height = SheetH + 110; UseLayoutRounding = true; FontFamily = new("Segoe UI Variable Text, Segoe UI");
        TextBlock T(string s, double z, string c, bool b = false) => new() { Text = s, FontSize = z, Foreground = U.Hex(c), FontWeight = b ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontFamily = new(z > 20 ? "Segoe UI Variable Display, Segoe UI" : "Segoe UI Variable Text, Segoe UI") };
        var foot = new StackPanel { Children = { new Border { Height = 1, Background = U.Hex("#DCE3EC"), Margin = new(0, 0, 0, 10) }, T("Conçu par Mercy Technology", 12.5, "#33415A", true), T($"Version {About.Version}  ·  logiciel libre, licence MIT", 11.5, "#6A7890") } }; DockPanel.SetDock(foot, Dock.Bottom);
        var body = new StackPanel { Children = { new Image { Source = U.Pic("logo.png"), Width = 78, Height = 78, Margin = new(0, 22, 0, 10) }, T("Imprelia", 34, "#0A1F42", true), T("Tous vos appareils, toutes vos imprimantes", 13.5, "#4A5A74").M(0, 0, 0, 20), _lines } }; DockPanel.SetDock(body, Dock.Top);
        _sheet = new Border { Width = SheetW, Height = SheetH, Background = Brushes.White, Padding = new(30, 0, 30, 16), CornerRadius = new(0, 0, 3, 3), RenderTransform = _y, VerticalAlignment = VerticalAlignment.Top, Child = new DockPanel { LastChildFill = false, Children = { foot, body } }, Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 8, Direction = 270, Opacity = .3, Color = (Color)ColorConverter.ConvertFromString("#0A1F42") } };
        // La feuille n'apparait que sous la fente de l'imprimante.
        var slot = new Border { ClipToBounds = true, Margin = new(0, 52, 0, 0), Child = _sheet }; _head = new Border { Width = 54, Height = 4, CornerRadius = new(2), Background = U.Hex("#7CC4FF"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _pass };
        var printer = new Border { Height = 64, CornerRadius = new(14), Margin = new(6, 6, 6, 0), VerticalAlignment = VerticalAlignment.Top, Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#1B63B4"), (Color)ColorConverter.ConvertFromString("#0A2454"), 90), Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 6, Direction = 270, Opacity = .35 }, Child = new Grid { Children = { new Border { Height = 14, Width = SheetW + 16, CornerRadius = new(7), Background = U.Hex("#061326"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 11), Child = _head }, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(20, 12, 0, 0), Children = { _led } } } } };
        Content = new Grid { Children = { printer, slot } }; MouseLeftButtonDown += (_, _) => _end.TrySetResult(); KeyDown += (_, _) => _end.TrySetResult(); Api.Changed += Fill; Closed += (_, _) => Api.Changed -= Fill; Fill();
    }

    /// <summary>Trois lignes vraies : le moteur, les imprimantes, le reseau.</summary>
    void Fill()
    {
        var s = Api.Now; var on = Api.Online; var all = s.Printers.Where(p => p.Config.Enabled).ToList(); var ok = all.Count(p => p.Live.Status is PrinterStatus.Ready or PrinterStatus.Printing or PrinterStatus.Warning); var a = s.Server.Addresses.FirstOrDefault(x => x.Main); _lines.Children.Clear();
        void L(string t, string v, bool? good) => _lines.Children.Add(new DockPanel { Margin = new(0, 5, 0, 5), Children = { new TextBlock { Text = good is null ? "\uE712" : good == true ? "\uE73E" : "\uE7BA", FontFamily = U.Icons, FontSize = 14, Width = 26, Foreground = U.Hex(good is null ? "#93A1B5" : good == true ? "#1A8A4B" : "#B86A00"), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = t, FontSize = 13.5, Foreground = U.Hex("#33415A") }, new TextBlock { Text = v, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = U.Hex("#0A1F42"), TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis } } });
        L("Moteur d'impression", on ? "prêt" : "démarrage", on ? true : null); L("Imprimantes", !on ? "" : all.Count == 0 ? "à ajouter" : $"{ok} sur {all.Count} prête{(ok > 1 ? "s" : "")}", !on ? null : ok > 0); L("Réseau", !on ? "" : a is null ? "aucun" : $"{a.Kind} {a.Address}", !on ? null : a is not null);
    }

    public async Task Play()
    {
        Show(); Activate(); if (!U.Motion) { _y.Y = 0; await Task.WhenAny(_end.Task, Task.Delay(900)); Close(); return; }
        // Avance par petits coups, comme une vraie imprimante, avec la tete qui va et vient.
        var k = new DoubleAnimationUsingKeyFrames(); const int n = 9; for (var i = 1; i <= n; i++) { var t = i * 125; k.KeyFrames.Add(new EasingDoubleKeyFrame(-SheetH + SheetH * i / n, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t - 25)), new CubicEase { EasingMode = EasingMode.EaseOut })); k.KeyFrames.Add(new DiscreteDoubleKeyFrame(-SheetH + SheetH * i / n, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t)))); }
        _y.BeginAnimation(TranslateTransform.YProperty, k); _pass.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-140, 140, TimeSpan.FromMilliseconds(125)) { AutoReverse = true, RepeatBehavior = new(n / 2.0) }); _led.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .25, TimeSpan.FromMilliseconds(250)) { AutoReverse = true, RepeatBehavior = new(3) });
        await Task.WhenAny(_end.Task, Task.Delay(n * 125 + 500)); for (var i = 0; i < 25 && !Api.Online && !_end.Task.IsCompleted; i++) await Task.Delay(100); if (!_end.Task.IsCompleted) await Task.WhenAny(_end.Task, Task.Delay(650));
        var d = TimeSpan.FromMilliseconds(260); _y.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(60, d) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } }); BeginAnimation(OpacityProperty, new DoubleAnimation(0, d)); await Task.Delay(270); Close();
    }
    /// <summary>Pour les captures : la feuille entierement sortie.</summary>
    public void Still() { _y.Y = 0; Fill(); }
}
