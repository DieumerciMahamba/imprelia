using System.Globalization;

namespace Imprelia.Printing;

public sealed record MediaSize(string Pwg, string Label, double WidthMm, double HeightMm, int WindowsPaper);

/// <summary>Formats de papier : nom reseau (PWG 5101.1), nom affiche, dimensions, code Windows.</summary>
public static class Media
{
    public static readonly MediaSize[] All =
    [
        new("iso_a4_210x297mm", "A4", 210, 297, 9),
        new("iso_a3_297x420mm", "A3", 297, 420, 8),
        new("iso_a5_148x210mm", "A5", 148, 210, 11),
        new("iso_a6_105x148mm", "A6", 105, 148, 70),
        new("iso_b5_176x250mm", "B5 ISO", 176, 250, 34),
        new("jis_b5_182x257mm", "B5 JIS", 182, 257, 13),
        new("jis_b4_257x364mm", "B4 JIS", 257, 364, 12),
        new("na_letter_8.5x11in", "Lettre", 215.9, 279.4, 1),
        new("na_legal_8.5x14in", "Légal", 215.9, 355.6, 5),
        new("na_ledger_11x17in", "Tabloïd", 279.4, 431.8, 3),
        new("na_executive_7.25x10.5in", "Exécutif", 184.15, 266.7, 7),
        new("na_index-4x6_4x6in", "Photo 10 x 15", 101.6, 152.4, 0),
        new("na_5x7_5x7in", "Photo 13 x 18", 127, 177.8, 0),
        new("oe_photo-l_3.5x5in", "Photo 9 x 13", 88.9, 127, 0),
        new("na_number-10_4.125x9.5in", "Enveloppe n° 10", 104.775, 241.3, 20),
        new("iso_dl_110x220mm", "Enveloppe DL", 110, 220, 27),
        new("iso_c5_162x229mm", "Enveloppe C5", 162, 229, 28),
        new("iso_c6_114x162mm", "Enveloppe C6", 114, 162, 31),
    ];

    static readonly Dictionary<string, MediaSize> ByName = All.ToDictionary(m => m.Pwg);
    public static MediaSize? Find(string name) => ByName.GetValueOrDefault(name) ?? ParseCustom(name);
    public static string Label(string name) => Find(name)?.Label ?? name;

    /// <summary>Papier connu dont les dimensions correspondent (portrait ou paysage), a 3 mm pres.</summary>
    public static MediaSize? Match(double w, double h, double tolerance = 3)
    {
        if (w > h) (w, h) = (h, w);
        return All.Where(m => Math.Abs(m.WidthMm - w) <= tolerance && Math.Abs(m.HeightMm - h) <= tolerance)
                  .OrderBy(m => Math.Abs(m.WidthMm - w) + Math.Abs(m.HeightMm - h)).FirstOrDefault();
    }

    /// <summary>"custom_80x200mm_80x200mm" ou "x_y_3x5in" -> dimensions en fin de nom.</summary>
    static MediaSize? ParseCustom(string name)
    {
        var dim = name[(name.LastIndexOf('_') + 1)..];
        double k;
        if (dim.EndsWith("mm")) { k = 1; dim = dim[..^2]; } else if (dim.EndsWith("in")) { k = 25.4; dim = dim[..^2]; } else return null;
        var p = dim.Split('x');
        return p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
            && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && w is > 10 and < 2000 && h is > 10 and < 5000
            ? new MediaSize(name, $"{w * k:0} x {h * k:0} mm", w * k, h * k, 0) : null;
    }
}

/// <summary>"1-3,5,8-" -> pages retenues.</summary>
public static class PageRanges
{
    public static bool IsValid(string s) => string.IsNullOrWhiteSpace(s) || TryParse(s, out _);

    static bool TryParse(string s, out List<(int a, int b)> list)
    {
        list = [];
        foreach (var part in s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var i = part.IndexOf('-');
            int a, b;
            if (i < 0) { if (!int.TryParse(part, out a)) return false; b = a; }
            else
            {
                if (i == 0) a = 1; else if (!int.TryParse(part[..i], out a)) return false;
                if (i == part.Length - 1) b = int.MaxValue; else if (!int.TryParse(part[(i + 1)..], out b)) return false;
            }
            if (a < 1 || b < a) return false;
            list.Add((a, b));
        }
        return list.Count > 0;
    }

    public static Func<int, bool> Filter(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || !TryParse(s, out var l)) return _ => true;
        return p => l.Any(r => p >= r.a && p <= r.b);
    }

    public static int Count(string s, int total) => Enumerable.Range(1, Math.Max(0, total)).Count(Filter(s));
}
