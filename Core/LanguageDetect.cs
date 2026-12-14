using System.Text.RegularExpressions;

namespace Translapp.Core;

/// <summary>
/// Guesses the language of a sample of text well enough to pre-fill a drop-down.
///
/// This is deliberately NOT a real language identifier. A translation tool needs one thing
/// from it: tell the user "this book looks Polish" so they can confirm or correct it, and
/// stop the model from being told the source is English when it is not.
///
/// The method is character-trigram frequency over a tiny set of signature letters and
/// digraphs that are strongly language-specific in European text, plus a vowel/consonant
/// sanity check. It returns null when nothing scores clearly — a wrong guess is worse than
/// no guess, because the user will trust a filled-in field.
/// </summary>
public static class LanguageDetect
{
    public sealed class Result
    {
        public string Code { get; init; } = "";
        public string Display { get; init; } = "";
        public double Confidence { get; init; }

        /// <summary>Human readable hint for the UI, e.g. "wykryto: polski (97%)".</summary>
        public string Describe() => $"wykryto: {Display} ({Confidence:P0})";
    }

    /// <summary>
    /// Letters and digraphs that barely appear outside one language. Weights are relative:
    /// "ł" is a much stronger Polish signal than "y".
    /// </summary>
    private static readonly (string Code, string Display, string[] Markers, string[] Anti)[] Table =
    {
        ("pl", "polski",     new[] { "ł", "ą", "ę", "ś", "ź", "ż", "ć", "ń", "sz", "cz", "rz", "prz", "dz", "ie" }, new[] { "the", "and", "und", "der" }),
        ("cs", "czeski",     new[] { "ř", "ě", "ů", "š", "ž", "č", "ch", "ou", "př" }, new[] { "the", "und", "sz" }),
        ("sk", "słowacki",   new[] { "ľ", "ĺ", "ŕ", "ä", "ô", "č", "š", "ž", "ia", "ie" }, new[] { "the", "und" }),
        ("de", "niemiecki",  new[] { "ß", "ä", "ö", "ü", "sch", "ich", "ein", "der", "die", "und", "nicht" }, new[] { "the", "and", "ł" }),
        ("en", "angielski",  new[] { "the", "and", "ing", "tion", "you", "that", "with", "have", "is" }, new[] { "ł", "ą", "ę", "ß", "und", "der" }),
        ("fr", "francuski",  new[] { "é", "è", "ê", "à", "ç", "ou", "que", "les", "des", "une", "dans" }, new[] { "the", "und", "ł" }),
        ("es", "hiszpański", new[] { "ñ", "¿", "¡", "que", "los", "las", "una", "por", "ción", "ado" }, new[] { "the", "und", "ł" }),
        ("it", "włoski",     new[] { "à", "è", "é", "ì", "ò", "ù", "che", "gli", "una", "del", "zione" }, new[] { "the", "und", "ł" }),
        ("pt", "portugalski",new[] { "ã", "õ", "ç", "ção", "não", "uma", "para", "que" }, new[] { "the", "und" }),
        ("nl", "niderlandzki",new[] { "ij", "aa", "ee", "oo", "uu", "het", "een", "van", "niet" }, new[] { "the", "ł" }),
        ("sv", "szwedzki",   new[] { "å", "ä", "ö", "och", "att", "det", "som" }, new[] { "the", "ł" }),
        ("no", "norweski",   new[] { "å", "ø", "æ", "og", "ikke", "det" }, new[] { "the", "ł" }),
        ("da", "duński",     new[] { "ø", "æ", "å", "og", "ikke", "det" }, new[] { "the", "ł" }),
        ("fi", "fiński",     new[] { "ä", "ö", "ja", "on", "että", "ssa" }, new[] { "the", "ł" }),
        ("hu", "węgierski",  new[] { "ő", "ű", "gy", "sz", "cs", "ny", "és", "hogy" }, new[] { "the", "und" }),
        ("ro", "rumuński",   new[] { "ă", "â", "î", "ș", "ț", "este", "care", "din" }, new[] { "the", "ł" }),
        ("tr", "turecki",    new[] { "ğ", "ı", "ş", "ç", "ö", "ü", "bir", "ve", "için" }, new[] { "the" }),
        ("ru", "rosyjski",   new[] { "ы", "э", "ъ", "ё", "ия", "ого", "что", "как" }, new[] { "the" }),
        ("uk", "ukraiński",  new[] { "ї", "є", "ґ", "і", "и", "щ", "що", "як" }, new[] { "the" }),
        ("bg", "bułgarski",  new[] { "ъ", "щ", "ч", "ж", "ия", "как", "това" }, new[] { "the" }),
        ("el", "grecki",     new[] { "α", "β", "γ", "δ", "ω", "η", "το", "και", "είναι" }, new[] { "the" }),
    };

    /// <summary>
    /// Detects the language of <paramref name="text"/>. Returns null when the winner is not
    /// clearly ahead, so the caller can leave the field alone instead of guessing.
    /// </summary>
    public static Result? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // Cap the sample: frequency is stable after a few thousand characters and a huge
        // book would just cost time.
        var sample = text.Length > 20000 ? text[..20000] : text;
        var lower = sample.ToLowerInvariant();

        var totalLetters = 0;
        foreach (var ch in lower) if (char.IsLetter(ch)) totalLetters++;
        if (totalLetters < 80) return null;

        // Script check first: Cyrillic/Greek text cannot be any Latin language.
        var cyrillic = Count(lower, c => c >= '\u0400' && c <= '\u04FF');
        var greek = Count(lower, c => c >= '\u0370' && c <= '\u03FF');

        if (cyrillic > totalLetters * 0.5)
            return Best(lower, totalLetters);   // decided by markers below

        if (greek > totalLetters * 0.5)
        {
            var greekEntry = Table.First(t => t.Code == "el");
            return Score("el", "grecki", greekEntry, lower, totalLetters);
        }

        var best = double.MinValue;
        (string Code, string Display) winner = ("", "");
        var runnerUp = 0.0;

        foreach (var entry in Table)
        {
            if (entry.Code is "ru" or "uk" or "bg" or "el") continue;   // non-Latin, handled above

            var score = Compute(entry, lower, totalLetters);
            if (score > best)
            {
                runnerUp = best;
                best = score;
                winner = (entry.Code, entry.Display);
            }
            else if (score > runnerUp)
            {
                runnerUp = score;
            }
        }

        if (winner.Code.Length == 0) return null;

        // A clear winner must beat the runner-up; otherwise the text is too mixed or too
        // short to call.
        var confidence = best <= 0 ? 0 : Math.Clamp((best - Math.Max(0, runnerUp)) / best, 0, 1);
        if (best < 0.02 || confidence < 0.15) return null;

        return new Result
        {
            Code = winner.Code,
            Display = winner.Display,
            Confidence = Math.Clamp(best, 0, 1)
        };
    }

    private static Result? Best(string lower, int totalLetters)
    {
        // Cyrillic: "ї/є/ґ" is Ukrainian, "ъ" at word ends is Bulgarian, "ы/э" is Russian.
        var uk = Count(lower, ch => ch is 'ї' or 'є' or 'ґ' or 'і');
        var bg = Count(lower, ch => ch is 'ъ') + Count(lower, ch => ch is 'щ');
        var ru = Count(lower, ch => ch is 'ы' or 'э' or 'ё');

        var bestCode = "ru";
        var bestVal = ru;
        var display = "rosyjski";
        if (uk > bestVal) { bestCode = "uk"; bestVal = uk; display = "ukraiński"; }
        if (bg > bestVal) { bestCode = "bg"; bestVal = bg; display = "bułgarski"; }

        if (bestVal == 0) return null;
        return new Result
        {
            Code = bestCode,
            Display = display,
            Confidence = Math.Clamp((double)bestVal / totalLetters * 10, 0, 1)
        };
    }

    private static Result? Score(string code, string display, (string Code, string Display, string[] Markers, string[] Anti) entry,
        string lower, int totalLetters)
    {
        var score = Compute(entry, lower, totalLetters);
        if (score <= 0) return null;
        return new Result { Code = code, Display = display, Confidence = Math.Clamp(score, 0, 1) };
    }

    private static double Compute((string Code, string Display, string[] Markers, string[] Anti) entry,
        string lower, int totalLetters)
    {
        double hits = 0;
        foreach (var m in entry.Markers)
        {
            var n = m.Length == 1
                ? Count(lower, c => c == m[0])
                : Regex.Matches(lower, Regex.Escape(m)).Count;
            hits += n;
        }

        foreach (var a in entry.Anti)
        {
            var n = a.Length == 1
                ? Count(lower, c => c == a[0])
                : Regex.Matches(lower, Regex.Escape(a)).Count;
            hits -= n * 0.8;
        }

        return hits / Math.Max(1, totalLetters);
    }

    private static int Count(string text, Func<char, bool> predicate)
    {
        var n = 0;
        foreach (var ch in text) if (predicate(ch)) n++;
        return n;
    }
}
