using Imprelia.Printing;
using Imprelia.Storage;

namespace Imprelia.Web;

public sealed record FileItem(string Name, bool Folder, long Size, DateTime Changed, bool Printable);

/// <summary>Dossiers partages par la page web. Rien ne peut sortir du dossier choisi.</summary>
public sealed class Files(Store store)
{
    public static readonly string[] Printable = [".pdf", ".jpg", ".jpeg", ".png", ".txt", ".tif", ".tiff", ".bmp", ".gif"];

    public static FolderRight RightOf(SharedFolder f, Person? who)
    {
        var r = who is not null && f.Rights.FirstOrDefault(x => x.Key.Equals(who.Name, StringComparison.CurrentCultureIgnoreCase)) is { Key: not null } own ? own.Value : FolderRight.None;
        return (FolderRight)Math.Max((int)r, (int)f.Everyone);
    }

    public SharedFolder Need(long id, Person? who, params FolderRight[] any)
    {
        var f = store.Folders().FirstOrDefault(x => x.Id == id); if (f is null || !any.Contains(RightOf(f, who))) throw new RefusedException("Vous n'avez pas accès à ce dossier.", "acces");
        return f;
    }

    /// <summary>Chemin reel d'un element, refuse s'il sort du dossier ou passe par un lien.</summary>
    public static string Resolve(string root, string rel)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); rel = (rel ?? "").Replace('/', '\\').Trim('\\');
        if (rel.Length == 0) return root;
        var path = root;
        foreach (var part in rel.Split('\\'))
        {
            if (!SafeName(part)) throw new RefusedException("Nom de fichier refusé.", "acces");
            path = Path.Combine(path, part);
            if (new FileInfo(path) is { Exists: true } fi && (fi.Attributes & FileAttributes.ReparsePoint) != 0 || new DirectoryInfo(path) is { Exists: true } di && (di.Attributes & FileAttributes.ReparsePoint) != 0) throw new RefusedException("Les raccourcis de dossier ne sont pas suivis.", "acces");
        }
        if (!Path.GetFullPath(path).StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase)) throw new RefusedException("Chemin refusé.", "acces");
        return path;
    }

    static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { "COM" + i, "LPT" + i })];
    public static bool SafeName(string n) => n.Length is > 0 and <= 200 && n is not ("." or "..") && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !n.EndsWith('.') && !n.EndsWith(' ') && !Reserved.Contains(n.Split('.')[0].ToUpperInvariant());

    public static List<FileItem> List(SharedFolder f, string rel)
    {
        var d = new DirectoryInfo(Resolve(f.Path, rel)); if (!d.Exists) throw new RefusedException("Ce dossier n'existe plus.");
        return d.EnumerateFileSystemInfos().Where(i => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0 && !i.Name.EndsWith(".imprelia-envoi")).Take(5000)
            .Select(i => i is FileInfo x ? new FileItem(x.Name, false, x.Length, x.LastWriteTimeUtc, Printable.Contains(x.Extension.ToLowerInvariant())) : new FileItem(i.Name, true, 0, i.LastWriteTimeUtc, false))
            .OrderByDescending(i => i.Folder).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Ecriture par fichier temporaire : un envoi coupe ne laisse jamais un fichier a moitie ecrit. N'ecrase pas.</summary>
    public static async Task<string> Save(SharedFolder f, string rel, string name, Stream body, long max, CancellationToken ct)
    {
        if (!SafeName(name)) throw new RefusedException("Nom de fichier refusé.");
        var dir = Resolve(f.Path, rel); if (!Directory.Exists(dir)) throw new RefusedException("Ce dossier n'existe plus.");
        var tmp = Path.Combine(dir, $"{Guid.NewGuid():N}.imprelia-envoi");
        try
        {
            await using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17, FileOptions.Asynchronous))
            {
                var b = new byte[1 << 17]; long n = 0; int r;
                while ((r = await body.ReadAsync(b, ct)) > 0) { if ((n += r) > max) throw new RefusedException("Fichier trop gros.", "taille"); await o.WriteAsync(b.AsMemory(0, r), ct); }
            }
            for (var i = 1; ; i++)
            {
                var n = i == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
                try { File.Move(tmp, Path.Combine(dir, n), false); return n; } catch (IOException) when (File.Exists(Path.Combine(dir, n)) && i < 1000) { }
            }
        }
        catch (UnauthorizedAccessException) { throw new RefusedException("Le serveur n'a pas le droit d'écrire dans ce dossier.", "acces"); }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>Refuse de partager un dossier systeme ou un disque entier.</summary>
    public static string? WhyNotShare(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return "Choisissez un dossier de ce PC.";
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); if (Path.GetPathRoot(path)!.TrimEnd('\\') == path.TrimEnd('\\')) return "Un disque entier ne peut pas être partagé. Choisissez un dossier.";
        string[] no = [Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)];
        if (no.Any(n => n.Length > 0 && (path + "\\").StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase))) return "Les dossiers de Windows et des programmes ne peuvent pas être partagés.";
        if (path.Equals(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Users"), StringComparison.OrdinalIgnoreCase)) return "Choisissez un dossier plus précis.";
        return Directory.Exists(path) ? null : "Ce dossier n'existe pas.";
    }
}
