using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Translapp.Core;
using Translapp.Core.Books;
using Translapp.Core.Game;

namespace Translapp.Views;

/// <summary>
/// "Tłumaczenie gry / moda" tab: pick a folder, scan it, choose files, translate with
/// the batch/resume behaviour of the original script, preview the result line by line.
///
/// Paths can be typed, picked with a dialog, or dropped from the desktop. Every switch and
/// path is written to <see cref="Settings"/> on change, so a restart lands on the same state.
/// </summary>
public sealed class GameView : UserControl
{
    private readonly StatusSink _setStatus;

    private readonly TextBox _folderBox = UiKit.Text("");
    private readonly TextBox _outputBox = UiKit.Text("");
    private readonly ComboBox _langBox = new() { MinWidth = 150 };
    private readonly ComboBox _srcLangBox = new() { MinWidth = 190 };
    // Fixed width and left alignment, exactly like the book tab. With MinWidth alone the
    // spinner stretches to the whole grid column, and that column is Auto — sized by a long
    // wrapping hint, which in an Auto column measures as one very wide line. The result was
    // a worker field running across the tab and painting over the prompt combo beside it.
    private readonly NumericUpDown _workers = new()
    {
        Minimum = 1, Maximum = Settings.MaxWorkers, Increment = 1, Value = 1, Width = 132,
        FormatString = "0", HorizontalAlignment = HorizontalAlignment.Left
    };
    private readonly ComboBox _promptBox = new() { MinWidth = 240 };
    private readonly CheckBox _subfolders = UiKit.Check("Podfoldery");
    private readonly CheckBox _skipTrivial = UiKit.Check("Pomiń linie bez tekstu");
    private readonly CheckBox _resume = UiKit.Check("Wznów przerwane");
    private readonly CheckBox _queueAll = UiKit.Check("Wszystkie pliki w kolejce");
    private readonly CheckBox _useMemory = UiKit.Check("Pamięć tłumaczeń (nie tłumacz ponownie)");
    private readonly ComboBox _profileBox = new() { MinWidth = 300 };
    private readonly TextBlock _profileInfo = UiKit.Dim("", 11);

    private List<GameProfile> _profiles = new();
    private GameProfile? _activeProfile;

    private readonly ListBox _filesList = new();
    private readonly TextBlock _scanInfo = UiKit.Dim("Wybierz katalog moda i kliknij „Skanuj”.");

    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100 };
    private readonly TextBlock _progressText = UiKit.Dim("");
    private readonly TextBlock _statsText = UiKit.Dim("");

    private readonly Button _scanButton;
    private readonly Button _startButton;
    private readonly Button _cancelButton;
    private readonly Button _previewButton;
    private readonly Button _clearProgressButton;

    private GameScanResult? _scan;
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>Translator of the running job; the preview window reads its live file list.</summary>
    private GameTranslator? _runningTranslator;

    /// <summary>Open preview window — reused instead of stacking a second one.</summary>
    private LinePreviewWindow? _livePreview;

    /// <summary>
    /// Files of the last job. Kept after it ends so cancelling does not blank an already open
    /// preview window.
    /// </summary>
    private IReadOnlyList<GameFile>? _lastFiles;
    private Button? _clearSource;
    private Button? _clearOutput;

    public GameView(StatusSink setStatus)
    {
        _setStatus = setStatus;

        _scanButton = UiKit.Button(T.S("Skanuj katalog"), () => _ = ScanAsync());
        _startButton = UiKit.Button("▶  " + T.S("Tłumacz"), () => _ = StartAsync(), accent: true);
        _cancelButton = UiKit.Button("■  " + T.S("Przerwij"), Cancel, danger: true);
        _previewButton = UiKit.Button(T.S("Podgląd pliku"), () => _ = PreviewAsync());
        _clearProgressButton = UiKit.Button(T.S("Wyczyść postęp"), ClearProgress);
        _cancelButton.IsEnabled = false;
        _previewButton.IsEnabled = false;

        Content = BuildLayout();
        RestoreState();

        BusyState.Changed += ApplyBusyState;
        ApplyBusyState();

        // Re-apply the visible texts when the interface language changes. The build methods
        // already run every literal through T.S, so a rebuild is the cheapest correct fix.
        // Post z priorytetem Background: przebudowa nie blokuje natychmiastowego odswiezenia
        // okna, wiec zmiana jezyka nie zacina UI. Wyjatek nie moze ubic programu.
        T.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Translapp.Core.CrashLog.Guard("Views/GameView.cs.ReapplyTexts", ReapplyTexts),
            Avalonia.Threading.DispatcherPriority.Background);

        // A folder remembered from the last session is scanned straight away, so the file
        // list is there when the program opens.
        if (Directory.Exists(_folderBox.Text)) _ = ScanAsync(silent: true);
    }

    private void RestoreState()
    {
        var s = Settings.Current;

        _folderBox.Text = s.LastGameFolder;
        _outputBox.Text = string.IsNullOrWhiteSpace(s.LastOutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Translapp")
            : s.LastOutputFolder;

        LanguageBox.Fill(_langBox, s.GameLanguage, s.DefaultTargetLanguage);
        LanguageBox.FillSource(_srcLangBox, string.IsNullOrWhiteSpace(s.GameSourceLanguage) ? s.SourceLanguage : s.GameSourceLanguage);
        PromptBox.Fill(_promptBox, "game", s.GamePromptId);

        _subfolders.IsChecked = s.GameSubfolders;
        _skipTrivial.IsChecked = s.GameSkipTrivial;
        _resume.IsChecked = s.GameResume;
        _queueAll.IsChecked = s.GameQueueAll;
        _useMemory.IsChecked = s.GameUseMemory;
        _workers.Value = Math.Clamp(s.GameWorkers, 1, Settings.MaxWorkers);
    }

    private Control BuildLayout()
    {
        // ---- source folder: drop area + clear + browse ----
        var browseFolder = UiKit.Button("Przeglądaj…", () => _ = PickFolderAsync(_folderBox));
        var source = DropTarget.PathField(_folderBox,
            "Przeciągnij folder moda tutaj (albo plik tekstowy z niego)",
            p => ApplySource(p), () => ClearSource(),
            DropTarget_PickSourceFolder,
            (browseFolder, 8));
        _clearSource = source.Clear;
        var sourceRow = source.Row;

        // ---- output folder: drop area + clear + browse + open ----
        var browseOutput = UiKit.Button("Przeglądaj…", () => _ = PickFolderAsync(_outputBox));
        var openOutput = UiKit.Button("Otwórz", OpenOutputFolder);
        var output = DropTarget.PathField(_outputBox,
            "Przeciągnij folder wynikowy tutaj",
            p => ApplyOutput(p), () => ClearOutput(),
            items => items.FirstOrDefault(Directory.Exists),
            (browseOutput, 8), (openOutput, 6));
        _clearOutput = output.Clear;
        var outputRow = output.Row;

        // ---- switches ----
        _subfolders.IsCheckedChanged += (_, _) => Track(() => Settings.Current.GameSubfolders = _subfolders.IsChecked == true);
        _skipTrivial.IsCheckedChanged += (_, _) => Track(() => Settings.Current.GameSkipTrivial = _skipTrivial.IsChecked == true);
        _resume.IsCheckedChanged += (_, _) => Track(() => Settings.Current.GameResume = _resume.IsChecked == true);
        _workers.ValueChanged += (_, _) =>
        {
            var v = (int)Math.Clamp(_workers.Value ?? 1, 1, Settings.MaxWorkers);
            Track(() => Settings.Current.GameWorkers = v);
        };
        _langBox.SelectionChanged += (_, _) => Track(() =>
        {
            var l = LanguageBox.Selected(_langBox);
            if (l is not null) Settings.Current.GameLanguage = l.Code;
        });
        _srcLangBox.SelectionChanged += (_, _) => Track(() =>
            Settings.Current.GameSourceLanguage = LanguageBox.SelectedCode(_srcLangBox));
        _promptBox.SelectionChanged += (_, _) => Track(() =>
        {
            var p = PromptBox.Selected(_promptBox);
            if (p is not null) Settings.Current.GamePromptId = p.Id;
        });

        var switches = new WrapPanel { Orientation = Orientation.Horizontal };
        switches.Children.Add(WithMargin(_subfolders, 0, 0, 18, 0));
        switches.Children.Add(WithMargin(_skipTrivial, 0, 0, 18, 0));
        switches.Children.Add(WithMargin(_resume, 0, 0, 18, 0));
        switches.Children.Add(WithMargin(_queueAll, 0, 0, 18, 0));
        switches.Children.Add(_useMemory);

        _queueAll.IsCheckedChanged += (_, _) => Track(() => Settings.Current.GameQueueAll = _queueAll.IsChecked == true);
        _useMemory.IsCheckedChanged += (_, _) => Track(() => Settings.Current.GameUseMemory = _useMemory.IsChecked == true);

        // ---- game profile ----
        // Nothing is hard-coded: every folder under Profiles/ with a profile.json appears in
        // the list. Choosing one swaps in that game's own role, rules and split settings.
        _profileBox.SelectionChanged += (_, _) => OnProfileSelected();
        _profileInfo.Margin = new Thickness(0, 2, 0, 0);
        var profileField = UiKit.FieldRow("Profil gry", 8, _profileBox,
            UiKit.Button("Odśwież", RefreshProfiles),
            UiKit.Button("Podgląd dzielenia…", ShowSplitPreview));
        RefreshProfiles();

        var editPrompts = UiKit.Button("Edytuj…", () => _ = EditPromptsAsync());
        editPrompts.VerticalAlignment = VerticalAlignment.Center;
        var promptField = UiKit.FieldRow("Prompt (zestaw instrukcji)", 8, _promptBox, editPrompts);

        var optionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        var srcField = UiKit.Field("Język źródłowy", _srcLangBox,
            "„wykryj automatycznie” = model rozpozna język sam");
        srcField.Margin = new Thickness(0, 0, 18, 0);
        optionRow.Children.Add(srcField);

        var langField = UiKit.Field("Język docelowy", _langBox);
        langField.Margin = new Thickness(0, 0, 18, 0);
        Grid.SetColumn(langField, 1);
        optionRow.Children.Add(langField);

        Grid.SetColumn(promptField, 2);
        optionRow.Children.Add(promptField);

        // No hint inside this field on purpose. The workers column is Auto, and a wrapping
        // TextBlock in an Auto column is measured at infinite width — it takes one very long
        // line and drags the whole column with it, which pushed the spinner across the tab and
        // painted it over the prompt combo. The hint goes below the row instead, where it can
        // wrap against the actual window width.
        var workersField = UiKit.Field("Pracownicy (1–50)", _workers);
        workersField.Margin = new Thickness(18, 0, 0, 0);
        Grid.SetColumn(workersField, 3);
        optionRow.ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto");
        optionRow.Children.Add(workersField);

        // Above ~10 the limit is the provider's, not the machine's: one API key at 50 workers
        // produces a queue of 429s. Said here so the raised maximum is not a trap.
        var workersHint = UiKit.Dim(
            "ile plików równolegle (maks. 50). Powyżej ~10 działa sensownie tylko przy wielu " +
            "kluczach — limit zapytań liczy się na klucz.", 11);
        workersHint.Margin = new Thickness(0, 2, 0, 0);

        var optionsCard = UiKit.Card(UiKit.Column(10,
            UiKit.Field("Katalog źródłowy (mod / gra)", sourceRow),
            UiKit.Field("Katalog wyjściowy", outputRow),
            profileField,
            _profileInfo,
            optionRow,
            workersHint,
            switches
        ));

        // ---- file list: fills the middle row ----
        _filesList.SelectionMode = SelectionMode.Multiple;

        var filesHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 0, 6) };
        var title = UiKit.H1("Pliki");
        title.VerticalAlignment = VerticalAlignment.Center;
        filesHeader.Children.Add(title);
        _scanInfo.Margin = new Thickness(12, 2, 0, 0);
        _scanInfo.VerticalAlignment = VerticalAlignment.Center;
        _scanInfo.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        Grid.SetColumn(_scanInfo, 1);
        filesHeader.Children.Add(_scanInfo);

        var filesButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _scanButton, _previewButton, _clearProgressButton }
        };

        var filesBody = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        filesBody.Children.Add(filesHeader);
        Grid.SetRow(_filesList, 1);
        filesBody.Children.Add(_filesList);
        Grid.SetRow(filesButtons, 2);
        filesBody.Children.Add(filesButtons);

        var filesCard = UiKit.Card(filesBody);

        var runCard = UiKit.Card(UiKit.Column(8,
            UiKit.Row(8, _startButton, _cancelButton),
            _progress,
            _progressText,
            _statsText
        ));

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(14)
        };
        grid.Children.Add(optionsCard);
        Grid.SetRow(filesCard, 1);
        filesCard.Margin = new Thickness(0, 10, 0, 0);
        grid.Children.Add(filesCard);
        Grid.SetRow(runCard, 2);
        runCard.Margin = new Thickness(0, 10, 0, 0);
        grid.Children.Add(runCard);

        // ScrollViewer, tak jak w Ustawieniach: przy otwartym panelu logu treść bywa wyższa
        // niż okno i bez przewijania przyciski zostają pod logiem.
        return new ScrollViewer
        {
            Content = grid,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0)
        };
    }

    private static Control WithMargin(Control c, double l, double t, double r, double b)
    {
        c.Margin = new Thickness(l, t, r, b);
        return c;
    }

    private void Track(Action change)
    {
        change();
        SettingsAutoSave.Touch();
    }

    /// <summary>A dropped folder is the source; a dropped text file means "its folder".</summary>
    private static string? DropTarget_PickSourceFolder(IEnumerable<string> items)
    {
        foreach (var p in items)
        {
            if (Directory.Exists(p)) return p;
        }
        foreach (var p in items)
        {
            if (File.Exists(p) && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(p);
        }
        return null;
    }

    private void ApplySource(string path)
    {
        string folder;
        if (Directory.Exists(path))
        {
            folder = path;
        }
        else if (File.Exists(path))
        {
            folder = Path.GetDirectoryName(path) ?? path;
        }
        else
        {
            return;
        }

        _folderBox.Text = folder;
        Track(() => Settings.Current.LastGameFolder = folder);

        UiKit.SetStatus(_scanInfo, $"Wczytano z przeciągnięcia: {Path.GetFileName(folder)}");
        _ = ScanAsync(silent: true);
    }

    private void ApplyOutput(string path)
    {
        if (!Directory.Exists(path)) return;
        _outputBox.Text = path;
        Track(() => Settings.Current.LastOutputFolder = path);
    }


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
            CrashLog.Write("Views.GameView.RefreshCounters", ex);
        }
    }

    // ---------------------------------------------------------------- game profile

    /// <summary>
    /// Fills the profile list from Presets/. A folder counts as a profile when it holds a
    /// profile.json OR a glossary/rules CSV — a preset set the user dropped in place is a
    /// profile too, just without the game-specific role and splitting.
    /// </summary>
    private void RefreshProfiles()
    {
        // Profiles live next to the presets: an EAW folder holds profile.json (the game
        // profile) and the usual glossary.csv / rules.csv. Discovered, never hard-coded —
        // adding a game means adding a folder.
        _profiles = GameProfile.LoadAll(PresetsRoot());

        var previous = _profileBox.SelectedItem as string;
        var names = new List<string> { T.S("(bez profilu)") };
        names.AddRange(_profiles.Select(p => p.Name));

        _profileBox.ItemsSource = names;

        // Restore by ID, not by name: the combo holds display names ("Star Wars: Empire at
        // War") while settings stores the id ("eaw") — comparing the two never matched, so
        // the profile was never restored after a restart and the tab always showed
        // "(bez profilu)".
        var stored = _profiles.FirstOrDefault(p => p.Id == Settings.Current.GameProfileId);

        // Nothing stored (a fresh install, or the folder was just dropped in): pick the first
        // profile instead of "(bez profilu)". Landing on an empty selection while profiles
        // exist looks like the program did not find them.
        var fallback = stored?.Name ?? _profiles.FirstOrDefault()?.Name;

        _profileBox.SelectedItem = names.FirstOrDefault(n => n == previous)
                                  ?? fallback
                                  ?? names[0];

        if (_profiles.Count == 0)
            UiKit.SetStatus(_profileInfo, T.S("Brak profili gier — utwórz Presets/<Nazwa>/profile.json"));
        else
            OnProfileSelected();

        // The name shown in the log is what makes a missing profile diagnosable: if the list
        // is empty at the user's machine, this line says so before any UI guesswork.
        Logger.Info(global::Translapp.T.Format("Profile gier: {0} ({1})",
            _profiles.Count, _profiles.Count == 0 ? "brak" : string.Join(", ", _profiles.Select(p => p.Id))));
    }

    /// <summary>
    /// Where the Presets folder lives. Profiles sit next to it, so both are found by the same
    /// search that already works for single-file publish (ProcessPath, not BaseDirectory).
    /// </summary>
    private static string PresetsRoot() => Presets.Root ?? AppContext.BaseDirectory;

    private void OnProfileSelected()
    {
        var name = _profileBox.SelectedItem as string;
        _activeProfile = _profiles.FirstOrDefault(p => p.Name == name);

        Track(() => Settings.Current.GameProfileId = _activeProfile?.Id ?? "");

        if (_activeProfile is null)
        {
            UiKit.SetStatus(_profileInfo, T.S("Brak profilu — używany jest prompt z listy poniżej."));
            return;
        }

        var p = _activeProfile;
        var tests = new List<string>();
        tests.Add(p.Split.Enabled ? $"dzielenie: tak (>{p.Split.EffectiveSplitOver} znaków, grup max {p.Split.MaxUnits}, znaków max {p.Split.MaxChars})" : "dzielenie: nie");
        if (p.HasGlossary) tests.Add("słownik");
        if (p.HasRules) tests.Add("reguły");
        if (p.BatchSize > 0) tests.Add($"partia {p.BatchSize}");

        UiKit.SetStatus(_profileInfo, $"{p.Name} — {string.Join(", ", tests)}");
        Logger.Info(global::Translapp.T.Format("Profil gry: {0} ({1})", p.Name, string.Join(", ", tests)));

        // The profile's prompt must win over whatever was selected in the prompt list.
        if (p.Role.Length > 0)
        {
            var matching = PromptCatalog.Load().FirstOrDefault(x => x.Role == p.Role);
            if (matching is not null) PromptBox.Fill(_promptBox, "game", matching.Id);
        }
    }

    /// <summary>Teksty dynamiczne: liczniki, ścieżki, statusy — nie są stałymi etykietami.</summary>
    private void RefreshCounters()
    {
        // ODŚWIEŻENIE LIST COMBOBOXÓW po zmianie języka: język źródłowy, docelowy i prompt.
        PromptBox.Fill(_promptBox, "game", Settings.Current.GamePromptId);
        LanguageBox.Fill(_langBox, Settings.Current.GameLanguage, Settings.Current.DefaultTargetLanguage);
        LanguageBox.FillSource(_srcLangBox,
            string.IsNullOrWhiteSpace(Settings.Current.GameSourceLanguage)
                ? Settings.Current.SourceLanguage
                : Settings.Current.GameSourceLanguage);
    }

    // ---------------------------------------------------------------- clearing

    private void ClearSource()
    {
        _folderBox.Text = "";
        _filesList.Items.Clear();
        _scan = null;
        Track(() => Settings.Current.LastGameFolder = "");
        UiKit.SetStatus(_scanInfo, "Katalog wyczyszczony.");
        _setStatus("Wyczyszczono katalog źródłowy.", ok: true);
    }

    private void ClearOutput()
    {
        _outputBox.Text = "";
        Track(() => Settings.Current.LastOutputFolder = "");
        _setStatus("Wyczyszczono katalog wyjściowy.", ok: true);
    }

    /// <summary>
    /// Destructive controls are disabled while a job runs. Cleared paths would leave the
    /// running job writing into a folder the user can no longer see, and "Wyczyść postęp"
    /// would delete the resume file the job is appending to.
    /// </summary>
    private void ApplyBusyState()
    {
        var busy = BusyState.IsBusy || _running;

        if (_clearSource is not null) _clearSource.IsEnabled = !busy;
        if (_clearOutput is not null) _clearOutput.IsEnabled = !busy;
        _clearProgressButton.IsEnabled = !busy;
        _scanButton.IsEnabled = !busy;
        _startButton.IsEnabled = !busy;

        // The switches and language choices define the run in progress, so they are frozen
        // until it ends — otherwise the same file would be translated under two settings.
        foreach (var c in new Control[]
                 {
                     _langBox, _srcLangBox, _subfolders, _skipTrivial, _resume, _promptBox,
                     _workers, _profileBox, _queueAll, _useMemory
                 })
        {
            c.IsEnabled = !busy;
        }

        // The preview stays available while a job runs: watching the lines fill in is the
        // whole point of it, and it was reachable only after the job ended.
        if (_scan is not null || _running) _previewButton.IsEnabled = true;
    }

    // ---------------------------------------------------------------- actions

    private async Task PickFolderAsync(TextBox target)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Wybierz katalog",
            AllowMultiple = false
        });

        if (folders.Count == 0) return;

        var path = folders[0].Path.LocalPath;
        target.Text = path;

        if (ReferenceEquals(target, _folderBox))
        {
            Track(() => Settings.Current.LastGameFolder = path);
            await ScanAsync();
        }
        else
        {
            Track(() => Settings.Current.LastOutputFolder = path);
        }
    }

    private TargetLanguage SelectedLanguage() =>
        LanguageBox.Selected(_langBox) ?? Settings.Current.GameLanguageResolved();

    private async Task ScanAsync(bool silent = false)
    {
        var folder = _folderBox.Text?.Trim() ?? "";
        if (!Directory.Exists(folder))
        {
            if (!silent) _setStatus("Katalog źródłowy nie istnieje.", true);
            return;
        }

        if (!silent)
        {
            Track(() =>
            {
                Settings.Current.LastGameFolder = folder;
                Settings.Current.LastOutputFolder = _outputBox.Text?.Trim() ?? "";
            });
        }

        _scanButton.IsEnabled = false;
        _filesList.Items.Clear();
        if (!silent) UiKit.SetStatus(_scanInfo, "Skanowanie…");

        try
        {
            var includeSub = _subfolders.IsChecked == true;
            var output = _outputBox.Text?.Trim() ?? "";
            _scan = await Task.Run(() => GameScanner.Scan(folder, includeSub, output));

            foreach (var f in _scan.Files)
                _filesList.Items.Add($"{f.Name}   —   {f.Count} linii");

            UiKit.SetStatus(_scanInfo,
                $"Znaleziono {_scan.Files.Count} plików, {_scan.TotalLines} linii " +
                $"({_scan.TotalTranslatable} z tekstem).");

            if (LanguageBox.IsAuto(_srcLangBox))
            {
                var sample = string.Join(" ", _scan.Files
                    .SelectMany(f => f.Lines.Take(60))
                    .Select(l => l.Text)
                    .Where(t => t.Length > 0)
                    .Take(200));

                var detected = LanguageDetect.Detect(sample);
                if (detected is not null)
                {
                    LanguageBox.FillSource(_srcLangBox, detected.Code);
                    Track(() => Settings.Current.GameSourceLanguage = detected.Code);
                    _setStatus($"Wykryty język źródłowy: {detected.Display} ({detected.Confidence:P0}).",
                        ok: true);
                }
            }

            if (!silent) _setStatus($"Zeskanowano: {_scan.Files.Count} plików.", ok: true);
        }
        catch (Exception ex)
        {
            UiKit.SetStatus(_scanInfo, "Błąd skanowania: " + ex.Message);
            if (!silent) _setStatus("Błąd skanowania: " + ex.Message, true);
        }
        finally
        {
            _scanButton.IsEnabled = true;
        }
    }

    private async Task EditPromptsAsync()
    {
        var window = new PromptEditorWindow("game");
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        await window.ShowDialog(owner);

        var previous = PromptBox.Selected(_promptBox)?.Id ?? Settings.Current.GamePromptId;
        PromptBox.Fill(_promptBox, "game", previous);
    }

    private async Task StartAsync()
    {
        if (_running) return;

        if (_scan is null || _scan.Files.Count == 0)
        {
            await ScanAsync();
            if (_scan is null || _scan.Files.Count == 0)
            {
                _setStatus("Brak plików do tłumaczenia.", true);
                return;
            }
        }

        var output = _outputBox.Text?.Trim() ?? "";
        if (output.Length == 0)
        {
            _setStatus("Wskaż katalog wyjściowy.", true);
            return;
        }

        if (!Settings.Current.HasUsableCredentials)
        {
            _setStatus("Brak klucza API — uzupełnij w zakładce Ustawienia.", true);
            return;
        }

        var selected = _filesList.SelectedItems?.OfType<string>().ToList() ?? new List<string>();
        var selectedPaths = new List<string>();
        foreach (var item in selected)
        {
            var file = _scan.Files.FirstOrDefault(f => item.StartsWith(f.Name + "   —", StringComparison.Ordinal));
            if (file is not null) selectedPaths.Add(file.Path);
        }

        var lang = SelectedLanguage();
        var promptId = PromptBox.Selected(_promptBox)?.Id ?? Settings.Current.GamePromptId;

        Track(() =>
        {
            Settings.Current.LastOutputFolder = output;
            Settings.Current.GamePromptId = promptId;
        });

        // The memory is opened before the job: it lives next to the output so it travels with
        // the translation. A mod update then costs only the changed lines.
        var memory = _useMemory.IsChecked == true ? TranslationMemory.Open(output) : null;

        var options = new GameJobOptions
        {
            Folder = _folderBox.Text!.Trim(),
            IncludeSubfolders = _subfolders.IsChecked == true,
            OutputFolder = output,
            TargetLanguage = lang.Code,
            Resume = _resume.IsChecked == true,
            OnlySelectedFiles = selectedPaths.Count > 0,
            SelectedPaths = selectedPaths,
            SkipNonTranslatable = _skipTrivial.IsChecked == true,
            PromptId = promptId,
            SourceLanguage = LanguageBox.SelectedCode(_srcLangBox),
            Workers = (int)Math.Clamp(_workers.Value ?? 1, 1, Settings.MaxWorkers),
            Profile = _activeProfile,
            Memory = memory,
            SingleQueue = _queueAll.IsChecked == true
        };

        _running = true;
        _startButton.IsEnabled = false;
        _cancelButton.IsEnabled = true;
        _progress.Value = 0;
        UiKit.SetStatus(_progressText, "Start…");
        _cts = new CancellationTokenSource();

        using var busy = BusyState.Enter("Tłumaczenie gry / moda");
        ApplyBusyState();

        try
        {
            // A profile brings its own glossary and rules. Without this the profile's
            // "słownik, reguły" would only be a caption: the job would read whatever is in
            // %APPDATA%, which on a fresh install is empty.
            var glossary = _activeProfile?.Folder is { Length: > 0 } folder
                ? Glossary.LoadFromFolder(folder)
                : Glossary.Load();

            var translator = new GameTranslator(Settings.Current, glossary);

            // Hand the translator over before the first request: the preview window reads its
            // live file list, and a window opened one second after Start must already see the
            // job (not just what is on disk).
            _runningTranslator = translator;
            _lastFiles = null;

            var report = new Progress<GameProgressReport>(p =>
            {
                _progress.Value = Math.Min(100, p.Percent);
                var line = $"{p.FileName} ({p.FileIndex}/{p.FileCount}) — {p.Current}/{p.Total} linii  •  " +
                           $"całość {p.Overall}/{p.OverallTotal} ({p.Percent:0.#}%)";

                UiKit.SetStatus(_progressText, line);
                _setStatus(line);
            });

            var result = await translator.RunAsync(options, report,
                partial => Dispatcher.UIThread.Post(() => ShowStats(partial)), _cts.Token);

            ShowStats(result);
            _progress.Value = 100;

            if (result.FromMemory > 0)
                Logger.Info(global::Translapp.T.Format(
                    "Pamięć tłumaczeń: {0} linii z pamięci, {1} wysłanych do modelu.",
                    result.FromMemory, result.Translated - result.FromMemory));

            if (result.FilesFailed > 0)
                _setStatus($"Gotowe z problemami: {result.Translated} linii, {result.FilesFailed} plików nieukończonych.", true);
            else if (result.FromMemory > 0)
                _setStatus($"Gotowe: {result.Translated} linii ({result.FromMemory} z pamięci) w {result.Duration.TotalMinutes:0.#} min.", ok: true);
            else
                _setStatus($"Gotowe: {result.Translated} linii w {result.Duration.TotalMinutes:0.#} min.", ok: true);
        }
        catch (OperationCanceledException)
        {
            _setStatus("Przerwano — postęp zapisany, można wznowić.", true);
        }
        catch (Exception ex)
        {
            Logger.Error("Tłumaczenie gry", ex);
            _setStatus("Błąd: " + ex.Message, true);
        }
        finally
        {
            // Close the memory before anything else: it holds an open file handle on the
            // output folder, and on Windows the folder cannot be renamed while that handle
            // is alive.
            memory?.Close();

            // Keep the file list: an open preview window must keep showing what was
            // translated after a cancel instead of going blank.
            _lastFiles ??= _runningTranslator?.LiveFiles;
            _runningTranslator = null;

            _running = false;
            _startButton.IsEnabled = true;
            _cancelButton.IsEnabled = false;
            _cts?.Dispose();
            _cts = null;
            ApplyBusyState();
        }
    }

    private void ShowStats(GameJobResult r)
    {
        var parts = new List<string>
        {
            $"pliki: {r.Files - r.FilesFailed}/{r.Files}",
            $"linie: {r.Translated}",
            $"niepewne: {r.Unsure}",
            $"błędy: {r.Failed}",
            $"pominięte: {r.Skipped}"
        };
        if (r.FromMemory > 0) parts.Add($"z pamięci: {r.FromMemory}");
        if (r.SplitLines > 0) parts.Add($"dzielone: {r.SplitLines}");
        if (r.Duration.TotalSeconds > 0)
            parts.Add($"czas: {r.Duration.TotalMinutes:0.#} min");

        UiKit.SetStatus(_statsText, string.Join("  •  ", parts));
    }

    // ---------------------------------------------------------------- split preview

    /// <summary>
    /// Shows what the splitting settings will do — to the settings, not to a line: how many
    /// lines the current scan has, how many exceed the limit, and how they would be cut into
    /// units and chunks. Measured on the real files instead of described in prose.
    /// </summary>
    private void ShowSplitPreview()
    {
        var split = _activeProfile?.Split;
        if (split is null)
        {
            _setStatus("Brak profilu — nie ma ustawień dzielenia do pokazania.", true);
            return;
        }

        var lines = _scan?.Files.SelectMany(f => f.Lines).ToList() ?? new List<TextLine>();
        if (lines.Count == 0)
        {
            _setStatus("Najpierw kliknij „Skanuj katalog” — podgląd liczy na prawdziwych plikach.", true);
            return;
        }

        var over = split.EffectiveSplitOver;
        var longLines = lines.Where(l => SentenceSplitter.NeedsSplit(l.Text, over)).ToList();
        var groups = longLines.Sum(l => SentenceSplitter.GroupSentences(l.Text, split.MaxUnit).Count);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Dzielenie zdań — {_activeProfile!.Name}");
        sb.AppendLine();
        sb.AppendLine($"dzielenie: {(split.Enabled ? "włączone" : "wyłączone")}");
        sb.AppendLine($"próg: linia dłuższa niż {over} znaków");
        sb.AppendLine($"grupa: max {split.MaxUnit} znaków");
        sb.AppendLine($"zapytanie: max {split.MaxChars} znaków, max {split.MaxUnits} grup");
        sb.AppendLine();
        sb.AppendLine($"linie w skanie: {lines.Count}");
        sb.AppendLine($"do podzielenia: {longLines.Count} ({100.0 * longLines.Count / Math.Max(1, lines.Count):0.#}%)");
        sb.AppendLine($"grup po podziale: {groups}");
        sb.AppendLine();

        if (longLines.Count > 0)
        {
            sb.AppendLine("przykład (pierwsza długa linia):");
            var first = longLines[0];
            var cut = SentenceSplitter.GroupSentences(first.Text, split.MaxUnit);
            sb.AppendLine($"  {first.Key} — {first.Text.Length} znaków → {cut.Count} grup");
            for (var i = 0; i < Math.Min(3, cut.Count); i++)
                sb.AppendLine($"    [{i + 1}] {cut[i][..Math.Min(90, cut[i].Length)]}…");
        }

        Logger.Info(sb.ToString());

        // The same summary goes to the user, without forcing them into the log panel.
        var tsc = TopLevel.GetTopLevel(this) as Window;
        if (tsc is null)
        {
            _setStatus($"Dzielenie zdań: {longLines.Count} z {lines.Count} linii do podziału, {groups} grup.");
            return;
        }

        _setStatus($"Dzielenie zdań: {longLines.Count} z {lines.Count} linii do podziału, {groups} grup.", ok: true);
    }

    private void Cancel()
    {
        _cts?.Cancel();
        _setStatus("Przerywanie…");
    }

    /// <summary>Public stop hook used by the tray menu and the close confirmation.</summary>
    public void CancelJob()
    {
        if (_cts is null) return;
        _cts.Cancel();
        _setStatus("Przerywanie tłumaczenia gry…");
    }

    private void OpenOutputFolder()
    {
        var path = _outputBox.Text?.Trim() ?? "";
        if (!Directory.Exists(path))
        {
            _setStatus("Katalog wyjściowy jeszcze nie istnieje.", true);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _setStatus("Nie można otworzyć katalogu: " + ex.Message, true);
        }
    }

    private async Task PreviewAsync()
    {
        // Already open: bring it to the front instead of stacking windows.
        if (_livePreview is not null)
        {
            _livePreview.Activate();
            return;
        }

        // A running job has its own live file list, already carrying what was translated —
        // the preview then follows the job. Without a job the scan is the source and the
        // window is a plain dialog.
        var live = _runningTranslator?.LiveFiles ?? _lastFiles;

        var file = PickPreviewFile(live);
        if (file is null)
        {
            _setStatus("Brak pliku do podglądu.", true);
            return;
        }

        var lang = SelectedLanguage();
        var output = Path.Combine(_outputBox.Text?.Trim() ?? "", file.Stem + "_" + lang.Code.ToUpperInvariant() + ".txt");

        var rows = new List<LinePreviewRow>();
        var translated = live is null && File.Exists(output)
            ? File.ReadLines(output).ToList()
            : new List<string>();

        for (var i = 0; i < file.Lines.Count; i++)
        {
            var l = file.Lines[i];
            var result = i < translated.Count ? translated[i] : "";
            var comma = result.IndexOf(',');
            var resultText = comma < 0 ? "" : result[(comma + 1)..];

            rows.Add(new LinePreviewRow
            {
                Number = i + 1,
                Key = l.Key,
                Source = l.Text,
                Result = resultText,
                State = result.Length == 0 ? "—" : resultText.Length == 0 ? "pusta" : "OK",
                HasTranslation = result.Length > 0 && resultText.Length > 0
            });
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        var window = new LinePreviewWindow(file.Name, rows);
        _livePreview = window;
        window.Closed += (_, _) => _livePreview = null;

        if (live is not null)
        {
            // Live: on every tick the window re-reads the translator's lines and updates only
            // the rows that changed. Same mechanism the book tab uses.
            window.EnableLive(all =>
            {
                var files = _runningTranslator?.LiveFiles ?? _lastFiles;
                var current = PickPreviewFile(files);
                if (current is null) return;

                for (var i = 0; i < all.Count && i < current.Lines.Count; i++)
                {
                    var l = current.Lines[i];
                    all[i].Result = l.Translated;
                    all[i].HasTranslation = l.Translated.Length > 0;
                    all[i].State = l.Failed ? "błąd"
                        : l.Translated.Length > 0 ? "OK"
                        : l.Skipped ? "—"
                        : "w toku";
                }
            });

            // Non-modal, so the user can keep watching while the job runs.
            window.Show(owner);
        }
        else
        {
            await window.ShowDialog(owner);
        }
    }

    /// <summary>
    /// Which file the preview shows: the one selected in the list, or the first of the job.
    /// The list holds formatted rows ("Name   —   N linii"), so the name is matched by prefix.
    /// </summary>
    private GameFile? PickPreviewFile(IReadOnlyList<GameFile>? files)
    {
        if (files is null || files.Count == 0) return null;

        var selected = _filesList.SelectedItems?.OfType<string>().FirstOrDefault();
        if (selected is not null)
        {
            var byName = files.FirstOrDefault(f => selected.StartsWith(f.Name + "   —", StringComparison.Ordinal));
            if (byName is not null) return byName;
        }

        return files[0];
    }

    private void ClearProgress()
    {
        try
        {
            var source = _folderBox.Text?.Trim() ?? "";
            if (source.Length == 0) return;

            var output = _outputBox.Text?.Trim() ?? "";
            var removed = 0;
            foreach (var job in JobProgress.All().Where(j => j.Kind == "game"))
            {
                if (job.SourcePath.StartsWith(source, StringComparison.OrdinalIgnoreCase))
                {
                    JobProgress.Delete(job);
                    removed++;
                }
            }

            // The output file has to go too, otherwise a resume would trust a stale prefix.
            if (_scan is not null)
            {
                var lang = SelectedLanguage();
                foreach (var f in _scan.Files)
                {
                    var path = Path.Combine(output, f.Stem + "_" + lang.Code.ToUpperInvariant() + ".txt");
                    if (File.Exists(path)) File.Delete(path);
                }
            }

            _setStatus($"Usunięto stan {removed} plików. Tłumaczenie zacznie się od początku.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Nie można wyczyścić postępu: " + ex.Message, true);
        }
    }
}
