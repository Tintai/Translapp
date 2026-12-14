using System.Text;
using Translapp.Core.Game;

namespace Translapp.Core;

/// <summary>
/// Builds the system message from a prompt profile plus the parts the program controls.
///
/// The split is deliberate:
///   • the profile supplies role and rules  — the user edits these in prompts.csv
///   • the program supplies the format contract and the glossary — these cannot be edited
///     away, because breaking them breaks parsing (KLUCZ,TEKST / §N§ / ⟦n⟧)
///
/// One place builds the message for both modes, so a fix cannot land in one translator and
/// miss the other.
/// </summary>
public static class PromptBuilder
{
    public static PromptProfile Resolve(string? id, string mode)
    {
        var all = PromptCatalog.Load();
        var profile = all.FirstOrDefault(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase))
                      ?? all.FirstOrDefault(p => p.AppliesTo(mode))
                      ?? all.FirstOrDefault();

        return profile ?? new PromptProfile
        {
            Id = "fallback",
            Name = "Wbudowany",
            Mode = "both",
            Role = "Jesteś profesjonalnym tłumaczem.",
            Rules = "Tłumacz wiernie i idiomatycznie."
        };
    }

    /// <summary>System message for translating game/mod lines (KLUCZ,TEKST).</summary>
    ///
    /// When a game profile is in force its role and rules replace the generic ones: the profile
    /// carries the instructions its own translation pipeline was written with (terminology
    /// rules, style for mission descriptions, the [UNSURE] convention). The format contract
    /// below stays the program's — a profile must not be able to break parsing.
    public static string ForGame(PromptProfile profile, TargetLanguage? source, TargetLanguage lang,
        Glossary glossary, Settings settings, GameProfile? gameProfile = null)
    {
        var sb = new StringBuilder();

        var role = gameProfile is { Role.Length: > 0 } ? gameProfile.Role : profile.Role;
        sb.AppendLine(role.Trim().Length > 0
            ? role.Trim()
            : "Jesteś profesjonalnym tłumaczeniem gier wideo i modów.");
        sb.AppendLine();

        if (gameProfile is { Rules.Length: > 0 })
        {
            sb.AppendLine(gameProfile.Rules.Trim());
            sb.AppendLine();
        }

        AppendRules(sb, profile);

        sb.AppendLine();
        sb.AppendLine("FORMAT ODPOWIEDZI — BEZWZGLĘDNIE PRZESTRZEGANY:");
        sb.AppendLine("1. Wejście to lista linii w formacie KLUCZ,TEKST.");
        sb.AppendLine("2. KLUCZ to wszystko przed PIERWSZYM przecinkiem, TEKST to wszystko po nim.");
        sb.AppendLine("3. W tekście mogą występować przecinki — nie dziel tekstu, nie zmieniaj kluczy.");
        sb.AppendLine("4. Zwróć DOKŁADNIE tyle linii, ile dostałeś, w TEJ SAMEJ kolejności.");
        sb.AppendLine("5. Linia bez tekstu wraca jako KLUCZ, (z przecinkiem i bez spacji).");
        sb.AppendLine("6. Nie dodawaj komentarzy, numeracji, cudzysłowów ani znaczników markdown.");
        sb.AppendLine();
        sb.AppendLine($"ZADANIE: {SourceClause(source, lang)}");
        sb.AppendLine("Jeśli nie jesteś pewien tłumaczenia, dopisz na końcu linii [UNSURE].");

        sb.Append(glossary.PromptBlock(settings.ApplyGlossary));

        return sb.ToString();
    }

    /// <summary>System message for translating book paragraphs (§N§ with ⟦n⟧ markers).</summary>
    public static string ForBook(PromptProfile profile, TargetLanguage? source, TargetLanguage lang, Glossary glossary, Settings settings)
    {
        var sb = new StringBuilder();

        sb.AppendLine(profile.Role.Trim().Length > 0
            ? profile.Role.Trim()
            : "Jesteś doświadczonym tłumaczem literatury.");

        sb.AppendLine();
        sb.AppendLine(SourceClause(source, lang));
        sb.AppendLine();

        AppendRules(sb, profile);

        sb.AppendLine();
        sb.AppendLine("TWARDE ZASADY FORMATU:");
        sb.AppendLine("1. Każdy akapit zaczyna się od znacznika §N§. Zacznij odpowiedź dokładnie tym samym znacznikiem, potem spacja, potem tekst.");
        sb.AppendLine("2. Zwróć dokładnie tyle akapitów, ile dostałeś, w niezmienionej kolejności. Żadnego nie pomiń, nie łącz, nie dodawaj.");
        sb.AppendLine("3. Przetłumacz każdy akapit w całości — niczego nie skracaj, nie streszczaj, nie objaśniaj.");
        sb.AppendLine("4. Znaczniki ⟦n⟧ i ⟦/n⟧ oznaczają formatowanie śródakapitowe (kursywa, pogrubienie, link).");
        sb.AppendLine("   Przenieś je w miejsce odpowiadające tłumaczeniu. Nigdy ich nie usuwaj i nie dodawaj nowych.");
        sb.AppendLine("   Każdy znacznik otwierający ⟦n⟧ musi mieć zamykający ⟦/n⟧, w tej samej kolejności.");
        sb.AppendLine("5. Nie dodawaj wstępu, komentarzy, tytułów ani cudzysłowów wokół całego akapitu.");

        sb.Append(glossary.PromptBlock(settings.ApplyGlossary));

        return sb.ToString();
    }

    /// <summary>System message for the optional grammar-only second pass over a book.</summary>
    public static string ForProofread(PromptProfile profile, TargetLanguage lang, Glossary glossary, Settings settings)
    {
        var sb = new StringBuilder();

        // The profile now supplies BOTH the role and the rules, like the translation prompts do.
        // Falling back to a hardcoded sentence kept the chosen profile from having any effect.
        sb.AppendLine(profile.Role.Trim().Length > 0
            ? profile.Role.Trim()
            : "Jesteś redaktorem tekstów literackich.");
        sb.AppendLine();

        sb.AppendLine($"Język tekstu: {lang.PromptName}.");
        sb.AppendLine();

        AppendRules(sb, profile);

        sb.AppendLine();
        sb.AppendLine("FORMAT: zwróć każdy akapit z tą samą, niezmienioną kennungą §N§, w tej samej kolejności.");
        sb.AppendLine("Nie dodawaj komentarzy ani wstępu.");
        if (profile.ProofreadHint.Trim().Length > 0)
            sb.AppendLine(profile.ProofreadHint.Trim());

        // Fewer terms in a proofread pass: the whole glossary would crowd out the text.
        sb.Append(glossary.PromptBlock(settings.ApplyGlossary, 120));

        return sb.ToString();
    }

    /// <summary>
    /// The task sentence. When the source language is known it is named — a model told
    /// "translate from English" while holding Polish text will happily return the Polish
    /// unchanged, which is exactly what looked like "nothing happened".
    /// When it is not known the model is told to detect it, instead of being given a wrong
    /// fact to reason from.
    /// </summary>
    private static string SourceClause(TargetLanguage? source, TargetLanguage target)
    {
        if (source is null)
        {
            return $"Rozpoznaj język źródłowy i przetłumacz tekst na {target.PromptName}. " +
                   "Tekst źródłowy może być w dowolnym języku — nie zakładaj, że to angielski.";
        }

        if (source.Code.Equals(target.Code, StringComparison.OrdinalIgnoreCase))
        {
            return $"Tekst źródłowy jest w języku {target.PromptName}. Popraw go i ujednolić " +
                   "styl, ale nie tłumacz go na inny język.";
        }

        return $"Przetłumacz tekst z języka {source.PromptName} na {target.PromptName}.";
    }

    private static void AppendRules(StringBuilder sb, PromptProfile profile)
    {
        var rules = profile.Rules
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(r => r.Trim())
            .Where(r => r.Length > 0)
            .ToList();

        if (rules.Count == 0) return;

        sb.AppendLine("ZASADY TŁUMACZENIA:");
        foreach (var r in rules)
            sb.AppendLine(r.StartsWith('•') || r.StartsWith('-') ? r : "• " + r);
    }
}
