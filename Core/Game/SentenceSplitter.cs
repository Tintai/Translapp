using System.Text;
using System.Text.RegularExpressions;

namespace Translapp.Core.Game;

/// <summary>
/// Splits a long line into sentence groups before it is sent to the model.
///
/// Why: a localisation line can be 1811 characters (measured: TEXT_PLANET_AITE_INFO_HIS_01 in
/// one Star Wars mod). Sending it whole inside a batch makes the model truncate it, and a
/// truncated line comes back half-translated with no error anywhere. The book pipeline
/// (achaja_de/tools/translate.py) solved this the same way, and the numbers below are taken
/// from there: MAX_UNIT 1500 source characters per group, then groups packed into chunks of
/// MAX_CHARS 4200 and MAX_UNITS 16 per request.
///
/// A group is always a whole number of sentences — a sentence is never cut in half, because a
/// half sentence translated on its own loses agreement (gender, case) with the other half.
/// </summary>
public static class SentenceSplitter
{
    /// <summary>Longest a sentence group may be, in source characters.</summary>
    public const int DefaultMaxUnit = 1500;

    /// <summary>Longest a whole chunk (one request) may be, in source characters.</summary>
    public const int DefaultMaxChars = 4200;

    /// <summary>Most sentence groups in one request.</summary>
    public const int DefaultMaxUnits = 16;

    /// <summary>
    /// Sentence boundary: end punctuation, then whitespace, then something that starts a
    /// sentence — a letter (uppercase or a typical opening quotemark) or an opening bracket or
    /// dash. The Polish uppercase set is spelled out because a plain [A-Z] misses ĄĆĘŁŃÓŚŹŻ and
    /// therefore misses the first sentence of many Polish paragraphs.
    ///
    /// The lookbehind/lookahead consumption is why the punctuation stays in its sentence:
    /// only the whitespace between sentences is matched.
    /// </summary>
    private static readonly Regex SentenceEnd = new(
        @"(?<=[.!?…])\s+(?=[„\""«(\u2014A-ZĄĆĘŁŃÓŚŹŻ])",
        RegexOptions.Compiled);

    /// <summary>
    /// Splits text into sentences. Joining the result back with a single space restores the
    /// original (modulo runs of whitespace) — the split only ever consumes the gap between
    /// two sentences.
    /// </summary>
    public static List<string> SplitSentences(string text)
    {
        if (text.Length == 0) return new List<string>();

        return SentenceEnd.Split(text)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Groups sentences so no group exceeds <paramref name="maxUnit"/> characters. A single
    /// sentence longer than the limit becomes its own group — cutting a sentence is worse
    /// than an over-long group, because the model at least sees a complete thought.
    /// </summary>
    public static List<string> GroupSentences(string text, int maxUnit = DefaultMaxUnit)
    {
        if (text.Length <= maxUnit) return new List<string> { text };

        var groups = new List<string>();
        var current = new StringBuilder();

        foreach (var sentence in SplitSentences(text))
        {
            // +1 for the space that will join the two parts.
            if (current.Length > 0 && current.Length + sentence.Length + 1 > maxUnit)
            {
                groups.Add(current.ToString().Trim());
                current.Clear();
            }

            if (current.Length > 0) current.Append(' ');
            current.Append(sentence);
        }

        if (current.Length > 0) groups.Add(current.ToString().Trim());
        return groups.Count == 0 ? new List<string> { text } : groups;
    }

    /// <summary>
    /// True when the text is long enough that splitting will happen — for the settings preview,
    /// so the user sees which lines are affected before starting a 20 000-line job.
    /// </summary>
    public static bool NeedsSplit(string text, int maxUnit = DefaultMaxUnit) => text.Length > maxUnit;

    /// <summary>
    /// Packs units into chunks: at most <paramref name="maxChars"/> source characters and
    /// <paramref name="maxUnits"/> units each. One chunk is one request.
    ///
    /// The +10 per unit stands for the "KEY," prefix — a key longer than ten characters makes
    /// the estimate slightly optimistic, which is why MaxChars keeps a margin below the usual
    /// context window.
    /// </summary>
    public static List<List<T>> BuildChunks<T>(IReadOnlyList<T> units, Func<T, string> text,
        int maxChars = DefaultMaxChars, int maxUnits = DefaultMaxUnits)
    {
        var chunks = new List<List<T>>();
        var current = new List<T>();
        var size = 0;

        foreach (var unit in units)
        {
            var len = text(unit).Length + 10;

            if (current.Count > 0 && (size + len > maxChars || current.Count >= maxUnits))
            {
                chunks.Add(current);
                current = new List<T>();
                size = 0;
            }

            current.Add(unit);
            size += len;
        }

        if (current.Count > 0) chunks.Add(current);
        return chunks;
    }
}
