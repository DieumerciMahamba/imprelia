using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Imprelia.App;

public abstract class PageView : StackPanel
{
    string _seen = ""; public virtual string Title => ""; public virtual UIElement? Tools() => null;
    /// <summary>Ce dont la page depend : elle n'est redessinee que si cela change.</summary>
    protected virtual object Key(Snapshot s) => 0; protected abstract void Draw(Snapshot s);
    public virtual void Update(Snapshot s, bool force = false) { var k = Json.Write(Key(s)); if (!force && k == _seen) return; _seen = k; Children.Clear(); Draw(s); }
    protected void Add(params UIElement?[] k) { foreach (var e in k) if (e is not null) { if (Children.Count > 0 && e is FrameworkElement f && f.Margin == default) f.Margin = new(0, 16, 0, 0); Children.Add(e); } }
    public void Redraw() => Update(Api.Now, true);
    /// <summary>Montre une partie precise de la page.</summary>
    public virtual void Open(string part) { }
}

public sealed class Main : Frame
{
    public static Main? I { get; private set; }
    readonly StackPanel _nav = new(), _toasts = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 26) }; readonly ContentControl _tools = new() { VerticalAlignment = VerticalAlignment.Center }; readonly TextBlock _title = U.T("", 26, true); readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; readonly Grid _veil = new() { Visibility = Visibility.Collapsed }; readonly Border _down = new() { Padding = new(18, 12, 18, 12), Margin = new(30, 0, 30, 12), CornerRadius = new(10), Visibility = Visibility.Collapsed };
    readonly Dictionary<string, (string t, string g, Func<PageView> make)> _pages = new() { ["home"] = ("Accueil", "\uE80F", () => new HomePage()), ["queue"] = ("File d'attente", "\uE8FD", () => new QueuePage()), ["printers"] = ("Imprimantes", "\uE749", () => new PrintersPage()), ["history"] = ("Historique", "\uE81C", () => new HistoryPage()), ["files"] = ("Fichiers partagés", "\uE8B7", () => new FilesPage()), ["people"] = ("Personnes", "\uE716", () => new PeoplePage()), ["connect"] = ("Connecter", "\uE8EA", () => new ConnectPage()), ["health"] = ("Diagnostic", "\uE95E", () => new HealthPage()), ["settings"] = ("Réglages", "\uE713", () => new SettingsPage()), ["about"] = ("À propos", "\uE946", () => new AboutPage()) };
    readonly TextBlock _state = U.T("", 12.5), _addr = U.T("", 12.5); readonly System.Windows.Shapes.Ellipse _dot = U.Dot(U.Faint, 9); PageView? _page; string _at = ""; readonly Dictionary<string, TextBlock> _badge = [];
    public PageView? Page => _page;

    readonly List<UIElement> _wide = []; readonly ColumnDefinition _rail = new() { Width = new(232) }; FrameworkElement _brand = null!, _foot = null!; Grid _head = null!; double _gap = 30; Border? _card; double _cardWidth;

    /// <summary>S'adapte a la place : menu complet, ou reduit a ses icones ; marges, scene et boites suivent.</summary>
    protected override void Fitted(double w, double h)
    {
        var slim = w < 960; _rail.Width = new(slim ? 64 : 232); foreach (var e in _wide) e.Visibility = slim ? Visibility.Collapsed : Visibility.Visible; _gap = w < 700 ? 16 : slim ? 22 : 30; _brand.Margin = slim ? new(14, h < 560 ? 10 : 20, 0, h < 560 ? 8 : 18) : new(20, h < 620 ? 12 : 22, 12, h < 620 ? 12 : 22); _foot.Margin = slim ? new(27, 0, 0, 18) : new(22, 6, 12, h < 620 ? 10 : 18); foreach (Border b in _nav.Children) { b.Margin = new(slim ? 8 : 12, 1, slim ? 8 : 12, 1); b.Padding = new(slim ? 14 : 12, h < 640 ? 7 : 10, slim ? 0 : 12, h < 640 ? 7 : 10); b.ToolTip = slim ? b.GetValue(System.Windows.Automation.AutomationProperties.NameProperty) : null; }
        _head.Margin = new(_gap, Bar - 2, _gap, 12); _down.Margin = new(_gap, 0, _gap, 12); _toasts.Margin = new(12, 0, 12, 20); if (_page is not null) _page.Margin = new(_gap, 6, _gap, 30); (_page as HomePage)?.Room(w - _rail.Width.Value, h); Card();
    }
    void Card() { if (_card is null) return; _card.Width = Math.Min(_cardWidth, Math.Max(200, _veil.ActualWidth > 0 ? _veil.ActualWidth - 24 : ActualWidth - 24)); _card.MaxHeight = Math.Max(180, (_veil.ActualHeight > 0 ? _veil.ActualHeight : ActualHeight) - 2 * Bar - 4); }

    public Main() : base("accueil", 1180, 780, 84)
    {
        I = this; Title = "Imprelia"; AllowDrop = true;
        var side = new DockPanel { LastChildFill = true, Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#0C2A5E"), (Color)ColorConverter.ConvertFromString("#071732"), 90) };
        var brand = U.H(12, new Image { Source = U.Pic("logo.png"), Width = 40, Height = 40 }, U.V(0, new TextBlock { Text = "Imprelia", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = new("Segoe UI Variable Display, Segoe UI") }, new TextBlock { Text = "Serveur d'impression", FontSize = 12, Foreground = U.Hex("#A9BCD6") })); _brand = brand; _wide.Add(brand.Children[1]); DockPanel.SetDock(brand, Dock.Top); side.Children.Add(brand);
        _state.Foreground = Brushes.White; _addr.Foreground = U.Hex("#A9BCD6"); var foot = U.V(3, U.H(8, _dot, _state), _addr); _foot = foot; _wide.Add(_state); _wide.Add(_addr); DockPanel.SetDock(foot, Dock.Bottom); side.Children.Add(foot); foreach (var (k, p) in _pages) _nav.Children.Add(Item(k, p.t, p.g)); var rail = new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }; System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_nav, true); System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_tools, true); System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_veil, true); side.Children.Add(rail); Handle(side);
        var head = _head = U.Cols("* auto", _title, _tools); var right = new Grid(); right.RowDefinitions.Add(new() { Height = GridLength.Auto }); right.RowDefinitions.Add(new() { Height = GridLength.Auto }); right.RowDefinitions.Add(new()); right.Children.Add(head); right.Children.Add(_down.At(0, 1)); right.Children.Add(_scroll.At(0, 2)); right.SetResourceReference(BackgroundProperty, "ImpPaper");
        _down.Background = U.Hex("#B4233C"); _down.Child = U.Cols("* auto", new TextBlock { Text = "Le moteur d'impression est arrêté. Les documents déjà reçus sont conservés et reprendront dès son redémarrage.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0) }, U.B("Redémarrer", async () => { if (await Api.Admin("service-start") is { } e) Toast(e, true); }));
        Body = new Grid().With(g => { g.ColumnDefinitions.Add(_rail); g.ColumnDefinitions.Add(new()); g.Children.Add(side); g.Children.Add(right.At(1)); g.Children.Add(_toasts.At(1)); g.Children.Add(_veil.At(0, 0, 2)); });
        Api.Changed += Refresh; Closing += (_, e) => { if (!App.Quitting) { e.Cancel = true; Hide(); App.Hidden(); } }; Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) App.PrintFiles(f); }; StateChanged += (_, _) => Refresh(); IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _veil.Visibility == Visibility.Visible) { Done(null); e.Handled = true; } else if (e.Key == Key.F1) Go("about"); else if (Keyboard.Modifiers != ModifierKeys.Control || _veil.Visibility == Visibility.Visible) return; else if (e.Key == Key.O) App.PickFiles(); else if (e.Key == Key.V && Keyboard.FocusedElement is not (TextBox or PasswordBox)) { App.Paste(); e.Handled = true; } else if (e.Key is >= Key.D1 and <= Key.D9 && _pages.Keys.ElementAtOrDefault(e.Key - Key.D1) is { } to) { Go(to); e.Handled = true; } }; Go("home");
    }

    FrameworkElement Item(string k, string t, string g)
    {
        var badge = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }; _badge[k] = badge; var b = new Border { Tag = k, Cursor = Cursors.Hand, CornerRadius = new(8), Margin = new(12, 1, 12, 1), Padding = new(12, 10, 12, 10), Background = Brushes.Transparent, Focusable = true, Child = U.Cols("30 * auto", U.Glyph(g, 17).With(x => { x.Foreground = U.Hex("#CFE6FB"); x.HorizontalAlignment = HorizontalAlignment.Left; }), new TextBlock { Text = t, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }.With(_wide.Add), badge.With(_wide.Add)) }; System.Windows.Automation.AutomationProperties.SetName(b, t); KeyboardNavigation.SetIsTabStop(b, true);
        b.MouseEnter += (_, _) => { if (_at != k) b.Background = U.Hex("#1AFFFFFF"); }; b.MouseLeave += (_, _) => { if (_at != k) b.Background = Brushes.Transparent; }; b.MouseLeftButtonUp += (_, _) => Go(k); b.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Go(k); e.Handled = true; } }; return b;
    }

    public void Go(string k, string part = "")
    {
        if (!_pages.TryGetValue(k, out var p)) return; _at = k; foreach (Border b in _nav.Children) b.Background = (string)b.Tag == k ? U.Hex("#33FFFFFF") : Brushes.Transparent; _page = p.make(); _page.Margin = new(_gap, 6, _gap, 30); (_page as HomePage)?.Room(ActualWidth / Size - _rail.Width.Value, ActualHeight / Size); _title.Text = _page.Title.Length > 0 ? _page.Title : p.t; _tools.Content = _page.Tools(); _scroll.Content = _page; _scroll.ScrollToTop(); if (part.Length > 0) _page.Open(part); _page.Update(Api.Now, true); U.Rise(_page);
    }

    void Refresh()
    {
        var s = Api.Now; _down.Visibility = Api.Online ? Visibility.Collapsed : Visibility.Visible; var live = s.Jobs.Count(j => !j.Finalized); _dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, !Api.Online ? U.Bad : s.Settings.ServerPaused ? U.Warn : U.Ok); _state.Text = !Api.Online ? "Moteur arrêté" : s.Settings.ServerPaused ? "En pause" : live > 0 ? $"{U.Pl(live, "document")} en cours" : "Prêt à imprimer"; var a = s.Server.Addresses.FirstOrDefault(x => x.Main); _addr.Text = a is null ? "Aucun réseau" : $"{a.Kind} {a.Address}";
        _badge["queue"].Text = live > 0 ? live.ToString() : ""; var bad = s.Printers.Count(p => p.Config.Enabled && p.Live.Status is PrinterStatus.Error or PrinterStatus.Offline); _badge["printers"].Text = bad > 0 ? bad.ToString() : ""; if (!IsVisible || WindowState == WindowState.Minimized || !Api.Online && s.Revision == 0) return; _page?.Update(s);
    }

    // ------------------------------------------------------------ messages et boites
    TaskCompletionSource<object?>? _ask;
    void Done(object? v) { _veil.Visibility = Visibility.Collapsed; _veil.Children.Clear(); _card = null; _ask?.TrySetResult(v); _ask = null; }
    /// <summary>Boite posee sur la fenetre. "ok" rend vrai si la boite peut se fermer.</summary>
    public async Task<bool> Box(string title, UIElement body, string ok, Func<Task>? go = null, bool danger = false, double width = 520)
    {
        Done(null); var t = _ask = new(); var err = U.T("", 14, false, U.Bad); err.Visibility = Visibility.Collapsed; Button b = null!; b = U.B(ok, async () => { b.IsEnabled = false; try { if (go is not null) await go(); Done(true); } catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException) { err.Text = e.Message; err.Visibility = Visibility.Visible; } b.IsEnabled = true; }, true); b.IsDefault = true; if (danger) b.Background = U.Hex("#B4233C"); System.Windows.Automation.AutomationProperties.SetName(b, ok);
        var move = new TranslateTransform(); var card = new Border { CornerRadius = new(14), Padding = new(26), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Child = new DockPanel().With(d => { var h = U.Cols("* 34", U.T(title, 20, true), U.B("", () => Done(null), false, "\uE711").Tip("Fermer").With(x => { x.BorderThickness = new(0); x.Background = Brushes.Transparent; x.VerticalAlignment = VerticalAlignment.Top; x.Padding = new(8, 6, 8, 6); })).M(0, 0, 0, 14); h.Background = Brushes.Transparent; Slide(h, move); DockPanel.SetDock(h, Dock.Top); d.Children.Add(h); var f = U.H(10, U.B("Annuler", () => Done(null)), b).M(0, 20).With(x => x.HorizontalAlignment = HorizontalAlignment.Right); DockPanel.SetDock(f, Dock.Bottom); d.Children.Add(f); DockPanel.SetDock(err.M(0, 12), Dock.Bottom); d.Children.Add(err); d.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Child = body, Padding = new(0, 0, 14, 0) }, Margin = new(0, 0, -14, 0), Focusable = false }); }) }; card.SetResourceReference(Border.BackgroundProperty, "ImpBox");
        _card = card; _cardWidth = width; Card(); _veil.Children.Add(new Border { Background = U.Hex("#99081428") }); _veil.Children.Add(new Grid { RenderTransform = move, Children = { card } }); _veil.Visibility = Visibility.Visible; U.Rise(card, 24); _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => card.MoveFocus(new(FocusNavigationDirection.First))); return await t.Task is true;
    }
    /// <summary>La boite se deplace par son titre, sans jamais sortir de la fenetre.</summary>
    void Slide(FrameworkElement h, TranslateTransform m)
    {
        Point from = default; h.Cursor = Cursors.SizeAll; h.MouseLeftButtonDown += (_, e) => { from = e.GetPosition(_veil) - new Vector(m.X, m.Y); h.CaptureMouse(); }; h.MouseLeftButtonUp += (_, _) => h.ReleaseMouseCapture();
        h.MouseMove += (_, e) => { if (!h.IsMouseCaptured || _card is null) return; var p = e.GetPosition(_veil) - from; double x = Math.Max(0, (_veil.ActualWidth - _card.ActualWidth) / 2 - 6), y = Math.Max(0, (_veil.ActualHeight - _card.ActualHeight) / 2 - 6); m.X = Math.Clamp(p.X, -x, x); m.Y = Math.Clamp(p.Y, -y, y); };
    }
    public static Task<bool> Ask(string title, string text, string ok, bool danger = false) => I!.Box(title, U.T(text, 15, false, U.Soft), ok, null, danger, 460);

    public static void Toast(string m, bool bad = false)
    {
        if (I is not { } w || m.Length == 0) return; var b = new Border { CornerRadius = new(10), Padding = new(18, 12, 18, 12), Margin = new(0, 8, 0, 0), MaxWidth = 560, Background = U.Hex(bad ? "#8E1B31" : "#0C2A5E"), Child = new TextBlock { Text = m, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap } }; w._toasts.Children.Add(b); while (w._toasts.Children.Count > 3) w._toasts.Children.RemoveAt(0); U.Rise(b, 20); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(bad ? 7 : 4) }; t.Tick += (_, _) => { t.Stop(); w._toasts.Children.Remove(b); }; t.Start();
    }
}
