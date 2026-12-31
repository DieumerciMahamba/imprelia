using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Imprelia.App;

/// <summary>
/// La salle d'impression en relief : l'ordinateur a gauche, les imprimantes a droite. Pendant une impression, les feuilles
/// (avec la vraie premiere page du document) quittent l'ecran, entrent dans l'imprimante choisie et ressortent.
/// Immobile quand rien ne s'imprime : la carte graphique et le processeur ne travaillent alors pas.
/// </summary>
public sealed class Scene : Grid
{
    readonly Viewport3D _v = new() { ClipToBounds = true, IsHitTestVisible = false }; readonly Canvas _labels = new() { IsHitTestVisible = false }; readonly Model3DGroup _room = new(), _paper = new();
    readonly PerspectiveCamera _cam = new() { FieldOfView = 40 }; readonly GeometryModel3D _screen; readonly Dictionary<string, Machine> _machines = []; readonly List<Sheet> _sheets = []; bool _run; TimeSpan _last; string _layout = "", _shown = ""; readonly TextBlock _who = Label("");
    sealed class Machine { public double X, S = 1; public SolidColorBrush Lamp = null!; public TextBlock Name = null!, State = null!; }
    sealed class Sheet { public GeometryModel3D G = null!; public MatrixTransform3D M = new(); public string Printer = ""; public double T; public long Job; }

    static Color C(string h) => (Color)ColorConverter.ConvertFromString(h);
    static Material Mat(Color c, double shine = 0) { var d = new DiffuseMaterial(new SolidColorBrush(c)); if (shine <= 0) return d; var g = new MaterialGroup(); g.Children.Add(d); g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb((byte)(shine * 255), 255, 255, 255)), 40)); return g; }
    static Material Lit(Brush b) { var g = new MaterialGroup(); g.Children.Add(new DiffuseMaterial(Brushes.Black)); g.Children.Add(new EmissiveMaterial(b)); return g; }
    static TextBlock Label(string s) => U.T(s, 13, true).With(t => { t.Foreground = Brushes.White; t.TextAlignment = TextAlignment.Center; t.One(); t.Width = 190; });

    /// <summary>Bloc aux coins arrondis, pose sur y = 0.</summary>
    static MeshGeometry3D Block(double w, double h, double d, double r)
    {
        var m = new MeshGeometry3D(); var p = new List<(double x, double z, Vector3D n)>(); const int N = 7; foreach (var (cx, cz, a0) in new[] { (w / 2 - r, d / 2 - r, 0.0), (-w / 2 + r, d / 2 - r, 90), (-w / 2 + r, -d / 2 + r, 180), (w / 2 - r, -d / 2 + r, 270) }) for (var i = 0; i <= N; i++) { var a = (a0 + 90.0 * i / N) * Math.PI / 180; p.Add((cx + r * Math.Cos(a), cz + r * Math.Sin(a), new(Math.Cos(a), 0, Math.Sin(a)))); }
        for (var i = 0; i < p.Count; i++) { var q = p[i]; m.Positions.Add(new(q.x, 0, q.z)); m.Normals.Add(q.n); m.Positions.Add(new(q.x, h, q.z)); m.Normals.Add(q.n); } for (var i = 0; i < p.Count; i++) { int a = 2 * i, b = 2 * ((i + 1) % p.Count); foreach (var t in new[] { a, a + 1, b, b, a + 1, b + 1 }) m.TriangleIndices.Add(t); }
        var top = m.Positions.Count; foreach (var q in p) { m.Positions.Add(new(q.x, h, q.z)); m.Normals.Add(new(0, 1, 0)); } for (var i = 1; i < p.Count - 1; i++) { m.TriangleIndices.Add(top); m.TriangleIndices.Add(top + i + 1); m.TriangleIndices.Add(top + i); } m.Freeze(); return m;
    }
    static MeshGeometry3D Plate(double w, double h) { var m = new MeshGeometry3D { Positions = [new(-w / 2, h / 2, 0), new(-w / 2, -h / 2, 0), new(w / 2, -h / 2, 0), new(w / 2, h / 2, 0)], TextureCoordinates = [new(0, 0), new(0, 1), new(1, 1), new(1, 0)], TriangleIndices = [0, 1, 2, 0, 2, 3], Normals = [new(0, 0, 1), new(0, 0, 1), new(0, 0, 1), new(0, 0, 1)] }; m.Freeze(); return m; }
    static Transform3D At(double x, double y, double z, double rx = 0, double ry = 0, double s = 1) { var m = Matrix3D.Identity; if (s != 1) m.Scale(new Vector3D(s, s, s)); if (rx != 0) m.Rotate(new Quaternion(new(1, 0, 0), rx)); if (ry != 0) m.Rotate(new Quaternion(new(0, 1, 0), ry)); m.Translate(new(x, y, z)); return new MatrixTransform3D(m); }
    static GeometryModel3D G(Geometry3D g, Material m, Transform3D t, Material? back = null) => new(g, m) { Transform = t, BackMaterial = back };
    static Brush Shade() { var b = new RadialGradientBrush(Color.FromArgb(120, 0, 8, 24), Color.FromArgb(0, 0, 8, 24)); b.Freeze(); return b; }

    static Brush Page(ImageSource? img)
    {
        if (img is not null) { var b = new ImageBrush(img) { Stretch = Stretch.Fill }; b.Freeze(); return b; }
        var d = new DrawingGroup(); using (var c = d.Open()) { c.DrawRectangle(Brushes.White, null, new(0, 0, 210, 297)); c.DrawRoundedRectangle(U.Hex("#1484D8"), null, new(24, 28, 90, 16), 3, 3); for (var i = 0; i < 11; i++) c.DrawRoundedRectangle(U.Hex("#C4D5E8"), null, new(24, 66 + i * 18, i % 4 == 3 ? 100 : 162, 7), 2, 2); } var x = new DrawingBrush(d); x.Freeze(); return x;
    }
    static Brush Desk(Brush page)
    {
        var d = new DrawingGroup(); using (var c = d.Open()) { c.DrawRectangle(new LinearGradientBrush(C("#1E6FC2"), C("#0B2F6B"), 60), null, new(0, 0, 320, 200)); c.DrawRoundedRectangle(U.Hex("#EAF2FB"), null, new(88, 18, 144, 164), 6, 6); c.DrawRectangle(page, null, new(110, 28, 100, 142)); } var x = new DrawingBrush(d); x.Freeze(); return x;
    }

    public Scene()
    {
        Height = 340; ClipToBounds = true; Children.Add(new Border { CornerRadius = new(12), Background = new RadialGradientBrush(C("#1D5DA8"), C("#071732")) { Center = new(.5, .3), GradientOrigin = new(.5, .25), RadiusX = .8, RadiusY = 1.05 } }); Children.Add(_v); Children.Add(_labels); _v.Camera = _cam;
        var lights = new Model3DGroup(); lights.Children.Add(new AmbientLight(C("#6D7B92"))); lights.Children.Add(new DirectionalLight(C("#B9C2CF"), new(.35, -1, -.75))); lights.Children.Add(new DirectionalLight(C("#3B4C66"), new(-1, -.25, -.4)));
        var pc = new Model3DGroup { Transform = At(-3.2, 0, 0, 0, 24) }; var dark = Mat(C("#26364F"), .35); pc.Children.Add(G(Plate(3.4, 1.8), new DiffuseMaterial(Shade()), At(0, .004, .1, -90))); pc.Children.Add(G(Block(1.15, .07, .75, .16), dark, At(0, 0, 0))); pc.Children.Add(G(Block(.2, .6, .12, .05), dark, At(0, .05, -.08)));
        pc.Children.Add(G(Block(2.75, .1, 1.78, .09), dark, At(0, 1.42, -.05, 90))); _screen = G(Plate(2.6, 1.62), Lit(Desk(Page(null))), At(0, 1.42, .06)); pc.Children.Add(_screen); pc.Children.Add(G(Block(1.9, .05, .6, .08), Mat(C("#DCE6F2"), .2), At(.05, 0, .95)));
        _v.Children.Add(new ModelVisual3D { Content = lights }); _v.Children.Add(new ModelVisual3D { Content = pc }); _v.Children.Add(new ModelVisual3D { Content = _room }); _v.Children.Add(new ModelVisual3D { Content = _paper }); _labels.Children.Add(_who); SizeChanged += (_, _) => Aim(); IsVisibleChanged += (_, _) => Pace(); Unloaded += (_, _) => { _run = false; CompositionTarget.Rendering -= Tick; }; Loaded += (_, _) => Pace();
    }

    void Aim()
    {
        // Le champ est horizontal : la largeur est toujours entiere, une vue tres allongee recule pour garder la hauteur.
        var a = ActualWidth / Math.Max(1, ActualHeight); var z = 13.4 * Math.Max(1, a / 2.75); _cam.Position = new(.1, 1.3 + z * .19, z); _cam.LookDirection = new Point3D(.1, 1.02, 0) - _cam.Position; _cam.UpDirection = new(0, 1, 0); Place();
    }
    Point Flat(Point3D p)
    {
        var f = _cam.LookDirection; f.Normalize(); var r = Vector3D.CrossProduct(f, _cam.UpDirection); r.Normalize(); var u = Vector3D.CrossProduct(r, f); var d = p - _cam.Position; var k = ActualWidth / 2 / (Vector3D.DotProduct(d, f) * Math.Tan(_cam.FieldOfView * Math.PI / 360)); return new(ActualWidth / 2 + Vector3D.DotProduct(d, r) * k, ActualHeight / 2 - Vector3D.DotProduct(d, u) * k);
    }
    void Place()
    {
        if (ActualWidth < 10) return; _labels.Visibility = ActualWidth < 520 ? Visibility.Collapsed : Visibility.Visible; void Put(TextBlock t, Point p, double dy) { t.Width = Math.Clamp(ActualWidth / 7.2, 90, 200); Canvas.SetLeft(t, p.X - t.Width / 2); Canvas.SetTop(t, Math.Min(ActualHeight - 38 + dy, p.Y + dy)); } Put(_who, Flat(new(-3.3, 0, 1.5)), 6); foreach (var m in _machines.Values) { var p = Flat(new(m.X, 0, 1.5 * m.S)); Put(m.Name, p, 6); Put(m.State, p, 23); }
    }

    /// <summary>Au plus quatre imprimantes : celles qui travaillent d'abord.</summary>
    public void Show(Snapshot s)
    {
        var jobs = s.Jobs.Where(j => j.State is JobState.Processing or JobState.Printing).ToList(); var l = s.Printers.Where(p => p.Config.Enabled).OrderByDescending(p => jobs.Any(j => j.PrinterId == p.Config.Id) || _machines.ContainsKey(p.Config.Id) && jobs.Count == 0).Take(4).OrderBy(p => p.Config.Name).ToList(); var key = string.Join('|', l.Select(p => p.Config.Id));
        if (key != _layout || _machines.Count == 0 && l.Count == 0 && _room.Children.Count == 0) { _layout = key; Build(l); }
        foreach (var p in l) if (_machines.TryGetValue(p.Config.Id, out var m)) { m.Name.Text = p.Config.Name; m.State.Text = p.Live.Message; m.Lamp.Color = p.Live.Status switch { PrinterStatus.Ready => C("#46E0A0"), PrinterStatus.Printing => C("#59B8FF"), PrinterStatus.Warning or PrinterStatus.Paused => C("#FFC23C"), PrinterStatus.Unknown => C("#8FA3BC"), _ => C("#FF5A6E") }; }
        _who.Text = jobs.Count > 0 ? jobs[0].User : s.Server.Machine; var on = jobs.Where(j => _machines.ContainsKey(j.PrinterId) && l.First(p => p.Config.Id == j.PrinterId).Live.Status is PrinterStatus.Ready or PrinterStatus.Printing or PrinterStatus.Warning).Take(4).ToList();
        foreach (var x in _sheets.Where(x => on.All(j => j.Id != x.Job)).ToList()) { _sheets.Remove(x); _paper.Children.Remove(x.G); }
        foreach (var j in on.Where(j => _sheets.All(x => x.Job != j.Id))) _ = Feed(j); if (on.Count == 0 && _shown.Length > 0) { _shown = ""; _screen.Material = Lit(Desk(Page(null))); } Pace();
    }

    async Task Feed(Job j)
    {
        var n = Math.Clamp(j.Impressions, 1, 3); Brush b = Page(null); void Set(Brush x) { foreach (var s in _sheets.Where(s => s.Job == j.Id)) s.G.Material = Paint(x); _shown = j.Id.ToString(); _screen.Material = Lit(Desk(x)); }
        for (var i = 0; i < n; i++) { var s = new Sheet { Printer = j.PrinterId, Job = j.Id, T = -.34 * i }; s.G = new GeometryModel3D(Plate(.98, 1.386), Paint(b)) { Transform = s.M, BackMaterial = Paint(Brushes.White) }; s.M.Matrix = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -50, 0, 1); _sheets.Add(s); _paper.Children.Add(s.G); }
        Set(b); if (j.HasPreview && !j.HasPin && await Api.Picture($"jobs/{j.Id}/preview") is { } img && _sheets.Any(s => s.Job == j.Id)) Set(Page(img));
        if (!U.Motion) { foreach (var s in _sheets) s.T = .86; Move(0); }
    }
    static Material Paint(Brush b) { var g = new MaterialGroup(); g.Children.Add(new DiffuseMaterial(b)); g.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(34, 38, 44)))); return g; }

    void Build(List<PrinterView> l)
    {
        foreach (var m in _machines.Values) { _labels.Children.Remove(m.Name); _labels.Children.Remove(m.State); } _machines.Clear(); _room.Children.Clear(); var n = Math.Max(1, l.Count); var gap = n switch { 1 => 0, 2 => 2.45, 3 => 1.8, _ => 1.4 }; var size = n switch { 1 => 1.28, 2 => 1.02, 3 => .8, _ => .64 };
        for (var i = 0; i < n; i++)
        {
            var x = n == 1 ? 2.5 : (n == 2 ? 1.1 : n == 3 ? .4 : -.1) + i * gap; var lamp = new SolidColorBrush(C("#8FA3BC")); var g = new Model3DGroup { Transform = At(x, 0, 0, 0, -12, size) }; var body = Mat(C("#E9F0F8"), .3); var grey = Mat(C("#B5C5D9"), .2); var black = Mat(C("#0D1A2E"), .5);
            g.Children.Add(G(Plate(3.1, 2.6), new DiffuseMaterial(Shade()), At(0, .004, .2, -90))); g.Children.Add(G(Block(2.05, .16, 1.5, .16), Mat(C("#2B4266"), .3), At(0, 0, 0))); g.Children.Add(G(Block(2, .74, 1.45, .17), body, At(0, .16, 0))); g.Children.Add(G(Block(1.8, .1, 1.24, .16), grey, At(0, .9, -.04)));
            g.Children.Add(G(Plate(1.36, .17), black, At(0, .42, .7255))); g.Children.Add(G(Block(1.3, .035, .85, .08), grey, At(0, .22, 1.02))); g.Children.Add(G(Plate(1.3, .06), black, At(0, 1.003, -.32, -90))); g.Children.Add(G(Plate(1.2, .8), grey, At(0, 1.32, -.52, -16), grey)); g.Children.Add(G(Plate(.42, .15), Mat(C("#16294A"), .6), At(-.66, .74, .7255))); g.Children.Add(G(Plate(.34, .09), Lit(U.Hex("#2A7CC9")), At(-.66, .74, .727))); g.Children.Add(G(Plate(.075, .075), Lit(lamp), At(.78, .74, .727))); _room.Children.Add(g);
            if (l.Count == 0) continue; var m = new Machine { X = x, S = size, Lamp = lamp, Name = Label(""), State = Label("").With(t => { t.FontWeight = FontWeights.Normal; t.FontSize = 12; t.Foreground = U.Hex("#B8CDE8"); }) }; _machines[l[i].Config.Id] = m; _labels.Children.Add(m.Name); _labels.Children.Add(m.State);
        }
        Place();
    }

    void Pace()
    {
        var want = _sheets.Count > 0 && IsVisible && U.Motion && Window.GetWindow(this) is { WindowState: not WindowState.Minimized }; if (want == _run) return; _run = want; if (want) { _last = default; CompositionTarget.Rendering += Tick; } else CompositionTarget.Rendering -= Tick;
    }
    void Tick(object? o, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime; if (_last == default) _last = now; var dt = (now - _last).TotalSeconds; if (dt < .03) return; _last = now; if (Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) { Pace(); return; } Move(Math.Min(dt, .1));
    }

    static double Ease(double x) => x < .5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;
    void Move(double dt)
    {
        foreach (var s in _sheets)
        {
            s.T += dt / 3.2; if (s.T > 1) s.T -= 1.02; if (s.T < 0 || !_machines.TryGetValue(s.Printer, out var m)) continue; var k = m.S; var t = s.T; double x, y, z, rx, ry = 0, sc = k;
            if (t < .5) { var u = Ease(t / .5); double x0 = -3.1, y0 = 1.45, z0 = .5, x2 = m.X, y2 = 2.35 * k, z2 = -.33 * k, x1 = (x0 + x2) / 2, y1 = 3.3, z1 = 1.5; double q(double a, double b, double c) => (1 - u) * (1 - u) * a + 2 * u * (1 - u) * b + u * u * c; (x, y, z) = (q(x0, x1, x2), q(y0, y1, y2), q(z0, z1, z2)); rx = -14 * u + 18 * Math.Sin(u * Math.PI); ry = 24 * (1 - u) - 12 * u + 34 * Math.Sin(u * Math.PI); sc = .75 + (k - .75) * u; }
            else if (t < .66) { var u = (t - .5) / .16; (x, y, z, rx, ry) = (m.X, (2.35 - 1.85 * u) * k, -.33 * k, -14 * (1 - u), -12); }
            else if (t < .93) { var u = Ease((t - .66) / .27); var a = -12 * Math.PI / 180; var d = (-.1 + 1.2 * u) * k; (x, y, z, rx, ry) = (m.X + d * Math.Sin(a), (.42 - .13 * u) * k, d * Math.Cos(a), -88 + 2 * u, -12); }
            else { var u = (t - .93) / .07; var a = -12 * Math.PI / 180; var d = 1.1 * k; (x, y, z, rx, ry, sc) = (m.X + d * Math.Sin(a), .29 * k, d * Math.Cos(a), -86, -12, k * (1 - .02 * u)); }
            var r = Matrix3D.Identity; r.Scale(new Vector3D(sc, sc, sc)); r.Rotate(new Quaternion(new(1, 0, 0), rx)); r.Rotate(new Quaternion(new(0, 1, 0), ry)); r.Translate(new(x, y, z)); s.M.Matrix = r;
        }
    }
}
