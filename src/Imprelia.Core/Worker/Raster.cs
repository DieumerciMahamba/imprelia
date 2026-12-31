using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace Imprelia.Worker;

public sealed record RasterHeader(int Width, int Height, int DpiX, int DpiY, int BitsPerPixel, int ColorSpace, bool Duplex, bool Tumble, int TotalPages)
{
    public int BytesPerLine => (Width * BitsPerPixel + 7) / 8;
}

/// <summary>Images de pages compressees envoyees par les telephones : URF (Apple) et PWG Raster (Android, Windows).</summary>
public sealed unsafe class RasterReader : IDisposable
{
    readonly BufferedStream _s;
    readonly bool _urf;
    readonly int _total;
    RasterHeader? _current;
    int _pixel;

    public RasterReader(string path)
    {
        _s = new BufferedStream(File.OpenRead(path), 1 << 18);
        Span<byte> m = stackalloc byte[4];
        Need(m);
        if (m.SequenceEqual("UNIR"u8))
        {
            Need(m); // "AST\0"
            _urf = true;
            Need(m);
            _total = BinaryPrimitives.ReadInt32BigEndian(m);
        }
        else if (!m.SequenceEqual("RaS2"u8)) throw new DocumentException("Image de page dans un format inconnu.");
    }

    public static bool IsUrf(ReadOnlySpan<byte> head) => head.StartsWith("UNIRAST"u8);
    public static bool IsPwg(ReadOnlySpan<byte> head) => head.StartsWith("RaS2"u8);

    void Need(Span<byte> b)
    {
        if (_s.ReadAtLeast(b, b.Length, false) < b.Length) throw new DocumentException("Document reçu incomplet.");
    }

    public RasterHeader? NextHeader()
    {
        if (_current is not null) SkipPage();
        if (_urf)
        {
            Span<byte> h = stackalloc byte[32];
            var n = _s.ReadAtLeast(h, 32, false);
            if (n == 0) return null;
            if (n < 32) throw new DocumentException("Document reçu incomplet.");
            int bpp = h[0], cs = h[1], dup = h[2];
            int w = BinaryPrimitives.ReadInt32BigEndian(h[12..]), ht = BinaryPrimitives.ReadInt32BigEndian(h[16..]), dpi = BinaryPrimitives.ReadInt32BigEndian(h[20..]);
            _current = new RasterHeader(w, ht, dpi, dpi, bpp, bpp == 8 ? 18 : cs == 6 ? 6 : 19, dup is 2 or 3, dup == 2, _total);
        }
        else
        {
            Span<byte> h = stackalloc byte[1796];
            var n = _s.ReadAtLeast(h, 1796, false);
            if (n == 0) return null;
            if (n < 1796) throw new DocumentException("Document reçu incomplet.");
            static int I(ReadOnlySpan<byte> h, int o) => BinaryPrimitives.ReadInt32BigEndian(h[o..]);
            _current = new RasterHeader(I(h, 372), I(h, 376), I(h, 276), I(h, 280), I(h, 388), I(h, 400), I(h, 272) != 0, I(h, 368) != 0, I(h, 452));
        }
        var c = _current;
        if (c.Width is < 1 or > 40000 || c.Height is < 1 or > 60000 || (long)c.Width * c.Height > 600_000_000 || c.DpiX is < 50 or > 2400 || c.DpiY is < 50 or > 2400
            || c.BitsPerPixel is not (1 or 8 or 24 or 32))
            throw new DocumentException("Image de page invalide.");
        _pixel = Math.Max(1, c.BitsPerPixel / 8);
        return c;
    }

    void SkipPage() => Decode((_, _) => { });

    /// <summary>Decode la page courante, reduite d'un facteur entier si demande (analyse rapide, apercu).</summary>
    public Bitmap ReadPage(int divide = 1)
    {
        var h = _current ?? throw new InvalidOperationException();
        int w = Math.Max(1, h.Width / divide), ht = Math.Max(1, h.Height / divide);
        var bmp = new Bitmap(w, ht, PixelFormat.Format24bppRgb);
        var d = bmp.LockBits(new(0, 0, w, ht), ImageLockMode.WriteOnly, bmp.PixelFormat);
        try
        {
            Decode((y, line) =>
            {
                if (y % divide != 0 || y / divide >= ht) return;
                var t = (byte*)d.Scan0 + (long)d.Stride * (y / divide);
                fixed (byte* s0 = line)
                    for (var x = 0; x < w; x++, t += 3)
                    {
                        var sx = x * divide;
                        if (h.BitsPerPixel == 1) { var on = (s0[sx >> 3] >> (7 - (sx & 7)) & 1) != 0; t[0] = t[1] = t[2] = (byte)(on == (h.ColorSpace == 3) ? 0 : 255); }
                        else if (h.BitsPerPixel == 8) { var v = s0[sx]; t[0] = t[1] = t[2] = h.ColorSpace == 3 ? (byte)(255 - v) : v; }
                        else if (h.BitsPerPixel == 24) { var s = s0 + sx * 3; t[0] = s[2]; t[1] = s[1]; t[2] = s[0]; }
                        else { var s = s0 + sx * 4; var k = 255 - s[3]; t[2] = (byte)((255 - s[0]) * k / 255); t[1] = (byte)((255 - s[1]) * k / 255); t[0] = (byte)((255 - s[2]) * k / 255); }
                    }
            });
        }
        finally { bmp.UnlockBits(d); }
        bmp.SetResolution(h.DpiX / (float)divide, h.DpiY / (float)divide);
        return bmp;
    }

    void Decode(Action<int, byte[]> row)
    {
        var h = _current!; _current = null;
        int bpl = h.BytesPerLine, unit = h.BitsPerPixel == 1 ? 1 : _pixel;
        var line = new byte[bpl];
        Span<byte> px = stackalloc byte[4];
        for (var y = 0; y < h.Height;)
        {
            var rep = _s.ReadByte();
            if (rep < 0) throw new DocumentException("Document reçu incomplet.");
            var x = 0;
            while (x < bpl)
            {
                var c = _s.ReadByte();
                if (c < 0) throw new DocumentException("Document reçu incomplet.");
                if (c == 128) { Array.Fill(line, (byte)(h.ColorSpace is 3 or 6 ? 0 : 255), x, bpl - x); x = bpl; }
                else if (c < 128)
                {
                    var p = px[..unit]; Need(p);
                    for (var i = 0; i <= c && x + unit <= bpl; i++, x += unit) p.CopyTo(line.AsSpan(x));
                }
                else
                {
                    var n = Math.Min((257 - c) * unit, bpl - x);
                    Need(line.AsSpan(x, n)); x += n;
                }
            }
            for (var i = 0; i <= rep && y < h.Height; i++, y++) row(y, line);
        }
    }

    public void Dispose() => _s.Dispose();
}

/// <summary>Production des memes formats, pour les imprimantes reseau sans pilote.</summary>
public sealed unsafe class RasterWriter : IDisposable
{
    readonly Stream _s;
    readonly bool _urf;

    public RasterWriter(Stream s, bool urf, int totalPages)
    {
        _s = s; _urf = urf;
        if (urf)
        {
            _s.Write("UNIRAST\0"u8);
            Span<byte> n = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(n, totalPages); _s.Write(n);
        }
        else _s.Write("RaS2"u8);
    }

    public void Page(Bitmap bmp, int dpi, bool color, bool duplex, bool tumble, string pwgMedia, double wMm, double hMm, int totalPages, int quality, int crossFeed = 1, int feed = 1)
    {
        int w = bmp.Width, h = bmp.Height, unit = color ? 3 : 1, bpl = w * unit;
        if (_urf)
        {
            Span<byte> p = stackalloc byte[32]; p.Clear();
            p[0] = (byte)(unit * 8); p[1] = (byte)(color ? 1 : 0); p[2] = (byte)(duplex ? tumble ? 2 : 3 : 1); p[3] = (byte)quality;
            BinaryPrimitives.WriteInt32BigEndian(p[12..], w); BinaryPrimitives.WriteInt32BigEndian(p[16..], h); BinaryPrimitives.WriteInt32BigEndian(p[20..], dpi);
            _s.Write(p);
        }
        else
        {
            var p = new byte[1796];
            void I(int o, int v) => BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(o), v);
            void S(int o, string v) => Encoding.ASCII.GetBytes(v.Length > 63 ? v[..63] : v, p.AsSpan(o));
            S(0, "PwgRaster"); S(1732, pwgMedia);
            I(272, duplex ? 1 : 0); I(276, dpi); I(280, dpi); I(340, 1); I(368, tumble ? 1 : 0);
            I(352, (int)Math.Round(wMm / 25.4 * 72)); I(356, (int)Math.Round(hMm / 25.4 * 72));
            I(372, w); I(376, h); I(384, 8); I(388, unit * 8); I(392, bpl); I(396, 0); I(400, color ? 19 : 18); I(420, unit);
            I(452, totalPages); I(456, crossFeed); I(460, feed); I(472, w); I(476, h); I(480, 0x00FFFFFF); I(484, quality);
            _s.Write(p);
        }

        var d = bmp.LockBits(new(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte[] cur = new byte[bpl], next = new byte[bpl];
            void Load(int y, byte[] into)
            {
                var s = (byte*)d.Scan0 + (long)d.Stride * y;
                fixed (byte* t0 = into)
                {
                    var t = t0;
                    if (color) for (var x = 0; x < w; x++, s += 3, t += 3) { t[0] = s[2]; t[1] = s[1]; t[2] = s[0]; }
                    else for (var x = 0; x < w; x++, s += 3) *t++ = (byte)((s[2] * 77 + s[1] * 150 + s[0] * 29 + 128) >> 8);
                }
            }
            Load(0, cur);
            for (var y = 0; y < h;)
            {
                var rep = 0;
                while (y + rep + 1 < h && rep < 255) { Load(y + rep + 1, next); if (!next.AsSpan().SequenceEqual(cur)) break; rep++; }
                _s.WriteByte((byte)rep);
                Line(cur, unit);
                y += rep + 1;
                if (y < h) Load(y, cur);
            }
        }
        finally { bmp.UnlockBits(d); }
    }

    void Line(byte[] l, int unit)
    {
        int n = l.Length / unit, i = 0;
        bool Same(int a, int b) { for (var k = 0; k < unit; k++) if (l[a * unit + k] != l[b * unit + k]) return false; return true; }
        while (i < n)
        {
            var run = 1;
            while (i + run < n && run < 128 && Same(i, i + run)) run++;
            if (run > 1 || i == n - 1) { _s.WriteByte((byte)(run - 1)); _s.Write(l, i * unit, unit); i += run; continue; }
            var lit = 1;
            while (i + lit < n && lit < 128 && !(i + lit + 1 < n && Same(i + lit, i + lit + 1))) lit++;
            if (lit == 1) { _s.WriteByte(0); _s.Write(l, i * unit, unit); }
            else { _s.WriteByte((byte)(257 - lit)); _s.Write(l, i * unit, lit * unit); }
            i += lit;
        }
    }

    public void Dispose() => _s.Flush();
}
