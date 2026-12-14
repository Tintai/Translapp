using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Translapp.Core;

namespace Translapp.Views;

/// <summary>
/// "Ustawienia" tab: API endpoint/model/keys, request tuning and behaviour shared by
/// both translation modes. Everything is saved to %APPDATA%\Translapp\settings.json.
/// </summary>
public sealed class SettingsView : UserControl
{
    private readonly StatusSink _setStatus;

    private readonly ComboBox _providerBox = new() { MinWidth = 230 };
    private readonly TextBlock _providerNote = UiKit.Dim("");
    private readonly TextBlock _keyHint = UiKit.Dim("");
    private readonly Button _openKeyPage;
    private readonly TextBox _baseUrl = UiKit.Text("");
    private readonly TextBox _model = UiKit.Text("");
    private readonly TextBox _keys = new()
    {
        AcceptsReturn = true,
        Height = 90,
        Watermark = T.S("jeden klucz na linię (można kilka — będą używane naprzemiennie)"),
        TextWrapping = Avalonia.Media.TextWrapping.Wrap
    };

    private readonly TextBox _temperature = UiKit.Text("");
    private readonly TextBox _maxTokens = UiKit.Text("");
    private readonly TextBox _timeout = UiKit.Text("");
    private readonly TextBox _retries = UiKit.Text("");
    private readonly TextBox _batch = UiKit.Text("");
    private readonly TextBox _delay = UiKit.Text("");
    private readonly TextBox _workers = UiKit.Text("");
    private readonly ComboBox _defaultLang = new() { MinWidth = 170 };
    private readonly ComboBox _uiLangBox = new() { MinWidth = 200 };
    private readonly ComboBox _gamePrompt = new() { MinWidth = 260 };
    private readonly ComboBox _bookPrompt = new() { MinWidth = 260 };

    private readonly CheckBox _disableReasoning = UiKit.Check("Wyłącz rozumowanie (reasoning)");
    private readonly CheckBox _stopOnPayment = UiKit.Check("402 — brak środków: zatrzymaj tłumaczenie");
    private readonly CheckBox _stopOnAuth = UiKit.Check("401/403 — zły klucz: zatrzymaj");
    private readonly CheckBox _stopOnBad = UiKit.Check("400/404 — złe żądanie lub model: zatrzymaj");
    private readonly CheckBox _stopOnServer = UiKit.Check("5xx — błąd serwera: zatrzymaj");
    private readonly CheckBox _stopOnRate = UiKit.Check("429 — limit zapytań: zatrzymaj");
    private readonly CheckBox _stopOnEmpty = UiKit.Check("Pusta odpowiedź modelu: zatrzymaj");
    private readonly TextBox _pauseAfterError = UiKit.Text("");
    private readonly TextBlock _diagText = UiKit.Dim("");
    private readonly TextBlock _lockedNote = UiKit.Dim("");

    private bool _langHandlerAttached;
    private Button _saveButton = null!;
    private Button _testButton = null!;

    private readonly CheckBox _glossary = UiKit.Check("Używaj słownika terminów");
    private readonly CheckBox _rules = UiKit.Check("Stosuj reguły poprawek");
    private readonly CheckBox _minimizeToTray = UiKit.Check("Minimalizuj do traya");
    private readonly CheckBox _closeToTray = UiKit.Check("Zamykanie chowa do traya (zamiast kończyć)");
    private readonly TextBlock _testResult = UiKit.Dim("");

    public SettingsView(StatusSink setStatus)
    {
        _setStatus = setStatus;

        _openKeyPage = UiKit.Button("Pobierz klucz", OpenProviderKeyPage);

        LoadFromSettings();
        Content = BuildLayout();

        BusyState.Changed += ApplyBusyState;
        ApplyBusyState();

        // Without this the Settings tab kept Polish labels after a language switch: only the
        // tab headers were rebuilt, never this view.
        // Post z priorytetem Background: przebudowa nie blokuje natychmiastowego odswiezenia
        // okna, wiec zmiana jezyka nie zacina UI. Wyjatek nie moze ubic programu.
        T.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Translapp.Core.CrashLog.Guard("Views/SettingsView.cs.ReapplyTexts", ReapplyTexts),
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Rebuilds the tab so every label picks up the new interface language.</summary>
    private void ReapplyTexts()
    {
        if (BusyState.IsBusy) return;

        // Bez przebudowy układu: pola widoku (TextBox, ListBox, przyciski) są współdzielone,
        // więc BuildLayout dodawałby te same instancje do nowych paneli i Avalonia rzucała
        // „The Control already has a parent”. L10n.Refresh podmienia tylko teksty.
        L10n.Refresh();

        try
        {
            RefreshCounters();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Views.SettingsView.RefreshCounters", ex);
        }
    }

    /// <summary>Teksty dynamiczne: liczniki, ścieżki, statusy — nie są stałymi etykietami.</summary>
    private void RefreshCounters()
    {
        // ODŚWIEŻENIE LIST COMBOBOXÓW po zmianie języka — to jest cała ta poprawka.
        // ComboBoxy promptów trzymają nazwy z katalogu, więc muszą dostać nową listę
        // w nowym języku. Wołane po L10n.Refresh, więc kolejność jest pewna.
        PromptBox.Fill(_gamePrompt, "game", Settings.Current.GamePromptId);
        PromptBox.Fill(_bookPrompt, "book", Settings.Current.BookPromptId);
    }

    /// <summary>
    /// While a translation runs, everything that changes HOW it runs is locked: the model,
    /// batch size, workers, reasoning, error policy. Changing the model mid-book would produce
    /// a book translated half by one model and half by another, and nobody would notice until
    /// reading it.
    ///
    /// The API key list stays editable on purpose — adding a key during a long job is the
    /// normal fix for a rate limit. Settings are saved when the user presses the button, so an
    /// edit during a job cannot affect the running one anyway.
    /// </summary>
    private void ApplyBusyState()
    {
        var busy = BusyState.IsBusy;

        foreach (var c in new Control[]
                 {
                     _baseUrl, _model, _temperature, _maxTokens, _timeout, _retries,
                     _batch, _delay, _workers, _defaultLang, _gamePrompt, _bookPrompt,
                     _pauseAfterError, _providerBox, _openKeyPage
                 })
        {
            c.IsEnabled = !busy;
        }

        foreach (var c in new CheckBox[]
                 {
                     _disableReasoning, _stopOnPayment, _stopOnAuth, _stopOnBad,
                     _stopOnServer, _stopOnRate, _stopOnEmpty, _glossary, _rules
                 })
        {
            c.IsEnabled = !busy;
        }

        _saveButton.IsEnabled = !busy;
        _testButton.IsEnabled = !busy;

        if (busy)
            UiKit.SetStatus(_lockedNote,
                "Ustawienia zablokowane na czas tłumaczenia. Przerwij zadanie, aby je zmienić.", true);
        else
            UiKit.SetStatus(_lockedNote, "");
    }

    private void LoadFromSettings()
    {
        var s = Settings.Current;
        _baseUrl.Text = s.ApiBaseUrl;
        _model.Text = s.Model;
        _keys.Text = string.Join(Environment.NewLine,
            s.ProviderKeys.GetValueOrDefault(s.ProviderId) ?? s.ApiKeys);
        _temperature.Text = s.Temperature.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _maxTokens.Text = s.MaxTokens.ToString();
        _timeout.Text = s.RequestTimeoutSeconds.ToString();
        _retries.Text = s.MaxRetries.ToString();
        _batch.Text = s.BatchSize.ToString();
        _delay.Text = s.DelaySeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _workers.Text = s.Workers.ToString();
        _glossary.IsChecked = s.ApplyGlossary;
        _rules.IsChecked = s.ApplyRepairRules;
        _disableReasoning.IsChecked = s.DisableReasoning;
        _stopOnPayment.IsChecked = s.StopOnPaymentRequired;
        _stopOnAuth.IsChecked = s.StopOnAuthError;
        _stopOnBad.IsChecked = s.StopOnBadRequest;
        _stopOnServer.IsChecked = s.StopOnServerError;
        _stopOnRate.IsChecked = s.StopOnRateLimit;
        _stopOnEmpty.IsChecked = s.StopOnEmptyResponse;
        _pauseAfterError.Text = s.PauseAfterErrorSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        _minimizeToTray.IsChecked = s.MinimizeToTray;
        _closeToTray.IsChecked = s.CloseToTray;

        var uiLangs = T.Catalog();
        _uiLangBox.ItemsSource = uiLangs;
        _uiLangBox.SelectedItem = uiLangs.FirstOrDefault(l => l.Code == s.UiLanguage) ?? uiLangs[0];
        _uiLangBox.SelectionChanged += (_, _) =>
        {
            if (_uiLangBox.SelectedItem is not T.Language lang) return;
            if (Settings.Current.UiLanguage == lang.Code) return;

            Settings.Current.UiLanguage = lang.Code;
            Settings.Current.Save();
            T.Use(lang.Code);       // raises Changed -> every view re-applies its texts
            _setStatus($"Język interfejsu: {lang.Display}", ok: true);
        };

        UpdateProviderHint();
        LanguageBox.Fill(_defaultLang, s.DefaultTargetLanguage);
        PromptBox.Fill(_gamePrompt, "game", s.GamePromptId);
        PromptBox.Fill(_bookPrompt, "book", s.BookPromptId);
    }

    private Control BuildLayout()
    {
        // Interface language switch: rebuilds texts through T.Changed, no restart.
        var uiLangs = T.Catalog();
        _uiLangBox.ItemsSource = uiLangs;
        _uiLangBox.SelectedItem = uiLangs.FirstOrDefault(l => l.Code == Settings.Current.UiLanguage) ?? uiLangs[0];
        // Handler podlaczany raz, w konstruktorze — nie w BuildLayout, bo każda przebudowa
        // dokładała kolejny (i każdy wołał T.Use).
        if (!_langHandlerAttached)
        {
            _langHandlerAttached = true;
            _uiLangBox.SelectionChanged += (_, _) =>
            {
                if (_uiLangBox.SelectedItem is not T.Language lang) return;
                if (Settings.Current.UiLanguage == lang.Code) return;

                Settings.Current.UiLanguage = lang.Code;
                Settings.Current.Save();
                T.Use(lang.Code);

                // Prompty wbudowane przeładowują się same — bez osobnego przycisku.
                // Musi to być PO T.Use, żeby PromptCatalog wziął nowy język.
                try
                {
                    PromptCatalog.ReloadBuiltInDefaults();
                }
                catch (Exception ex)
                {
                    CrashLog.Write("SettingsView.ReloadPromptsOnLanguage", ex);
                }

                // ComboBoxy promptów muszą pokazać nowe nazwy (tłumaczone przy wyświetlaniu).
                try
                {
                    PromptBox.Fill(_gamePrompt, "game", Settings.Current.GamePromptId);
                    PromptBox.Fill(_bookPrompt, "book", Settings.Current.BookPromptId);
                }
                catch (Exception ex)
                {
                    CrashLog.Write("SettingsView.RefreshPromptBoxes", ex);
                }

                _setStatus($"Język interfejsu: {lang.Display}", ok: true);
            };
        }

        // Provider drop-down: switching swaps the key list and the endpoint defaults.
        var providers = Provider.Catalog();
        _providerBox.ItemsSource = providers;
        _providerBox.SelectedItem = providers.FirstOrDefault(p => p.Id == Settings.Current.ProviderId)
                                   ?? providers[0];
        _providerBox.SelectionChanged += (_, _) =>
        {
            if (_providerBox.SelectedItem is not Provider p) return;

            // The key box must show THIS provider's keys, so it is reloaded from the map.
            Settings.Current.SwitchProvider(p.Id, overwriteEndpoint: true);
            _baseUrl.Text = Settings.Current.ApiBaseUrl;
            _model.Text = Settings.Current.Model;
            _keys.Text = string.Join(Environment.NewLine, Settings.Current.ProviderKeys.GetValueOrDefault(p.Id) ?? new List<string>());
            UpdateProviderHint();

            // Persist immediately: a provider switch that only lives in memory is a trap.
            Settings.Current.Save();
        };

        var testButton = UiKit.Button("Testuj połączenie", () => _ = TestAsync());
        var saveButton = UiKit.Button("Zapisz ustawienia", Save, accent: true);
        _testButton = testButton;
        _saveButton = saveButton;
        var openData = UiKit.Button("Otwórz folder danych", OpenDataFolder);
        var editPrompts = UiKit.Button("Edytuj prompty…", () => _ = EditPromptsAsync());

        var apiCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Dostawca AI"),
            UiKit.Dim("Wybierz dostawcę — adres i model ustawią się same. Klucze są pamiętane OSOBNO dla każdego " +
                      "dostawcy, więc przełączanie nie kasuje tego, co już wpisałeś."),
            UiKit.Row(10, _providerBox, _openKeyPage),
            _providerNote,
            UiKit.Separator(),
            UiKit.H1("Połączenie"),
            UiKit.Field("Adres bazowy", _baseUrl, "np. https://api.deepseek.com — ścieżka /chat/completions jest dopisywana automatycznie"),
            UiKit.Field("Model", _model, "nazwa modelu u dostawcy"),
            UiKit.Field("Klucze API (dla wybranego dostawcy)", _keys),
            _keyHint,
            UiKit.Row(10, testButton),
            _testResult,
            _lockedNote
        ));

        var reasoningCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Rozumowanie modelu"),
            UiKit.Dim("Modele „myślące” (deepseek-reasoner, o1/o3, qwen thinking) zużywają limit tokenów " +
                      "na ukryte rozumowanie i zwracają PUSTĄ odpowiedź — mimo HTTP 200 i poprawnym kluczu. " +
                      "Tłumaczenie nie wymaga rozumowania, więc domyślnie jest ono wyłączane."),
            _disableReasoning,
            UiKit.Dim("Wyłączenie wysyła wszystkie znane warianty przełącznika (reasoning.effort, thinking, " +
                      "enable_thinking, chat_template_kwargs). Jeśli model i tak zwróci pustą odpowiedź, " +
                      "program wypisze w logu, ile tokenów poszło na rozumowanie — wtedy zwiększ „Max tokenów”.")
        ));

        var errorsCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Obsługa błędów API"),
            UiKit.Dim("Zaznaczone = przy tym błędzie CAŁE zadanie się zatrzymuje i zapisuje postęp — " +
                      "po naprawie wystarczy wznowić. Odznaczone = program próbuje dalej."),
            UiKit.Column(6, _stopOnPayment, _stopOnAuth, _stopOnBad, _stopOnServer, _stopOnRate, _stopOnEmpty),
            CreateGrid(
                UiKit.Field("Pauza po błędzie (s)", _pauseAfterError, "odczekaj przed następną partią"),
                new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    Spacing = 6,
                    Children =
                    {
                        UiKit.Label("Diagnostyka"),
                        UiKit.Button("Pokaż ostatnie żądanie i odpowiedź", () => _ = ShowDiagnostics())
                    }
                }),
            _diagText
        ));

        var tuningCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Zachowanie tłumaczenia"),
            CreateGrid(
                UiKit.Field("Temperatura", _temperature, "0–1; niżej = bardziej dosłownie"),
                UiKit.Field("Max tokenów", _maxTokens),
                UiKit.Field("Limit czasu (s)", _timeout),
                UiKit.Field("Prób przy błędzie", _retries)),
            CreateGrid(
                UiKit.Field("Fragmentów na żądanie", _batch, "linie w grach, akapity w książkach"),
                UiKit.Field("Przerwa (s)", _delay, "odstęp między żądaniami"),
                UiKit.Field("Domyślni pracownicy", _workers, "start dla trybu bez własnego ustawienia"),
                UiKit.Field("Domyślny język", _defaultLang)),
            UiKit.Row(18, _glossary, _rules)
        ));

        var trayCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Tray i zamykanie"),
            UiKit.Dim("Ikona w zasobniku systemowym daje menu: pokaż okno, przerwij tłumaczenie, zakończ program. " +
                      "Kliknięcie ikony przywraca okno."),
            UiKit.Row(18, _minimizeToTray, _closeToTray),
            UiKit.Dim("Gdy tłumaczenie trwa, zamknięcie okna zawsze pyta o potwierdzenie — niezależnie od tych ustawień.")
        ));

        var languageCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Język interfejsu"),
            UiKit.Dim("Zmiana działa natychmiast, bez restartu. Nie wpływa na język tłumaczenia."),
            UiKit.FieldRow("Język", 8, _uiLangBox),
            UiKit.Dim("Prompty wbudowane przeładowują się automatycznie na wybrany język. " +
                      "TWOJE własne prompty pozostają bez zmian.")
        ));

        var promptCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Prompty dla AI"),
            UiKit.Dim("Prompt to rola i zasady przekazywane modelowi. Leżą w pliku prompts.csv — " +
                      "możesz je edytować tutaj albo w arkuszu. Format odpowiedzi dokleja program i nie da się go zepsuć."),
            CreateRow(
                UiKit.Field("Prompt w trybie gry", _gamePrompt),
                UiKit.Field("Prompt w trybie książki", _bookPrompt)),
            UiKit.Row(10, editPrompts, UiKit.Button("Wczytaj prompty z pliku", ReloadPrompts))
        ));

        var dataCard = UiKit.Card(UiKit.Column(10,
            UiKit.H1("Dane i kopie"),
            UiKit.Dim(T.Format("Ustawienia, słownik, reguły, prompty i postęp tłumaczeń: {0}", AppInfo.DataDir)),
            UiKit.Row(10, openData, saveButton)
        ));

        languageCard.Margin = new Thickness(14, 14, 14, 0);
        apiCard.Margin = new Thickness(14, 10, 14, 0);
        reasoningCard.Margin = new Thickness(14, 10, 14, 0);
        errorsCard.Margin = new Thickness(14, 10, 14, 0);
        tuningCard.Margin = new Thickness(14, 10, 14, 0);
        trayCard.Margin = new Thickness(14, 10, 14, 0);
        promptCard.Margin = new Thickness(14, 10, 14, 0);
        dataCard.Margin = new Thickness(14, 10, 14, 14);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Children = { languageCard, apiCard, reasoningCard, errorsCard, tuningCard, trayCard, promptCard, dataCard }
            }
        };
    }

    private static Grid CreateGrid(params Control[] fields)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i].Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0);
            Grid.SetColumn(fields[i], i);
            g.Children.Add(fields[i]);
        }
        return g;
    }

    private static Grid CreateRow(params Control[] fields)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i].Margin = new Thickness(i == 0 ? 0 : 14, 0, 0, 0);
            Grid.SetColumn(fields[i], i);
            g.Children.Add(fields[i]);
        }
        return g;
    }

    // ---------------------------------------------------------------- actions

    private void Save()
    {
        var s = Settings.Current;
        s.ApiBaseUrl = _baseUrl.Text?.Trim() ?? "";
        s.Model = _model.Text?.Trim() ?? "";

        s.ApiKeys = (_keys.Text ?? "")
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(k => k.Trim())
            .Where(k => k.Length > 0)
            .ToList();
        s.ProviderKeys[s.ProviderId] = new List<string>(s.ApiKeys);

        s.Temperature = ParseDouble(_temperature.Text, s.Temperature, 0, 2);
        s.MaxTokens = ParseInt(_maxTokens.Text, s.MaxTokens, 256, 32768);
        s.RequestTimeoutSeconds = ParseInt(_timeout.Text, s.RequestTimeoutSeconds, 15, 900);
        s.MaxRetries = ParseInt(_retries.Text, s.MaxRetries, 1, 10);
        s.BatchSize = ParseInt(_batch.Text, s.BatchSize, 1, 100);
        s.DelaySeconds = ParseDouble(_delay.Text, s.DelaySeconds, 0, 60);
        s.Workers = ParseInt(_workers.Text, s.Workers, 1, Settings.MaxWorkers);

        s.ApplyGlossary = _glossary.IsChecked == true;
        s.ApplyRepairRules = _rules.IsChecked == true;
        s.DisableReasoning = _disableReasoning.IsChecked == true;
        s.StopOnPaymentRequired = _stopOnPayment.IsChecked == true;
        s.StopOnAuthError = _stopOnAuth.IsChecked == true;
        s.StopOnBadRequest = _stopOnBad.IsChecked == true;
        s.StopOnServerError = _stopOnServer.IsChecked == true;
        s.StopOnRateLimit = _stopOnRate.IsChecked == true;
        s.StopOnEmptyResponse = _stopOnEmpty.IsChecked == true;
        s.PauseAfterErrorSeconds = ParseDouble(_pauseAfterError.Text, s.PauseAfterErrorSeconds, 0, 120);
        s.MinimizeToTray = _minimizeToTray.IsChecked == true;
        s.CloseToTray = _closeToTray.IsChecked == true;

        var lang = LanguageBox.Selected(_defaultLang);
        if (lang is not null) s.DefaultTargetLanguage = lang.Code;

        var gamePrompt = PromptBox.Selected(_gamePrompt);
        if (gamePrompt is not null) s.GamePromptId = gamePrompt.Id;

        var bookPrompt = PromptBox.Selected(_bookPrompt);
        if (bookPrompt is not null) s.BookPromptId = bookPrompt.Id;

        try
        {
            s.Save();
            LoadFromSettings();
            _setStatus("Ustawienia zapisane.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Nie można zapisać ustawień: " + ex.Message, true);
        }
    }

    /// <summary>
    /// Shows exactly what went over the wire and what came back. Without this, "empty response"
    /// is a dead end for the user — the payload and the raw body answer it immediately.
    /// </summary>
    private async Task ShowDiagnostics()
    {
        Save();

        if (!Settings.Current.HasUsableCredentials)
        {
            UiKit.SetStatus(_diagText, "Najpierw wpisz klucz API.", true);
            return;
        }

        UiKit.SetStatus(_diagText, "Wysyłam próbne zapytanie…");
        try
        {
            using var client = new TranslationClient(Settings.Current, Settings.Current.ValidKeys());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));

            var payload = client.BuildPayload("test", "KEY_A,Hello");
            var message = await client.TestAsync(cts.Token);

            var report = new StringBuilder();
            report.AppendLine("=== ŻĄDANIE ===");
            report.AppendLine(payload.ToJsonString());
            report.AppendLine();
            report.AppendLine("=== WYNIK ===");
            report.AppendLine(message);
            report.AppendLine();
            report.AppendLine("=== SUROWA ODPOWIEDŹ ===");
            report.AppendLine(client.LastRawResponse.Length > 4000
                ? client.LastRawResponse[..4000] + "…"
                : client.LastRawResponse);

            AppInfo.WriteAtomic(Path.Combine(AppInfo.DataDir, "last-request.txt"), report.ToString());
            UiKit.SetStatus(_diagText, message, !message.StartsWith("Połączenie OK"),
                message.StartsWith("Połączenie OK"));

            Logger.Info("Diagnostyka zapisana: " + Path.Combine(AppInfo.DataDir, "last-request.txt"));
        }
        catch (Exception ex)
        {
            UiKit.SetStatus(_diagText, "Błąd diagnostyki: " + ex.Message, true);
        }
    }

    private void UpdateProviderHint()
    {
        var p = Provider.ById(Settings.Current.ProviderId);

        UiKit.SetStatus(_providerNote, T.S(p.Note));

        var keys = Settings.Current.ProviderKeys.GetValueOrDefault(p.Id) ?? new List<string>();
        if (p.KeyOptional)
            UiKit.SetStatus(_keyHint, T.S("Ten dostawca działa lokalnie — klucz nie jest potrzebny."), ok: true);
        else if (keys.Count == 0)
            UiKit.SetStatus(_keyHint, $"{T.S("Brak klucza dla")} {p.Display}.", true);
        else
            UiKit.SetStatus(_keyHint, T.Format("{0} klucz(e) zapisane dla {1}.", keys.Count, p.Display), ok: true);
    }

    private void OpenProviderKeyPage()
    {
        var p = Provider.ById(Settings.Current.ProviderId);
        if (p.KeyUrl.Length == 0)
        {
            _setStatus("Ten dostawca nie ma strony z kluczami (praca lokalna).", true);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = p.KeyUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _setStatus("Nie można otworzyć strony: " + ex.Message, true);
        }
    }

    private void ReloadPrompts()
    {
        var s = Settings.Current;
        PromptBox.Fill(_gamePrompt, "game", s.GamePromptId);
        PromptBox.Fill(_bookPrompt, "book", s.BookPromptId);
        _setStatus($"Wczytano prompty: {PromptCatalog.FilePath}", ok: true);
    }

    private async Task EditPromptsAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        var window = new PromptEditorWindow("both");
        await window.ShowDialog(owner);
        ReloadPrompts();
    }

    private async Task TestAsync()
    {
        Save();

        if (!Settings.Current.HasUsableCredentials)
        {
            UiKit.SetStatus(_testResult, "Najpierw wpisz klucz API.", true);
            return;
        }

        UiKit.SetStatus(_testResult, "Łączenie…");
        try
        {
            using var client = new TranslationClient(Settings.Current, Settings.Current.ValidKeys());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var message = await client.TestAsync(cts.Token);

            var ok = message.StartsWith("Połączenie OK", StringComparison.Ordinal);
            UiKit.SetStatus(_testResult, message, !ok, ok);
            _setStatus(ok ? "Połączenie z API działa." : "Test API nie powiódł się.", !ok, ok);
        }
        catch (Exception ex)
        {
            UiKit.SetStatus(_testResult, "Błąd: " + ex.Message, true);
            _setStatus("Test API nie powiódł się: " + ex.Message, true);
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            AppInfo.EnsureDirs();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppInfo.DataDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _setStatus("Nie można otworzyć folderu: " + ex.Message, true);
        }
    }

    private static int ParseInt(string? text, int fallback, int min, int max)
    {
        if (!int.TryParse(text?.Trim(), out var v)) return fallback;
        return Math.Clamp(v, min, max);
    }

    private static double ParseDouble(string? text, double fallback, double min, double max)
    {
        if (!double.TryParse(text?.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) &&
            !double.TryParse(text?.Trim(), out v))
            return fallback;
        return Math.Clamp(v, min, max);
    }
}
