using System.Globalization;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Buduje komunikaty w formacie z tłumaczeniem.
///
/// Problem, który to rozwiązuje: `Logger.Info($"Słownik: {n} terminów")` tworzy gotowy napis
/// z wstawioną liczbą, więc klucz tłumaczenia nigdy nie pasuje do tabeli w T.cs. Wzorzec
/// („Słownik: {0} terminów") jest stały i to on jest kluczem; wartości wstawiamy PO tłumaczeniu.
/// </summary>
public static class TF
{
    /// <summary>
    /// Tłumaczy wzorzec, potem podstawia argumenty. Kolejność jest istotna: gdyby najpierw
    /// podstawić wartości, klucz przestałby pasować.
    /// </summary>
    public static string Format(string pattern, params object?[] args)
    {
        var translated = T.S(pattern);
        if (args.Length == 0) return translated;

        try
        {
            return string.Format(CultureInfo.InvariantCulture, translated, args);
        }
        catch (FormatException)
        {
            // Wzorzec tłumaczenia może mieć inną liczbę placeholderów niż oryginał.
            // Lepiej pokazać sensowny tekst niż wywalić program.
            try { return string.Format(CultureInfo.InvariantCulture, pattern, args); }
            catch { return pattern; }
        }
    }
}
