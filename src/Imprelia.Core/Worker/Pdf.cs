using System.Runtime.InteropServices;

namespace Imprelia.Worker;

/// <summary>
/// Lecture des PDF par le moteur fourni avec Windows (Windows.Data.Pdf), appele directement en COM :
/// aucune bibliotheque a livrer, et le meme moteur que Microsoft Edge d'origine.
/// </summary>
public sealed unsafe class PdfReader : IDisposable
{
    [DllImport("combase.dll")] static extern int RoInitialize(int type);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("combase.dll")] static extern int RoActivateInstance(nint name, out nint instance);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int len, out nint h);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(nint h);
    [DllImport("shcore.dll", CharSet = CharSet.Unicode)] static extern int CreateRandomAccessStreamOnFile(string path, int mode, in Guid iid, out nint stream);
    [DllImport("shcore.dll")] static extern int CreateRandomAccessStreamOverStream(nint stream, int options, in Guid iid, out nint result);
    [DllImport("ole32.dll")] static extern int CreateStreamOnHGlobal(nint h, bool free, out nint stream);
    [DllImport("ole32.dll")] static extern int GetHGlobalFromStream(nint stream, out nint h);
    [DllImport("kernel32.dll")] static extern byte* GlobalLock(nint h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint h);

    static readonly Guid IidStatics = new("433a0b5f-c007-4788-90f2-08143d922599");
    static readonly Guid IidOptions = new("3c98056f-b7cf-4c29-9a04-52d90267f425");
    static readonly Guid IidStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    static readonly Guid IidAsync = new("00000036-0000-0000-c000-000000000046");
    static readonly Guid BmpEncoder = new("69be8bb4-d66d-47c8-865a-ed1589433782");

    static void* Slot(nint o, int i) => (*(void***)o)[i];
    static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        if ((uint)hr == 0x8007052B) throw new DocumentException("Ce PDF est protégé par un mot de passe.");
        throw new DocumentException($"{what} (0x{hr:X8})");
    }
    static nint H(string s) { Check(WindowsCreateString(s, s.Length, out var h), "Chaîne"); return h; }

    nint _doc, _source;
    public int PageCount { get; }

    public PdfReader(string path)
    {
        RoInitialize(1);
        nint factory = 0, op = 0, name = H("Windows.Data.Pdf.PdfDocument");
        try
        {
            Check(RoGetActivationFactory(name, IidStatics, out factory), "Moteur PDF de Windows indisponible");
            Check(CreateRandomAccessStreamOnFile(path, 0, IidStream, out _source), "Fichier illisible");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 8))(factory, _source, &op), "PDF illisible");
            Wait(op, "PDF illisible ou endommagé");
            nint doc = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(op, 8))(op, &doc), "PDF illisible ou endommagé");
            _doc = doc;
            uint n = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(_doc, 7))(_doc, &n), "PDF sans page");
            PageCount = (int)n;
        }
        catch { Dispose(); throw; }
        finally { WindowsDeleteString(name); Free(ref op); Free(ref factory); }
    }

    static void Wait(nint op, string what)
    {
        var iid = IidAsync; nint info;
        Check(Marshal.QueryInterface(op, in iid, out info), what);
        try
        {
            for (var i = 0; ; i++)
            {
                int st = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 7))(info, &st), what);
                if (st == 1) return;
                if (st != 0)
                {
                    int err = 0;
                    ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 8))(info, &err);
                    Check(err < 0 ? err : unchecked((int)0x80004005), what);
                }
                Thread.Sleep(i < 50 ? 1 : 5);
            }
        }
        finally { Free(ref info); }
    }

    nint Page(int index)
    {
        nint p = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_doc, 6))(_doc, (uint)index, &p), $"Page {index + 1} illisible");
        return p;
    }

    /// <summary>Dimensions en mm (rotation comprise).</summary>
    public (double w, double h) PageSize(int index)
    {
        var p = Page(index);
        try
        {
            float* s = stackalloc float[2];
            Check(((delegate* unmanaged[Stdcall]<nint, float*, int>)Slot(p, 10))(p, s), $"Page {index + 1} illisible");
            return (s[0] / 96.0 * 25.4, s[1] / 96.0 * 25.4);
        }
        finally { Free(ref p); }
    }

    // Windows multiplie la taille demandee par le zoom de l'ecran (100, 140, 180 %...). On mesure ce facteur et on le compense.
    static double _zoom = 1;

    public System.Drawing.Bitmap Render(int index, int width, int height)
    {
        for (var attempt = 0; ; attempt++)
        {
            var b = RenderRaw(index, (int)Math.Round(width / _zoom), (int)Math.Round(height / _zoom));
            var k = b.Width * _zoom / width;
            if (attempt == 0 && Math.Abs(b.Width - width) > 2 && k > 0.2) { _zoom = k; b.Dispose(); continue; }
            if (b.Width == width && b.Height == height) return b;
            // Arrondi d'un point : on complete au lieu de recalculer toute l'image (net et rapide).
            using (b) return Math.Abs(b.Width - width) <= 2 && Math.Abs(b.Height - height) <= 2 ? Images.Crop(b, width, height) : Images.Resize(b, width, height);
        }
    }

    System.Drawing.Bitmap RenderRaw(int index, int width, int height)
    {
        nint page = Page(index), opt = 0, insp = 0, mem = 0, ras = 0, act = 0, name = H("Windows.Data.Pdf.PdfPageRenderOptions");
        try
        {
            Check(RoActivateInstance(name, out insp), "Rendu PDF");
            var iid = IidOptions;
            Check(Marshal.QueryInterface(insp, in iid, out opt), "Rendu PDF");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(opt, 9))(opt, (uint)width), "Rendu PDF");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(opt, 11))(opt, (uint)height), "Rendu PDF");
            Check(((delegate* unmanaged[Stdcall]<nint, Guid, int>)Slot(opt, 17))(opt, BmpEncoder), "Rendu PDF");
            Check(CreateStreamOnHGlobal(0, true, out mem), "Mémoire");
            Check(CreateRandomAccessStreamOverStream(mem, 0, IidStream, out ras), "Mémoire");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(page, 7))(page, ras, opt, &act), $"Rendu de la page {index + 1}");
            Wait(act, $"Rendu de la page {index + 1}");
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Slot(act, 8))(act), $"Rendu de la page {index + 1}");
            Check(GetHGlobalFromStream(mem, out var hg), "Mémoire");
            var b = GlobalLock(hg);
            try { return FromBmp(b, (long)GlobalSize(hg)); }
            finally { GlobalUnlock(hg); }
        }
        finally
        {
            WindowsDeleteString(name);
            Free(ref act); Free(ref ras); Free(ref mem); Free(ref opt); Free(ref insp); Free(ref page);
        }
    }

    static System.Drawing.Bitmap FromBmp(byte* b, long size)
    {
        if (size < 54 || b[0] != 'B' || b[1] != 'M') throw new DocumentException("Rendu PDF inattendu");
        int off = *(int*)(b + 10), w = *(int*)(b + 18), h = *(int*)(b + 22), bpp = *(short*)(b + 28);
        var top = h < 0; h = Math.Abs(h);
        if (bpp is not (24 or 32)) throw new DocumentException("Rendu PDF inattendu");
        var stride = (w * bpp / 8 + 3) / 4 * 4;
        var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        var d = bmp.LockBits(new(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        for (var y = 0; y < h; y++)
        {
            var s = b + off + (long)stride * (top ? y : h - 1 - y);
            var t = (byte*)d.Scan0 + (long)d.Stride * y;
            if (bpp == 24) Buffer.MemoryCopy(s, t, w * 3, w * 3);
            else for (var x = 0; x < w; x++, s += 4, t += 3)
            {
                var a = s[3];
                if (a == 255) { t[0] = s[0]; t[1] = s[1]; t[2] = s[2]; }
                else { t[0] = (byte)Math.Min(255, s[0] + 255 - a); t[1] = (byte)Math.Min(255, s[1] + 255 - a); t[2] = (byte)Math.Min(255, s[2] + 255 - a); }
            }
        }
        bmp.UnlockBits(d);
        return bmp;
    }

    static void Free(ref nint p) { if (p != 0) Marshal.Release(p); p = 0; }
    public void Dispose() { Free(ref _doc); Free(ref _source); }
}

/// <summary>Erreur due au document lui-meme : changer d'imprimante n'y changera rien.</summary>
public sealed class DocumentException(string message) : Exception(message);
