using System.Globalization;
using System.Text.RegularExpressions;

namespace SedraPetrol.Api.Common;

/// <summary>
/// Floor names as used in the UAE: a floor is a short name, not only a number.
/// Examples: B2, B1, LG, G / GF, UG, M / M2, P1…P9 (podium), 1, 2 …, PH, R (roof).
/// <list type="bullet">
/// <item><see cref="Normalize"/>: the name stored in <c>unit.floor_label</c> (trimmed, upper-case; Arabic words mapped).</item>
/// <item><see cref="SortKey"/>: the order from the bottom of the building to the top (<c>unit.floor_sort</c>).</item>
/// <item><see cref="Number"/>: the numeric floor kept in <c>unit.floor_no</c> for old screens (G = 0, B2 = −2, 7 = 7, others null).</item>
/// </list>
/// The portal has the same rules in <c>src/utils/floors.ts</c> — keep both in step.
/// </summary>
public static class FloorName
{
    public const int MaxLength = 10;

    private static readonly Regex Num = new(@"^-?\d{1,3}$", RegexOptions.Compiled);
    private static readonly Regex Prefixed = new(@"^(B|M|P|PH|MZ|POD)\s*-?\s*(\d{1,2})$", RegexOptions.Compiled);

    /// <summary>Clean the name the user typed. Returns null for empty input.</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = Regex.Replace(input.Trim(), @"\s+", " ").ToUpperInvariant();
        s = s.Replace('٠', '0').Replace('١', '1').Replace('٢', '2').Replace('٣', '3').Replace('٤', '4')
             .Replace('٥', '5').Replace('٦', '6').Replace('٧', '7').Replace('٨', '8').Replace('٩', '9');
        s = s switch
        {
            "أرضي" or "ارضي" or "الأرضي" or "الارضي" or "GROUND" or "GRD" => "G",
            "ميزانين" or "الميزانين" or "MEZZANINE" or "MEZ" => "M",
            "سطح" or "السطح" or "ROOF" or "RF" => "R",
            "بنتهاوس" or "PENTHOUSE" => "PH",
            "بدروم" or "قبو" or "BASEMENT" => "B1",
            "LOWER GROUND" => "LG",
            "UPPER GROUND" => "UG",
            _ => s,
        };
        if (Num.IsMatch(s))
        {
            var n = int.Parse(s, CultureInfo.InvariantCulture);
            s = n == 0 ? "G" : n < 0 ? $"B{-n}" : n.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            var m = Prefixed.Match(s);
            if (m.Success) s = $"{m.Groups[1].Value}{int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)}";
        }
        if (s.Length > MaxLength) throw new AppException($"Floor name '{input}' is too long (max {MaxLength} characters).");
        return s;
    }

    /// <summary>Order from the lowest floor to the highest. Numbered floor n = n × 100.</summary>
    public static int? SortKey(string? label)
    {
        var s = Normalize(label);
        if (s == null) return null;
        if (Num.IsMatch(s)) return int.Parse(s, CultureInfo.InvariantCulture) * 100;
        switch (s)
        {
            case "G": case "GF": case "GR": return 0;
            case "LG": case "LGF": return -50;
            case "UG": case "UGF": return 10;
            case "B": return -100;
            case "M": case "MZ": case "MEZ": return 20;
            case "P": case "POD": return 40;
            case "PH": return 900_000;
            case "R": case "RF": case "TR": return 1_000_000;
        }
        var m = Prefixed.Match(s);
        if (m.Success)
        {
            var n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return m.Groups[1].Value switch
            {
                "B" => -100 * n,
                "M" or "MZ" => 20 + n,          // M1, M2 … after the ground floor
                "P" or "POD" => 40 + n,         // podium floors P1…P59, below floor 1
                "PH" => 900_000 + n,
                _ => 800_000,
            };
        }
        // a number with a letter (e.g. "1M", "12A"): just above that numbered floor
        var lead = Regex.Match(s, @"^(\d{1,3})");
        if (lead.Success) return int.Parse(lead.Value, CultureInfo.InvariantCulture) * 100 + 50;
        return 800_000;                         // any other name: above the numbered floors, below PH / roof
    }

    /// <summary>The numeric floor for <c>floor_no</c>: numbers, G = 0, B n = −n; other names null.</summary>
    public static int? Number(string? label)
    {
        var s = Normalize(label);
        if (s == null) return null;
        if (Num.IsMatch(s)) return int.Parse(s, CultureInfo.InvariantCulture);
        if (s is "G" or "GF" or "GR") return 0;
        var m = Regex.Match(s, @"^B(\d{1,2})$");
        return m.Success ? -int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>The name for a unit, falling back to the old numeric floor.</summary>
    public static string? Of(string? label, int? number) =>
        label ?? (number == null ? null : number == 0 ? "G" : number < 0 ? $"B{-number}" : number.Value.ToString(CultureInfo.InvariantCulture));
}
