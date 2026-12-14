using Avalonia.Controls;

namespace Translapp;

/// <summary>
/// Fills a language ComboBox and reads the selection back.
///
/// Avalonia's ComboBox matches <c>SelectedItem</c> by reference for plain objects, so
/// assigning a freshly created <see cref="Core.TargetLanguage"/> — even one equal by value —
/// leaves the box empty. Everything therefore works on the single catalog list that is
/// actually bound to the control.
/// </summary>
public static class LanguageBox
{
    public static void Fill(ComboBox box, string? code, string? fallbackCode = null)
    {
        // Display names follow the interface language; the ComboBox needs a fresh list for that.
        var catalog = Core.TargetLanguage.Catalog();
        foreach (var l in catalog) l.Display = T.S(l.Display);
        box.ItemsSource = catalog;

        var wanted = !string.IsNullOrWhiteSpace(code) ? code! : fallbackCode ?? "pl";
        box.SelectedItem = catalog.FirstOrDefault(l =>
                               l.Code.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                           ?? catalog.FirstOrDefault(l => l.Code == "pl");
    }

    public static Core.TargetLanguage? Selected(ComboBox box) => box.SelectedItem as Core.TargetLanguage;

    /// <summary>
    /// Sentinel shown in the SOURCE language list: "detect it yourself". Kept as a real
    /// object so the combo has a single item type, and recognised by <see cref="IsAuto"/>.
    /// </summary>
    public static readonly Core.TargetLanguage Auto = new()
    {
        Code = "auto",
        Display = T.S("wykryj automatycznie"),
        PromptName = "auto"
    };

    public static bool IsAuto(ComboBox box) =>
        (box.SelectedItem as Core.TargetLanguage)?.Code == Auto.Code;

    /// <summary>Fills a SOURCE language list: "auto" first, then every language.</summary>
    public static void FillSource(ComboBox box, string? code)
    {
        var items = new List<Core.TargetLanguage> { Auto };
        var catalog = Core.TargetLanguage.Catalog();
        foreach (var l in catalog) l.Display = T.S(l.Display);
        items.AddRange(catalog);
        box.ItemsSource = items;

        var wanted = string.IsNullOrWhiteSpace(code) ? Auto.Code : code!;
        box.SelectedItem = items.FirstOrDefault(l =>
                               l.Code.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                           ?? Auto;
    }

    /// <summary>Code to store: "auto" or a two-letter code.</summary>
    public static string SelectedCode(ComboBox box) =>
        (box.SelectedItem as Core.TargetLanguage)?.Code ?? "auto";
}
