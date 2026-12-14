using System.Numerics;
using System.Text.RegularExpressions;

namespace SedraPetrol.Api.Common;

/// <summary>
/// Format checks for phone numbers, Emirates ID and IBAN (UAT-01-02/03/04).
/// Same rules as the portal (Portal/src/utils/validators.ts). Empty values pass.
/// </summary>
public static class ContactValidation
{
    private static readonly Regex PhoneChars = new(@"^\+?[\d\s\-().]+$", RegexOptions.Compiled);
    private static readonly Regex UaeRest = new(@"^[1-9]\d{7,8}$", RegexOptions.Compiled);
    private static readonly Regex UaeLocal = new(@"^0[1-9]\d{7,8}$", RegexOptions.Compiled);
    // UAT R2-01: UAE mobiles (5X) are 9 digits after 971, 10 digits locally (05X XXX XXXX)
    private static readonly Regex UaeMobileRest = new(@"^5\d{8}$", RegexOptions.Compiled);
    private static readonly Regex UaeMobileLocal = new(@"^05\d{8}$", RegexOptions.Compiled);
    private static readonly Regex EidChars = new(@"^[\d\s-]+$", RegexOptions.Compiled);
    private static readonly Regex IbanShape = new(@"^[A-Z]{2}\d{2}[A-Z0-9]{10,30}$", RegexOptions.Compiled);
    private static readonly Regex AeIban = new(@"^AE\d{21}$", RegexOptions.Compiled);

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    public static string? PhoneError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var raw = value.Trim();
        if (!PhoneChars.IsMatch(raw)) return $"Phone '{raw}' may contain digits only.";
        var plus = raw.StartsWith('+');
        var d = Digits(raw);
        var uae = plus ? d.StartsWith("971") : d.StartsWith("00971") || d.StartsWith("971");
        if (uae)
        {
            var rest = d.StartsWith("00971") ? d[5..] : d[3..];
            if (rest.StartsWith('5'))
                return UaeMobileRest.IsMatch(rest) ? null : $"Phone '{raw}' is not a valid UAE mobile number (9 digits after +971, e.g. +971 50 123 4567).";
            return UaeRest.IsMatch(rest) ? null : $"Phone '{raw}' is not a valid UAE number (e.g. +971 50 123 4567).";
        }
        if (plus || d.StartsWith("00"))
        {
            var n = d.StartsWith("00") ? d[2..] : d;
            return n.Length is >= 8 and <= 15 ? null : $"Phone '{raw}' is not a valid international number.";
        }
        if (d.StartsWith("05"))
            return UaeMobileLocal.IsMatch(d) ? null : $"Phone '{raw}' is not a valid UAE mobile number (10 digits, e.g. 050 123 4567).";
        return UaeLocal.IsMatch(d) ? null : $"Phone '{raw}' is not valid (e.g. 050 123 4567 or +971 50 123 4567).";
    }

    public static string? EmiratesIdError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var raw = value.Trim();
        if (!EidChars.IsMatch(raw)) return $"Emirates ID '{raw}' may contain digits only.";
        var d = Digits(raw);
        if (d.Length != 15) return $"Emirates ID '{raw}' must have 15 digits.";
        if (!d.StartsWith("784")) return $"Emirates ID '{raw}' must start with 784.";
        return null;
    }

    public static string? IbanError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (!IbanShape.IsMatch(s)) return $"IBAN '{value.Trim()}' is not valid (e.g. AE07 0331 2345 6789 0123 456).";
        if (s.StartsWith("AE") && !AeIban.IsMatch(s)) return $"IBAN '{value.Trim()}': a UAE IBAN is AE followed by 21 digits.";
        var moved = s[4..] + s[..4];
        var num = string.Concat(moved.Select(c => char.IsLetter(c) ? (c - 55).ToString() : c.ToString()));
        return BigInteger.Parse(num) % 97 == 1 ? null : $"IBAN '{value.Trim()}' has an invalid check digit.";
    }
}
