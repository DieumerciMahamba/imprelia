using System.Buffers.Binary;
using System.Text;

namespace Imprelia.Ipp;

public static class Tag
{
    public const byte Operation = 1, Job = 2, End = 3, Printer = 4, Unsupported = 5,
        UnsupportedValue = 0x10, Unknown = 0x12, NoValue = 0x13, Integer = 0x21, Boolean = 0x22, Enum = 0x23, OctetString = 0x30, DateTime = 0x31,
        Resolution = 0x32, Range = 0x33, BeginCollection = 0x34, TextLang = 0x35, NameLang = 0x36, EndCollection = 0x37, Text = 0x41, Name = 0x42, Keyword = 0x44,
        Uri = 0x45, UriScheme = 0x46, Charset = 0x47, Language = 0x48, Mime = 0x49, MemberName = 0x4A;
}

public static class Op
{
    public const int PrintJob = 2, ValidateJob = 4, CreateJob = 5, SendDocument = 6, CancelJob = 8, GetJobAttributes = 9, GetJobs = 10, GetPrinterAttributes = 11,
        CancelMyJobs = 0x39, CloseJob = 0x3B, IdentifyPrinter = 0x3C;
}

public static class St
{
    public const int Ok = 0, OkIgnored = 1, BadRequest = 0x400, Forbidden = 0x401, NotAuthorized = 0x403, NotPossible = 0x404, NotFound = 0x406, TooLarge = 0x408,
        FormatNotSupported = 0x40A, AttributesNotSupported = 0x40B, CharsetNotSupported = 0x40D, CompressionError = 0x410, DocFormatError = 0x411, Internal = 0x500, OpNotSupported = 0x501,
        ServiceUnavailable = 0x502, VersionNotSupported = 0x503, NotAccepting = 0x506, Busy = 0x507;
}

public readonly record struct IppRes(int X, int Y) { public override string ToString() => $"{X}x{Y}dpi"; }
public readonly record struct IppRange(int Low, int High);
public sealed class IppCol : List<IppAttr>
{
    public IppCol Add(string name, byte tag, params object[] v) { Add(new IppAttr(name, tag, v)); return this; }
    public IppAttr? this[string name] => Find(a => a.Name == name);
}

public sealed record IppAttr(string Name, byte ValueTag, IReadOnlyList<object> Values)
{
    public string Str => Values.Count > 0 ? Values[0].ToString() ?? "" : "";
    public int? Int => Values.Count > 0 && Values[0] is int i ? i : null;
    public IEnumerable<string> Strings => Values.Select(v => v.ToString() ?? "");
}

public sealed class IppGroup(byte tag) : List<IppAttr>
{
    public byte GroupTag { get; } = tag;
    public IppAttr? this[string name] => Find(a => a.Name == name);
    public IppGroup Add(string name, byte tag, params object[] values) { Add(new IppAttr(name, tag, values)); return this; }
    public IppGroup Strings(string name, byte tag, IEnumerable<string> values) { Add(new IppAttr(name, tag, values.Cast<object>().ToArray())); return this; }
    public IppGroup Ints(string name, byte tag, IEnumerable<int> values) { Add(new IppAttr(name, tag, values.Cast<object>().ToArray())); return this; }
}

public sealed class IppFormatException(string m) : Exception(m);

public sealed class IppMessage
{
    public byte Major = 2, Minor;
    public int Code;
    public int RequestId = 1;
    public List<IppGroup> Groups = [];

    public IppGroup Group(byte tag)
    {
        var g = Groups.Find(x => x.GroupTag == tag);
        if (g is null) Groups.Add(g = new IppGroup(tag));
        return g;
    }
    public IppGroup? Find(byte tag) => Groups.Find(x => x.GroupTag == tag);
    public IppAttr? Attr(string name) => Groups.Select(g => g[name]).FirstOrDefault(a => a is not null);

    // ---------- ecriture
    public byte[] Encode()
    {
        var m = new MemoryStream(1024);
        m.WriteByte(Major); m.WriteByte(Minor); U16(m, Code); I32(m, RequestId);
        foreach (var g in Groups)
        {
            m.WriteByte(g.GroupTag);
            foreach (var a in g) Attr(m, a.Name, a);
        }
        m.WriteByte(Tag.End);
        return m.ToArray();
    }

    static void U16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    static void I32(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); s.Write(b); }
    static void Str(Stream s, string v) { var b = Encoding.UTF8.GetBytes(v); U16(s, b.Length); s.Write(b); }

    static void Attr(Stream s, string name, IppAttr a)
    {
        if (a.Values.Count == 0) return;
        for (var i = 0; i < a.Values.Count; i++) { Value(s, i == 0 ? name : "", a.ValueTag, a.Values[i]); }
    }

    static void Value(Stream s, string name, byte tag, object v)
    {
        s.WriteByte(tag); Str(s, name);
        if (tag is Tag.NoValue or Tag.Unknown or Tag.UnsupportedValue) { U16(s, 0); return; }
        switch (v)
        {
            case bool b: U16(s, 1); s.WriteByte(b ? (byte)1 : (byte)0); break;
            case int i: U16(s, 4); I32(s, i); break;
            case IppRes r: U16(s, 9); I32(s, r.X); I32(s, r.Y); s.WriteByte(3); break;
            case IppRange r: U16(s, 8); I32(s, r.Low); I32(s, r.High); break;
            case DateTime t:
                t = t.ToUniversalTime(); U16(s, 11); U16(s, t.Year);
                s.Write([(byte)t.Month, (byte)t.Day, (byte)t.Hour, (byte)t.Minute, (byte)t.Second, 0, (byte)'+', 0, 0]); break;
            case byte[] o: U16(s, o.Length); s.Write(o); break;
            case IppCol c:
                U16(s, 0);
                foreach (var m in c)
                {
                    s.WriteByte(Tag.MemberName); U16(s, 0); Str(s, m.Name);
                    foreach (var x in m.Values) Value(s, "", m.ValueTag, x);
                }
                s.WriteByte(Tag.EndCollection); U16(s, 0); U16(s, 0);
                break;
            default:
                var str = v.ToString() ?? "";
                var by = Encoding.UTF8.GetBytes(str);
                var max = tag is Tag.Name ? 255 : tag is Tag.Uri or Tag.Text ? 1023 : 255;
                if (by.Length > max) by = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(by, 0, max).TrimEnd('\uFFFD'));
                U16(s, by.Length); s.Write(by); break;
        }
    }

    // ---------- lecture
    public static IppMessage Decode(byte[] data) { using var m = new MemoryStream(data); return ReadAsync(m, default).GetAwaiter().GetResult(); }

    /// <summary>Lit les attributs ; le flux reste place au debut du document.</summary>
    public static async Task<IppMessage> ReadAsync(Stream s, CancellationToken ct)
    {
        var r = new Reader(s, ct);
        var h = await r.Take(8);
        var m = new IppMessage { Major = h[0], Minor = h[1], Code = h[2] << 8 | h[3], RequestId = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(4)) };
        IppGroup? g = null;
        string name = ""; byte tag = 0; List<object> vals = [];
        void Flush() { if (vals.Count > 0) g?.Add(new IppAttr(name, tag, vals)); vals = []; }
        while (true)
        {
            var t = (await r.Take(1))[0];
            if (t < 0x10)
            {
                Flush();
                if (t == Tag.End) return m;
                m.Groups.Add(g = new IppGroup(t));
                if (m.Groups.Count > 500) throw new IppFormatException("Trop de groupes");
                continue;
            }
            var n = await r.Text();
            var raw = await r.Bytes();
            if (n.Length > 0) { Flush(); name = n; tag = t; }
            if (g is null) throw new IppFormatException("Attribut sans groupe");
            vals.Add(t == Tag.BeginCollection ? await Collection(r, 0) : Parse(t, raw));
        }
    }

    static async Task<IppCol> Collection(Reader r, int depth)
    {
        if (depth > 8) throw new IppFormatException("Collection trop profonde");
        var c = new IppCol(); string name = ""; byte tag = 0; List<object> vals = [];
        void Flush() { if (name.Length > 0 && vals.Count > 0) c.Add(new IppAttr(name, tag, vals)); vals = []; }
        while (true)
        {
            var t = (await r.Take(1))[0]; await r.Text(); var raw = await r.Bytes();
            if (t == Tag.EndCollection) { Flush(); return c; }
            if (t == Tag.MemberName) { Flush(); name = Encoding.UTF8.GetString(raw); continue; }
            tag = t; vals.Add(t == Tag.BeginCollection ? await Collection(r, depth + 1) : Parse(t, raw));
        }
    }

    static object Parse(byte t, byte[] b)
    {
        switch (t)
        {
            case Tag.Integer or Tag.Enum when b.Length == 4: return BinaryPrimitives.ReadInt32BigEndian(b);
            case Tag.Boolean when b.Length == 1: return b[0] != 0;
            case Tag.Range when b.Length == 8: return new IppRange(BinaryPrimitives.ReadInt32BigEndian(b), BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(4)));
            case Tag.Resolution when b.Length == 9:
                int x = BinaryPrimitives.ReadInt32BigEndian(b), y = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(4));
                return b[8] == 4 ? new IppRes((int)Math.Round(x * 2.54), (int)Math.Round(y * 2.54)) : new IppRes(x, y);
            case Tag.TextLang or Tag.NameLang when b.Length >= 4:
                var l = b[0] << 8 | b[1];
                if (4 + l > b.Length) return "";
                return Encoding.UTF8.GetString(b.AsSpan(4 + l));
            case Tag.DateTime or Tag.OctetString: return b;
            default: return t < 0x20 ? "" : Encoding.UTF8.GetString(b);
        }
    }

    /// <summary>Lit exactement ce qu'il faut (jamais au-dela, le document suit) avec une limite globale.</summary>
    sealed class Reader(Stream s, CancellationToken ct)
    {
        int _left = 1 << 20;
        public async Task<byte[]> Take(int n)
        {
            if ((_left -= n) < 0) throw new IppFormatException("Requête trop longue");
            if (n == 0) return [];
            var b = new byte[n];
            if (await s.ReadAtLeastAsync(b, n, false, ct) < n) throw new IppFormatException("Requête incomplète");
            return b;
        }
        public async Task<byte[]> Bytes() { var l = await Take(2); return await Take(l[0] << 8 | l[1]); }
        public async Task<string> Text() => Encoding.UTF8.GetString(await Bytes());
    }
}
