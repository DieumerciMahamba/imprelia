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

public sealed class Main : Window
{
    public static Main? I { get; private set; }
    readonly StackPanel _nav = new(), _toasts = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 26) }; readonly ContentControl _tools = new() { VerticalAlignment = VerticalAlignment.Center }; readonly TextBlock _title = U.T("", 26, true); readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; readonly Grid _veil = new() { Visibility = Visibility.Collapsed }; readonly Border _down = new() { Padding = new(18, 12, 18, 12), Margin = new(30, 0, 30, 12), CornerRadius = new(10), Visibility = Visibility.Collapsed };
    readonly Dictionary<string, (string t, string g, Func<PageView> make)> _pages = new() { ["home"] = ("Accueil", "\uE80F", () => new HomePage()), ["queue"] = ("File d'attente", "\uE8FD", () => new QueuePage()), ["printers"] = ("Imprimantes", "\uE749", () => new PrintersPage()), ["history"] = ("Historique", "\uE81C", () => new HistoryPage()), ["files"] = ("Fichiers partagés", "\uE8B7", () => new FilesPage()), ["people"] = ("Personnes", "\uE716", () => new PeoplePage()), ["connect"] = ("Connecter", "\uE8EA", () => new ConnectPage()), ["health"] = ("Diagnostic", "\uE95E", () => new HealthPage()), ["settings"] = ("Réglages", "\uE713", () => new SettingsPage()) };
    readonly TextBlock _state = U.T("", 12.5), _addr = U.T("", 12.5); readonly System.Windows.Shapes.Ellipse _dot = U.Dot(U.Faint, 9); PageView? _page; string _at = ""; readonly Dictionary<string, TextBlock> _badge = [];
    public PageView? Page => _page;

    public Main()
    {
        I = this; Title = "Imprelia"; Icon = U.Pic("logo.png"); Width = 1180; Height = 780; MinWidth = 820; MinHeight = 560; WindowStartupLocation = WindowStartupLocation.CenterScreen; AllowDrop = true; UseLayoutRounding = true; FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        var side = new DockPanel { LastChildFill = false, Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#0C2A5E"), (Color)ColorConverter.ConvertFromString("#071732"), 90) };
        var brand = U.H(12, new Image { Source = U.Pic("logo.png"), Width = 40, Height = 40 }, U.V(0, new TextBlock { Text = "Imprelia", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = new("Segoe UI Variable Display, Segoe UI") }, new TextBlock { Text = "Serveur d'impression", FontSize = 12, Foreground = U.Hex("#A9BCD6") })).M(20, 22, 20, 22); DockPanel.SetDock(brand, Dock.Top); side.Children.Add(brand); DockPanel.SetDock(_nav, Dock.Top); side.Children.Add(_nav);
        _state.Foreground = Brushes.White; _addr.Foreground = U.Hex("#A9BCD6"); var foot = U.V(3, U.H(8, _dot, _state), _addr).M(22, 0, 16, 18); DockPanel.SetDock(foot, Dock.Bottom); side.Children.Add(foot); foreach (var (k, p) in _pages) _nav.Children.Add(Item(k, p.t, p.g));
        var head = U.Cols("* auto", _title, _tools).M(30, 26, 30, 14); var right = new Grid(); right.RowDefinitions.Add(new() { Height = GridLength.Auto }); right.RowDefinitions.Add(new() { Height = GridLength.Auto }); right.RowDefinitions.Add(new()); right.Children.Add(head); right.Children.Add(_down.At(0, 1)); right.Children.Add(_scroll.At(0, 2)); right.SetResourceReference(BackgroundProperty, "ImpPaper");
        _down.Background = U.Hex("#B4233C"); _down.Child = U.Cols("* auto", new TextBlock { Text = "Le moteur d'impression est arrêté. Les documents déjà reçus sont conservés et reprendront dès son redémarrage.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0) }, U.B("Redémarrer", async () => { if (await Api.Admin("service-start") is { } e) Toast(e, true); }));
        Content = new Grid().With(g => { g.ColumnDefinitions.Add(new() { Width = new(232) }); g.ColumnDefinitions.Add(new()); g.Children.Add(side); g.Children.Add(right.At(1)); g.Children.Add(_toasts.At(1)); g.Children.Add(_veil.At(0, 0, 2)); });
        Api.Changed += Refresh; Closing += (_, e) => { if (!App.Quitting) { e.Cancel = true; Hide(); App.Hidden(); } }; Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) App.PrintFiles(f); }; StateChanged += (_, _) => Refresh(); IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _veil.Visibility == Visibility.Visible) { Done(null); e.Handled = true; } else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) App.PickFiles(); }; Go("home");
    }

    FrameworkElement Item(string k, string t, string g)
    {
        var badge = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }; _badge[k] = badge; var b = new Border { Tag = k, Cursor = Cursors.Hand, CornerRadius = new(8), Margin = new(12, 1, 12, 1), Padding = new(12, 10, 12, 10), Background = Brushes.Transparent, Focusable = true, Child = U.Cols("30 * auto", U.Glyph(g, 17).With(x => { x.Foreground = U.Hex("#CFE6FB"); x.HorizontalAlignment = HorizontalAlignment.Left; }), new TextBlock { Text = t, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, badge) }; System.Windows.Automation.AutomationProperties.SetName(b, t); KeyboardNavigation.SetIsTabStop(b, true);
        b.MouseEnter += (_, _) => { if (_at != k) b.Background = U.Hex("#1AFFFFFF"); }; b.MouseLeave += (_, _) => { if (_at != k) b.Background = Brushes.Transparent; }; b.MouseLeftButtonUp += (_, _) => Go(k); b.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Go(k); e.Handled = true; } }; return b;
    }

    public void Go(string k, string part = "")
    {
        if (!_pages.TryGetValue(k, out var p)) return; _at = k; foreach (Border b in _nav.Children) b.Background = (string)b.Tag == k ? U.Hex("#33FFFFFF") : Brushes.Transparent; _page = p.make(); _page.Margin = new(30, 6, 30, 30); _title.Text = _page.Title.Length > 0 ? _page.Title : p.t; _tools.Content = _page.Tools(); _scroll.Content = _page; _scroll.ScrollToTop(); if (part.Length > 0) _page.Open(part); _page.Update(Api.Now, true); U.Rise(_page);
    }

    void Refresh()
    {
        var s = Api.Now; _down.Visibility = Api.Online ? Visibility.Collapsed : Visibility.Visible; var live = s.Jobs.Count(j => !j.Finalized); _dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, !Api.Online ? U.Bad : s.Settings.ServerPaused ? U.Warn : U.Ok); _state.Text = !Api.Online ? "Moteur arrêté" : s.Settings.ServerPaused ? "En pause" : live > 0 ? $"{U.Pl(live, "document")} en cours" : "Prêt à imprimer"; var a = s.Server.Addresses.FirstOrDefault(x => x.Main); _addr.Text = a is null ? "Aucun réseau" : $"{a.Kind} {a.Address}";
        _badge["queue"].Text = live > 0 ? live.ToString() : ""; var bad = s.Printers.Count(p => p.Config.Enabled && p.Live.Status is PrinterStatus.Error or PrinterStatus.Offline); _badge["printers"].Text = bad > 0 ? bad.ToString() : ""; if (!IsVisible || WindowState == WindowState.Minimized || !Api.Online && s.Revision == 0) return; _page?.Update(s);
    }

    // ------------------------------------------------------------ messages et boites
    TaskCompletionSource<object?>? _ask;
    void Done(object? v) { _veil.Visibility = Visibility.Collapsed; _veil.Children.Clear(); _ask?.TrySetResult(v); _ask = null; }
    /// <summary>Boite posee sur la fenetre. "ok" rend vrai si la boite peut se fermer.</summary>
    public async Task<bool> Box(string title, UIElement body, string ok, Func<Task>? go = null, bool danger = false, double width = 520)
    {
        Done(null); var t = _ask = new(); var err = U.T("", 14, false, U.Bad); err.Visibility = Visibility.Collapsed; Button b = null!; b = U.B(ok, async () => { b.IsEnabled = false; try { if (go is not null) await go(); Done(true); } catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException) { err.Text = e.Message; err.Visibility = Visibility.Visible; } b.IsEnabled = true; }, true); b.IsDefault = true; if (danger) b.Background = U.Hex("#B4233C"); System.Windows.Automation.AutomationProperties.SetName(b, ok);
        var card = new Border { Width = width, MaxHeight = Math.Max(400, ActualHeight - 60), CornerRadius = new(14), Padding = new(26), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Child = new DockPanel().With(d => { var h = U.T(title, 20, true).M(0, 0, 0, 14); DockPanel.SetDock(h, Dock.Top); d.Children.Add(h); var f = U.H(10, U.B("Annuler", () => Done(null)), b).M(0, 20).With(x => x.HorizontalAlignment = HorizontalAlignment.Right); DockPanel.SetDock(f, Dock.Bottom); d.Children.Add(f); DockPanel.SetDock(err.M(0, 12), Dock.Bottom); d.Children.Add(err); d.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false }); }) }; card.SetResourceReference(Border.BackgroundProperty, "ImpBox");
        _veil.Children.Add(new Border { Background = U.Hex("#99081428") }); _veil.Children.Add(card); _veil.Visibility = Visibility.Visible; U.Rise(card, 24); _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => card.MoveFocus(new(FocusNavigationDirection.First))); return await t.Task is true;
    }
    public static Task<bool> Ask(string title, string text, string ok, bool danger = false) => I!.Box(title, U.T(text, 15, false, U.Soft), ok, null, danger, 460);

    public static void Toast(string m, bool bad = false)
    {
        if (I is not { } w || m.Length == 0) return; var b = new Border { CornerRadius = new(10), Padding = new(18, 12, 18, 12), Margin = new(0, 8, 0, 0), MaxWidth = 560, Background = U.Hex(bad ? "#8E1B31" : "#0C2A5E"), Child = new TextBlock { Text = m, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap } }; w._toasts.Children.Add(b); while (w._toasts.Children.Count > 3) w._toasts.Children.RemoveAt(0); U.Rise(b, 20); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(bad ? 7 : 4) }; t.Tick += (_, _) => { t.Stop(); w._toasts.Children.Remove(b); }; t.Start();
    }
}
