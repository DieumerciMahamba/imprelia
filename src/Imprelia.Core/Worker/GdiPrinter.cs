using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Imprelia.Printing;

namespace Imprelia.Worker;

/// <summary>Impression par le pilote Windows (USB, imprimantes de tickets, tout ce qui est installe dans Windows).</summary>
static unsafe class GdiPrinter
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateDCW(string driver, string device, string? port, byte* dm);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(nint dc, int i);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int StartDocW(nint dc, DocInfo* di);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int EndDoc(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int AbortDoc(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int StartPage(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int EndPage(nint dc);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(nint dc, int x, int y, nint p);
    [DllImport("gdi32.dll", SetLastError = true)] static extern int StretchDIBits(nint dc, int xd, int yd, int wd, int hd, int xs, int ys, int ws, int hs, void* bits, BitmapInfoHeader* bi, uint usage, uint rop);

    [StructLayout(LayoutKind.Sequential)] struct DocInfo { public int Size; public nint Name, Output, Datatype; public int Type; }
    [StructLayout(LayoutKind.Sequential)] struct BitmapInfoHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }

    public static void Print(WorkerTask t)
    {
        var info = Winspool.Printers().FirstOrDefault(p => p.Name == t.Target) ?? throw new PrinterException("L'imprimante n'existe plus dans Windows.");
        using var dm = DevMode.Default(t.Target) ?? throw new PrinterException("Le pilote de l'imprimante ne répond pas.");
        var roll = t.Caps.RollWidthMm > 0;
        var duplex = !roll && t.Sides is Sides.LongEdge or Sides.ShortEdge;
        var media = Media.Find(t.MediaName) ?? Media.All[0];
        dm.Portrait();
        if (!roll)
        {
            var best = Winspool.Papers(t.Target, info.Port)
                .Where(p => Math.Abs(p.w - media.WidthMm) < 3 && Math.Abs(p.h - media.HeightMm) < 3)
                .OrderBy(p => p.id == media.WindowsPaper ? 0 : 1).ThenBy(p => Math.Abs(p.w - media.WidthMm) + Math.Abs(p.h - media.HeightMm)).FirstOrDefault();
            if (best.w > 0) dm.Paper(best.id); else if (media.WindowsPaper > 0) dm.Paper((short)media.WindowsPaper);
            dm.Duplex(duplex ? t.Sides : Sides.OneSided);
            if (t.Caps.Color) dm.Color(t.Color);
            if (t.Options.Tray.Length > 0 && t.Caps.Trays.Any(x => x.Id == t.Options.Tray) && short.TryParse(t.Options.Tray, out var bin)) dm.Tray(bin);
            if (t.Options.MediaType.Length > 0 && Winspool.DriverMediaType(t.Target, info.Port, t.Options.MediaType) is { } mt) dm.MediaType(mt);
            if (t.Options.Quality != Quality.Normal) dm.QualityLevel((short)(t.Options.Quality == Quality.Draft ? -1 : -4));
        }
        var repeat = 1;
        if (t.Options.Copies > 1)
        {
            if (!roll && t.StartPage == 1 && t.Caps.MaxCopies >= t.Options.Copies && t.Options.Collate) { dm.Copies(t.Options.Copies); dm.Collate(); }
            else repeat = t.Options.Copies;
        }
        dm.Validate();

        var dc = CreateDCW("WINSPOOL", t.Target, null, dm.P);
        if (dc == 0) throw new PrinterException("Connexion au pilote impossible.");
        try
        {
            int dpiX = GetDeviceCaps(dc, 88), dpiY = GetDeviceCaps(dc, 90), hr = GetDeviceCaps(dc, 8), vr = GetDeviceCaps(dc, 10),
                pw = GetDeviceCaps(dc, 110), ph = GetDeviceCaps(dc, 111), ox = GetDeviceCaps(dc, 112), oy = GetDeviceCaps(dc, 113);
            if (dpiX <= 0 || dpiY <= 0 || hr <= 0 || vr <= 0) throw new PrinterException("Le pilote donne une réponse incohérente.");
            var want = t.Options.Quality switch { Quality.Draft => 200, Quality.High => 600, _ => 300 };
            var dpi = roll ? dpiX : dpiX < want ? dpiX : dpiX is 360 or 720 && want <= 360 ? 360 : want;
            SetStretchBltMode(dc, 4); SetBrushOrgEx(dc, 0, 0, 0);

            nint name = Marshal.StringToHGlobalUni(t.Title);
            nint output = t.OutputFile.Length > 0 ? Marshal.StringToHGlobalUni(t.OutputFile) : 0;
            var di = new DocInfo { Size = sizeof(DocInfo), Name = name, Output = output };
            var id = StartDocW(dc, &di);
            var err = Marshal.GetLastWin32Error();
            Marshal.FreeHGlobal(name); Marshal.FreeHGlobal(output);
            if (id <= 0) throw new PrinterException($"Windows refuse le document : {new Win32Exception(err).Message}");
            WorkerProgram.Emit(new WorkerEvent { T = "started", JobId = id });
            var ok = false;
            try
            {
                var n = 0;
                if (roll) n = Roll(t, dc, dpi, hr, vr, repeat);
                else
                {
                    double mx = Math.Max(ox, pw - hr - ox) * 25.4 / dpiX, my = Math.Max(oy, ph - vr - oy) * 25.4 / dpiY;
                    foreach (var sheet in WorkerProgram.Sheets(t, pw * 25.4 / dpiX, ph * 25.4 / dpiY, Math.Max(0, Math.Max(mx, my)), dpi, repeat, duplex))
                        using (sheet) { Page(dc, sheet, 0, sheet.Height, -ox, -oy, pw, ph); WorkerProgram.Emit(new WorkerEvent { T = "page", N = ++n }); }
                }
                if (EndDoc(dc) <= 0) throw new PrinterException($"Windows n'a pas accepté la fin du document : {new Win32Exception().Message}");
                ok = true;
                WorkerProgram.Emit(new WorkerEvent { T = "sent", N = n, JobId = id });
            }
            finally { if (!ok) AbortDoc(dc); }
        }
        finally { DeleteDC(dc); }
    }

    static void Page(nint dc, Bitmap b, int srcY, int srcH, int x, int y, int w, int h)
    {
        if (StartPage(dc) <= 0) throw new PrinterException($"L'imprimante refuse la page : {new Win32Exception().Message}");
        var d = b.LockBits(new(0, srcY, b.Width, srcH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var bi = new BitmapInfoHeader { Size = sizeof(BitmapInfoHeader), Width = b.Width, Height = -srcH, Planes = 1, Bits = 24 };
            // LockBits partage le pas de la ligne de l'image entiere : aligne sur 4 octets, comme l'attend GDI.
            if (StretchDIBits(dc, x, y, w, h, 0, 0, b.Width, srcH, (void*)d.Scan0, &bi, 0, 0x00CC0020) == 0) throw new PrinterException("Le pilote n'a pas accepté l'image de la page.");
        }
        finally { b.UnlockBits(d); }
        if (EndPage(dc) <= 0) throw new PrinterException($"L'imprimante a interrompu la page : {new Win32Exception().Message}");
    }

    /// <summary>Rouleau : le document est mis a la largeur du papier et decoupe en bandes, sans blanc inutile en bas.</summary>
    static int Roll(WorkerTask t, nint dc, int dpi, int width, int maxHeight, int repeat)
    {
        var n = 0; var keep = PageRanges.Filter(t.Options.PageRanges);
        for (var c = 0; c < repeat; c++)
        {
            using var doc = t.Format == TestPage.Format ? new TestPage(t.Document) : DocumentFormats.Open(t.Document, t.Format);
            var i = 0;
            foreach (var p in doc.Pages())
            {
                if (!keep(++i)) continue;
                using var b = p.Render(width, Math.Max(1, (int)(width * p.HeightMm / p.WidthMm)));
                Images.ToGray(b);
                var bottom = LastInk(b);
                for (var y = 0; y < bottom; y += maxHeight) { var h = Math.Min(maxHeight, bottom - y); Page(dc, b, y, h, 0, 0, width, h); }
                WorkerProgram.Emit(new WorkerEvent { T = "page", N = ++n });
            }
        }
        return n;
    }

    static int LastInk(Bitmap b)
    {
        var d = b.LockBits(new(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (var y = b.Height - 1; y > 0; y--)
            {
                var p = (byte*)d.Scan0 + (long)d.Stride * y;
                for (var x = 0; x < b.Width; x++) if (p[x * 3] < 200) return Math.Min(b.Height, y + 24);
            }
            return Math.Min(b.Height, 24);
        }
        finally { b.UnlockBits(d); }
    }
}
