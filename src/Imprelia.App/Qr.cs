namespace Imprelia.App;

/// <summary>Codes QR, sans bibliotheque : mode octets, correction moyenne, versions 1 a 10 (213 caracteres).</summary>
public static class Qr
{
    static readonly int[] Total = [26, 44, 70, 100, 134, 172, 196, 242, 292, 346], Ecc = [10, 16, 26, 18, 24, 16, 18, 22, 22, 26], Blocks = [1, 1, 1, 2, 2, 4, 4, 4, 5, 5];
    static readonly int[][] Marks = [[], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];
    static readonly byte[] Exp = new byte[512], Log = new byte[256];
    static Qr() { var x = 1; for (var i = 0; i < 255; i++) { Exp[i] = Exp[i + 255] = (byte)x; Log[x] = (byte)i; x = x << 1 ^ (x >= 128 ? 0x11D : 0); } }
    static byte Mul(int a, int b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    static byte[] Check(byte[] d, int n)
    {
        var g = new byte[n]; g[n - 1] = 1; var r = 1; for (var i = 0; i < n; i++) { for (var j = 0; j < n; j++) { g[j] = Mul(g[j], r); if (j + 1 < n) g[j] ^= g[j + 1]; } r = Mul(r, 2); }
        var o = new byte[n]; foreach (var b in d) { var f = (byte)(b ^ o[0]); Array.Copy(o, 1, o, 0, n - 1); o[n - 1] = 0; for (var j = 0; j < n; j++) o[j] ^= Mul(g[j], f); } return o;
    }

    public static bool[,] Make(string text)
    {
        var data = System.Text.Encoding.UTF8.GetBytes(text); int v = 1; while (v <= 10 && data.Length + (v > 9 ? 3 : 2) > Total[v - 1] - Ecc[v - 1] * Blocks[v - 1]) v++; if (v > 10) throw new ArgumentException("Texte trop long pour un code QR.");
        var cap = Total[v - 1] - Ecc[v - 1] * Blocks[v - 1]; var bits = new List<bool>(); void Put(int x, int n) { for (var i = n - 1; i >= 0; i--) bits.Add((x >> i & 1) == 1); }
        Put(4, 4); Put(data.Length, v > 9 ? 16 : 8); foreach (var b in data) Put(b, 8); Put(0, Math.Min(4, cap * 8 - bits.Count)); while (bits.Count % 8 > 0) bits.Add(false); for (var p = 0; bits.Count < cap * 8; p++) Put(p % 2 == 0 ? 0xEC : 0x11, 8);
        var all = new byte[cap]; for (var i = 0; i < bits.Count; i++) if (bits[i]) all[i / 8] |= (byte)(128 >> i % 8);
        var nb = Blocks[v - 1]; var shortLen = cap / nb; var longs = cap % nb; var ds = new List<byte[]>(); var at = 0; for (var i = 0; i < nb; i++) { var n = shortLen + (i >= nb - longs ? 1 : 0); ds.Add(all[at..(at + n)]); at += n; } var es = ds.Select(d => Check(d, Ecc[v - 1])).ToList();
        var o = new List<byte>(); for (var i = 0; i <= shortLen; i++) foreach (var d in ds) if (i < d.Length) o.Add(d[i]); for (var i = 0; i < Ecc[v - 1]; i++) foreach (var e in es) o.Add(e[i]);

        var z = 17 + 4 * v; var m = new bool[z, z]; var fix = new bool[z, z]; void Set(int r, int c, bool b) { if (r < 0 || c < 0 || r >= z || c >= z) return; m[r, c] = b; fix[r, c] = true; }
        for (var i = 0; i < z; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        foreach (var (r, c) in new[] { (3, 3), (3, z - 4), (z - 4, 3) }) for (var y = -4; y <= 4; y++) for (var x = -4; x <= 4; x++) { var k = Math.Max(Math.Abs(x), Math.Abs(y)); Set(r + y, c + x, k is not (2 or 4)); }
        var mk = Marks[v - 1]; foreach (var r in mk) foreach (var c in mk) { if (r == 6 && c == 6 || r == 6 && c == z - 7 || r == z - 7 && c == 6) continue; for (var y = -2; y <= 2; y++) for (var x = -2; x <= 2; x++) Set(r + y, c + x, Math.Max(Math.Abs(x), Math.Abs(y)) != 1); }
        void Format(int mask) { int d = mask, r = d; for (var i = 0; i < 10; i++) r = r << 1 ^ (r >> 9) * 0x537; var f = (d << 10 | r) ^ 0x5412; bool B(int i) => (f >> i & 1) == 1; for (var i = 0; i <= 5; i++) Set(i, 8, B(i)); Set(7, 8, B(6)); Set(8, 8, B(7)); Set(8, 7, B(8)); for (var i = 9; i < 15; i++) Set(8, 14 - i, B(i)); for (var i = 0; i < 8; i++) Set(8, z - 1 - i, B(i)); for (var i = 8; i < 15; i++) Set(z - 15 + i, 8, B(i)); Set(z - 8, 8, true); }
        Format(0); if (v >= 7) { var r = v; for (var i = 0; i < 12; i++) r = r << 1 ^ (r >> 11) * 0x1F25; var b = v << 12 | r; for (var i = 0; i < 18; i++) { var on = (b >> i & 1) == 1; Set(i / 3, z - 11 + i % 3, on); Set(z - 11 + i % 3, i / 3, on); } }
        var n2 = 0; for (var right = z - 1; right >= 1; right -= 2) { if (right == 6) right = 5; for (var k = 0; k < z; k++) for (var j = 0; j < 2; j++) { var c = right - j; var r = (right + 1 & 2) == 0 ? z - 1 - k : k; if (!fix[r, c] && n2 < o.Count * 8) { m[r, c] = (o[n2 >> 3] >> 7 - (n2 & 7) & 1) == 1; n2++; } } }

        bool Mask(int k, int r, int c) => k switch { 0 => (r + c) % 2 == 0, 1 => r % 2 == 0, 2 => c % 3 == 0, 3 => (r + c) % 3 == 0, 4 => (r / 2 + c / 3) % 2 == 0, 5 => r * c % 2 + r * c % 3 == 0, 6 => (r * c % 2 + r * c % 3) % 2 == 0, _ => ((r + c) % 2 + r * c % 3) % 2 == 0 };
        void Flip(int k) { for (var r = 0; r < z; r++) for (var c = 0; c < z; c++) if (!fix[r, c] && Mask(k, r, c)) m[r, c] = !m[r, c]; }
        int Score() { var s = 0; var dark = 0; for (var a = 0; a < z; a++) for (var w = 0; w < 2; w++) { var run = 0; var prev = false; for (var b = 0; b < z; b++) { var x = w == 0 ? m[a, b] : m[b, a]; if (w == 0 && x) dark++; run = b > 0 && x == prev ? run + 1 : 1; prev = x; if (run == 5) s += 3; else if (run > 5) s++; } } for (var r = 1; r < z; r++) for (var c = 1; c < z; c++) if (m[r, c] == m[r - 1, c] && m[r, c] == m[r, c - 1] && m[r, c] == m[r - 1, c - 1]) s += 3; return s + Math.Abs(dark * 20 - z * z * 10) / (z * z) * 10; }
        int best = 0, low = int.MaxValue; for (var k = 0; k < 8; k++) { Flip(k); Format(k); var s = Score(); if (s < low) (low, best) = (s, k); Flip(k); } Flip(best); Format(best); return m;
    }

    public static System.Windows.Media.DrawingImage Image(string text)
    {
        var m = Make(text); var z = m.GetLength(0); var g = new System.Windows.Media.StreamGeometry(); using (var c = g.Open()) for (var r = 0; r < z; r++) for (var x = 0; x < z; x++) if (m[r, x]) { var n = x; while (n < z && m[r, n]) n++; c.BeginFigure(new(x + 4, r + 4), true, true); c.LineTo(new(n + 4, r + 4), false, false); c.LineTo(new(n + 4, r + 5), false, false); c.LineTo(new(x + 4, r + 5), false, false); x = n; }
        var d = new System.Windows.Media.DrawingGroup(); d.Children.Add(new System.Windows.Media.GeometryDrawing(System.Windows.Media.Brushes.White, null, new System.Windows.Media.RectangleGeometry(new(0, 0, z + 8, z + 8)))); d.Children.Add(new System.Windows.Media.GeometryDrawing(U.Hex("#0A1F42"), null, g)); var i = new System.Windows.Media.DrawingImage(d); i.Freeze(); return i;
    }
}
