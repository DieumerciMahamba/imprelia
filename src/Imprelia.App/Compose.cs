using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Imprelia.App;

/// <summary>Tous les reglages d'un document ou d'un prereglage.</summary>
public sealed class Options(JobOptions o, Func<PrinterConfig?> printer, Action changed) : StackPanel
{
    public JobOptions Value => o;
    public void Draw()
    {
        Children.Clear(); void On(Action f, bool again = false) { f(); o.Clean(); changed(); if (again) Draw(); }
        var s = Api.Now; var p = printer(); var on = p is not null ? [p] : s.Printers.Where(x => x.Config.Enabled && x.Config.InPool).Select(x => x.Config).ToList(); var color = on.Count == 0 || on.Any(x => x.CanColor); var duplex = on.Count == 0 || on.Any(x => x.CanDuplex); var media = on.SelectMany(x => x.Caps.Media).Distinct().Where(m => !m.StartsWith("custom")).DefaultIfEmpty("iso_a4_210x297mm").Distinct().Take(30).ToList(); if (o.Media.Length > 0 && !media.Contains(o.Media)) media.Add(o.Media);
        void Sec(string t, params UIElement?[] k) => Children.Add(U.V(12, [U.T(t, 16, true), .. k]).M(0, Children.Count > 0 ? 22 : 0));
        Sec("L'essentiel", U.Fields(
            U.F("Copies", U.Num(o.Copies, v => On(() => o.Copies = (int)v), 1, 999)), color ? U.F("Couleur", U.Pick([(ColorMode.Auto, "Comme le document"), (ColorMode.Mono, "Noir et blanc"), (ColorMode.Color, "Couleur")], o.Color, v => On(() => o.Color = v))) : null,
            duplex ? U.F("Recto verso", U.Pick([(Sides.Auto, "Comme le document"), (Sides.OneSided, "Recto seul"), (Sides.LongEdge, "Recto verso, bord long"), (Sides.ShortEdge, "Recto verso, bord court")], o.Sides, v => On(() => o.Sides = v))) : null, U.F("Papier", U.Pick(media.Select(m => (m, Names.Paper(m))).Prepend(("", "Comme le document")), o.Media, v => On(() => o.Media = v))),
            U.F("Qualité", U.Pick([(Quality.Draft, "Brouillon"), (Quality.Normal, "Normale"), (Quality.High, "Haute")], o.Quality, v => On(() => o.Quality = v))), U.F("Pages (toutes, ou 1-3, 5)", Late(o.PageRanges, v => On(() => o.PageRanges = v))), U.F("Orientation", U.Pick([(PageOrientation.Auto, "Automatique"), (PageOrientation.Portrait, "Portrait"), (PageOrientation.Landscape, "Paysage")], o.Orientation, v => On(() => o.Orientation = v)))));
        var nup = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 }; foreach (var n in new[] { 1, 2, 4, 6, 9, 16 }) nup.Children.Add(Tile(n, () => On(() => { o.Booklet = false; o.Poster = 1; o.PagesPerSheet = n; }, true)));
        Sec("Mise en page", U.F("Pages par feuille", nup), U.Fields(U.F("Affiche en plusieurs feuilles", U.Pick([(1, "Non"), (2, "2 x 2 feuilles"), (3, "3 x 3 feuilles"), (4, "4 x 4 feuilles")], o.Poster, v => On(() => { o.Poster = v; if (v > 1) { o.Booklet = false; o.PagesPerSheet = 1; } }, true))), U.F("Ajustement", U.Pick([(Scaling.Auto, "Automatique"), (Scaling.Fit, "Ajuster à la feuille"), (Scaling.Actual, "Taille réelle"), (Scaling.Fill, "Remplir la feuille")], o.Scaling, v => On(() => o.Scaling = v))), U.F("Échelle en % (0 : automatique)", U.Num(o.ScalePercent, v => On(() => o.ScalePercent = (int)v), 0, 400)), U.F("Marges en mm (0 : automatique)", U.Num(o.MarginMm, v => On(() => o.MarginMm = (int)v), 0, 40)), U.F("Quelles pages", U.Pick([(Parity.All, "Toutes"), (Parity.Odd, "Impaires"), (Parity.Even, "Paires")], o.Parity, v => On(() => o.Parity = v)))),
            U.Fields(U.Chk("Livret à plier au milieu", o.Booklet, v => On(() => { o.Booklet = v; if (v) { o.PagesPerSheet = 1; o.Poster = 1; } }, true)), o.PagesPerSheet > 1 ? U.Chk("Cadre autour de chaque page", o.PageBorder, v => On(() => o.PageBorder = v)) : null, U.Chk("Image en miroir (transfert)", o.Mirror, v => On(() => o.Mirror = v))));
        Sec("Finitions", U.Fields(U.F("Filigrane", Late(o.Watermark, v => On(() => o.Watermark = v))), p?.Caps.Trays.Count > 0 ? U.F("Bac", U.Pick(p.Caps.Trays.Select(t => (t.Id, t.Label)).Prepend(("", "Automatique")), o.Tray, v => On(() => o.Tray = v))) : null, p?.Caps.MediaTypes.Count > 0 ? U.F("Type de papier", U.Pick(p.Caps.MediaTypes.Select(t => (t.Id, t.Label)).Prepend(("", "Automatique")), o.MediaType, v => On(() => o.MediaType = v))) : null),
            U.Fields(U.Chk("Économiser l'encre", o.InkSave, v => On(() => o.InkSave = v)), U.Chk("Numéroter les pages", o.PageNumbers, v => On(() => o.PageNumbers = v)), U.Chk("Ajouter nom, date et titre", o.Stamp, v => On(() => o.Stamp = v)), U.Chk("Commencer par la dernière page", o.Reverse, v => On(() => o.Reverse = v)), U.Chk("Copies assemblées", o.Collate, v => On(() => o.Collate = v)), on.Any(x => x.Caps.Staple) ? U.Chk("Agrafer", o.Staple, v => On(() => o.Staple = v)) : null));
    }
    static TextBox Late(string v, Action<string> set) { var b = new TextBox { Text = v, Padding = new(10, 7, 10, 7) }; b.LostFocus += (_, _) => { if (b.Text != v) set(v = b.Text); }; b.KeyDown += (_, e) => { if (e.Key == Key.Enter && b.Text != v) { set(v = b.Text); e.Handled = true; } }; return b; }
    Button Tile(int n, Action go)
    {
        var c = n switch { 1 => 1, 2 => 2, 4 => 2, 6 => 3, 9 => 3, _ => 4 }; var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = c, Width = 20, Height = 26, Background = Brushes.White }; for (var i = 0; i < n; i++) g.Children.Add(new Border { Background = U.Hex("#8FB6DC"), Margin = new(1) }); var on = o.PagesPerSheet == n && !o.Booklet && o.Poster < 2; var b = new Button { Margin = new(0, 0, 6, 0), Padding = new(0, 7, 0, 5), HorizontalAlignment = HorizontalAlignment.Stretch, Content = U.V(4, new Border { Child = g, BorderBrush = U.Hex("#8B99AD"), BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Center }, U.T(n.ToString(), 12, on).With(t => t.TextAlignment = TextAlignment.Center)) }; b.Click += (_, _) => go(); b.Tip($"{U.Pl(n, "page")} par feuille"); if (on) { b.SetResourceReference(Control.BorderBrushProperty, U.Blue); b.SetResourceReference(Control.BackgroundProperty, "ImpSoft"); b.BorderThickness = new(2); } return b;
    }
}

public static class Names
{
    static readonly Dictionary<string, string> P = new() { ["iso_a4_210x297mm"] = "A4", ["iso_a3_297x420mm"] = "A3", ["iso_a5_148x210mm"] = "A5", ["iso_a6_105x148mm"] = "A6", ["na_letter_8.5x11in"] = "Lettre US", ["na_legal_8.5x14in"] = "Légal US", ["na_ledger_11x17in"] = "Tabloïd", ["iso_b5_176x250mm"] = "B5 ISO", ["jis_b5_182x257mm"] = "B5", ["iso_dl_110x220mm"] = "Enveloppe DL", ["iso_c5_162x229mm"] = "Enveloppe C5", ["na_index-4x6_4x6in"] = "Photo 10 x 15", ["na_5x7_5x7in"] = "Photo 13 x 18", ["na_number-10_4.125x9.5in"] = "Enveloppe n° 10", ["na_executive_7.25x10.5in"] = "Exécutif" };
    public static string Paper(string m) => P.TryGetValue(m, out var n) ? n : m.Split('_') is [_, var a, var z] ? $"{a.ToUpperInvariant()} ({z.Replace("x", " x ").Replace("mm", " mm").Replace("in", " po")})" : m;
}

/// <summary>Fenetre "Apercu avant impression" : la feuille telle qu'elle sortira, tous les reglages, puis l'envoi.</summary>
public sealed class Compose : Frame
{
    readonly List<(long id, string name)> _docs; int _cur, _page = 1, _seen, _ver; string _target = "", _pin = ""; DateTime? _at; readonly JobOptions _o; readonly Options _opts; bool _sent, _busy; readonly DispatcherTimer _late = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly Image _img = new() { Stretch = Stretch.Uniform }; readonly Border _sheet; readonly Grid _stage = new(); readonly TextBlock _count = U.T("", 14).One(), _wait = U.T("", 15, true), _sum = U.T("", 20, true), _sub = U.T("", 13, false, U.Soft); readonly ScaleTransform _turn = new(1, 1); readonly TranslateTransform _fly = new(); readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal }; Button _go = null!, _prev = null!, _next = null!; readonly StackPanel _waiting;
    static JobOptions _last = new();

    Grid _cols = null!; FrameworkElement _left = null!, _right = null!, _foot = null!; bool? _tall;
    /// <summary>Large : l'apercu a gauche, les reglages a droite. Etroit : l'un sous l'autre. Le bouton Imprimer reste toujours visible.</summary>
    protected override void Fitted(double w, double h)
    {
        _sheet.Margin = h < 640 || w < 720 ? new(16, 14, 16, 14) : new(46, 40, 46, 40); var tall = w < 720; if (_tall == tall) return; _tall = tall; _cols.ColumnDefinitions.Clear(); _cols.RowDefinitions.Clear();
        if (tall) { _cols.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star), MinHeight = 150 }); _cols.RowDefinitions.Add(new() { Height = new(1.1, GridUnitType.Star) }); _cols.RowDefinitions.Add(new() { Height = GridLength.Auto }); _left.At(0, 0).M(16, Bar, 16, 4); _right.At(0, 1); _foot.At(0, 2); }
        else { _cols.ColumnDefinitions.Add(new() { Width = new(1.15, GridUnitType.Star) }); _cols.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); _cols.RowDefinitions.Add(new()); _cols.RowDefinitions.Add(new() { Height = GridLength.Auto }); _left.At(0, 0).M(24, Bar + 2, 13, 18); Grid.SetRowSpan(_left, 2); _right.At(1, 0); _foot.At(1, 1); }
        if (tall) Grid.SetRowSpan(_left, 1); _right.Margin = new(0, tall ? 0 : Bar, 0, 0);
    }

    public Compose(List<(long, string)> docs) : base("apercu", 1120, 800)
    {
        _docs = docs; _o = _last with { Copies = 1, PageRanges = "", Watermark = "" }; _opts = new(_o, () => Api.Now.Printers.FirstOrDefault(p => p.Config.Id == _target)?.Config, Later); Title = "Imprelia Aperçu";
        _sheet = new Border { Background = Brushes.White, Child = _img, Margin = new(46, 40, 46, 40), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TransformGroup { Children = [_turn, _fly] }, Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 12, Direction = 270, Opacity = .38, Color = (Color)ColorConverter.ConvertFromString("#0A1F42") } }; RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        _waiting = U.V(14, new ProgressBar { IsIndeterminate = true, Width = 190, Height = 4 }, _wait).With(x => { x.VerticalAlignment = VerticalAlignment.Center; x.HorizontalAlignment = HorizontalAlignment.Center; }); _wait.TextAlignment = TextAlignment.Center; _wait.Foreground = U.Hex("#0A1F42"); _stage.Children.Add(new Border { CornerRadius = new(14), Background = new RadialGradientBrush((Color)ColorConverter.ConvertFromString("#DCE9F7"), (Color)ColorConverter.ConvertFromString("#AFC4DC")) { Center = new(.5, .25), RadiusX = .9, RadiusY = .9 } }); _stage.Children.Add(_sheet); _stage.Children.Add(_waiting); _stage.ClipToBounds = true;
        var nav = U.H(12, _prev = U.B("", () => Turn(-1), false, "\uE76B").Tip("Page précédente"), _count, _next = U.B("", () => Turn(1), false, "\uE76C").Tip("Page suivante")).M(0, 12).With(x => x.HorizontalAlignment = HorizontalAlignment.Center); var left = new DockPanel { Margin = new(26, 22, 13, 22) }; var th = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tabs, Margin = new(0, 0, 0, 12) }; DockPanel.SetDock(th, Dock.Top); left.Children.Add(th); DockPanel.SetDock(nav, Dock.Bottom); left.Children.Add(nav); left.Children.Add(_stage);
        var dest = new List<(string, string)> { ("", "Choix automatique") }; dest.AddRange(Api.Now.Settings.Groups.Select(g => (PrinterGroup.Prefix + g.Id, g.Name))); dest.AddRange(Api.Now.Printers.Where(p => p.Config.Enabled).Select(p => (p.Config.Id, p.Live.Status is PrinterStatus.Error or PrinterStatus.Offline ? $"{p.Config.Name} ({p.Live.Message.ToLowerInvariant()})" : p.Config.Name)));
        var chips = U.Wrap([U.B("Normal", () => Use(new())), .. Api.Now.Settings.Presets.Select(p => (UIElement)U.B(p.Name, () => Use(p.Options)))]); _opts.Draw(); var when = new TextBox { Padding = new(10, 7, 10, 7), ToolTip = "Exemple : 18:30, ou 04/01 07:15" }; when.LostFocus += (_, _) => { _at = When(when.Text); if (when.Text.Trim().Length > 0) when.Text = _at?.ToString("dd/MM HH:mm") ?? ""; };
        var body = U.V(18, U.F("Imprimante", U.Pick(dest, "", v => { _target = v; _opts.Draw(); })), chips, _opts, U.V(12, U.T("Retrait et heure", 16, true), U.Fields(U.F("Code de retrait (4 chiffres ou plus)", U.Box("", v => _pin = v.Trim())), U.F("Imprimer à (vide : tout de suite)", when)))); _go = U.B("Imprimer", Print, true, "\uE749"); _go.Padding = new(26, 12, 26, 12); _go.FontSize = 16; _go.IsDefault = false;
        var foot = U.Cols("* auto", U.V(1, _sum, _sub), _go).M(20, 10, 22, 14); var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body.M(16, 4, 20, 10), Focusable = false }; (_left, _right, _foot) = (left, right, foot); _cols = new Grid { Children = { left, right, foot } }; var name = U.H(9, new Image { Source = U.Pic("logo.png"), Width = 20, Height = 20 }, U.T("Imprelia Aperçu", 13)).M(14, 0).With(x => { x.Height = Bar; x.VerticalAlignment = VerticalAlignment.Top; x.HorizontalAlignment = HorizontalAlignment.Left; }); Body = new Grid { Children = { _cols, name } };
        _late.Tick += async (_, _) => { _late.Stop(); await Apply(); }; Api.Changed += Tick; Closed += (_, _) => { Api.Changed -= Tick; _late.Stop(); if (!_sent && !App.Ending) foreach (var d in _docs) _ = Quiet(() => Api.Post($"jobs/{d.id}", new JobAction { Action = "cancel" })); }; PreviewKeyDown += (_, e) => { if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem) return; if (e.Key is Key.Right or Key.PageDown) { Turn(1); e.Handled = true; } else if (e.Key is Key.Left or Key.PageUp) { Turn(-1); e.Handled = true; } else if (e.Key == Key.Escape) Close(); else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control && _go.IsEnabled) _ = Print(); }; Tabs(); Tick(); if (_o.LayoutKey != new JobOptions().LayoutKey) Later();
    }

    static async Task Quiet(Func<Task> f) { try { await f(); } catch (ApiException) { } }
    public static DateTime? When(string s) { s = s.Trim(); var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR"); if (s.Length == 0) return null; if (TimeOnly.TryParse(s, fr, out var t)) { var d = DateTime.Today + t.ToTimeSpan(); return d < DateTime.Now ? d.AddDays(1) : d; } return DateTime.TryParse(s, fr, out var x) && x > DateTime.Now ? x : null; }
    void Use(JobOptions p) { var n = _o.Copies; foreach (var f in typeof(JobOptions).GetProperties().Where(f => f.CanWrite)) f.SetValue(_o, f.GetValue(p)); _o.Copies = n; _opts.Draw(); Later(); }
    void Later() { _late.Stop(); _late.Start(); Sum(); }
    async Task Apply() { try { foreach (var d in _docs) if (J(d.id) is { State: JobState.Held }) await Api.Post($"jobs/{d.id}", new JobAction { Action = "options", Options = _o }); _ver++; Tick(); } catch (ApiException e) { MessageBox.Show(this, e.Message, "Imprelia"); } }
    static Job? J(long id) => Api.Now.Jobs.FirstOrDefault(j => j.Id == id);

    void Tabs()
    {
        _tabs.Children.Clear(); for (var i = 0; i < _docs.Count; i++) { var k = i; var d = _docs[i]; var b = new Button { Margin = new(0, 0, 8, 0), Padding = new(10, 7, 12, 7), Content = U.H(9, U.Kind(J(d.id)?.Kind ?? FileKind.Of(d.name, ""), 26), U.T(d.name, 14, _cur == i).One().With(t => t.MaxWidth = _docs.Count > 1 ? 170 : 420)) }; b.Click += (_, _) => { _cur = k; _page = 1; _seen = 0; Tabs(); Tick(); }; if (_docs.Count == 1) { b.Background = Brushes.Transparent; b.BorderThickness = new(0); b.Padding = new(0, 0, 0, 0); } _tabs.Children.Add(b); }
    }
    void Turn(int d) { var n = J(_docs[_cur].id)?.Pages ?? 0; if (_page + d < 1 || _page + d > n) return; _page += d; _ = Load(d); }
    void Sum()
    {
        var f = _docs.Sum(d => J(d.id)?.Pages ?? 0) * _o.Copies; var two = _o.Booklet || _o.Sides is Sides.LongEdge or Sides.ShortEdge; var s = two ? _docs.Sum(d => ((J(d.id)?.Pages ?? 0) + 1) / 2) * _o.Copies : f; _sum.Text = U.Pl(s, "feuille"); var mono = _o.Color == ColorMode.Mono || _docs.All(d => J(d.id) is { ColorPages: 0 }); var cost = f * (mono ? Api.Now.Settings.CostMono : Api.Now.Settings.CostColor); _sub.Text = $"{U.Pl(f, "face")}, {(mono ? "noir et blanc" : "couleur")}{(cost > 0 ? $", {cost:#,0.##} {Api.Now.Settings.Currency}" : "")}";
    }
    void Tick()
    {
        if (_busy) return; var j = J(_docs[_cur].id); var ok = j is { State: JobState.Held, Hold: HoldReason.Draft }; _go.IsEnabled = _docs.All(d => J(d.id) is { State: JobState.Held, Hold: HoldReason.Draft }); Sum(); var n = Math.Max(1, j?.Pages ?? 1); if (_page > n) _page = n; _count.Text = ok ? $"{_page} sur {n}" : ""; _prev.IsEnabled = ok && _page > 1; _next.IsEnabled = ok && _page < n; _waiting.Visibility = ok && _img.Source is not null ? Visibility.Collapsed : Visibility.Visible;
        if (j is { Finalized: true }) { _waiting.Children[0].Visibility = Visibility.Collapsed; _wait.Text = j.StateText; } else _wait.Text = "Lecture du document"; var key = HashCode.Combine(_docs[_cur].id, _ver, n); if (ok && key != _seen) { _seen = key; _ = Load(0); }
    }
    async Task Load(int dir)
    {
        var (id, page) = (_docs[_cur].id, _page); Tick(); var b = await Api.Picture($"jobs/{id}/preview?page={page}"); if (id != _docs[_cur].id || page != _page || b is null) return; _img.Source = b; Tick(); if (!U.Motion || dir == 0 && _img.Tag is not null) return; _img.Tag = 1; var e = new CubicEase(); var t = TimeSpan.FromMilliseconds(280);
        if (dir == 0) { _fly.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(60, 0, t) { EasingFunction = e }); _sheet.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, t)); } else { _sheet.RenderTransformOrigin = new(dir > 0 ? 0 : 1, .5); _turn.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.35, 1, t) { EasingFunction = e }); _fly.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dir * 70, 0, t) { EasingFunction = e }); }
    }

    async Task Print()
    {
        if (_pin.Length is > 0 and < 4) { MessageBox.Show(this, "Le code de retrait doit avoir au moins 4 chiffres.", "Imprelia"); return; } if (_late.IsEnabled) { _late.Stop(); await Apply(); } _busy = true; _go.IsEnabled = false;
        try { foreach (var d in _docs.ToList()) { await Api.Post($"jobs/{d.id}", new JobAction { Action = "start", Options = _o, PrinterId = _target, Pin = _pin.Length > 0 ? _pin : null, At = _at?.ToUniversalTime() }); App.Follow(d.id); } }
        catch (ApiException e) { _busy = false; Tick(); MessageBox.Show(this, e.Message, "Imprelia"); return; }
        _sent = true; _last = _o; if (U.Motion) { var t = TimeSpan.FromMilliseconds(420); var e = new CubicEase { EasingMode = EasingMode.EaseIn }; _sheet.RenderTransformOrigin = new(.5, 0); _fly.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-_stage.ActualHeight, t) { EasingFunction = e }); _turn.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.5, t) { EasingFunction = e }); _turn.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.5, t) { EasingFunction = e }); await Task.Delay(430); } Close(); if (Main.I is { IsVisible: true } w) w.Go("home");
    }
}
