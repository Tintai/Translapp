using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Translapp.Core;

namespace Translapp;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        AppInfo.EnsureDirs();
        // Jezyk interfejsu ustawiony PRZED pierwszym komunikatem — inaczej komunikaty startowe
        // (tworzenie plikow, sprzatanie prompts.csv) leca po polsku mimo wybranego jezyka.
        T.Use(Settings.Current.UiLanguage);

        Logger.Info(T.Format("{0} {1} — start. Dane: {2}", AppInfo.Name, AppInfo.Version, AppInfo.DataDir));

        // Data files that live next to the code and are meant to be edited by the user:
        // settings.json, prompts.csv, glossary.csv, rules.csv. All four are created empty or
        // with neutral defaults on first run; no game-specific terminology ships in the binary.
        try
        {
            Settings.SaveIfMissing();
            if (PromptCatalog.EnsureFile()) Logger.Info(T.Format("Utworzono {0}", PromptCatalog.FilePath));

            // Older versions saved the CSV header as a prompt. Remove such rows once, so an
            // existing installation heals itself instead of showing a prompt called "nazwa".
            var cleaned = PromptCatalog.SanitizeFile();
            if (cleaned > 0) Logger.Warn(T.Format("Naprawiono prompts.csv: usunięto {0} wierszy-nagłówków.", cleaned));

            if (!File.Exists(Glossary.GlossaryPath))
            {
                Csv.WriteFile(Glossary.GlossaryPath, new List<IEnumerable<string>>
                {
                    new[] { "zrodlo", "tlumaczenie", "uwaga", "wielkosc_liter" }
                });
                Logger.Info(T.Format("Utworzono pusty {0}", Glossary.GlossaryPath));
            }

            if (!File.Exists(Glossary.RulesPath))
            {
                Csv.WriteFile(Glossary.RulesPath, new List<IEnumerable<string>>
                {
                    new[] { "wzorzec", "zamien", "uwaga", "regex", "aktywna" }
                });
                Logger.Info(T.Format("Utworzono pusty {0}", Glossary.RulesPath));
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(T.Format("Nie można przygotować plików danych: {0}", ex.Message));
        }

        var presets = Presets.List();
        if (presets.Count == 0)
            Logger.Warn("Nie znaleziono folderu Presets obok programu — zestawów słowników nie będzie na liście.");

        // Prompty wbudowane mają być w języku interfejsu także po STARCIE (nie tylko po
        // zmianie języka). Musi to być PO EnsureFile/SanitizeFile — wcześniej plik jeszcze
        // nie istniał i przeładowanie nie miało czego zapisać, co psuło ładowanie promptów.
        try
        {
            PromptCatalog.ReloadBuiltInDefaults();
        }
        catch (Exception ex)
        {
            CrashLog.Write("App.StartupReloadPrompts", ex);
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            desktop.ShutdownRequested += (_, _) => SettingsAutoSave.Flush();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
