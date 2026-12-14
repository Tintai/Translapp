using System.Text;

namespace Translapp.Core.Books;

/// <summary>
/// Repairs text produced by PDF→EPUB converters (pdftohtml, toepub.com, calibre conversions
/// of scanned books).
///
/// Those converters lose the original fonts and encode Polish (and other) letters in the
/// Unicode Private Use Area instead of the proper characters. The file then looks like
/// valid UTF-8, but the reader shows boxes because no font has glyphs for U+F76E and
/// friends. A real example from a converted EPUB:
///
///     \uF76A\uF761\uF76E \uF76B\uF76F\uF777\uF761\uF68E\uF773\uF76B\uF769
///
/// which is really "JAN KOWAŃSKI". Sending the private-use characters to a model
/// would either get them silently mangled or translated as garbage, so they are decoded
/// before anything else touches the text.
///
/// Two rules, both derived from the same PDP-11 style layout the converter used:
///   • U+F740..U+F77F  =  ASCII 0x20..0x5F  (space, punctuation, digits, uppercase A-Z)
///   • U+F643..U+F67F  =  ASCII 0x30..0x6C  (digits 0-9, then lowercase a-z)
///
/// Anything outside those ranges that still falls in the private area cannot be decoded
/// from the file alone, so it is counted and reported instead of guessed.
/// </summary>
public static class ScriptRepair
{
    private const int PuaStart = 0xF600;
    private const int PuaEnd = 0xF8FF;

    private const int UpperBase = 0xF720;   // 0xF740 -> ' '
    private const int DigitBase = 0xF613;   // 0xF643 -> '0'

    /// <summary>
    /// Characters seen in the wild that do not follow the generic offsets.
    /// Both occur inside all-uppercase headings, so both map to uppercase letters:
    /// U+F68E appears exactly once in the whole book, inside "ANDRZEJ ZIEMIA?SKI".
    /// </summary>
    private static readonly Dictionary<char, char> Specials = new()
    {
        ['\uF68E'] = 'Ń',   // "KOWAŃSKI" - title page, bold uppercase
        ['\uF6F9'] = 'Ł',   // "ROZDZIAŁ"  - chapter headings, uppercase
    };

    /// <summary>
    /// Suffix appended to the book title so the translated copy is recognisable next to the
    /// original in an e-reader library. In the target language, not in Polish: a German
    /// translation labelled "(tłumaczenie)" looks like a bug.
    /// </summary>
    public static string TranslationSuffix(string targetCode) => targetCode.ToLowerInvariant() switch
    {
        "pl" => "tłumaczenie",
        "de" => "Übersetzung",
        "fr" => "traduction",
        "es" => "traducción",
        "it" => "traduzione",
        "pt" or "pt-br" => "tradução",
        "nl" => "vertaling",
        "sv" => "översättning",
        "no" => "oversettelse",
        "da" => "oversættelse",
        "fi" => "käännös",
        "is" => "þýðing",
        "cs" => "překlad",
        "sk" => "preklad",
        "hu" => "fordítás",
        "ro" => "traducere",
        "bg" => "превод",
        "hr" => "prijevod",
        "sr" => "превод",
        "sl" => "prevod",
        "lt" => "vertimas",
        "lv" => "tulkojums",
        "et" => "tõlge",
        "ru" => "перевод",
        "uk" => "переклад",
        "be" => "пераклад",
        "el" => "μετάφραση",
        "tr" => "çeviri",
        "he" => "תרגום",
        "ar" => "ترجمة",
        "fa" => "ترجمه",
        "hi" => "अनुवाद",
        "th" => "คำแปล",
        "vi" => "bản dịch",
        "id" => "terjemahan",
        "ms" => "terjemahan",
        "ko" => "번역",
        "ja" => "翻訳",
        "zh" or "zh-tw" => "译本",
        "la" => "translatio",
        "eo" => "traduko",
        "en" => "translated",
        _ => "translated"
    };

    public static bool ContainsPrivateUse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
            if (ch >= PuaStart && ch <= PuaEnd) return true;
        return false;
    }

    /// <summary>Counts private-use characters without changing anything (for reporting).</summary>
    public static int CountPrivateUse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var n = 0;
        foreach (var ch in text)
            if (ch >= PuaStart && ch <= PuaEnd) n++;
        return n;
    }

    /// <summary>
    /// Decodes private-use characters into readable text. Characters that cannot be mapped
    /// are left untouched — losing them silently would be worse than showing that the file
    /// has a problem.
    /// </summary>
    public static string Fix(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (!ContainsPrivateUse(text)) return text;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var code = (int)ch;

            if (code < PuaStart || code > PuaEnd)
            {
                sb.Append(ch);
                continue;
            }

            if (Specials.TryGetValue(ch, out var special))
            {
                sb.Append(special);
                continue;
            }

            if (code >= 0xF740 && code <= 0xF77F)
            {
                sb.Append((char)(code - UpperBase));
                continue;
            }

            if (code >= 0xF643 && code <= 0xF67F)
            {
                sb.Append((char)(code - DigitBase));
                continue;
            }

            // Unknown private-use character: keep it so the user sees the gap, not silence.
            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Decodes and reports what is left. Returns the repaired text plus the set of
    /// still-undecodable code points, so the caller can log them once per book.
    /// </summary>
    public static (string Text, List<string> Remaining) FixAndReport(string text)
    {
        var fixedText = Fix(text);
        var remaining = new List<string>();

        foreach (var ch in fixedText)
        {
            if (ch >= PuaStart && ch <= PuaEnd)
            {
                var token = $"U+{(int)ch:X4}";
                if (!remaining.Contains(token)) remaining.Add(token);
            }
        }

        return (fixedText, remaining);
    }
}
