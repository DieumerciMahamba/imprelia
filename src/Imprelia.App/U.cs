using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Imprelia.App;

/// <summary>Briques de l'interface : textes, boutons, cartes, champs, icones.</summary>
public static class U
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public const string Ink = "TextFillColorPrimaryBrush", Soft = "TextFillColorSecondaryBrush", Faint = "TextFillColorTertiaryBrush", Ok = "SystemFillColorSuccessBrush", Warn = "SystemFillColorCautionBrush", Bad = "SystemFillColorCriticalBrush", Blue = "ImpBlue";
    public static SolidColorBrush Hex(string h) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)); b.Freeze(); return b; }
    public static string N(long v) => v.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
    public static string Pl(long n, string w) => $"{N(n)} {w}{(n > 1 ? "s" : "")}";
    public static bool Motion => SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 > 0;

    public static T With<T>(this T e, Action<T> f) { f(e); return e; }
    public static T M<T>(this T e, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement { e.Margin = new(l, t, r, b); return e; }
    public static T At<T>(this T e, int col, int row = 0, int span = 1) where T : UIElement { Grid.SetColumn(e, col); Grid.SetRow(e, row); Grid.SetColumnSpan(e, span); return e; }

    public static TextBlock T(string s, double size = 14, bool bold = false, string brush = Ink)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center }; if (size >= 18) t.FontFamily = new("Segoe UI Variable Display, Segoe UI"); t.SetResourceReference(TextBlock.ForegroundProperty, brush); return t;
    }
    public static TextBlock One(this TextBlock t) { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; return t; }
    public static TextBlock Glyph(string g, double size = 18, string brush = Ink) { var t = T(g, size, false, brush); t.FontFamily = Icons; t.TextWrapping = TextWrapping.NoWrap; t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    public static StackPanel V(double gap, params UIElement?[] k) => Stack(Orientation.Vertical, gap, k);
    public static StackPanel H(double gap, params UIElement?[] k) => Stack(Orientation.Horizontal, gap, k);
    static StackPanel Stack(Orientation o, double gap, UIElement?[] k)
    {
        var p = new StackPanel { Orientation = o }; foreach (var e in k) { if (e is null) continue; if (p.Children.Count > 0 && e is FrameworkElement f && f.Margin == default) f.Margin = o == Orientation.Vertical ? new(0, gap, 0, 0) : new(gap, 0, 0, 0); p.Children.Add(e); } return p;
    }
    public static WrapPanel Wrap(params UIElement?[] k) { var p = new WrapPanel(); foreach (var e in k) { if (e is null) continue; if (e is FrameworkElement f) f.Margin = new(0, 0, 8, 8); p.Children.Add(e); } return p; }
    /// <summary>Colonnes : "auto", "*" ou "2*", separees par des espaces.</summary>
    public static Grid Cols(string def, params UIElement?[] k)
    {
        var g = new Grid(); foreach (var d in def.Split(' ')) g.ColumnDefinitions.Add(new() { Width = (GridLength)new GridLengthConverter().ConvertFromInvariantString(d)! }); for (var i = 0; i < k.Length; i++) if (k[i] is { } e) g.Children.Add(e.At(i)); return g;
    }
    /// <summary>Champs repartis en colonnes qui s'adaptent a la largeur.</summary>
    public static Panel Fields(params UIElement?[] k) => new Flow().With(p => { foreach (var e in k) if (e is not null) p.Children.Add(e); });

    public static Border Card(params UIElement?[] k) => new Border { CornerRadius = new(10), Padding = new(18), BorderThickness = new(1), Child = k is [{ } one] ? one : V(10, k) }.With(b => { b.SetResourceReference(Border.BackgroundProperty, "ImpCard"); b.SetResourceReference(Border.BorderBrushProperty, "ImpLine"); });
    public static StackPanel Sec(string title, string text, params UIElement?[] k) => V(10, [T(title, 17, true), text.Length > 0 ? T(text, 13, false, Soft).M(0, 2) : null, .. k]);

    public static Button B(string label, Action go, bool main = false, string glyph = "")
    {
        var b = new Button { Content = glyph.Length > 0 ? H(8, Glyph(glyph, 15, main ? "TextOnAccentFillColorPrimaryBrush" : Ink), label.Length > 0 ? new TextBlock { Text = label } : null) : label, Padding = label.Length > 0 ? new(14, 7, 14, 7) : new(9, 7, 9, 7), VerticalAlignment = VerticalAlignment.Center }; if (main) b.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle"); b.Click += (_, _) => go(); if (label.Length > 0) System.Windows.Automation.AutomationProperties.SetName(b, label); return b;
    }
    public static Button B(string label, Func<Task> go, bool main = false, string glyph = "") { Button b = null!; async void Run() { b.IsEnabled = false; try { await go(); } catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException) { Main.Toast(e.Message, true); } finally { b.IsEnabled = true; } } return b = B(label, (Action)Run, main, glyph); }
    public static Button Tip(this Button b, string t) { b.ToolTip = t; System.Windows.Automation.AutomationProperties.SetName(b, t); return b; }

    public static StackPanel F(string label, UIElement c) { var t = T(label, 13, false, Soft); if (c is FrameworkElement f) { f.Margin = new(0, 5, 0, 0); System.Windows.Automation.AutomationProperties.SetName(f, label); } return V(0, t, c); }
    public static TextBox Box(string v, Action<string> set) { var b = new TextBox { Text = v, Padding = new(10, 7, 10, 7) }; b.TextChanged += (_, _) => set(b.Text); return b; }
    public static TextBox Num(decimal v, Action<decimal> set, decimal min = 0, decimal max = 1_000_000)
    {
        var fr = System.Globalization.CultureInfo.CurrentCulture; var b = new TextBox { Text = v.ToString("0.####", fr), Padding = new(10, 7, 10, 7) }; b.LostFocus += (_, _) => { if (decimal.TryParse(b.Text.Replace('.', ',').Replace(",", fr.NumberFormat.NumberDecimalSeparator), out var x)) set(v = Math.Clamp(x, min, max)); b.Text = v.ToString("0.####", fr); }; b.KeyDown += (_, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); }; return b;
    }
    public static ComboBox Pick<TV>(IEnumerable<(TV v, string t)> l, TV cur, Action<TV> set)
    {
        var a = l.ToList(); var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }; foreach (var (_, t) in a) c.Items.Add(t); c.SelectedIndex = a.FindIndex(x => EqualityComparer<TV>.Default.Equals(x.v, cur)); c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(a[c.SelectedIndex].v); }; return c;
    }
    public static CheckBox Chk(string t, bool v, Action<bool> set) { var c = new CheckBox { Content = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap }, IsChecked = v, VerticalAlignment = VerticalAlignment.Center }; c.Click += (_, _) => set(c.IsChecked == true); return c; }

    public static Ellipse Dot(string brush, double d = 11) { var e = new Ellipse { Width = d, Height = d, VerticalAlignment = VerticalAlignment.Center }; e.SetResourceReference(Shape.FillProperty, brush); return e; }
    public static string StatusBrush(PrinterStatus s) => s switch { PrinterStatus.Ready => Ok, PrinterStatus.Printing => Blue, PrinterStatus.Warning or PrinterStatus.Paused => Warn, PrinterStatus.Error or PrinterStatus.Offline => Bad, _ => Faint };
    public static string StateBrush(JobState s) => s switch { JobState.Completed => Ok, JobState.Attention or JobState.Failed => Bad, JobState.Held => Warn, _ => Soft };

    /// <summary>Barre de progression qui glisse doucement.</summary>
    public static Border Bar(double v, Brush? color = null, double h = 6)
    {
        var fill = new Border { CornerRadius = new(h / 2), RenderTransform = new ScaleTransform(Math.Clamp(v, 0, 1), 1) }; if (color is null) fill.SetResourceReference(Border.BackgroundProperty, Blue); else fill.Background = color; var b = new Border { Height = h, CornerRadius = new(h / 2), Child = fill, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center }; b.SetResourceReference(Border.BackgroundProperty, "ImpTrack"); return b;
    }
    public static void Slide(Border bar, double v) { var s = (ScaleTransform)((Border)bar.Child).RenderTransform; if (Motion) s.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(Math.Clamp(v, 0, 1), TimeSpan.FromMilliseconds(400)) { EasingFunction = new CubicEase() }); else s.ScaleX = Math.Clamp(v, 0, 1); }

    /// <summary>Apparition d'une page : monte doucement en s'eclairant.</summary>
    public static void Rise(FrameworkElement e, double from = 14, int delay = 0)
    {
        if (!Motion) return; var t = new TranslateTransform(0, from); e.RenderTransform = t; e.Opacity = 0; var d = TimeSpan.FromMilliseconds(delay); var ease = new CubicEase();
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { BeginTime = d }); t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { BeginTime = d, EasingFunction = ease });
    }

    static readonly Dictionary<string, (string t, string c)> Kinds = new() { ["pdf"] = ("PDF", "#C8323C"), ["word"] = ("DOC", "#2B5FB4"), ["excel"] = ("XLS", "#1D7A4C"), ["powerpoint"] = ("PPT", "#C4552B"), ["image"] = ("IMG", "#7A4BB0"), ["text"] = ("TXT", "#5B6673"), ["page"] = ("PAGE", "#0B62C1") };
    /// <summary>Feuille au coin plie avec le type du document d'origine.</summary>
    public static FrameworkElement Kind(string k, double h = 38)
    {
        var (t, c) = Kinds.GetValueOrDefault(k, Kinds["page"]); var g = new Canvas { Width = 32, Height = 40 };
        g.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M4,1 H20 L29,10 V37 A2,2 0 0 1 27,39 H4 A2,2 0 0 1 2,37 V3 A2,2 0 0 1 4,1 Z"), Fill = Brushes.White, Stroke = Hex("#C3CAD3") }); g.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M20,1 V8 A2,2 0 0 0 22,10 H29 Z"), Fill = Hex("#DFE5EB") }); g.Children.Add(new Rectangle { Width = 27, Height = 12, Fill = Hex(c) }.With(r => { Canvas.SetLeft(r, 2); Canvas.SetTop(r, 20); }));
        g.Children.Add(new TextBlock { Text = t, Width = 27, TextAlignment = TextAlignment.Center, FontSize = t.Length > 3 ? 7.6 : 9, FontWeight = FontWeights.Bold, Foreground = Brushes.White }.With(x => { Canvas.SetLeft(x, 2); Canvas.SetTop(x, t.Length > 3 ? 20.6 : 19.6); })); return new Viewbox { Height = h, Width = h * .8, Child = g, VerticalAlignment = VerticalAlignment.Center, ToolTip = t };
    }

    static readonly Dictionary<string, BitmapImage> Pics = [];
    public static BitmapImage Pic(string n) { if (Pics.TryGetValue(n, out var b)) return b; b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = typeof(U).Assembly.GetManifestResourceStream(n); b.EndInit(); b.Freeze(); return Pics[n] = b; }

    /// <summary>Etat vide : dit ce qui apparaitra ici, et propose la suite.</summary>
    public static Border Empty(string glyph, string title, string text, UIElement? action = null) => Card(V(8, Glyph(glyph, 40, Blue), T(title, 18, true).With(t => t.TextAlignment = TextAlignment.Center), T(text, 14, false, Soft).With(t => { t.TextAlignment = TextAlignment.Center; t.MaxWidth = 460; }), action is FrameworkElement f ? f.M(0, 14).With(x => x.HorizontalAlignment = HorizontalAlignment.Center) : null).M(0, 26, 0, 26));

    public static string When(DateTime t) { t = t.ToLocalTime(); return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("dd/MM HH:mm"); }
}

/// <summary>Colonnes de meme largeur, au moins 210 points chacune ; un element marque "large" prend toute la ligne.</summary>
public sealed class Flow : Panel
{
    public double Min { get; set; } = 210; public double Gap { get; set; } = 14;
    int Count(double w) => Math.Max(1, (int)((w + Gap) / (Min + Gap)));
    Size Lay(Size z, bool place)
    {
        var w = double.IsInfinity(z.Width) ? Min : z.Width; var n = Count(w); var cw = (w - Gap * (n - 1)) / n; double y = 0, row = 0; var i = 0;
        foreach (UIElement e in InternalChildren)
        {
            if (e.Visibility == Visibility.Collapsed) continue; var wide = e is FrameworkElement { Tag: "large" }; if (wide && i > 0) { y += row + Gap; row = 0; i = 0; } if (!place) e.Measure(new(wide ? w : cw, double.PositiveInfinity));
            if (place) e.Arrange(new(i * (cw + Gap), y, wide ? w : cw, e.DesiredSize.Height)); row = Math.Max(row, e.DesiredSize.Height); i = wide ? n : i + 1; if (i >= n) { y += row + Gap; row = 0; i = 0; }
        }
        return new(w, Math.Max(0, i > 0 ? y + row : y - Gap));
    }
    protected override Size MeasureOverride(Size s) => Lay(s, false); protected override Size ArrangeOverride(Size s) { Lay(s, true); return s; }
}
