using System.Numerics;

namespace HamiChap_MES_ERP.Models.Sales;

/// <summary>Offline screen approximations. Source and license in Data/Colors/Pantone.NOTICE.txt.</summary>
public static class PantoneCatalog
{
    public sealed record Swatch(string Code, string Hex);
    private sealed record Entry(Swatch Swatch, Vector3 Lab);
    private static readonly Dictionary<string, Entry> Entries = Load();

    private static Dictionary<string, Entry> Load()
    {
        using var reader = new StreamReader(typeof(PantoneCatalog).Assembly.GetManifestResourceStream("Pantone.csv")!);
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split(',');
            entries.Add(fields[0], new(new("PANTONE " + fields[0], fields[1]), ToOklab(fields[1])));
        }
        return entries;
    }

    public static Swatch? Find(string reference, bool uncoated = false)
    {
        // A Persian keyboard can produce Persian or Arabic-Indic digits.
        var key = string.Concat(reference.Trim().Select(c =>
            char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));
        if (key.StartsWith("PANTONE", StringComparison.OrdinalIgnoreCase)) key = key[7..].Trim();
        if (key.Length == 0) return null;
        if (key.Length > 1 && char.IsDigit(key[^2]) && key[^1] is 'C' or 'c' or 'U' or 'u')
            key = key.Insert(key.Length - 1, " ");
        return (Entries.GetValueOrDefault(key) ?? Entries.GetValueOrDefault(key + (uncoated ? " U" : " C")))?.Swatch;
    }

    public static Swatch Closest(string hex, bool uncoated = false)
    {
        if (!RollPantoneColor.IsValidHex(hex)) throw new ArgumentException("Expected #RRGGBB.", nameof(hex));
        var target = ToOklab(hex);
        var stock = uncoated ? 'U' : 'C';
        return Entries.Values.Where(e => e.Swatch.Code[^1] == stock)
            .MinBy(e => Vector3.DistanceSquared(target, e.Lab))!.Swatch;
    }

    // Linearize sRGB, then apply the Oklab transform (https://bottosson.github.io/posts/oklab/).
    private static Vector3 ToOklab(string hex)
    {
        double Linear(int start)
        {
            double channel = Convert.ToByte(hex.Substring(start, 2), 16) / 255.0;
            return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
        }
        double r = Linear(1), g = Linear(3), b = Linear(5);
        var l = Math.Cbrt(.4122214708 * r + .5363325363 * g + .0514459929 * b);
        var m = Math.Cbrt(.2119034982 * r + .6806995451 * g + .1073969566 * b);
        var s = Math.Cbrt(.0883024619 * r + .2817188376 * g + .6299787005 * b);
        return new((float)(.2104542553 * l + .7936177850 * m - .0040720468 * s),
                   (float)(1.9779984951 * l - 2.4285922050 * m + .4505937099 * s),
                   (float)(.0259040371 * l + .7827717662 * m - .8086757660 * s));
    }
}
