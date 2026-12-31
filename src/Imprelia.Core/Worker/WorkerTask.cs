namespace Imprelia.Worker;

public sealed record WorkerTask
{
    /// <summary>analyze, print, probe.</summary>
    public string Kind { get; set; } = "";
    public string Document { get; set; } = "";
    public string Format { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Backend { get; set; } = "";
    public string Target { get; set; } = "";
    public string Title { get; set; } = "";
    public string User { get; set; } = "";
    public JobOptions Options { get; set; } = new();
    public PrinterCaps Caps { get; set; } = new();
    public string MediaName { get; set; } = "iso_a4_210x297mm";
    public bool Color { get; set; }
    public Sides Sides { get; set; } = Sides.OneSided;
    public int StartPage { get; set; } = 1;
    public int Pages { get; set; }
    /// <summary>Tests seulement : le pilote ecrit dans ce fichier au lieu d'imprimer.</summary>
    public string OutputFile { get; set; } = "";
}

/// <summary>Ce que le processus d'impression annonce au moteur, une ligne JSON par evenement.</summary>
public sealed record WorkerEvent
{
    /// <summary>info (analyse finie), started (travail cree chez l'imprimante), page, alive, sent (tout est parti), caps, fail.</summary>
    public string T { get; set; } = "";
    public int Pages { get; set; }
    public int ColorPages { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public bool Preview { get; set; }
    public int JobId { get; set; }
    public string Uri { get; set; } = "";
    public int N { get; set; }
    /// <summary>document : inutile de reessayer ailleurs ; printer : essayer une autre ; busy : attendre.</summary>
    public string Kind { get; set; } = "";
    public string Msg { get; set; } = "";
    public PrinterCaps? Caps { get; set; }
}

public sealed class PrinterException(string message, string kind = "printer") : Exception(message) { public string Kind { get; } = kind; }
