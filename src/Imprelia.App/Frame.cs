using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Imprelia.App;

/// <summary>
/// Cadre commun a toutes les fenetres : reduire, agrandir, fermer, deplacement par tout le haut, taille calculee sur l'ecran reel,
/// position retenue d'une fois sur l'autre, zoom du texte. Une fenetre n'est jamais plus grande que l'ecran.
/// </summary>
public class Frame : Window
{
    public const double Bar = 40; const string Key = @"HKEY_CURRENT_USER\Software\Imprelia";
    /// <summary>Vrai pendant les captures : la fenetre reste hors de l'ecran.</summary>
    public static bool Still;
    readonly string _name; readonly double _w, _h, _grip; readonly Grid _root = new(), _page = new(); readonly WindowChrome _chrome; readonly Button _max; bool _full; WindowState _before; HwndSource? _src;
    static double _zoom = Math.Clamp((Microsoft.Win32.Registry.GetValue(Key, "Zoom", 100) as int? ?? 100) / 100.0, .8, 1.75); static readonly List<Frame> All = [];

    /// <summary>Largeur et hauteur utiles, zoom compris.</summary>
    protected virtual void Fitted(double w, double h) { }
    protected UIElement Body { set { _page.Children.Clear(); _page.Children.Add(value); } }

    protected Frame(string name, double w, double h, double grip = Bar)
    {
        (_name, _w, _h, _grip) = (name, w, h, grip); All.Add(this); Width = w; Height = h; MinWidth = 460; MinHeight = 380; WindowStartupLocation = WindowStartupLocation.Manual; UseLayoutRounding = true; FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 14; Icon = U.Pic("logo.png"); SetResourceReference(BackgroundProperty, "ImpPaper");
        _chrome = new WindowChrome { CaptionHeight = grip * _zoom, ResizeBorderThickness = new(7), GlassFrameThickness = new(0, 0, 0, 1), CornerRadius = new(0), UseAeroCaptionButtons = false }; WindowChrome.SetWindowChrome(this, _chrome);
        Button Cap(string g, string tip, Action go) { var b = new Button { Width = 46, Height = 34, Padding = new(0), BorderThickness = new(0), Background = Brushes.Transparent, Content = U.Glyph(g, 10.5), Focusable = false, VerticalAlignment = VerticalAlignment.Top }.Tip(tip); b.Click += (_, _) => go(); WindowChrome.SetIsHitTestVisibleInChrome(b, true); return b; }
        var shut = Cap("\uE8BB", "Fermer", Close); shut.MouseEnter += (_, _) => { shut.Background = U.Hex("#C42B1C"); ((TextBlock)shut.Content).Foreground = Brushes.White; }; shut.MouseLeave += (_, _) => { shut.Background = Brushes.Transparent; ((TextBlock)shut.Content).SetResourceReference(TextBlock.ForegroundProperty, U.Ink); }; shut.Resources["ButtonBackgroundPointerOver"] = U.Hex("#C42B1C");
        _max = Cap("\uE922", "Agrandir", Grow); var caps = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 2, 2, 0) }; caps.Children.Add(Cap("\uE921", "Réduire", () => WindowState = WindowState.Minimized)); caps.Children.Add(_max); caps.Children.Add(shut); Panel.SetZIndex(caps, 5);
        _root.Children.Add(_page); _root.Children.Add(caps); _root.SetResourceReference(Panel.BackgroundProperty, "ImpPaper"); Content = _root; Scale(); _page.SizeChanged += (_, e) => Fitted(e.NewSize.Width, e.NewSize.Height);
        SourceInitialized += (_, _) => { _src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); _src?.AddHook(Hook); if (!Still) Place(); }; StateChanged += (_, _) => Shape(); DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => { Shape(); Fit(); }); Microsoft.Win32.SystemEvents.DisplaySettingsChanged += Moved;
        Closing += (_, _) => Remember(); Closed += (_, _) => { All.Remove(this); Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= Moved; };
        PreviewKeyDown += (_, e) =>
        {
            var ctrl = Keyboard.Modifiers == ModifierKeys.Control; e.Handled = true;
            switch (e.Key)
            {
                case System.Windows.Input.Key.F11: Full(!_full); break;
                case System.Windows.Input.Key.Escape when _full: Full(false); break;
                case System.Windows.Input.Key.Add or System.Windows.Input.Key.OemPlus when ctrl: Zoom(_zoom + .1); break;
                case System.Windows.Input.Key.Subtract or System.Windows.Input.Key.OemMinus when ctrl: Zoom(_zoom - .1); break;
                case System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0 when ctrl: Zoom(1); break;
                default: e.Handled = false; break;
            }
        };
        PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control) { Zoom(_zoom + (e.Delta > 0 ? .1 : -.1)); e.Handled = true; } };
    }

    // ------------------------------------------------------------ zoom et plein ecran
    public static double Size => _zoom;
    public static void Zoom(double z) { _zoom = Math.Round(Math.Clamp(z, .8, 1.75), 2); Microsoft.Win32.Registry.SetValue(Key, "Zoom", (int)Math.Round(_zoom * 100)); foreach (var f in All) f.Scale(); }
    void Scale() { _page.LayoutTransform = _zoom == 1 ? Transform.Identity : new ScaleTransform(_zoom, _zoom); _chrome.CaptionHeight = _grip * _zoom; }
    void Grow() { if (_full) { Full(false); return; } WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
    public void Full(bool on)
    {
        if (on == _full) return; _full = on; if (on) { _before = WindowState; Remember(); WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowState = WindowState.Maximized; } else { WindowState = WindowState.Normal; WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize; WindowState = _before; } Shape();
    }
    /// <summary>Permet de saisir la fenetre par une zone vide, en plus de la barre du haut.</summary>
    public void Handle(UIElement e) => e.MouseLeftButtonDown += (_, a) => { if (a.OriginalSource is not (Panel or Border or Image or TextBlock)) return; if (a.ClickCount == 2) Grow(); else if (WindowState == WindowState.Normal && a.ButtonState == MouseButtonState.Pressed) DragMove(); };

    // ------------------------------------------------------------ taille et position
    /// <summary>Une fenetre agrandie deborde un peu de l'ecran : on rentre son contenu d'autant.</summary>
    void Shape()
    {
        var on = WindowState == WindowState.Maximized; ((TextBlock)_max.Content).Text = on ? "\uE923" : "\uE922"; _max.Tip(_full ? "Quitter le plein écran" : on ? "Taille normale" : "Agrandir"); if (!on || _src is null || !GetWindowRect(_src.Handle, out var r)) { _root.Margin = default; return; }
        var m = Screen(MonitorFromWindow(_src.Handle, 2)); var a = _full ? m.All : m.Work; var k = VisualTreeHelper.GetDpi(this).DpiScaleX; double In(int v) => Math.Clamp(v / k, 0, 16); _root.Margin = new(In(a.L - r.L), In(a.T - r.T), In(r.R - a.R), In(r.B - a.B));
    }
    void Moved(object? s, EventArgs e) => Dispatcher.BeginInvoke(() => { Shape(); Fit(); }, System.Windows.Threading.DispatcherPriority.Background);

    void Place()
    {
        if (_src is null) return; RECT want = default; var known = Microsoft.Win32.Registry.GetValue(Key, "Fenetre." + _name, null) is string t && t.Split(',') is { Length: 5 } p && p.All(x => int.TryParse(x, out _)) && (want = new() { L = int.Parse(p[0]), T = int.Parse(p[1]), R = int.Parse(p[2]), B = int.Parse(p[3]) }) is { } && want.R - want.L > 200 && MonitorFromRect(ref want, 0) != 0; var big = known && Microsoft.Win32.Registry.GetValue(Key, "Fenetre." + _name, "") is string z && z.EndsWith(",1"); GetCursorPos(out var c); var m = known ? MonitorFromRect(ref want, 2) : MonitorFromPoint(c, 2); var s = Screen(m); GetDpiForMonitor(m, 0, out var dpi, out _); var k = dpi / 96.0;
        if (!known) { var w = (int)Math.Min(_w * k, s.Work.W * .96); var h = (int)Math.Min(_h * k, s.Work.H * .95); var n = All.Count(f => f != this && f._name == _name) * (int)(28 * k); want = new() { L = s.Work.L + (s.Work.W - w) / 2 + n, T = s.Work.T + (s.Work.H - h) / 2 + n }; want.R = want.L + w; want.B = want.T + h; }
        Within(ref want, s.Work); MinWidth = Math.Min(MinWidth, s.Work.W / k); MinHeight = Math.Min(MinHeight, s.Work.H / k); SetWindowPos(_src.Handle, 0, want.L, want.T, want.W, want.H, 0x14); SetWindowPos(_src.Handle, 0, want.L, want.T, want.W, want.H, 0x14); if (big) WindowState = WindowState.Maximized;
    }
    /// <summary>L'ecran a change (autre moniteur, autre definition) : la fenetre se remet entierement dedans.</summary>
    void Fit() { if (Still || _src is null || WindowState != WindowState.Normal || !GetWindowRect(_src.Handle, out var r)) return; var s = Screen(MonitorFromRect(ref r, 2)); var n = r; Within(ref n, s.Work); if (n.L != r.L || n.T != r.T || n.R != r.R || n.B != r.B) SetWindowPos(_src.Handle, 0, n.L, n.T, n.W, n.H, 0x14); }
    static void Within(ref RECT r, RECT a) { var w = Math.Min(r.W, a.W); var h = Math.Min(r.H, a.H); r.L = Math.Clamp(r.L, a.L, a.R - w); r.T = Math.Clamp(r.T, a.T, a.B - h); r.R = r.L + w; r.B = r.T + h; }
    void Remember()
    {
        if (Still || _full || _src is null) return; var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() }; if (!GetWindowPlacement(_src.Handle, ref p)) return; var r = p.normal; var s = Screen(MonitorFromWindow(_src.Handle, 2)); r.L += s.Work.L - s.All.L; r.R += s.Work.L - s.All.L; r.T += s.Work.T - s.All.T; r.B += s.Work.T - s.All.T; Microsoft.Win32.Registry.SetValue(Key, "Fenetre." + _name, $"{r.L},{r.T},{r.R},{r.B},{(WindowState == WindowState.Maximized ? 1 : 0)}");
    }

    // ------------------------------------------------------------ Windows
    bool _over;
    void Over(bool on) { if (on == _over) return; _over = on; if (on) _max.SetResourceReference(BackgroundProperty, "ImpTrack"); else _max.Background = Brushes.Transparent; }
    nint Hook(nint h, int m, nint w, nint l, ref bool done)
    {
        switch (m)
        {
            // Le bouton Agrandir annonce sa place a Windows 11, qui montre alors ses dispositions d'ecran.
            case 0x84: { if (_full || !_max.IsVisible) return 0; var p = _max.PointFromScreen(new((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))); var on = p.X >= 0 && p.Y >= 0 && p.X < _max.ActualWidth && p.Y < _max.ActualHeight; Over(on); if (!on) return 0; done = true; return 9; }
            case 0x2A2: Over(false); return 0;
            case 0xA1 when w == 9: done = true; return 0;
            case 0xA2 when w == 9: done = true; Grow(); return 0;
            case 0x232: Dispatcher.BeginInvoke(() => { if (_src is not null && WindowState == WindowState.Normal && GetWindowRect(_src.Handle, out var r)) { var s = Screen(MonitorFromRect(ref r, 2)).Work; if (r.W > s.W || r.H > s.H || r.T < s.T) Fit(); } }); return 0;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public readonly int W => R - L; public readonly int H => B - T; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT All, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPLACEMENT { public int length, flags, show; public POINT min, max; public RECT normal; }
    static MONITORINFO Screen(nint m) { var i = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() }; GetMonitorInfo(m, ref i); return i; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out RECT r); [DllImport("user32.dll")] static extern bool GetWindowPlacement(nint h, ref WINDOWPLACEMENT p); [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h, uint f); [DllImport("user32.dll")] static extern nint MonitorFromRect(ref RECT r, uint f); [DllImport("user32.dll")] static extern nint MonitorFromPoint(POINT p, uint f); [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(nint m, ref MONITORINFO i); [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p); [DllImport("user32.dll")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint f); [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint m, int t, out uint x, out uint y);
}

/// <summary>Colonnes qui se replient : si le texte n'a plus assez de place, les boutons passent dessous.</summary>
public sealed class Row : Grid
{
    bool _low; const double Need = 150;
    public Row() { RowDefinitions.Add(new() { Height = GridLength.Auto }); }
    protected override Size MeasureOverride(Size z)
    {
        var n = ColumnDefinitions.Count; if (double.IsInfinity(z.Width) || n < 2 || InternalChildren.Count < 2) return base.MeasureOverride(z); var last = InternalChildren[^1]; var end = ColumnDefinitions[^1].Width; double used = 0; for (var i = 0; i < InternalChildren.Count; i++) { var c = InternalChildren[i]; var w = ColumnDefinitions[Math.Min(i, n - 1)].Width; if (w.IsAbsolute) used += w.Value; else if (w.IsAuto) { c.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); used += c.DesiredSize.Width; } }
        // "... * auto" : le dernier (les actions) descend. "auto *" : c'est le texte qui descend sous une grande image.
        var can = end.IsAuto && ColumnDefinitions.Any(c => c.Width.IsStar) && (last is Button or Panel or ContentControl) || n == 2 && ColumnDefinitions[0].Width.IsAuto && end.IsStar && InternalChildren[0].DesiredSize.Width > 150; var low = can && last.Visibility == Visibility.Visible && !(end.IsAuto && last.DesiredSize.Width < 64) && z.Width - used < (end.IsStar ? 240 : Need);
        if (low != _low) { _low = low; if (low) { if (RowDefinitions.Count < 2) RowDefinitions.Add(new() { Height = GridLength.Auto }); SetRow(last, 1); var from = n > 2 && ColumnDefinitions[0].Width.IsAuto && InternalChildren[0].DesiredSize.Width < 60 ? 1 : 0; SetColumn(last, from); SetColumnSpan(last, n - from); if (last is FrameworkElement f) { f.Tag ??= f.Margin; f.Margin = new(0, 10, 0, 0); if (end.IsAuto) f.HorizontalAlignment = HorizontalAlignment.Left; } } else { SetRow(last, 0); SetColumn(last, n - 1); SetColumnSpan(last, 1); if (last is FrameworkElement { Tag: Thickness t } f) { f.Margin = t; f.HorizontalAlignment = HorizontalAlignment.Stretch; } } }
        return base.MeasureOverride(z);
    }
}
