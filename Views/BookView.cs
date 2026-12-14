using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Translapp.Core;
using Translapp.Core.Books;

namespace Translapp.Views;

/// <summary>
/// "Tłumaczenie książki (EPUB)" tab: pick a file (or drop it), pick a language, press start.
/// Paragraphs are translated with resume support; at the end the EPUB is rebuilt with the
/// original structure, styles, images and table of contents.
///
/// Every control writes its state to <see cref="Settings"/> on change, so closing the
/// program and starting it again lands on exactly the same tab, file and options.
/// </summary>
public sealed class BookView : UserControl
{
    private readonly StatusSink _setStatus;

    private readonly TextBox _epubBox = UiKit.Text("");
    private readonly TextBox _outputBox = UiKit.Text("");
    private readonly ComboBox _langBox = new() { MinWidth = 150 };
    private readonly ComboBox _srcLangBox = new() { MinWidth = 190 };
    private readonly NumericUpDown _workers = new()
    {
        Minimum = 1, Maximum = Settings.MaxWorkers, Increment = 1, Value = 1, Width = 132,
        FormatString = "0", HorizontalAlignment = HorizontalAlignment.Left
    };
    private readonly ComboBox _promptBox = new() { MinWidth = 250 };
    private readonly ComboBox _proofPromptBox = new() { MinWidth = 250 };
    private readonly CheckBox _resume = UiKit.Check("Wznów przerwane");
    private readonly CheckBox _proofread = UiKit.Check("Korekta gramatyki");
    private readonly CheckBox _markTitle = UiKit.Check("Oznacz tytuł jako tłumaczenie");
    private readonly CheckBox _skipTrivial = UiKit.Check("Pomiń akapity bez liter");

    private readonly TextBlock _bookInfo = UiKit.Dim("Wybierz plik EPUB — możesz też przeciągnąć go z pulpitu.");
    private readonly TextBlock _progressText = UiKit.Dim("");
    private readonly TextBlock _statsText = UiKit.Dim("");
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100 };

    private Button _startButton = null!;
    private Button _cancelButton = null!;
    private Button _previewButton = null!;
    private Button _openResultButton = null!;

    private CancellationTokenSource? _cts;
    private bool _running;
    private string _lastResult = "";
    private bool _loaded;
    private Button? _clearEpub;
    private Button? _clearOutput;
    private BookTranslator? _runningTranslator;
    private LinePreviewWindow? _livePreview;

    /// <summary>
    /// Blocks of the last (running or cancelled) job. Kept after the job ends so the paragraph
    /// window still shows what was translated — before this, cancelling dropped the source and
    /// the open window froze with an empty translation column.
    /// </summary>
    private IReadOnlyList<BookBlock>? _lastBlocks;

    public BookView(StatusSink setStatus)
    {
        _setStatus = setStatus;

        Content = BuildLayout();
        RestoreState();
        _loaded = true;

        BusyState.Changed += ApplyBusyState;
        ApplyBusyState();

        // Re-apply the visible texts when the interface language changes. The build methods
        // already run every literal through T.S, so a rebuild is the cheapest correct fix.
        // Post z priorytetem Background: przebudowa nie blokuje natychmiastowego odswiezenia
        // okna, wiec zmiana jezyka nie zacina UI. Wyjatek nie moze ubic programu.
        T.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Translapp.Core.CrashLog.Guard("Views/BookView.cs.ReapplyTexts", ReapplyTexts),
            Avalonia.Threading.DispatcherPriority.Background);

        if (File.Exists(_epubBox.Text)) _ = LoadInfoAsync();
    }

    private void RestoreState()
    {
        var s = Settings.Current;

        _epubBox.Text = s.LastEpubFile;
        _outputBox.Text = s.BookOutputFolder;
        LanguageBox.Fill(_langBox, s.BookLanguage, s.DefaultTargetLanguage);
        LanguageBox.FillSource(_srcLangBox, string.IsNullOrWhiteSpace(s.BookSourceLanguage) ? s.SourceLanguage : s.BookSourceLanguage);
        PromptBox.Fill(_promptBox, "book", s.BookPromptId);
        PromptBox.Fill(_proofPromptBox, "proof", s.ProofreadPromptId);

        _resume.IsChecked = s.BookResume;
        _proofread.IsChecked = s.BookProofread;
        _markTitle.IsChecked = s.BookMarkTitle;
        _skipTrivial.IsChecked = s.BookSkipTrivial;
        _workers.Value = Math.Clamp(s.BookWorkers, 1, Settings.MaxWorkers);
    }

    private Control BuildLayout()
    {
        // ---- source file: drop area + clear + browse ----
        var browse = UiKit.Button("Przeglądaj…", () => _ = PickEpubAsync());
        var source = DropTarget.PathField(_epubBox, "Przeciągnij plik .epub tutaj",
            p => ApplyEpub(p), ClearEpub, DropTarget_PickEpub, (browse, 8));
        _clearEpub = source.Clear;
        var sourceRow = source.Row;

        // ---- output folder: drop area + clear + browse ----
        var browseOut = UiKit.Button("Przeglądaj…", () => _ = PickOutputFolderAsync());
        var output = DropTarget.PathField(_outputBox, "Przeciągnij folder wynikowy tutaj",
            p => ApplyOutputFolder(p), ClearOutput, items => items.FirstOrDefault(Directory.Exists), (browseOut, 8));
        _clearOutput = output.Clear;
        var outputRow = output.Row;

        _resume.IsCheckedChanged += (_, _) => Track(() => Settings.Current.BookResume = _resume.IsChecked == true);
        _proofread.IsCheckedChanged += (_, _) => Track(() => Settings.Current.BookProofread = _proofread.IsChecked == true);
        _markTitle.IsCheckedChanged += (_, _) => Track(() => Settings.Current.BookMarkTitle = _markTitle.IsChecked == true);
        _skipTrivial.IsCheckedChanged += (_, _) => Track(() => Settings.Current.BookSkipTrivial = _skipTrivial.IsChecked == true);
        _workers.ValueChanged += (_, _) =>
        {
            var v = (int)Math.Clamp(_workers.Value ?? 1, 1, Settings.MaxWorkers);
            Track(() => Settings.Current.BookWorkers = v);
        };
        _langBox.SelectionChanged += (_, _) => Track(() =>
        {
            var l = LanguageBox.Selected(_langBox);
            if (l is not null) Settings.Current.BookLanguage = l.Code;
        });
        _srcLangBox.SelectionChanged += (_, _) => Track(() =>
            Settings.Current.BookSourceLanguage = LanguageBox.SelectedCode(_srcLangBox));
        _promptBox.SelectionChanged += (_, _) => Track(() =>
        {
            var p = PromptBox.Selected(_promptBox);
            if (p is not null) Settings.Current.BookPromptId = p.Id;
        });
        _proofPromptBox.SelectionChanged += (_, _) => Track(() =>
        {
            var p = PromptBox.Selected(_proofPromptBox);
            if (p is not null) Settings.Current.ProofreadPromptId = p.Id;
        });

        // The correction prompt only matters when the correction pass is enabled.
        _proofread.IsCheckedChanged += (_, _) => _proofPromptBox.IsEnabled = _proofread.IsChecked == true;

        // Switches sit in two rows so nothing is squeezed at a small window width.
        var switches = new WrapPanel { Orientation = Orientation.Horizontal, ItemWidth = 215, Margin = new Thickness(0, 0, 0, 0) };
        switches.Children.Add(_resume);
        switches.Children.Add(_proofread);
        switches.Children.Add(_markTitle);
        switches.Children.Add(_skipTrivial);

        var card = UiKit.Card(UiKit.Column(10,
            UiKit.Field("Plik EPUB", sourceRow),
            UiKit.Field("Katalog wynikowy", outputRow),
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
                Children =
                {
                    WithMargin(UiKit.Field("Język źródłowy", _srcLangBox,
                        "„wykryj automatycznie” każe modelowi rozpoznać język; wybierz ręcznie, jeśli wykryje źle"),
                        0, 0, 18, 0),
                    WithColumn(WithMargin(UiKit.Field("Język docelowy", _langBox), 0, 0, 18, 0), 1),
                    WithColumn(UiKit.Field("Pracownicy (1–50)", _workers,
                        WorkersHint), 2)
                }
            },
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { PromptField() }
            },
            switches,
            UiKit.FieldRow("Prompt korekty gramatyki", 8, _proofPromptBox,
                UiKit.Button("Edytuj…", () => _ = EditPromptsAsync("proof"))),
            UiKit.Dim("„Oznacz tytuł jako tłumaczenie” dopisuje do tytułu książki słowo „tłumaczenie” " +
                      "w języku docelowym (np. „Übersetzung” dla niemieckiego), żeby w czytniku odróżnić " +
                      "przetłumaczony plik od oryginału. Nie zmienia treści książki."),
            _bookInfo
        ));

        _startButton = UiKit.Button("▶  " + T.S("Tłumacz książkę"), () => _ = StartAsync(), accent: true);
        _cancelButton = UiKit.Button("■  " + T.S("Przerwij"), Cancel, danger: true);
        _previewButton = UiKit.Button(T.S("Pokaż akapity"), () => _ = PreviewAsync());
        _openResultButton = UiKit.Button(T.S("Otwórz wynik"), OpenResult);
        _cancelButton.IsEnabled = false;
        _previewButton.IsEnabled = false;
        _openResultButton.IsEnabled = false;

        var runCard = UiKit.Card(UiKit.Column(8,
            UiKit.Row(10, _startButton, _cancelButton, _previewButton, _openResultButton),
            _progress,
            _progressText,
            _statsText
        ));

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(14) };
        grid.Children.Add(card);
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

    /// <summary>
    /// The hint appears under the worker field and has to answer the obvious question about
    /// the raised limit: "can I just set 50?". NO for a single key — the provider counts
    /// requests per key, so one key at 50 workers is a queue of 429s, not speed. The honest
    /// advice is many keys or a low number.
    /// </summary>
    private static string WorkersHint =>
        "ile ZAPYTAŃ równolegle (maks. 50); akapitów w zapytaniu = „Fragmentów na żądanie”. " +
        "Powyżej ~10 działa sensownie tylko przy wielu kluczach — dostawca liczy limit na klucz, " +
        "a przy jednym kluczu 50 równoległych zapytań skończy się serią błędów 429.";

    private Control PromptField()
    {
        var edit = UiKit.Button("Edytuj…", () => _ = EditPromptsAsync());
        edit.VerticalAlignment = VerticalAlignment.Center;

        var field = UiKit.FieldRow("Prompt (zestaw instrukcji)", 8, _promptBox, edit);
        return field;
    }

    /// <summary>
    /// Places a control in a grid column. Forgetting this once put the target-language
    /// combo on top of the source-language combo, which looked like a missing field.
    /// </summary>
    private static Control WithColumn(Control c, int column)
    {
        Grid.SetColumn(c, column);
        return c;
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

    private static string? DropTarget_PickEpub(IEnumerable<string> items) =>
        items.FirstOrDefault(p => File.Exists(p) && p.EndsWith(".epub", StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- state changes from drops

    private void ApplyEpub(string path)
    {
        if (!File.Exists(path)) return;

        _epubBox.Text = path;
        Track(() => Settings.Current.LastEpubFile = path);

        // Dropped a book from another folder: the output folder follows it unless the user
        // already pointed at a different one.
        var dir = Path.GetDirectoryName(path) ?? "";
        if (string.IsNullOrWhiteSpace(_outputBox.Text) ||
            string.Equals(_outputBox.Text!.Trim(), Path.GetDirectoryName(Settings.Current.LastEpubFile) ?? "", StringComparison.OrdinalIgnoreCase))
        {
            _outputBox.Text = dir;
            Track(() => Settings.Current.BookOutputFolder = dir);
        }

        UiKit.SetStatus(_bookInfo, $"Wczytano z przeciągnięcia: {Path.GetFileName(path)}");
        _ = LoadInfoAsync();
    }

    private void ApplyOutputFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        _outputBox.Text = path;
        Track(() => Settings.Current.BookOutputFolder = path);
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
            CrashLog.Write("Views.BookView.RefreshCounters", ex);
        }
    }

    /// <summary>Teksty dynamiczne: liczniki, ścieżki, statusy — nie są stałymi etykietami.</summary>
    private void RefreshCounters()
    {
        // ODŚWIEŻENIE LIST COMBOBOXÓW po zmianie języka: prompty i języki.
        PromptBox.Fill(_promptBox, "book", Settings.Current.BookPromptId);
        PromptBox.Fill(_proofPromptBox, "proof", Settings.Current.ProofreadPromptId);
        LanguageBox.Fill(_langBox, Settings.Current.BookLanguage, Settings.Current.DefaultTargetLanguage);
        LanguageBox.FillSource(_srcLangBox,
            string.IsNullOrWhiteSpace(Settings.Current.BookSourceLanguage)
                ? Settings.Current.SourceLanguage
                : Settings.Current.BookSourceLanguage);
    }

    // ---------------------------------------------------------------- clearing

    private void ClearEpub()
    {
        _epubBox.Text = "";
        _lastResult = "";
        _openResultButton.IsEnabled = false;
        _previewButton.IsEnabled = false;
        UiKit.SetStatus(_bookInfo, "Plik wyczyszczony. Wybierz EPUB — możesz też przeciągnąć go z pulpitu.");
        Track(() => Settings.Current.LastEpubFile = "");
        _setStatus("Wyczyszczono plik EPUB.", ok: true);
    }

    private void ClearOutput()
    {
        _outputBox.Text = "";
        Track(() => Settings.Current.BookOutputFolder = "");
        _setStatus("Wyczyszczono katalog wynikowy.", ok: true);
    }

    /// <summary>
    /// Same rule as the game tab: no clearing paths while a job is running. The job holds
    /// the output path internally, so wiping the field would only hide where the file goes.
    /// </summary>
    private void ApplyBusyState()
    {
        var busy = BusyState.IsBusy || _running;

        if (_clearEpub is not null) _clearEpub.IsEnabled = !busy;
        if (_clearOutput is not null) _clearOutput.IsEnabled = !busy;
        _startButton.IsEnabled = !busy;

        // Everything that decides HOW the job runs is locked while it runs. Changing the
        // model or the languages mid-book would leave the file half translated one way and
        // half another, with nothing on screen saying so.
        foreach (var c in new Control[]
                 {
                     _langBox, _srcLangBox, _proofread, _markTitle, _skipTrivial, _resume,
                     _promptBox, _workers, _proofPromptBox
                 })
        {
            c.IsEnabled = !busy;
        }
    }

    // ---------------------------------------------------------------- actions

    private async Task PickEpubAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Wybierz książkę",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("EPUB") { Patterns = new[] { "*.epub" } },
                new FilePickerFileType("Wszystkie pliki") { Patterns = new[] { "*" } }
            }
        });

        if (files.Count == 0) return;
        ApplyEpub(files[0].Path.LocalPath);
    }

    private async Task PickOutputFolderAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Katalog wynikowy",
            AllowMultiple = false
        });

        if (folders.Count == 0) return;
        ApplyOutputFolder(folders[0].Path.LocalPath);
    }

    private async Task EditPromptsAsync(string mode = "book")
    {
        var window = new PromptEditorWindow(mode);
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        await window.ShowDialog(owner);

        // Reload and keep the previous selection when it still exists.
        var previous = PromptBox.Selected(_promptBox)?.Id ?? Settings.Current.BookPromptId;
        PromptBox.Fill(_promptBox, "book", previous);
        PromptBox.Fill(_proofPromptBox, "proof", Settings.Current.ProofreadPromptId);
    }

    private async Task LoadInfoAsync()
    {
        var path = _epubBox.Text?.Trim() ?? "";
        if (!File.Exists(path))
        {
            UiKit.SetStatus(_bookInfo, "Plik nie istnieje.");
            _previewButton.IsEnabled = false;
            return;
        }

        try
        {
            var info = await Task.Run(() =>
            {
                using var book = EpubBook.Open(path);

                // Sample the body, not the metadata: PDF conversions often carry a wrong
                // <dc:language> ("en" on a Polish book), and the text is the honest witness.
                var sample = string.Join(" ", book.Blocks.Skip(2).Take(40).Select(b => b.ReadableTemplate));
                var detected = LanguageDetect.Detect(sample);
                return (book.Documents.Count, book.Blocks.Count, book.Title, book.Language, detected);
            });

            var metaLang = info.Item4;
            var detected = info.Item5;

            // "auto" means: show what we found, but keep the field editable.
            if (LanguageBox.IsAuto(_srcLangBox) && detected is not null)
            {
                LanguageBox.FillSource(_srcLangBox, detected.Code);
                Track(() => Settings.Current.BookSourceLanguage = detected.Code);
                _setStatus(T.Format("Wykryty język źródłowy: {0} ({1}). Możesz go zmienić powyżej.",
                           detected.Display, detected.Confidence.ToString("P0")), ok: true);
            }

            var langNote = detected is not null
                ? T.Format("wykryty: {0}", detected.Display)
                : (metaLang.Length > 0 ? T.Format("z metadanych: {0}", metaLang) : T.S("nie wykryto"));

            UiKit.SetStatus(_bookInfo,
                T.Format("„{0}” — {1} dokumentów, {2} akapitów, język źródłowy: {3}",
                    info.Item3.Length > 0 ? info.Item3 : Path.GetFileNameWithoutExtension(path),
                    info.Item1, info.Item2, langNote));

            _previewButton.IsEnabled = true;

            var resume = JobProgress.Find("epub", path);
            if (resume is { Completed: false, NextUnit: > 0 })
            {
                UiKit.SetStatus(_bookInfo, _bookInfo.Text + $"  •  przerwane na {resume.ProgressText}");
                if (_loaded) _setStatus(T.Format("Ta książka jest przerwana na {0} — „Tłumacz” wznowi ją.", resume.ProgressText));
            }

            if (detected is not null && metaLang.Length >= 2 &&
                !detected.Code.Equals(metaLang[..2], StringComparison.OrdinalIgnoreCase))
            {
                Logger.Warn(T.Format("Metadane EPUB podają język „{0}”, ale tekst wygląda na {1}. Używam wykrytego — sprawdź pole „Język źródłowy”.", metaLang, detected.Display));
            }

            _lastResult = "";
            _openResultButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            UiKit.SetStatus(_bookInfo, "Nie można otworzyć EPUB: " + ex.Message);
            _previewButton.IsEnabled = false;
        }
    }

    private async Task StartAsync()
    {
        if (_running) return;

        var path = _epubBox.Text?.Trim() ?? "";
        if (!File.Exists(path))
        {
            _setStatus("Wskaż istniejący plik EPUB.", true);
            return;
        }

        if (!Settings.Current.HasUsableCredentials)
        {
            _setStatus("Brak klucza API — uzupełnij w zakładce Ustawienia.", true);
            return;
        }

        var lang = LanguageBox.Selected(_langBox) ?? Settings.Current.BookLanguageResolved();

        var outDir = _outputBox.Text?.Trim() ?? "";
        if (outDir.Length == 0)
        {
            outDir = Path.GetDirectoryName(path) ?? "";
            _outputBox.Text = outDir;
            Track(() => Settings.Current.BookOutputFolder = outDir);
        }

        Directory.CreateDirectory(outDir);
        var outPath = Path.Combine(outDir,
            Path.GetFileNameWithoutExtension(path) + "_" + lang.Code.ToUpperInvariant() + ".epub");

        var promptId = PromptBox.Selected(_promptBox)?.Id ?? Settings.Current.BookPromptId;
        Track(() => Settings.Current.BookPromptId = promptId);

        var options = new BookJobOptions
        {
            EpubPath = path,
            OutputPath = outPath,
            TargetLanguage = lang.Code,
            Resume = _resume.IsChecked == true,
            Proofread = _proofread.IsChecked == true,
            MarkTitle = _markTitle.IsChecked == true,
            SkipNonTranslatable = _skipTrivial.IsChecked == true,
            PromptId = promptId,
            SourceLanguage = LanguageBox.SelectedCode(_srcLangBox),
            Workers = (int)Math.Clamp(_workers.Value ?? 1, 1, Settings.MaxWorkers),
            ProofreadPromptId = PromptBox.Selected(_proofPromptBox)?.Id ?? Settings.Current.ProofreadPromptId
        };

        _running = true;
        _startButton.IsEnabled = false;
        _cancelButton.IsEnabled = true;
        _progress.Value = 0;
        UiKit.SetStatus(_progressText, "Start…");
        _cts = new CancellationTokenSource();

        using var busy = BusyState.Enter("Tłumaczenie książki");
        ApplyBusyState();

        try
        {
            var translator = new BookTranslator(Settings.Current, Glossary.Load());
            _runningTranslator = translator;
            _lastBlocks = null;
            var report = new Progress<BookProgressReport>(p =>
            {
                _progress.Value = Math.Min(100, p.Percent);
                var chapter = p.Chapter.Length > 0 ? "  •  " + p.Chapter : "";
                var line = $"{p.Stage}: {p.Current}/{p.Total} ({p.Percent:0.#}%){chapter}";

                UiKit.SetStatus(_progressText, line);

                // Also in the shell's bottom bar: the user watches that line, and a job that
                // only updates its own tab looks frozen when the tab is scrolled away.
                _setStatus(line);
            });

            var runTask = translator.RunAsync(options, report, _cts.Token);

            // Grab the block list as soon as the job exposes it (it is set at the very start),
            // so a cancel keeps the data for the preview.
            _ = Task.Run(async () =>
            {
                for (var i = 0; i < 100 && _lastBlocks is null; i++)
                {
                    var live = translator.LiveBlocks;
                    if (live is not null) { _lastBlocks = live; return; }
                    await Task.Delay(50).ConfigureAwait(false);
                }
            });

            var result = await runTask;

            ShowStats(result);

            // The bar must show the real state: a cancelled or failed job is NOT 100%.
            var donePercent = result.Blocks <= 0 ? 0 : 100.0 * result.Translated / result.Blocks;
            _progress.Value = Math.Clamp(donePercent, 0, 100);
            _lastResult = outPath;
            _openResultButton.IsEnabled = result.Ok;

            if (translator.StopReason is { Length: > 0 } stop)
            {
                // Fatal API error: the job stopped on purpose, postęp jest zapisany.
                _setStatus($"Zatrzymano: {stop} Postęp zapisany — po naprawie wznów tłumaczenie.", true);
                UiKit.SetStatus(_progressText,
                    $"Zatrzymano po {result.Translated}/{result.Blocks} akapitach. {stop}");
            }
            else if (!result.Ok)
                _setStatus("Nie udało się ukończyć tłumaczenia — szczegóły w logu.", true);
            else if (result.Failed > 0)
                _setStatus($"EPUB zapisany, ale {result.Failed} akapitów nie zostało przetłumaczonych — wznów, aby dokończyć.", true);
            else
                _setStatus($"Gotowe: {Path.GetFileName(outPath)}", ok: true);
        }
        catch (OperationCanceledException)
        {
            // Report the real state instead of leaving the bar at whatever it was.
            var blocks = _lastBlocks;
            var done = blocks?.Count(b => b.Translated.Length > 0) ?? 0;
            var total = blocks?.Count ?? 0;

            _progress.Value = total <= 0 ? 0 : Math.Clamp(100.0 * done / total, 0, 100);
            UiKit.SetStatus(_progressText, $"Przerwano: {done}/{total} akapitów ({_progress.Value:0.#}%)");
            _setStatus($"Przerwano — {done} z {total} akapitów zapisane, można wznowić.", true);
        }
        catch (Exception ex)
        {
            Logger.Error("Tłumaczenie książki", ex);
            _setStatus("Błąd: " + ex.Message, true);
        }
        finally
        {
            _running = false;
            // _lastBlocks is intentionally NOT cleared: the paragraph window must keep showing
            // what was translated when the job was cancelled.
            _runningTranslator = null;
            _startButton.IsEnabled = true;
            _cancelButton.IsEnabled = false;
            _cts?.Dispose();
            _cts = null;
            ApplyBusyState();
        }
    }

    private void ShowStats(BookJobResult r)
    {
        var parts = new List<string>
        {
            $"akapity: {r.Translated}/{r.Blocks}",
            $"niepewne: {r.Unsure}",
            $"błędy: {r.Failed}"
        };
        if (r.FormattingLost > 0) parts.Add($"bez formatowania: {r.FormattingLost}");
        if (r.Duration.TotalSeconds > 0) parts.Add($"czas: {r.Duration.TotalMinutes:0.#} min");

        UiKit.SetStatus(_statsText, string.Join("  •  ", parts));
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
        _setStatus("Przerywanie tłumaczenia książki…");
    }

    private void OpenResult()
    {
        if (_lastResult.Length == 0)
        {
            // After a restart the in-memory result path is gone; recompute it from the fields.
            var dir = _outputBox.Text?.Trim() ?? "";
            var src = _epubBox.Text?.Trim() ?? "";
            if (dir.Length > 0 && src.Length > 0)
            {
                var code = (LanguageBox.Selected(_langBox) ?? Settings.Current.BookLanguageResolved()).Code.ToUpperInvariant();
                var candidate = Path.Combine(dir, Path.GetFileNameWithoutExtension(src) + "_" + code + ".epub");
                if (File.Exists(candidate)) _lastResult = candidate;
            }
        }

        if (_lastResult.Length == 0 || !File.Exists(_lastResult))
        {
            _setStatus("Brak pliku wynikowego.", true);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _lastResult,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _setStatus("Nie można otworzyć pliku: " + ex.Message, true);
        }
    }

    private async Task PreviewAsync()
    {
        if (_livePreview is not null)
        {
            // Already open: bring it to the front instead of stacking windows.
            _livePreview.Activate();
            return;
        }

        var path = _epubBox.Text?.Trim() ?? "";
        if (!File.Exists(path)) return;

        _previewButton.IsEnabled = false;
        try
        {
            // When a job is running, read the translator's own blocks: they already carry the
            // translations produced so far, so the table shows real progress from the first
            // second instead of an empty column.
            var live = _runningTranslator?.LiveBlocks ?? _lastBlocks;

            var rows = await Task.Run(() =>
            {
                if (live is not null)
                {
                    return live.Select(b => new LinePreviewRow
                    {
                        Number = b.Index + 1,
                        Key = Path.GetFileName(b.DocPath),
                        Source = b.ReadableTemplate,
                        Result = b.ReadableTranslated,
                        State = b.Failed ? "błąd" : b.Skipped ? "OK" : b.Translated.Length > 0 ? "OK" : "w toku",
                        HasTranslation = b.Translated.Length > 0
                    }).ToList();
                }

                using var book = EpubBook.Open(path);
                return book.Blocks.Select(b => new LinePreviewRow
                {
                    Number = b.Index + 1,
                    Key = Path.GetFileName(b.DocPath),
                    Source = b.ReadableTemplate,
                    Result = "",
                    State = "",
                    HasTranslation = false
                }).ToList();
            });

            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner is null) return;

            var window = new LinePreviewWindow(Path.GetFileName(path), rows);
            _livePreview = window;
            window.Closed += (_, _) => _livePreview = null;

            if (live is not null)
            {
                // Live: the callback re-reads the translator's blocks on every tick, and the
                // estimate comes from the translator so the rate reflects this session only.
                window.EnableLive(all =>
                {
                    var blocks = _runningTranslator?.LiveBlocks ?? _lastBlocks;
                    if (blocks is null) return;

                    for (var i = 0; i < all.Count && i < blocks.Count; i++)
                    {
                        var b = blocks[i];
                        all[i].Result = b.ReadableTranslated;
                        all[i].HasTranslation = b.Translated.Length > 0;
                        all[i].State = b.Failed ? "błąd"
                            : b.Translated.Length > 0 ? "OK"
                            : "w toku";
                    }
                }, () => _runningTranslator?.LiveSnapshot());

                // Non-modal, so the user can keep watching while the job runs.
                window.Show(owner);
            }
            else
            {
                await window.ShowDialog(owner);
            }
        }
        catch (Exception ex)
        {
            _setStatus("Nie można wczytać akapitów: " + ex.Message, true);
        }
        finally
        {
            _previewButton.IsEnabled = true;
        }
    }
}
