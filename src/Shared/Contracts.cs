namespace Imprelia;

/// <summary>Objets echanges entre le moteur et l'interface (JSON), et enregistres dans la base.</summary>
public enum JobState { Receiving, Analyzing, Held, Queued, Processing, Printing, Attention, Completed, Failed, Canceled }

public enum PrinterStatus { Unknown, Ready, Printing, Warning, Error, Offline, Paused }

public enum ColorMode { Auto, Color, Mono }
public enum Sides { Auto, OneSided, LongEdge, ShortEdge }
public enum Quality { Draft, Normal, High }
/// <summary>Auto : taille reelle si le papier correspond, sinon ajuste. Fill : remplit la feuille, quitte a rogner.</summary>
public enum Scaling { Auto, Fit, Actual, Fill }
public enum PageOrientation { Auto, Portrait, Landscape }
public enum Parity { All, Odd, Even }
public enum HoldReason { None, Pin, Manual, Quota, ServerPaused, Release, Draft }
public enum PartialPolicy { Ask, ReprintAll, Finish }

public sealed record JobOptions
{
    public int Copies { get; set; } = 1;
    public ColorMode Color { get; set; } = ColorMode.Auto;
    public Sides Sides { get; set; } = Sides.Auto;
    public Quality Quality { get; set; } = Quality.Normal;
    public Scaling Scaling { get; set; } = Scaling.Auto;
    /// <summary>Nom PWG du papier (iso_a4_210x297mm) ou vide = d'apres le document.</summary>
    public string Media { get; set; } = "";
    /// <summary>Pages demandees, ex. "1-3,5". Vide = toutes.</summary>
    public string PageRanges { get; set; } = "";
    public Parity Parity { get; set; } = Parity.All;
    public bool Reverse { get; set; }
    /// <summary>Copies assemblees : 1-2-3, 1-2-3. Sinon 1-1, 2-2, 3-3.</summary>
    public bool Collate { get; set; } = true;

    // Mise en page
    public PageOrientation Orientation { get; set; } = PageOrientation.Auto;
    /// <summary>1, 2, 4, 6, 9 ou 16.</summary>
    public int PagesPerSheet { get; set; } = 1;
    public bool PageBorder { get; set; }
    public bool Booklet { get; set; }
    /// <summary>Affiche : 2 = 2 x 2 feuilles, 3 = 3 x 3, 4 = 4 x 4.</summary>
    public int Poster { get; set; } = 1;
    /// <summary>0 = automatique, sinon 25 a 400.</summary>
    public int ScalePercent { get; set; }
    /// <summary>Marge minimale en mm, 0 = automatique.</summary>
    public int MarginMm { get; set; }
    public bool Mirror { get; set; }

    // Ajouts
    public string Watermark { get; set; } = "";
    public bool PageNumbers { get; set; }
    /// <summary>Nom, date et titre au bas de chaque page.</summary>
    public bool Stamp { get; set; }
    public bool InkSave { get; set; }

    // Selon l'imprimante
    /// <summary>Nom reseau du bac, vide = automatique.</summary>
    public string Tray { get; set; } = "";
    /// <summary>Nature du papier : stationery, photographic, photographic-glossy, cardstock, labels, envelope, transparency...</summary>
    public string MediaType { get; set; } = "";
    public bool Staple { get; set; }

    /// <summary>Le serveur doit refaire la mise en page : le document ne peut pas etre transmis tel quel.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsLayout => PagesPerSheet > 1 || Booklet || Poster > 1 || ScalePercent > 0 || MarginMm > 0 || Mirror || Watermark.Trim().Length > 0 || PageNumbers || Stamp || InkSave || Reverse || Parity != Parity.All || Orientation != PageOrientation.Auto || Scaling == Scaling.Fill;
    /// <summary>Ce qui change le nombre de faces.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string LayoutKey => $"{NeedsLayout}|{PageRanges}|{Parity}|{PagesPerSheet}|{Booklet}|{Poster}|{Color == ColorMode.Mono}";

    /// <summary>Remet dans des limites sures ce qui vient d'un appareil.</summary>
    public void Clean()
    {
        Copies = Math.Clamp(Copies, 1, 999); if (PagesPerSheet is not (1 or 2 or 4 or 6 or 9 or 16)) PagesPerSheet = 1; Poster = Math.Clamp(Poster, 1, 4); ScalePercent = ScalePercent <= 0 ? 0 : Math.Clamp(ScalePercent, 25, 400); MarginMm = Math.Clamp(MarginMm, 0, 40);
        if (Booklet) { PagesPerSheet = 1; Poster = 1; Sides = Sides.ShortEdge; } if (Poster > 1) { PagesPerSheet = 1; Sides = Sides.OneSided; }
        Watermark = Short(Watermark, 40); Tray = Short(Tray, 60); MediaType = Short(MediaType, 60); PageRanges = Short(PageRanges, 200);
    }
    static string Short(string? s, int n) => new string((s ?? "").Where(c => !char.IsControl(c)).Take(n).ToArray()).Trim();
}

public sealed record Named(string Id, string Label);

/// <summary>Reglages enregistres sous un nom, proposes a tous.</summary>
public sealed record Preset
{
    public string Name { get; set; } = "";
    public JobOptions Options { get; set; } = new();
    public static List<Preset> Defaults() =>
    [
        new() { Name = "Économique", Options = new() { PagesPerSheet = 2, Sides = Sides.LongEdge, Color = ColorMode.Mono, Quality = Quality.Draft, InkSave = true } },
        new() { Name = "Livret", Options = new() { Booklet = true, Sides = Sides.ShortEdge } },
        new() { Name = "Photo", Options = new() { Quality = Quality.High, Scaling = Scaling.Fill, MediaType = "photographic" } },
        new() { Name = "Affiche 2 x 2", Options = new() { Poster = 2 } },
    ];
}

public sealed record Supply(string Name, string Color, int Level);

public sealed record PrinterCaps
{
    public bool Color { get; set; }
    public bool Duplex { get; set; }
    public int MaxDpi { get; set; } = 600;
    public int Ppm { get; set; }
    public int MaxCopies { get; set; } = 1;
    /// <summary>Papiers acceptes, noms PWG.</summary>
    public List<string> Media { get; set; } = [];
    public string DefaultMedia { get; set; } = "";
    /// <summary>Rouleau (imprimante de tickets) : largeur du papier en mm, 0 sinon.</summary>
    public double RollWidthMm { get; set; }
    public List<string> Formats { get; set; } = [];
    public string Model { get; set; } = "";
    public string RasterBack { get; set; } = "normal";
    public List<int> Resolutions { get; set; } = [];
    public bool SupportsCreateJob { get; set; }
    public List<Named> Trays { get; set; } = [];
    public List<Named> MediaTypes { get; set; } = [];
    public bool Staple { get; set; }
}

public static class FileKind
{
    /// <summary>Les applications nomment leurs impressions "Microsoft Word - rapport.docx" : on retrouve le type d'origine.</summary>
    public static string Of(string name, string format)
    {
        var n = name.ToLowerInvariant(); bool E(params string[] x) => x.Any(e => n.EndsWith(e) || n.Contains(e + " "));
        if (n.StartsWith("microsoft word") || E(".doc", ".docx", ".odt", ".rtf")) return "word"; if (n.StartsWith("microsoft excel") || E(".xls", ".xlsx", ".ods", ".csv")) return "excel"; if (n.StartsWith("microsoft powerpoint") || n.StartsWith("powerpoint") || E(".ppt", ".pptx", ".odp")) return "powerpoint";
        if (format.StartsWith("image/") && format is not ("image/urf" or "image/pwg-raster") || E(".jpg", ".jpeg", ".png", ".heic", ".gif", ".bmp", ".tif", ".tiff")) return "image"; if (E(".pdf") || format == "application/pdf") return "pdf"; return format == "text/plain" || E(".txt") ? "text" : "page";
    }
}

/// <summary>Imprimante ajoutee par la personne (configuration enregistree).</summary>
public sealed record PrinterConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"windows" = file d'attente Windows ; "ipp" = envoi direct a l'imprimante reseau.</summary>
    public string Backend { get; set; } = "windows";
    /// <summary>Nom de la file Windows ou adresse ipp://...</summary>
    public string Target { get; set; } = "";
    /// <summary>Adresse reseau pour l'etat detaille (SNMP / IPP), si connue.</summary>
    public string Host { get; set; } = "";
    /// <summary>Identite annoncee par l'imprimante : permet de la retrouver quand son adresse change.</summary>
    public string Uuid { get; set; } = "";
    public string Connection { get; set; } = "";
    public string Location { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Shared { get; set; } = true;
    public bool InPool { get; set; } = true;
    /// <summary>1 (en dernier) a 5 (en premier).</summary>
    public int Priority { get; set; } = 3;
    /// <summary>Usage : "standard", "brouillon", "photo", "tickets".</summary>
    public string Role { get; set; } = "standard";
    public bool? ColorOverride { get; set; }
    public bool? DuplexOverride { get; set; }
    public decimal CostMono { get; set; }
    public decimal CostColor { get; set; }
    public PrinterCaps Caps { get; set; } = new();
    public DateTime Added { get; set; } = DateTime.UtcNow;

    public bool CanColor => ColorOverride ?? Caps.Color;
    public bool CanDuplex => DuplexOverride ?? Caps.Duplex;
}

public sealed record PrinterLive
{
    public PrinterStatus Status { get; set; } = PrinterStatus.Unknown;
    public string Message { get; set; } = "";
    /// <summary>Codes stables : "papier", "encre", "bourrage", "capot", "hors-ligne", "pause", "intervention".</summary>
    public List<string> Reasons { get; set; } = [];
    public List<Supply> Supplies { get; set; } = [];
    public int ActiveJobs { get; set; }
    public int WaitingJobs { get; set; }
    /// <summary>Travaux presents dans l'imprimante mais envoyes par un autre programme.</summary>
    public int ForeignJobs { get; set; }
    public DateTime Checked { get; set; }
    /// <summary>D'ou vient l'etat : "windows", "snmp", "ipp".</summary>
    public string Source { get; set; } = "";
    public int ConsecutiveFailures { get; set; }
    public DateTime? CooldownUntil { get; set; }
}

public sealed record PrinterView
{
    public PrinterConfig Config { get; set; } = new();
    public PrinterLive Live { get; set; } = new();
    public long PagesToday { get; set; }
    public long PagesTotal { get; set; }
    public string IppUrl { get; set; } = "";
}

public sealed record DiscoveredPrinter
{
    /// <summary>Cle stable (uuid, adresse ou nom de file) pour ne pas la reproposer.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public string Backend { get; set; } = "";
    public string Target { get; set; } = "";
    public string Host { get; set; } = "";
    public string Connection { get; set; } = "";
    public bool Addable { get; set; } = true;
    public string Note { get; set; } = "";
    public bool Color { get; set; }
    public bool Duplex { get; set; }
    public string Uuid { get; set; } = "";
    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public bool Online { get; set; } = true;
    public bool Ignored { get; set; }
}

public sealed record JobAttempt
{
    public string PrinterId { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Result { get; set; } = "";
    public string Why { get; set; } = "";
}

public sealed record Job
{
    public long Id { get; set; }
    public string Uuid { get; set; } = "";
    public string Name { get; set; } = "Document";
    public string User { get; set; } = "";
    /// <summary>"telephone", "web", "dossier", "essai".</summary>
    public string Source { get; set; } = "";
    public string SourceAddress { get; set; } = "";
    /// <summary>Jeton du navigateur qui a envoye le document (page web).</summary>
    public string OwnerToken { get; set; } = "";
    public JobState State { get; set; }
    public string StateText { get; set; } = "";
    public HoldReason Hold { get; set; }
    /// <summary>Vide = choix automatique, sinon identifiant de l'imprimante demandee.</summary>
    public string Target { get; set; } = "";
    public string PrinterId { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public string ChoiceText { get; set; } = "";
    public string Format { get; set; } = "";
    /// <summary>pdf, word, excel, powerpoint, image, text, page : pour l'icone.</summary>
    public string Kind { get; set; } = "page";
    public string File { get; set; } = "";
    public long Size { get; set; }
    public JobOptions Options { get; set; } = new();
    public int Priority { get; set; } = 50;
    public int Pages { get; set; }
    public int ColorPages { get; set; }
    public double PageWidthMm { get; set; }
    public double PageHeightMm { get; set; }
    public int PagesSent { get; set; }
    public int PagesPrinted { get; set; }
    /// <summary>Premiere page de la copie a reprendre (1 = tout).</summary>
    public int StartPage { get; set; } = 1;
    public decimal Cost { get; set; }
    public string PinHash { get; set; } = "";
    public bool HasPin => PinHash.Length > 0;
    public bool HasPreview { get; set; }
    public int SpoolJobId { get; set; }
    public string RemoteJobUri { get; set; } = "";
    public List<JobAttempt> Attempts { get; set; } = [];
    public List<string> Excluded { get; set; } = [];
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime? Started { get; set; }
    public DateTime? Finished { get; set; }
    public DateTime? RetryAt { get; set; }
    /// <summary>Impression programmee : pas avant cette heure (UTC).</summary>
    public DateTime? NotBefore { get; set; }

    public bool Finalized => State is JobState.Completed or JobState.Failed or JobState.Canceled;
    /// <summary>Faces imprimees (pages du document x copies).</summary>
    public int Impressions => Math.Max(0, Pages) * Math.Max(1, Options.Copies);
}

/// <summary>Groupe d'imprimantes, vu par les appareils comme une imprimante de plus ("Secretariat", "Couleur"...).</summary>
public sealed record PrinterGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Identifiants des imprimantes. Vide = toutes celles du choix automatique.</summary>
    public List<string> Printers { get; set; } = [];
    public bool ForceMono { get; set; }
    public bool ForceDuplex { get; set; }
    public Quality? Quality { get; set; }
    /// <summary>Le document attend que la personne vienne le retirer.</summary>
    public bool Release { get; set; }
    public const string Prefix = "groupe:";
}

public sealed record Settings
{
    // Identite reseau
    public string ServerName { get; set; } = "";
    public string SmartPrinterName { get; set; } = "Imprelia";
    public string SecurePrinterName { get; set; } = "Imprelia retrait sur code";
    public int IppPort { get; set; } = 631;
    public int WebPort { get; set; } = 8631;
    public bool AnnounceOnNetwork { get; set; } = true;
    public bool LocalNetworkOnly { get; set; } = true;
    public bool SharePhysicalPrinters { get; set; } = true;
    public bool EnableSecurePrinter { get; set; } = true;
    /// <summary>Imprimante qui ouvre l'apercu et les reglages au lieu d'imprimer tout de suite.</summary>
    public string PreviewPrinterName { get; set; } = "Imprelia Aperçu";
    public bool EnablePreviewPrinter { get; set; } = true;
    /// <summary>L'annoncer aussi aux autres appareils : la suite se fait alors sur la page web.</summary>
    public bool SharePreviewPrinter { get; set; }
    /// <summary>Cartes reseau a ignorer (nom Windows).</summary>
    public List<string> IgnoredInterfaces { get; set; } = [];
    public bool UseVirtualInterfaces { get; set; }

    public List<PrinterGroup> Groups { get; set; } = [];
    public List<Preset> Presets { get; set; } = Preset.Defaults();

    // Choix automatique
    /// <summary>Chacun son tour : cent pages d'une personne ne bloquent pas les autres.</summary>
    public bool FairQueue { get; set; } = true;
    public bool Failover { get; set; } = true;
    public bool FailoverForChosenPrinter { get; set; }
    public int FailoverDelaySeconds { get; set; } = 60;
    public int MaxAttempts { get; set; } = 5;
    public PartialPolicy PartialPolicy { get; set; } = PartialPolicy.Ask;
    /// <summary>Un document sans couleur part vers une imprimante noir et blanc si possible.</summary>
    public bool DetectMono { get; set; } = true;
    /// <summary>Autoriser une couleur demandee a sortir en noir si aucune imprimante couleur n'existe.</summary>
    public bool AllowColorDowngrade { get; set; } = true;
    public bool AllowDuplexDowngrade { get; set; } = true;
    public string DefaultMedia { get; set; } = "iso_a4_210x297mm";

    // Detection
    public bool DiscoverNetwork { get; set; } = true;
    public bool ScanSubnet { get; set; } = true;
    public int ScanMinutes { get; set; } = 10;
    public bool AutoAdd { get; set; }
    public string SnmpCommunity { get; set; } = "public";

    // Documents
    public int MaxFileMb { get; set; } = 300;
    public bool KeepDocuments { get; set; } = true;
    public int KeepDocumentsDays { get; set; } = 2;
    public int KeepHistoryDays { get; set; } = 365;
    public int HeldJobHours { get; set; } = 24;
    public bool ServerPaused { get; set; }

    // Couts et quotas
    public string Currency { get; set; } = "";
    public decimal CostMono { get; set; }
    public decimal CostColor { get; set; }
    /// <summary>0 = pas de limite. Faces par personne et par mois.</summary>
    public int MonthlyQuota { get; set; }
    public int MaxPagesPerJob { get; set; }

    // Page web
    public bool WebEnabled { get; set; } = true;
    public bool WebShowQueue { get; set; } = true;
    /// <summary>Personne n'imprime par la page web sans compte.</summary>
    public bool WebRequireLogin { get; set; }
    /// <summary>Gestion depuis un autre poste du reseau, par les personnes qui en ont le role.</summary>
    public bool RemoteManagement { get; set; } = true;
    /// <summary>Un serveur en veille ne recoit plus rien.</summary>
    public bool KeepAwake { get; set; } = true;
    /// <summary>Impression depuis Internet, par un relais, pour les appareils autorises un par un.</summary>
    public bool InternetAccess { get; set; } public string RelayUrl { get; set; } = ""; public string RelayKey { get; set; } = "";
    public int HttpsPort { get; set; } = 8643;
    /// <summary>Deconseille : le mot de passe des responsables circulerait en clair.</summary>
    public bool AllowPlainManagement { get; set; }
    public string WebAccessCodeHash { get; set; } = "";
    /// <summary>Envoye par l'interface pour changer le code ; jamais enregistre.</summary>
    public string? NewWebAccessCode { get; set; }

    // Dossier surveille
    public string WatchFolder { get; set; } = "";
    public bool WatchFolderEnabled { get; set; }

    public bool SetupDone { get; set; }
}

/// <summary>User : imprime. Operator : s'occupe de la file et des pannes. Manager : regle aussi les imprimantes et les personnes.</summary>
public enum Role { User, Operator, Manager }

/// <summary>Appareil autorise a imprimer par Internet, ou lien d'autorisation pas encore ouvert (Pair).</summary>
public sealed record Device
{
    public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Person { get; set; } = ""; public bool Pair { get; set; } public DateTime Created { get; set; } public DateTime? Until { get; set; } public DateTime? Seen { get; set; } public bool Online { get; set; }
    /// <summary>Jamais envoye a l'interface.</summary>
    public string Secret { get; set; } = ""; public Dictionary<string, string> Cookies { get; set; } = [];
}

public sealed record Person
{
    public Role Role { get; set; } = Role.User;
    /// <summary>Service, classe ou bureau : sert aux statistiques.</summary>
    public string Service { get; set; } = "";
    /// <summary>Ses documents passent avant les autres (connexion exigee).</summary>
    public bool Express { get; set; }
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? NewPassword { get; set; }
    /// <summary>-1 = regle generale, 0 = sans limite, sinon faces par mois.</summary>
    public int MonthlyQuota { get; set; } = -1;
    public bool ColorAllowed { get; set; } = true;
    public bool Blocked { get; set; }
    public int UsedThisMonth { get; set; }
}

public enum FolderRight { None, Read, Deposit, Write }

public sealed record SharedFolder
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Droit de tous les visiteurs de la page web.</summary>
    public FolderRight Everyone { get; set; } = FolderRight.None;
    /// <summary>Nom de personne -> droit.</summary>
    public Dictionary<string, FolderRight> Rights { get; set; } = [];
    /// <summary>Nom du partage Windows (\\PC\nom) s'il existe.</summary>
    public string SmbName { get; set; } = "";
    public string Problem { get; set; } = "";
}

public sealed record LogEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    /// <summary>"info", "ok", "attention", "erreur".</summary>
    public string Level { get; set; } = "info";
    public string Category { get; set; } = "";
    public string Message { get; set; } = "";
    public long? JobId { get; set; }
    public string PrinterId { get; set; } = "";
}

public sealed record DiagnosticItem
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>"ok", "attention", "erreur", "info".</summary>
    public string Level { get; set; } = "info";
    public string Detail { get; set; } = "";
    /// <summary>Action de reparation connue de l'interface, vide sinon.</summary>
    public string Fix { get; set; } = "";
    public string FixLabel { get; set; } = "";
}

/// <summary>Kind : "Wi-Fi", "Câble" ou "Virtuelle". Main : l'adresse a donner aux autres.</summary>
public sealed record NetworkAddress(string Interface, string Description, string Address, string Mask, bool Used, bool Virtual, int Index = 0, string Kind = "", string Gateway = "", List<string>? Dns = null, bool Automatic = true, bool Main = false);

public sealed record ServerInfo
{
    public string Version { get; set; } = "";
    public string Machine { get; set; } = "";
    public string HostName { get; set; } = "";
    public DateTime Started { get; set; }
    public bool AsService { get; set; }
    public string DataFolder { get; set; } = "";
    public int IppPort { get; set; }
    public int WebPort { get; set; }
    public string WebUrl { get; set; } = "";
    public string WebUrlFriendly { get; set; } = "";
    public string ManageUrl { get; set; } = "";
    public bool InternetReady { get; set; } public string InternetProblem { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public List<NetworkAddress> Addresses { get; set; } = [];
    public bool Announcing { get; set; }
    public long MemoryMb { get; set; }
    public double FreeDiskGb { get; set; }
    public string PortProblem { get; set; } = "";
}

public sealed record DayStat(string Day, int Pages, int Color, int Jobs, decimal Cost);
public sealed record NamedStat(string Name, int Pages, int Jobs, decimal Cost);

public sealed record Stats
{
    public int PagesToday { get; set; }
    public int JobsToday { get; set; }
    public int PagesMonth { get; set; }
    public int JobsMonth { get; set; }
    public decimal CostMonth { get; set; }
    public int FailedMonth { get; set; }
    public int Rerouted { get; set; }
    public List<DayStat> Days { get; set; } = [];
    public List<NamedStat> Printers { get; set; } = [];
    public List<NamedStat> People { get; set; } = [];
    public List<NamedStat> Services { get; set; } = [];
}

/// <summary>Tout ce que l'interface affiche en direct.</summary>
public sealed record Snapshot
{
    public long Revision { get; set; }
    public ServerInfo Server { get; set; } = new();
    public Settings Settings { get; set; } = new();
    public List<PrinterView> Printers { get; set; } = [];
    public List<DiscoveredPrinter> Discovered { get; set; } = [];
    public List<Job> Jobs { get; set; } = [];
    public List<LogEntry> Recent { get; set; } = [];
    public int PagesToday { get; set; }
    public int JobsToday { get; set; }
    public int PagesMonth { get; set; }
    public decimal CostMonth { get; set; }
    public bool Scanning { get; set; }
}

public sealed record JobAction
{
    /// <summary>cancel, hold, release, retry, reprint, priority, move, options, resume-from, finish.</summary>
    public string Action { get; set; } = "";
    public string? PrinterId { get; set; }
    public int? Value { get; set; }
    public JobOptions? Options { get; set; }
    // Pour "start" : lancer un document prepare avec son apercu.
    public string? Pin { get; set; }
    public DateTime? At { get; set; }
    public string? User { get; set; }
}

public sealed record AddPrinterRequest(List<string> Keys);
public sealed record AddByAddressRequest(string Address, string? Name);
public sealed record SubmitFileRequest(string Path, string Target, JobOptions Options, string? Pin, string User, bool Draft = false);
/// <summary>Sauvegarde des reglages (pas des documents).</summary>
public sealed record Backup
{
    public string App { get; set; } = "Imprelia"; public int Format { get; set; } = 1; public DateTime At { get; set; } = DateTime.UtcNow;
    public Settings Settings { get; set; } = new(); public List<PrinterConfig> Printers { get; set; } = []; public List<Person> People { get; set; } = []; public List<SharedFolder> Folders { get; set; } = [];
}
public sealed record ApiResult(bool Ok, string Message = "", long Id = 0);
