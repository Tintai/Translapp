using Avalonia.Controls;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Pozycja listy promptów. Trzyma profil i sama odpowiada za tekst, który widzi użytkownik.
///
/// Dlaczego nie ItemTemplate: `FuncDataTemplate` tworzy kontrolkę raz i Avalonia cache'uje ją
/// dla danego elementu. Po zmianie języka i ponownym wypełnieniu listy combo dalej pokazywało
/// starą nazwę — dopiero zmiana zaznaczenia wymuszała ponowne renderowanie. ComboBox bez
/// ItemTemplate czyta `ToString()` przy każdym renderowaniu, więc podmiana języka działa.
/// </summary>
public sealed class PromptChoice
{
    public PromptProfile Profile { get; init; } = null!;
    public string Id => Profile.Id;

    public override string ToString() => PromptCatalog.LocalisedName(Profile);
}

/// <summary>
/// Wypełnia ComboBox promptów z prompts.csv i czyta zaznaczenie z powrotem.
///
/// Ta sama pułapka co przy językach: ComboBox dopasowuje SelectedItem po referencji, więc
/// elementy pokazane muszą być tymi samymi obiektami, które później czytamy — bez kopii.
/// </summary>
public static class PromptBox
{
    public static void Fill(ComboBox box, string mode, string? selectedId)
    {
        var all = PromptCatalog.Load()
            .Where(p => p.AppliesTo(mode))
            .ToList();

        if (all.Count == 0)
            all = PromptCatalog.Fallback().Where(p => p.AppliesTo(mode)).ToList();

        // Nowe obiekty przy każdym wypełnieniu — ToString() policzy nazwę w aktualnym języku.
        var choices = all.Select(p => new PromptChoice { Profile = p }).ToList();

        // TWARDE przeładowanie listy. Samo przypisanie ItemsSource nie wystarcza: Avalonia
        // porównuje kolekcje i przy tej samej zawartości nie przebudowuje kontenerów, więc
        // combo dalej pokazywało nazwy w starym języku. Trzy kroki niżej wymuszają
        // ponowne wygenerowanie elementów:
        //   1. odłącz źródło (kontrolki tracą właściciela),
        //   2. wyczyść zaznaczenie (bez tego SelectedItem trzyma stary obiekt),
        //   3. podaj nową listę.
        box.ItemsSource = null;
        box.SelectedItem = null;

        // Wymuś synchroniczne przetworzenie kolejki układu, żeby kontrolki zdążyły się odłączyć.
        box.UpdateLayout();

        box.ItemsSource = choices;


        var wanted = selectedId ?? "";
        box.SelectedItem =
            choices.FirstOrDefault(c => c.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault();
    }

    public static PromptProfile? Selected(ComboBox box) =>
        (box.SelectedItem as PromptChoice)?.Profile;
}
