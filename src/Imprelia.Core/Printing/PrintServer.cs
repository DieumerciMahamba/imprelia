using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Imprelia.Net;
using Imprelia.Storage;
using Imprelia.Worker;

namespace Imprelia.Printing;

public sealed class RefusedException(string message, string kind = "refus") : Exception(message) { public string Kind { get; } = kind; }

/// <summary>
/// Le moteur : recoit les documents, les garde sur disque, choisit l'imprimante, suit l'impression,
/// bascule en cas de panne et reprend apres une coupure.
/// </summary>
public sealed class PrintServer : IAsyncDisposable
{
    public Store Store { get; }
    public PrinterManager Printers { get; }
    public Discovery Discovery { get; }
    public Mdns Mdns { get; }
    public DateTime Started { get; } = DateTime.UtcNow;
    volatile Settings _settings;
    public Settings Settings => _settings;
    public string PortProblem { get; set; } = "";
    public int IppPort { get; set; } public int WebPort { get; set; }
    public bool AsService { get; init; }
    public event Action? SettingsChanged;
    public Func<(int Port, string Print, string Problem)>? HttpsInfo; public Func<(bool, string)>? InternetInfo;
    public void RaiseSettingsChanged() => SettingsChanged?.Invoke();

    readonly Dictionary<long, Job> _jobs = [];                 // travaux non termines, proteges par _gate
    readonly List<Job> _recent = [];                           // derniers termines, pour l'affichage
    readonly Dictionary<long, Running> _running = [];
    readonly Lock _gate = new();
    readonly SemaphoreSlim _analysis = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    readonly SemaphoreSlim _wake = new(0, 1);
    readonly CancellationTokenSource _stop = new();
    readonly WindowsBackend _windows = new(); readonly IppBackend _ipp = new();
    readonly List<Task> _loops = [];
    long _rev = 1; TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<LogEntry> _log;

    sealed class Running { public CancellationTokenSource Cts = new(); public string Why = ""; public JobAction? Decision; public Task? Task; }

    /// <summary>Rythme de suivi, raccourci par les tests.</summary>
    public TimeSpan FollowEvery { get; set; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(4);

    public PrintServer(string folder)
    {
        Store = new Store(folder);
        _settings = Store.LoadSettings();
        if (_settings.ServerName.Length == 0) { _settings.ServerName = Environment.MachineName; Store.SaveSettings(_settings); }
        _log = Store.ReadLog(60); _log.Reverse();
        Printers = new PrinterManager(Store, () => _settings, (l, c, m) => Log(l, c, m), () => { Touch(); Wake(); });
        Mdns = new Mdns(() => Interfaces.Used(_settings), m => Log("attention", "réseau", m));
        Discovery = new Discovery(Printers, Mdns, () => _settings, Store.Ignored(), (l, c, m) => Log(l, c, m), Touch);
        _recent.AddRange(Store.History(30, 0, null, null).AsEnumerable().Reverse());
        IppPort = _settings.IppPort; WebPort = _settings.WebPort;
    }

    public static string Mark(Job j) => $"[IMP-{j.Uuid[..8]}]";
    public string FolderOf(long id) => Path.Combine(Store.JobsFolder, id.ToString("D8"));
    IBackend Backend(PrinterConfig p) => p.Backend == "ipp" ? _ipp : _windows;

    // ================================================================= vie du serveur
    public void Start()
    {
        Log("info", "serveur", $"Serveur démarré{(AsService ? " par Windows" : "")}.");
        _loops.Add(Task.Run(async () => { await Guard("reprise", Recover); await Loop("répartition", Dispatch, () => _wake.WaitAsync(TimeSpan.FromSeconds(3), _stop.Token)); }));
        _loops.Add(Task.Run(() => Loop("état des imprimantes", async () => { await Printers.Poll(_stop.Token); Discovery.FromWindows(); await AutoAdd(); }, () => Task.Delay(PollEvery, _stop.Token))));
        _loops.Add(Task.Run(async () => { await Task.Delay(2500); await Loop("détection", () => Discovery.Run(false, _stop.Token), () => Task.Delay(TimeSpan.FromSeconds(30), _stop.Token)); }));
        _loops.Add(Task.Run(() => Loop("entretien", Housekeeping, () => Task.Delay(TimeSpan.FromMinutes(10), _stop.Token))));
        _loops.Add(Task.Run(() => Loop("dossier surveillé", Watch, () => Task.Delay(TimeSpan.FromSeconds(4), _stop.Token))));
    }

    /// <summary>Une erreur imprevue est notee et la boucle continue : le serveur ne s'arrete pas pour autant.</summary>
    async Task Loop(string name, Func<Task> work, Func<Task> wait)
    {
        while (!_stop.IsCancellationRequested) { await Guard(name, work); try { await wait(); } catch (OperationCanceledException) { return; } }
    }
    readonly ConcurrentDictionary<string, (string msg, DateTime at)> _lastError = new();
    async Task Guard(string name, Func<Task> work)
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (_lastError.TryGetValue(name, out var l) && l.msg == e.Message && DateTime.UtcNow - l.at < TimeSpan.FromMinutes(10)) return;
            _lastError[name] = (e.Message, DateTime.UtcNow);
            try { Log("erreur", "serveur", $"Problème interne ({name}) : {e.Message}"); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel(); Mdns.Dispose();
        List<Task> t; lock (_gate) { foreach (var r in _running.Values) { r.Why = "arret"; r.Cts.Cancel(); } t = [.. _loops, .. _running.Values.Select(r => r.Task).OfType<Task>()]; }
        try { await Task.WhenAll(t).WaitAsync(TimeSpan.FromSeconds(8)); } catch { }
        try { Log("info", "serveur", "Serveur arrêté proprement."); } catch { }
        Store.Dispose();
    }

    // ================================================================= affichage en direct
    public void Touch() { Interlocked.Increment(ref _rev); Interlocked.Exchange(ref _changed, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(); }
    void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }
    public async Task WaitChange(long since, TimeSpan max, CancellationToken ct)
    {
        var c = Volatile.Read(ref _changed);
        if (Interlocked.Read(ref _rev) != since) return;
        try { await c.Task.WaitAsync(max, ct); } catch (TimeoutException) { }
    }

    public LogEntry Log(string level, string cat, string msg, long? job = null, string printer = "")
    {
        // Le titre d'un document protege par un code n'est ecrit nulle part dans le journal.
        if (job is { } n) { Job? secret; lock (_gate) secret = _jobs.GetValueOrDefault(n) ?? _recent.FirstOrDefault(x => x.Id == n); if (secret is { HasPin: true, Name.Length: > 0 }) msg = msg.Replace($"« {secret.Name} »", "Un document confidentiel"); }
        var e = Store.Log(level, cat, msg, job, printer);
        lock (_log) { _log.Add(e); if (_log.Count > 80) _log.RemoveRange(0, _log.Count - 60); }
        Touch(); return e;
    }

    public Snapshot Snapshot()
    {
        var rev = Interlocked.Read(ref _rev);
        List<Job> jobs; lock (_gate) jobs = [.. _jobs.Values.Select(Clone), .. _recent.TakeLast(12).Select(Clone)];
        var (pt, jt) = Store.Printed(DateTime.Now.Date); var st = Month();
        var ip = PreferredAddress();
        return new Snapshot
        {
            Revision = rev, Settings = Settings, Printers = Printers.Views(id => $"ipp://{ip}:{IppPort}/ipp/print/{id}"), Discovered = Discovery.List(), Jobs = jobs, PagesToday = pt, JobsToday = jt, PagesMonth = st.pages, CostMonth = st.cost, Scanning = Discovery.Scanning,
            Recent = LogTail(), Server = Info()
        };
    }
    List<LogEntry> LogTail() { lock (_log) return _log.AsEnumerable().Reverse().Take(25).ToList(); }
    (DateTime at, int pages, decimal cost) _month;
    (int pages, decimal cost) Month() { if (DateTime.UtcNow - _month.at > TimeSpan.FromSeconds(20)) { var s = Store.Stats(); _month = (DateTime.UtcNow, s.PagesMonth, s.CostMonth); } return (_month.pages, _month.cost); }

    public string PreferredAddress() => Interfaces.Used(Settings) is { Count: > 0 } u ? (u.FirstOrDefault(i => !i.Address.ToString().StartsWith("169.254")) ?? u[0]).Address.ToString() : "127.0.0.1";

    static readonly System.Diagnostics.Process Me = System.Diagnostics.Process.GetCurrentProcess();
    public ServerInfo Info()
    {
        var used = Interfaces.Used(Settings).Select(i => i.Address.ToString()).ToHashSet(); var ip = PreferredAddress();
        double free = 0; try { free = Math.Round(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Store.Folder))!).AvailableFreeSpace / 1e9, 1); } catch { }
        Me.Refresh(); var h = HttpsInfo?.Invoke() ?? (0, "", ""); var net = InternetInfo?.Invoke() ?? (false, "");
        return new ServerInfo
        {
            Version = typeof(PrintServer).Assembly.GetName().Version?.ToString(3) ?? "", Machine = Environment.MachineName, HostName = Mdns.Host, Started = Started, AsService = AsService, DataFolder = Store.Folder, IppPort = IppPort, WebPort = WebPort,
            WebUrl = $"http://{ip}:{WebPort}", WebUrlFriendly = $"http://{Mdns.Host}:{WebPort}", Announcing = Mdns.Running && Settings.AnnounceOnNetwork, MemoryMb = Me.WorkingSet64 / 1048576, FreeDiskGb = free, PortProblem = PortProblem, ManageUrl = h.Item1 > 0 ? $"https://{ip}:{h.Item1}" : "", Fingerprint = h.Item2, InternetReady = net.Item1, InternetProblem = net.Item2,
            Addresses = Interfaces.All().Select(i => new NetworkAddress(i.Name, i.Description, i.Address.ToString(), i.Mask.ToString(), used.Contains(i.Address.ToString()), i.Virtual, i.Index, i.Virtual ? "Virtuelle" : i.Kind, i.Gateway, i.Dns, i.Automatic, i.Address.ToString() == ip)).OrderByDescending(a => a.Main).ThenBy(a => a.Virtual).ToList()
        };
    }

    static Job Clone(Job j) => j with { Options = j.Options with { }, Attempts = [.. j.Attempts], Excluded = [.. j.Excluded] };
    public Job? Find(long id) { lock (_gate) if (_jobs.TryGetValue(id, out var j)) return Clone(j); return Store.GetJob(id); }
    public List<Job> Active() { lock (_gate) return _jobs.Values.Select(Clone).ToList(); }
    public List<Job> RecentDone() { lock (_gate) return _recent.Select(Clone).ToList(); }

    /// <summary>Modifie un travail, l'enregistre sur disque, puis previent l'interface.</summary>
    void Change(Job j, Action<Job> f, bool save = true)
    {
        lock (_gate) { f(j); if (save) Store.SaveJob(j); }
        Touch();
    }

    // ================================================================= reglages
    public void UpdateSettings(Settings s)
    {
        if (s.NewWebAccessCode is { } code) s.WebAccessCodeHash = code.Trim().Length == 0 ? "" : Secrets.Hash(code.Trim());
        s.NewWebAccessCode = null; Validate(s);
        _settings = s; Store.SaveSettings(s); SettingsChanged?.Invoke(); Touch(); Wake();
    }

    static void Validate(Settings s)
    {
        string? bad = s.ServerName.Trim().Length is 0 or > 40 ? "Donnez un nom au serveur (40 caractères au plus)."
            : s.SmartPrinterName.Trim().Length is 0 or > 50 ? "Donnez un nom à l'imprimante intelligente (50 caractères au plus)."
            : s.EnablePreviewPrinter && (s.PreviewPrinterName.Trim().Length is 0 or > 50 || s.PreviewPrinterName.Trim() == s.SmartPrinterName.Trim() || s.PreviewPrinterName.Trim() == s.SecurePrinterName.Trim()) ? "L'imprimante d'aperçu doit avoir son propre nom."
            : s.EnableSecurePrinter && (s.SecurePrinterName.Trim().Length is 0 or > 50 || s.SecurePrinterName.Trim() == s.SmartPrinterName.Trim()) ? "L'imprimante à retrait doit avoir un autre nom que la première."
            : s.IppPort is < 1 or > 65535 || s.WebPort is < 1 or > 65535 || s.IppPort == s.WebPort ? "Les deux ports doivent être différents, entre 1 et 65535."
            : s.WatchFolderEnabled && !Path.IsPathFullyQualified(s.WatchFolder) ? "Choisissez le dossier surveillé."
            : Media.Find(s.DefaultMedia) is null ? "Format de papier inconnu."
            : s.Groups.Any(g => g.Name.Trim().Length is 0 or > 50) ? "Donnez un nom à chaque groupe (50 caractères au plus)."
            : s.Groups.Select(g => g.Name.Trim().ToLowerInvariant()).Append(s.SmartPrinterName.Trim().ToLowerInvariant()).GroupBy(x => x).Any(x => x.Count() > 1) ? "Deux groupes portent le même nom." : null;
        if (bad is not null) throw new RefusedException(bad);
        s.FailoverDelaySeconds = Math.Clamp(s.FailoverDelaySeconds, 5, 3600); s.MaxAttempts = Math.Clamp(s.MaxAttempts, 1, 20); s.MaxFileMb = Math.Clamp(s.MaxFileMb, 1, 2000);
        s.KeepDocumentsDays = Math.Clamp(s.KeepDocumentsDays, 0, 365); s.KeepHistoryDays = Math.Clamp(s.KeepHistoryDays, 7, 3650); s.HeldJobHours = Math.Clamp(s.HeldJobHours, 1, 24 * 30);
        s.ScanMinutes = Math.Clamp(s.ScanMinutes, 2, 1440); s.MonthlyQuota = Math.Max(0, s.MonthlyQuota); s.MaxPagesPerJob = Math.Max(0, s.MaxPagesPerJob);
        foreach (var g in s.Groups) { g.Name = g.Name.Trim(); if (g.Id.Length == 0) g.Id = Guid.NewGuid().ToString("N")[..8]; }
        s.ServerName = s.ServerName.Trim(); s.SmartPrinterName = s.SmartPrinterName.Trim(); s.SecurePrinterName = s.SecurePrinterName.Trim(); s.PreviewPrinterName = s.PreviewPrinterName.Trim();
    }

    // ================================================================= reception
    /// <summary>Verifie qu'on peut accepter un document avant de le recevoir.</summary>
    public void EnsureAccepting()
    {
        if (_stop.IsCancellationRequested) throw new RefusedException("Le serveur s'arrête.", "arret");
        try { if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Store.Folder))!).AvailableFreeSpace < 300_000_000) throw new RefusedException("Le disque du serveur est plein.", "disque"); }
        catch (ArgumentException) { }
        lock (_gate) if (_jobs.Count >= 1000) throw new RefusedException("La file d'attente est pleine.", "plein");
    }

    public Job Create(string name, string user, string source, string address, string target, JobOptions options, string? pin, string ownerToken = "", HoldReason hold = HoldReason.None, DateTime? notBefore = null, bool express = false)
    {
        EnsureAccepting();
        var group = target.StartsWith(PrinterGroup.Prefix) ? Settings.Groups.FirstOrDefault(g => PrinterGroup.Prefix + g.Id == target) : null;
        if (target.Length > 0 && group is null && Printers.Get(target) is null) throw new RefusedException("Cette imprimante n'existe pas sur le serveur.");
        if (!PageRanges.IsValid(options.PageRanges)) throw new RefusedException("Les pages demandées sont mal écrites. Exemple : 1-3, 5.");
        if (options.Media.Length > 0 && Media.Find(options.Media) is null) options.Media = "";
        options.Clean();
        Apply(group, options); if (group is { Release: true } && hold == HoldReason.None) hold = HoldReason.Release;
        var j = new Job
        {
            Uuid = Guid.NewGuid().ToString("N"), Name = Clean(name, 120, "Document"), User = Clean(user, 60, "Invité"), Source = source, SourceAddress = address, Target = target, Options = options, State = JobState.Receiving, StateText = "Réception",
            OwnerToken = ownerToken, PinHash = string.IsNullOrEmpty(pin) ? "" : Secrets.Hash(pin), Hold = !string.IsNullOrEmpty(pin) ? HoldReason.Pin : hold,
            NotBefore = notBefore > DateTime.UtcNow ? notBefore > DateTime.UtcNow.AddDays(30) ? throw new RefusedException("Choisissez une heure dans les 30 jours.") : notBefore : null, Priority = express ? 80 : 50
        };
        lock (_gate) { Store.InsertJob(j); _jobs[j.Id] = j; }
        Directory.CreateDirectory(FolderOf(j.Id)); Touch();
        return Clone(j);
    }

    static void Apply(PrinterGroup? g, JobOptions o) { if (g is null) return; if (g.ForceMono) o.Color = ColorMode.Mono; if (g.ForceDuplex && o.Sides is Sides.Auto or Sides.OneSided) o.Sides = Sides.LongEdge; if (g.Quality is { } q) o.Quality = q; }

    static string Clean(string s, int max, string empty) { s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(); return s.Length == 0 ? empty : s.Length > max ? s[..max] : s; }

    /// <summary>Ecrit le document sur disque. Au retour, il est a l'abri d'une coupure de courant.</summary>
    public async Task Receive(long id, Stream body, CancellationToken ct)
    {
        Job j; lock (_gate) j = _jobs.GetValueOrDefault(id) ?? throw new RefusedException("Ce document n'existe plus.");
        var path = Path.Combine(FolderOf(id), "document.bin"); var max = Settings.MaxFileMb * 1048576L; long n = 0;
        try
        {
            await using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 17, FileOptions.Asynchronous))
            {
                var buf = new byte[1 << 17]; int r;
                while ((r = await body.ReadAsync(buf, ct)) > 0)
                {
                    if ((n += r) > max) throw new RefusedException($"Le document dépasse {Settings.MaxFileMb} Mo.", "taille");
                    await f.WriteAsync(buf.AsMemory(0, r), ct);
                }
                await Task.Run(() => f.Flush(true), ct);
            }
            if (n == 0) throw new RefusedException("Le document est vide.", "vide");
        }
        catch { Drop(id); throw; }
        Accept(j, path, n); await Store.Durable();
    }

    void Accept(Job j, string path, long size)
    {
        var fmt = DocumentFormats.Detect(path);
        if (!DocumentFormats.CanPrint(fmt)) { Drop(j.Id); throw new RefusedException(DocumentFormats.WhyNot(fmt), "format"); }
        Change(j, x => { x.File = path; x.Size = size; x.Format = fmt; x.Kind = FileKind.Of(x.Name, fmt); x.State = JobState.Analyzing; x.StateText = "Lecture du document"; });
        Log("info", "file", $"« {j.Name} » reçu de {j.User} ({SourceLabel(j)}).", j.Id);
        _ = Task.Run(() => Analyze(j));
    }

    static string SourceLabel(Job j) => j.Source switch { "reseau" => "impression réseau", "web" => "page web", "dossier" => "dossier surveillé", "essai" => "page d'essai", _ => "ce PC" };

    /// <summary>Abandonne un travail dont le document n'est jamais arrive en entier.</summary>
    public void Drop(long id)
    {
        lock (_gate) { if (!_jobs.Remove(id, out var j)) return; j.State = JobState.Canceled; j.StateText = "Envoi interrompu"; j.Finished = DateTime.UtcNow; Store.SaveJob(j); _recent.Add(j); }
        DeleteFolder(id); Touch();
    }

    public async Task<Job> SubmitFile(string path, string name, string user, string source, string target, JobOptions o, string? pin)
    {
        await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var j = Create(name, user, source, "", target, o, pin); await Receive(j.Id, f, _stop.Token); return Find(j.Id)!;
    }

    public Job SubmitTest(string printerId)
    {
        var p = Printers.Get(printerId) ?? throw new RefusedException("Imprimante inconnue.");
        var j = Create($"Page d'essai, {p.Name}", "Administrateur", "essai", "", p.Id, new JobOptions { Color = p.CanColor ? ColorMode.Color : ColorMode.Mono, Media = "" }, null);
        var file = Path.Combine(FolderOf(j.Id), "document.bin");
        File.WriteAllLines(file, [$"Imprimante : {p.Name}", $"Modèle : {p.Caps.Model}", $"Connexion : {p.Connection}{(p.Host.Length > 0 ? ", " + p.Host : "")}", $"Serveur : {Settings.ServerName}", $"Date : {DateTime.Now:dd/MM/yyyy HH:mm}"]);
        Job live; lock (_gate) live = _jobs[j.Id];
        Change(live, x => { x.File = file; x.Format = TestPage.Format; x.Size = new FileInfo(file).Length; x.State = JobState.Analyzing; });
        Log("info", "file", $"Page d'essai demandée sur {p.Name}.", j.Id, p.Id);
        _ = Task.Run(() => Analyze(live)); return Clone(live);
    }

    // ================================================================= analyse et regles
    async Task Analyze(Job j)
    {
        try
        {
            await _analysis.WaitAsync(_stop.Token);
            try
            {
                WorkerEvent? info = null; WorkerResult r = null!;
                for (var t = 0; t < 2 && info is null; t++)
                {
                    r = await WorkerHost.Run(new WorkerTask { Kind = "analyze", Document = j.File, Format = j.Format, Folder = FolderOf(j.Id), Options = j.Options, Title = j.Name, User = j.User }, e => { if (e.T == "info") info = e; }, _stop.Token);
                    if (r.Kind == "document") break;
                }
                lock (_gate) if (j.Finalized) return;
                if (info is null) { Finish(j, JobState.Failed, r.Kind == "crash" ? "Le document est illisible ou endommagé" : r.Message.TrimEnd('.')); return; }
                Change(j, x =>
                {
                    x.Pages = x.Options.NeedsLayout ? info.Pages : PageRanges.Count(x.Options.PageRanges, info.Pages); x.ColorPages = Math.Min(info.ColorPages, x.Pages); x.PageWidthMm = Math.Round(info.W, 1); x.PageHeightMm = Math.Round(info.H, 1); x.HasPreview = info.Preview;
                });
                if (j.Pages == 0) { Finish(j, JobState.Failed, $"Les pages demandées n'existent pas : le document en a {info.Pages}"); return; }
                Rules(j);
            }
            finally { _analysis.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log("erreur", "file", $"« {j.Name} » : analyse impossible, {e.Message}", j.Id); Finish(j, JobState.Failed, "Analyse impossible"); }
        Wake();
    }

    void Rules(Job j)
    {
        var s = Settings; var p = Store.FindPerson(j.User);
        if (p is { Blocked: true }) { Finish(j, JobState.Failed, "Cette personne n'a pas le droit d'imprimer"); return; }
        if (p is { ColorAllowed: false } && j.Options.Color != ColorMode.Mono) Change(j, x => x.Options.Color = ColorMode.Mono);
        var hold = j.Hold; var text = hold switch { HoldReason.Draft => "À régler avant impression", HoldReason.Pin => "Attend le code", HoldReason.Release => "Attend le retrait", HoldReason.Manual => "En attente", _ => "" };
        if (j.Source != "essai" && hold == HoldReason.None)
        {
            var quota = p is { MonthlyQuota: >= 0 } ? p.MonthlyQuota : s.MonthlyQuota;
            if (s.MaxPagesPerJob > 0 && j.Impressions > s.MaxPagesPerJob) { hold = HoldReason.Quota; text = $"{j.Impressions} faces : à autoriser (limite {s.MaxPagesPerJob})"; }
            else if (quota > 0)
            {
                int pending; lock (_gate) pending = _jobs.Values.Where(x => x.Id != j.Id && x.User.Equals(j.User, StringComparison.CurrentCultureIgnoreCase) && x.State is JobState.Queued or JobState.Processing or JobState.Printing).Sum(x => x.Impressions);
                var used = Store.PagesOf(j.User) + pending;
                if (used + j.Impressions > quota) { hold = HoldReason.Quota; text = $"Quota du mois dépassé ({used} sur {quota})"; }
            }
        }
        Change(j, x => { x.Hold = hold; x.State = hold == HoldReason.None ? JobState.Queued : JobState.Held; x.StateText = hold == HoldReason.None ? Waiting(x) : text; });
        if (hold == HoldReason.Quota) Log("attention", "file", $"« {j.Name} » de {j.User} est retenu : {text.ToLowerInvariant()}.", j.Id);
    }

    // ================================================================= repartition
    Task Dispatch()
    {
        List<Job> queue; var now = DateTime.UtcNow;
        lock (_gate)
        {
            queue = Order(_jobs.Values, now, Settings.FairQueue);
        }
        if (queue.Count == 0) return Task.CompletedTask;
        if (Settings.ServerPaused) { foreach (var j in queue) Text(j, "Serveur en pause"); return Task.CompletedTask; }
        foreach (var j in queue)
        {
            var c = Router.Choose(j, Printers.Candidates(), Settings, now);
            if (c.Printer is null)
            {
                // Toutes celles qui conviennent ont echoue : on leur redonne une chance plus tard, dans la limite des essais.
                if (j.Excluded.Count > 0 && c.Possible && Router.Choose(j with { Excluded = [] }, Printers.Candidates(), Settings, now).Printer is not null)
                { Change(j, x => { x.Excluded.Clear(); x.RetryAt = now.AddSeconds(15); x.StateText = "Nouvel essai dans 15 s"; }); continue; }
                Text(j, c.Text); continue;
            }
            var r = new Running();
            lock (_gate)
            {
                if (j.State != JobState.Queued || _running.ContainsKey(j.Id)) continue;
                _running[j.Id] = r;
                j.State = JobState.Processing; j.PrinterId = c.Printer.Id; j.PrinterName = c.Printer.Name; j.ChoiceText = c.Text; j.StateText = $"Préparation pour {c.Printer.Name}"; j.Started ??= now; j.PagesSent = 0; j.PagesPrinted = 0; j.SpoolJobId = 0; j.RemoteJobUri = ""; j.RetryAt = null;
                j.Attempts.Add(new JobAttempt { PrinterId = c.Printer.Id, PrinterName = c.Printer.Name, Result = "en cours", Why = c.Text });
                Store.SaveJob(j);
            }
            Printers.Began(c.Printer.Id);
            r.Task = Task.Run(() => Drive(j, c, r));
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Ordre de passage. A priorite egale : premier arrive, premier servi ; en mode equitable, chaque personne passe a son tour,
    /// donc quelqu'un qui envoie cinquante documents ne fait pas attendre celui qui n'en a qu'un.
    /// </summary>
    public static List<Job> Order(IEnumerable<Job> jobs, DateTime now, bool fair)
    {
        var all = jobs.ToList(); var ready = all.Where(j => j.State == JobState.Queued && !(j.RetryAt > now) && !(j.NotBefore > now)).OrderByDescending(j => j.Priority).ThenBy(j => j.Id).ToList(); if (!fair) return ready;
        static string Who(Job j) => (j.User + "|" + j.SourceAddress).ToLowerInvariant();
        var turn = all.Where(j => j.State is JobState.Processing or JobState.Printing).GroupBy(Who).ToDictionary(g => g.Key, g => g.Count());
        return ready.Select(j => { var w = Who(j); var n = turn.GetValueOrDefault(w); turn[w] = n + 1; return (j, n); }).OrderByDescending(x => x.j.Priority).ThenBy(x => x.n).ThenBy(x => x.j.Id).Select(x => x.j).ToList();
    }

    void Text(Job j, string t) { if (j.StateText != t) Change(j, x => x.StateText = t, false); }

    async Task Drive(Job j, Choice c, Running r)
    {
        var p = c.Printer!;
        try
        {
            if (await Produce(j, c, r)) await Follow(j, p, r, false);
        }
        catch (OperationCanceledException) { await Canceled(j, p, r); }
        catch (Exception e) { Log("erreur", "file", $"« {j.Name} » : {e.Message}", j.Id, p.Id); Retry(j, p, e.Message, true); }
        finally { lock (_gate) if (_running.GetValueOrDefault(j.Id) == r) _running.Remove(j.Id); Printers.Ended(p.Id); r.Cts.Dispose(); Wake(); }
    }

    /// <summary>Fabrique et envoie. Vrai si l'imprimante a tout recu.</summary>
    async Task<bool> Produce(Job j, Choice c, Running r)
    {
        var p = c.Printer!; var token = r.Cts.Token;
        using var local = CancellationTokenSource.CreateLinkedTokenSource(token);
        var task = new WorkerTask
        {
            Kind = "print", Document = j.File, Format = j.Format, Folder = FolderOf(j.Id), Backend = p.Backend, Target = p.Target, Title = $"{j.Name} {Mark(j)}", User = j.User, Options = j.Options, Caps = p.Caps, MediaName = c.MediaName, Color = c.Color, Sides = c.Sides, StartPage = Math.Max(1, j.StartPage), Pages = j.Pages
        };
        var began = false; var sent = false;
        // Pendant l'envoi, une imprimante en panne depuis trop longtemps declenche la bascule.
        var watch = Task.Run(async () =>
        {
            DateTime? since = null;
            while (!local.IsCancellationRequested)
            {
                try { await Task.Delay(FollowEvery, local.Token); } catch (OperationCanceledException) { return; }
                var l = Printers.Live(p.Id);
                if (l.Status is PrinterStatus.Offline or PrinterStatus.Error) { since ??= DateTime.UtcNow; if (DateTime.UtcNow - since > TimeSpan.FromSeconds(Settings.FailoverDelaySeconds) && CanMove(j)) { r.Why = "bascule:" + l.Message; try { local.Cancel(); } catch (ObjectDisposedException) { } return; } }
                else since = null;
            }
        });
        WorkerResult w;
        try
        {
            w = await WorkerHost.Run(task, e =>
            {
                if (e.T == "started") { began = true; Change(j, x => { x.SpoolJobId = e.JobId; x.RemoteJobUri = e.Uri; x.StateText = $"Envoi à {p.Name}"; }); }
                else if (e.T == "page") Change(j, x => x.PagesSent = e.N, false);
                else if (e.T == "sent") { sent = true; Change(j, x => { x.SpoolJobId = e.JobId; if (e.Uri.Length > 0) x.RemoteJobUri = e.Uri; x.PagesSent = e.N; x.State = JobState.Printing; x.StateText = $"Impression sur {p.Name}"; }); }
            }, local.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            local.Cancel(); await watch;
            if (sent) return true;
            if (began) await Backend(p).Cancel(p, j, CancellationToken.None);
            Printers.Failed(p.Id); Retry(j, p, r.Why.StartsWith("bascule:") ? r.Why[8..] : "Ne répond plus", true); return false;
        }
        local.Cancel(); await watch;
        if (sent) return true;
        if (began) await Backend(p).Cancel(p, j, CancellationToken.None);
        if (w.Kind == "document") { Attempt(j, "échec", w.Message); Finish(j, JobState.Failed, w.Message.TrimEnd('.')); return false; }
        if (w.Kind == "busy") { Attempt(j, "occupée", w.Message); Change(j, x => { x.State = JobState.Queued; x.Attempts.RemoveAt(x.Attempts.Count - 1); x.RetryAt = DateTime.UtcNow.AddSeconds(8); x.StateText = $"{p.Name} est occupée par un autre ordinateur"; }); return false; }
        Printers.Failed(p.Id); Retry(j, p, w.Message, true); return false;
    }

    static bool Auto(Job j) => j.Target.Length == 0 || j.Target.StartsWith(PrinterGroup.Prefix);
    bool CanMove(Job j) => Settings.Failover && (Auto(j) || Settings.FailoverForChosenPrinter);
    bool HasAlternative(Job j, string without) => CanMove(j) && Router.Choose(j with { Target = Auto(j) ? j.Target : "", Excluded = [.. j.Excluded, without] }, Printers.Candidates(), Settings, DateTime.UtcNow) is { Printer: not null };

    /// <summary>Suit le document jusqu'a la sortie du papier.</summary>
    async Task Follow(Job j, PrinterConfig p, Running r, bool recovered)
    {
        DateTime? blocked = null; var b = Backend(p); var ct = r.Cts.Token; var gone = 0; var seen = false;
        while (true)
        {
            var t = await b.Follow(p, j, ct);
            if (t.PagesPrinted > j.PagesPrinted) Change(j, x => x.PagesPrinted = t.PagesPrinted, true);
            if (r.Decision is { } d) { r.Decision = null; if (await Decide(j, p, b, d)) return; }
            switch (t.State)
            {
                case TrackState.Done: Finish(j, JobState.Completed, "Imprimé"); Printers.Succeeded(p.Id); return;
                case TrackState.Canceled: Attempt(j, "annulé", "Annulé sur l'imprimante"); Finish(j, JobState.Canceled, "Annulé sur l'imprimante"); return;
                case TrackState.Failed:
                    if (j.PagesPrinted > 0) { blocked ??= DateTime.UtcNow.AddHours(-1); if (await Partial(j, p, b, t.Message)) return; break; }
                    Printers.Failed(p.Id); Retry(j, p, t.Message, true); return;
                case TrackState.Gone:
                    if (++gone < 2) break;
                    // Disparu du spouleur : Windows retire un travail quand il est sorti.
                    if (recovered && !seen && p.Backend == "ipp") { Attention(j, $"{p.Name} a perdu la trace du document après la coupure. Vérifiez s'il est sorti."); break; }
                    Finish(j, JobState.Completed, "Imprimé"); Printers.Succeeded(p.Id); return;
                case TrackState.Blocked or TrackState.Unreachable:
                    var live = Printers.Live(p.Id); var why = t.Message.Length > 0 && t.State == TrackState.Blocked ? t.Message : live.Status is PrinterStatus.Error or PrinterStatus.Offline ? live.Message : t.Message;
                    blocked ??= DateTime.UtcNow; var waited = DateTime.UtcNow - blocked.Value;
                    if (j.State != JobState.Attention) Text(j, $"{p.Name} : {why.ToLowerInvariant()}");
                    if (waited.TotalSeconds < Settings.FailoverDelaySeconds) break;
                    if (j.PagesPrinted > 0 || t.State == TrackState.Unreachable && p.Backend == "ipp" && j.State == JobState.Printing) { if (await Partial(j, p, b, why)) return; break; }
                    if (!HasAlternative(j, p.Id)) break;
                    if (await b.Cancel(p, j, ct) || t.State == TrackState.Unreachable) { Printers.Failed(p.Id); Retry(j, p, why, true); return; }
                    break;
                default:
                    seen = true; gone = 0; blocked = null;
                    if (j.State == JobState.Attention) Change(j, x => x.State = JobState.Printing);
                    Text(j, t.State == TrackState.Waiting ? $"Dans la file de {p.Name}" : j.PagesPrinted > 0 && j.Impressions > 1 ? $"Impression sur {p.Name}, {Math.Min(j.PagesPrinted, j.Impressions)} sur {j.Impressions}" : $"Impression sur {p.Name}");
                    // Windows ne dit pas toujours qu'une imprimante USB est debranchee : on se fie aussi a son etat.
                    if (Printers.Live(p.Id) is { Status: PrinterStatus.Offline or PrinterStatus.Error } lv)
                    {
                        _offline.TryAdd(j.Id, DateTime.UtcNow); Text(j, $"{p.Name} : {lv.Message.ToLowerInvariant()}");
                        if (DateTime.UtcNow - _offline[j.Id] > TimeSpan.FromSeconds(Settings.FailoverDelaySeconds))
                        {
                            if (j.PagesPrinted > 0) { if (await Partial(j, p, b, lv.Message)) return; }
                            else if (HasAlternative(j, p.Id) && await b.Cancel(p, j, ct)) { Printers.Failed(p.Id); Retry(j, p, lv.Message, true); return; }
                        }
                    }
                    else _offline.TryRemove(j.Id, out _);
                    break;
            }
            await Task.Delay(FollowEvery, ct);
        }
    }
    readonly ConcurrentDictionary<long, DateTime> _offline = new();

    /// <summary>Une partie est deja sortie : reimprimer tout sans demander gaspillerait du papier.</summary>
    async Task<bool> Partial(Job j, PrinterConfig p, IBackend b, string why)
    {
        switch (Settings.PartialPolicy)
        {
            case PartialPolicy.ReprintAll when HasAlternative(j, p.Id):
                await b.Cancel(p, j, CancellationToken.None); Printers.Failed(p.Id); Retry(j, p, why, true); return true;
            case PartialPolicy.Finish when HasAlternative(j, p.Id) && j.Options.Copies == 1 && j.PagesPrinted > 0:
                await b.Cancel(p, j, CancellationToken.None); Printers.Failed(p.Id); var from = j.StartPage + j.PagesPrinted;
                if (from > j.Pages) { Finish(j, JobState.Completed, "Imprimé"); return true; }
                Change(j, x => x.StartPage = from); Retry(j, p, $"{why}, suite à partir de la page {from}", true); return true;
            default:
                Attention(j, j.PagesPrinted > 0 ? $"{p.Name} : {why.ToLowerInvariant()}. {j.PagesPrinted} page(s) déjà sortie(s)." : $"{p.Name} : {why.ToLowerInvariant()}. Vérifiez si le document est sorti."); return false;
        }
    }

    void Attention(Job j, string text)
    {
        if (j.State == JobState.Attention && j.StateText == text) return;
        var first = j.State != JobState.Attention; Change(j, x => { x.State = JobState.Attention; x.StateText = text; });
        if (first) Log("attention", "file", $"« {j.Name} » attend une décision. {text}", j.Id, j.PrinterId);
    }

    async Task<bool> Decide(Job j, PrinterConfig p, IBackend b, JobAction d)
    {
        if (d.Action == "finish") { await b.Cancel(p, j, CancellationToken.None); Finish(j, JobState.Completed, "Imprimé (confirmé)"); return true; }
        await b.Cancel(p, j, CancellationToken.None);
        var from = d.Action == "resume-from" ? Math.Clamp(d.Value ?? 1, 1, Math.Max(1, j.Pages)) : 1;
        if (d.Action == "move" && d.PrinterId is not null) Change(j, x => { x.Target = d.PrinterId; x.StartPage = 1; x.Excluded.Clear(); Close(x, "déplacé", "Changement demandé"); Requeue(x, "Changement d'imprimante"); });
        else Change(j, x => { x.StartPage = from; Close(x, "repris", from > 1 ? $"Suite à partir de la page {from}" : "Nouvelle impression demandée"); if (Auto(x) && Printers.Live(p.Id).Status is PrinterStatus.Offline or PrinterStatus.Error) x.Excluded.Add(p.Id); Requeue(x, from > 1 ? $"Reprise à la page {from}" : "Reprise du document"); });
        return true;
    }

    static void Close(Job x, string result, string why) { if (x.Attempts.Count > 0) x.Attempts[^1] = x.Attempts[^1] with { Result = result, Why = why }; }
    static void Requeue(Job x, string text) { x.State = JobState.Queued; x.StateText = text; x.PrinterId = ""; x.PrinterName = ""; x.SpoolJobId = 0; x.RemoteJobUri = ""; x.PagesPrinted = 0; x.PagesSent = 0; x.ChoiceText = ""; }
    void Attempt(Job j, string result, string why) => Change(j, x => Close(x, result, why));

    void Retry(Job j, PrinterConfig p, string why, bool exclude)
    {
        why = why.TrimEnd('.');
        Attempt(j, "échec", why); _offline.TryRemove(j.Id, out _);
        if (j.Attempts.Count(a => a.Result == "échec") >= Settings.MaxAttempts) { Finish(j, JobState.Failed, $"{j.Attempts.Count} essais sans succès. Dernier : {why}"); return; }
        Change(j, x =>
        {
            if (exclude && !x.Excluded.Contains(p.Id)) x.Excluded.Add(p.Id);
            Requeue(x, $"{p.Name} : {why.ToLowerInvariant()}. Recherche d'une autre imprimante");
            if (!Auto(x) && !Settings.FailoverForChosenPrinter) { x.Excluded.Clear(); x.RetryAt = DateTime.UtcNow.AddSeconds(20); x.StateText = $"{p.Name} : {why.ToLowerInvariant()}. Nouvel essai dans 20 s"; }
        });
        Log("attention", "file", $"« {j.Name} » n'est pas sorti sur {p.Name} : {why.ToLowerInvariant()}.{(CanMove(j) ? " Bascule." : "")}", j.Id, p.Id); Wake();
    }

    async Task Canceled(Job j, PrinterConfig p, Running r)
    {
        if (r.Why == "arret" || _stop.IsCancellationRequested) return; // repris au prochain demarrage
        if (r.Decision is { } d) { r.Decision = null; await Decide(j, p, Backend(p), d); return; }
        var ok = await Backend(p).Cancel(p, j, CancellationToken.None);
        Attempt(j, "annulé", "Annulé"); Finish(j, JobState.Canceled, ok ? "Annulé" : "Annulé, mais l'imprimante n'a pas confirmé");
    }

    void Finish(Job j, JobState st, string text)
    {
        lock (_gate)
        {
            if (j.Finalized) return;
            var p = Printers.Get(j.PrinterId); decimal mono = p is { CostMono: > 0 } ? p.CostMono : Settings.CostMono, color = p is { CostColor: > 0 } ? p.CostColor : Settings.CostColor;
            j.State = st; j.StateText = text; j.Finished = DateTime.UtcNow; j.Hold = HoldReason.None;
            if (st == JobState.Completed)
            {
                Close(j, "imprimé", j.ChoiceText); var n = Math.Max(1, j.Options.Copies); var c = j.Options.Color == ColorMode.Mono || p is { CanColor: false } ? 0 : j.ColorPages;
                j.ColorPages = c; j.PagesPrinted = j.Impressions; j.Cost = Math.Round((j.Pages - c) * n * mono + c * n * color, 4);
            }
            Store.SaveJob(j); _jobs.Remove(j.Id); _recent.Add(j); if (_recent.Count > 60) _recent.RemoveRange(0, 20);
        }
        _offline.TryRemove(j.Id, out _); _month = default;
        Printers.RefreshCounters();
        Log(st == JobState.Completed ? "ok" : st == JobState.Failed ? "erreur" : "info", "file", st switch { JobState.Completed => $"« {j.Name} » imprimé sur {j.PrinterName} ({j.Impressions} face{(j.Impressions > 1 ? "s" : "")}).", JobState.Failed => $"« {j.Name} » n'a pas pu être imprimé : {char.ToLower(text[0]) + text[1..]}.", _ => $"« {j.Name} » annulé." }, j.Id, j.PrinterId);
        // Un document protege par code ne reste jamais sur le disque une fois sorti.
        if (st == JobState.Canceled || st == JobState.Completed && (!Settings.KeepDocuments || j.HasPin || Settings.KeepDocumentsDays == 0)) { DeleteFolder(j.Id); lock (_gate) { j.File = ""; j.HasPreview = false; Store.SaveJob(j); } }
        Wake();
    }

    void DeleteFolder(long id) { try { if (Directory.Exists(FolderOf(id))) Directory.Delete(FolderOf(id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    // ================================================================= actions
    static string Waiting(Job j) => j.NotBefore is { } t && t > DateTime.UtcNow ? $"Prévu le {t.ToLocalTime():dd/MM} à {t.ToLocalTime():HH:mm}" : "En file";

    public void Act(long id, JobAction a)
    {
        Job? j; Running? r; lock (_gate) { j = _jobs.GetValueOrDefault(id); r = _running.GetValueOrDefault(id); }
        if (j is null)
        {
            if (a.Action is not ("reprint" or "retry")) throw new RefusedException("Ce document est déjà terminé.");
            Reprint(Store.GetJob(id) ?? throw new RefusedException("Document introuvable."), a); return;
        }
        switch (a.Action)
        {
            case "cancel": if (r is not null) { r.Why = "annule"; r.Cts.Cancel(); Text(j, "Annulation"); } else { Finish(j, JobState.Canceled, "Annulé"); } break;
            case "hold": if (j.State is not JobState.Queued) throw new RefusedException("Ce document est déjà en cours."); Change(j, x => { x.State = JobState.Held; x.Hold = HoldReason.Manual; x.StateText = "En attente"; }); break;
            case "release": if (j.State != JobState.Held) return; Change(j, x => { x.State = JobState.Queued; x.Hold = HoldReason.None; x.StateText = Waiting(x); x.RetryAt = null; }); Wake(); break;
            case "start":
                if (j.State != JobState.Held || j.Hold != HoldReason.Draft) throw new RefusedException("Ce document est déjà parti."); if (a.PrinterId is { Length: > 0 } t && Printers.Get(t) is null && Settings.Groups.All(g => PrinterGroup.Prefix + g.Id != t)) throw new RefusedException("Cette imprimante n'existe pas sur le serveur."); if (a.At > DateTime.UtcNow.AddDays(30)) throw new RefusedException("Choisissez une heure dans les 30 jours.");
                var so = a.Options ?? j.Options; if (!PageRanges.IsValid(so.PageRanges)) throw new RefusedException("Les pages demandées sont mal écrites. Exemple : 1-3, 5."); so.Clean(); var grp = Settings.Groups.FirstOrDefault(g => PrinterGroup.Prefix + g.Id == a.PrinterId); Apply(grp, so); var redo = so.LayoutKey != j.Options.LayoutKey;
                Change(j, x => { x.Options = so; if (a.PrinterId is not null) x.Target = a.PrinterId; if (a.User is { Length: > 0 } u) x.User = Clean(u, 60, "Invité"); if (a.At > DateTime.UtcNow) x.NotBefore = a.At; if (a.Pin is { Length: > 0 } pn) x.PinHash = Secrets.Hash(pn); x.Hold = x.PinHash.Length > 0 ? HoldReason.Pin : grp is { Release: true } ? HoldReason.Release : HoldReason.None; if (redo) { x.State = JobState.Analyzing; x.StateText = "Lecture du document"; } });
                if (redo) _ = Task.Run(() => Analyze(j)); else { Rules(j); Wake(); } break;
            case "now": Change(j, x => { x.NotBefore = null; if (x.State == JobState.Queued) x.StateText = "En file"; }); Wake(); break;
            case "priority": Change(j, x => x.Priority = Math.Clamp(a.Value ?? 50, 1, 100)); Wake(); break;
            case "options" when a.Options is { } o:
                if (j.State is not (JobState.Queued or JobState.Held)) throw new RefusedException("Ce document est déjà en cours."); if (!PageRanges.IsValid(o.PageRanges)) throw new RefusedException("Les pages demandées sont mal écrites.");
                o.Clean(); var again = o.LayoutKey != j.Options.LayoutKey; Change(j, x => { x.Options = o; if (again) { x.State = JobState.Analyzing; x.StateText = "Lecture du document"; } });
                if (again) _ = Task.Run(() => Analyze(j)); else Wake(); break;
            case "move":
                if (a.PrinterId is null || a.PrinterId.Length > 0 && Printers.Get(a.PrinterId) is null && Settings.Groups.All(g => PrinterGroup.Prefix + g.Id != a.PrinterId)) throw new RefusedException("Imprimante inconnue.");
                if (r is not null) { r.Decision = a; if (j.State == JobState.Processing) r.Cts.Cancel(); } else Change(j, x => { x.Target = a.PrinterId; x.Excluded.Clear(); x.RetryAt = null; }); Wake(); break;
            case "retry" or "resume-from" or "finish": if (r is not null) r.Decision = a; else if (a.Action == "retry") { Change(j, x => { x.Excluded.Clear(); x.RetryAt = null; }); Wake(); } break;
            default: throw new RefusedException("Action inconnue.");
        }
    }

    void Reprint(Job old, JobAction a)
    {
        if (old.File.Length == 0 || !File.Exists(old.File)) throw new RefusedException("Le document n'est plus conservé sur le serveur. Renvoyez-le.");
        var j = Create(old.Name, old.User, old.Source, old.SourceAddress, a.PrinterId ?? (Printers.Get(old.Target) is null && Settings.Groups.All(g => PrinterGroup.Prefix + g.Id != old.Target) ? "" : old.Target), a.Options ?? old.Options with { }, null, old.OwnerToken);
        var path = Path.Combine(FolderOf(j.Id), "document.bin"); File.Copy(old.File, path, true); Job live; lock (_gate) live = _jobs[j.Id];
        if (old.Format == TestPage.Format) { Change(live, x => { x.File = path; x.Format = old.Format; x.Size = old.Size; x.State = JobState.Analyzing; }); _ = Task.Run(() => Analyze(live)); }
        else Accept(live, path, old.Size);
    }

    readonly ConcurrentDictionary<long, int> _pinTries = new();
    public void ReleaseWithPin(long id, string? pin)
    {
        Job? j; lock (_gate) j = _jobs.GetValueOrDefault(id); if (j is not { State: JobState.Held }) throw new RefusedException("Ce document n'attend pas de retrait.");
        if (j.Hold == HoldReason.Draft) throw new RefusedException("Ce document attend encore ses réglages."); if (j.Hold is HoldReason.Quota or HoldReason.Manual) throw new RefusedException("Seul l'administrateur peut libérer ce document.");
        if (j.HasPin)
        {
            if (_pinTries.GetValueOrDefault(id) >= 8) throw new RefusedException("Trop d'essais. Demandez à l'administrateur.");
            if (!Secrets.Verify(pin ?? "", j.PinHash)) { _pinTries.AddOrUpdate(id, 1, (_, n) => n + 1); throw new RefusedException("Code incorrect."); }
        }
        _pinTries.TryRemove(id, out _); Act(id, new JobAction { Action = "release" });
    }

    readonly SemaphoreSlim _pages = new(2);
    /// <summary>Apercu d'une face telle qu'elle sortira, mise en page comprise. Jamais pour un document protege par un code.</summary>
    public async Task<byte[]?> PreviewPage(long id, int page, CancellationToken ct)
    {
        var j = Find(id); if (j is null || j.HasPin || j.File.Length == 0 || page < 1 || page > Math.Max(1, j.Pages) || !File.Exists(j.File) || j.State is JobState.Receiving or JobState.Analyzing) return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.Write(j.Options with { Copies = 1, Tray = "", MediaType = "" }))))[..12]; var f = Path.Combine(FolderOf(id), $"vue-{key}-{page}.png"); if (File.Exists(f)) return await File.ReadAllBytesAsync(f, ct); await _pages.WaitAsync(ct);
        try
        {
            if (!File.Exists(f)) { var r = await WorkerHost.Run(new WorkerTask { Kind = "preview", Document = j.File, Format = j.Format, Folder = FolderOf(id), Options = j.Options, Title = j.Name, User = j.User, StartPage = page, OutputFile = f, Color = j.Options.Color != ColorMode.Mono }, _ => { }, ct); if (!File.Exists(f)) return null; }
            return await File.ReadAllBytesAsync(f, ct);
        }
        catch (IOException) { return null; }
        finally { _pages.Release(); }
    }

    public byte[]? Preview(long id) { try { var f = Path.Combine(FolderOf(id), "apercu.png"); return File.Exists(f) ? File.ReadAllBytes(f) : null; } catch (IOException) { return null; } }

    // ================================================================= reprise apres coupure
    async Task Recover()
    {
        var jobs = Store.ActiveJobs(); if (jobs.Count == 0) return; int kept = 0;
        lock (_gate) foreach (var j in jobs) _jobs[j.Id] = j;
        foreach (var j in jobs)
        {
            if (j.State == JobState.Receiving) { Drop(j.Id); continue; } // l'appareil n'avait pas eu de confirmation
            kept++;
            if (!File.Exists(j.File)) { Finish(j, JobState.Failed, "Le document a disparu du disque"); continue; }
            if (j.State == JobState.Analyzing) { _ = Task.Run(() => Analyze(j)); continue; }
            if (j.State is not (JobState.Processing or JobState.Printing or JobState.Attention)) continue;
            if (Printers.Get(j.PrinterId) is not { } p) { Change(j, x => { Close(x, "interrompu", "Imprimante retirée"); Requeue(x, "Reprise après l'arrêt du serveur"); }); continue; }
            var (started, sent, id) = Trace(j);
            if (!started && !sent) { Change(j, x => { x.Attempts.RemoveAt(x.Attempts.Count - 1); Requeue(x, "Reprise après l'arrêt du serveur"); }); continue; }
            if (id > 0) j.SpoolJobId = id;
            var r = new Running(); lock (_gate) _running[j.Id] = r; Printers.Began(p.Id);
            r.Task = Task.Run(async () =>
            {
                try
                {
                    var b = Backend(p);
                    if (sent) { Change(j, x => { x.State = JobState.Printing; x.StateText = $"Reprise du suivi sur {p.Name}"; }); await Follow(j, p, r, true); return; }
                    // Coupure pendant l'envoi : on retire le morceau recu par l'imprimante avant de recommencer.
                    if (j.SpoolJobId == 0) j.SpoolJobId = await b.Find(p, Mark(j), r.Cts.Token) ?? 0;
                    var t = j.SpoolJobId > 0 ? await b.Follow(p, j, r.Cts.Token) : new Track(TrackState.Gone);
                    if (p.Backend == "ipp" && t.State == TrackState.Done) { Finish(j, JobState.Completed, "Imprimé"); return; }
                    await b.Cancel(p, j, r.Cts.Token);
                    if (t.PagesPrinted > 0) { j.PagesPrinted = t.PagesPrinted; Attention(j, $"Coupure pendant l'impression sur {p.Name}. {t.PagesPrinted} page(s) déjà sortie(s)."); while (r.Decision is null) await Task.Delay(300, r.Cts.Token); var d = r.Decision; r.Decision = null; await Decide(j, p, b, d); return; }
                    Change(j, x => { Close(x, "interrompu", "Coupure pendant l'envoi"); Requeue(x, "Reprise après l'arrêt du serveur"); });
                }
                catch (OperationCanceledException) { await Canceled(j, p, r); }
                catch (Exception e) { Log("erreur", "file", $"« {j.Name} » : reprise difficile, {e.Message}", j.Id); Change(j, x => { Close(x, "interrompu", e.Message); Requeue(x, "Reprise après l'arrêt du serveur"); }); }
                finally { lock (_gate) if (_running.GetValueOrDefault(j.Id) == r) _running.Remove(j.Id); Printers.Ended(p.Id); Wake(); }
            });
        }
        if (kept > 0) Log("info", "serveur", $"{kept} document(s) en attente retrouvé(s) après l'arrêt.");
        await Task.CompletedTask;
    }

    (bool started, bool sent, int id) Trace(Job j)
    {
        var f = Path.Combine(FolderOf(j.Id), "trace.jsonl"); bool st = false, se = j.State is JobState.Printing or JobState.Attention; var id = j.SpoolJobId;
        if (!File.Exists(f) || File.GetLastWriteTimeUtc(f) < (j.Attempts.Count > 0 ? j.Attempts[^1].At.AddSeconds(-2) : DateTime.MinValue)) return (se || j.SpoolJobId > 0, se, id);
        try
        {
            using var s = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (s.ReadLine() is { } l)
            {
                WorkerEvent? e; try { e = Json.Read<WorkerEvent>(l); } catch (System.Text.Json.JsonException) { continue; }
                if (e?.T is "started") st = true; else if (e?.T is "sent") se = true; else continue;
                if (e.JobId > 0) id = e.JobId;
            }
        }
        catch (IOException) { }
        return (st, se, id);
    }

    // ================================================================= entretien
    async Task AutoAdd()
    {
        if (!Settings.AutoAdd) return;
        foreach (var d in Discovery.List().Where(d => d.Addable && d.Online && !d.Ignored && d.Note.Length == 0).ToList())
            try { await Printers.Add(d, _stop.Token); SettingsChanged?.Invoke(); }
            catch (Exception e) when (e is not OperationCanceledException) { Store.SetIgnored(d.Key, true); Discovery.Ignored.Add(d.Key); Log("attention", "détection", $"{d.Name} n'a pas pu être ajoutée seule : {e.Message}"); }
    }

    Task Housekeeping()
    {
        var s = Settings;
        List<Job> late; lock (_gate) late = _jobs.Values.Where(j => j.State == JobState.Held && j.Hold is HoldReason.Pin or HoldReason.Release && DateTime.UtcNow - j.Created > TimeSpan.FromHours(s.HeldJobHours) || j.State == JobState.Held && j.Hold == HoldReason.Draft && DateTime.UtcNow - j.Created > TimeSpan.FromHours(2) || j.State == JobState.Receiving && DateTime.UtcNow - j.Created > TimeSpan.FromHours(2)).ToList();
        foreach (var j in late) Finish(j, JobState.Canceled, j.State == JobState.Receiving ? "Envoi interrompu" : j.Hold == HoldReason.Draft ? "Jamais lancé" : "Jamais retiré");
        foreach (var j in Store.JobsWithExpiredFiles(DateTime.UtcNow.AddDays(-s.KeepDocumentsDays))) { DeleteFolder(j.Id); j.File = ""; j.HasPreview = false; Store.SaveJob(j); }
        Store.PurgeHistory(DateTime.UtcNow.AddDays(-s.KeepHistoryDays));
        HashSet<string> alive; lock (_gate) alive = _jobs.Keys.Select(k => k.ToString("D8")).ToHashSet();
        foreach (var d in Directory.GetDirectories(Store.JobsFolder))
        {
            var n = Path.GetFileName(d); if (alive.Contains(n) || Directory.GetLastWriteTimeUtc(d) > DateTime.UtcNow.AddHours(-3)) continue;
            if (!long.TryParse(n, out var id) || Store.GetJob(id) is not { File.Length: > 0 }) try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Store.Checkpoint(); Printers.RefreshCounters();
        return Task.CompletedTask;
    }

    readonly Dictionary<string, long> _watched = [];
    async Task Watch()
    {
        var s = Settings; if (!s.WatchFolderEnabled || !Directory.Exists(s.WatchFolder)) return;
        foreach (var f in new DirectoryInfo(s.WatchFolder).GetFiles().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).Take(50))
        {
            if (f.Extension.ToLowerInvariant() is not (".pdf" or ".jpg" or ".jpeg" or ".png" or ".txt" or ".tif" or ".tiff" or ".bmp" or ".gif")) continue;
            // Un fichier encore en cours de copie change de taille : on attend qu'il soit stable.
            if (!_watched.TryGetValue(f.FullName, out var size) || size != f.Length || f.Length == 0) { _watched[f.FullName] = f.Length; continue; }
            var done = Path.Combine(s.WatchFolder, "Imprimés"); var bad = Path.Combine(s.WatchFolder, "Refusés"); string to;
            try { await SubmitFile(f.FullName, Path.GetFileNameWithoutExtension(f.Name), "Dossier surveillé", "dossier", "", new JobOptions(), null); to = done; }
            catch (RefusedException e) { Log("attention", "file", $"{f.Name} refusé : {e.Message}"); to = bad; }
            catch (IOException) { continue; }
            Directory.CreateDirectory(to); var dest = Path.Combine(to, f.Name); for (var i = 2; File.Exists(dest); i++) dest = Path.Combine(to, $"{Path.GetFileNameWithoutExtension(f.Name)} ({i}){f.Extension}");
            File.Move(f.FullName, dest); _watched.Remove(f.FullName);
        }
    }
}

public static class Secrets
{
    public static string Hash(string s) { var salt = RandomNumberGenerator.GetBytes(16); return $"1.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(s), salt, 60000, HashAlgorithmName.SHA256, 32))}"; }
    public static bool Verify(string s, string hash)
    {
        var p = hash.Split('.'); if (p.Length != 3) return false;
        return CryptographicOperations.FixedTimeEquals(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(s), Convert.FromBase64String(p[1]), 60000, HashAlgorithmName.SHA256, 32), Convert.FromBase64String(p[2]));
    }
}
