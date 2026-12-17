namespace SedraPetrol.Api.Common;

/// <summary>
/// M-02: a field meant for Arabic text takes Arabic letters only, a field meant for English text takes Latin letters only.
/// Digits, spaces and punctuation are accepted in both. Same rules as the portal (Portal/src/utils/validators.ts).
/// </summary>
public static class NameLanguage
{
    private static bool IsArabic(char c) =>
        c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF';

    private static bool IsLatin(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00C0' and <= '\u024F' or >= '\u1E00' and <= '\u1EFF';

    public static bool HasArabic(string? s) => s != null && s.Any(IsArabic);

    public static string? ArabicError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Any(c => char.IsLetter(c) && !IsArabic(c)) ? $"'{value.Trim()}': this field takes Arabic text only. هذا الحقل للنص العربي فقط." : null;
    }

    public static string? EnglishError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Any(c => IsArabic(c) || (char.IsLetter(c) && !IsLatin(c))) ? $"'{value.Trim()}': this field takes English text only. هذا الحقل للنص الإنجليزي فقط." : null;
    }
}
