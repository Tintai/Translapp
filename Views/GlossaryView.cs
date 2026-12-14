using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Translapp.Core;

namespace Translapp.Views;

/// <summary>
/// "Słownik i reguły" tab.
///
/// Two independent tables, each backed by its own CSV file:
///   glossary.csv — terms that must be translated a fixed way
///   rules.csv    — find/replace corrections applied to the produced text
///
/// Both can be imported and exported as CSV (a whole file, or the whole set). Any folder
/// under `Presets/` next to the executable is offered as a loadable set — the application
/// itself ships no terminology.
/// </summary>
public sealed class GlossaryView : UserControl
{
    private readonly StatusSink _setStatus;

    private readonly StackPanel _entryRows = new() { Orientation = Orientation.Vertical, Spacing = 6 };
    private readonly StackPanel _ruleRows = new() { Orientation = Orientation.Vertical, Spacing = 6 };
    private readonly TextBlock _info = UiKit.Dim("");
    private readonly TextBlock _rulesInfo = UiKit.Dim("");

    private Glossary _glossary = Glossary.Load();

    private readonly Button _clearEntriesButton;
    private readonly Button _clearRulesButton;
    private ComboBox _presetBox = null!;

    public GlossaryView(StatusSink setStatus)
    {
        _setStatus = setStatus;

        _clearEntriesButton = UiKit.Button("Wyczyść słownik", () => _ = ClearEntriesAsync(), danger: true);
        _clearRulesButton = UiKit.Button("Wyczyść reguły", () => _ = ClearRulesAsync(), danger: true);

        Content = BuildLayout();
        Rebuild();

        BusyState.Changed += ApplyBusyState;
        ApplyBusyState();

        // Post z priorytetem Background: przebudowa nie blokuje natychmiastowego odswiezenia
        // okna, wiec zmiana jezyka nie zacina UI. Wyjatek nie moze ubic programu.
        T.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Translapp.Core.CrashLog.Guard("Views/GlossaryView.cs.ReapplyTexts", ReapplyTexts),
            Avalonia.Threading.DispatcherPriority.Background);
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
            CrashLog.Write("Views.GlossaryView.RefreshCounters", ex);
        }
    }

    /// <summary>Teksty dynamiczne: liczniki, ścieżki, statusy — nie są stałymi etykietami.</summary>
    /// <summary>Liczniki i ścieżki — przeliczane przy każdej zmianie języka.</summary>
    private void RefreshCounters()
    {
        var entries = _glossary.Entries.Count(e => !string.IsNullOrWhiteSpace(e.Source));
        UiKit.SetStatus(_info, T.Format("{0} terminów  •  {1}", entries, Glossary.GlossaryPath));
        UiKit.SetStatus(_rulesInfo,
            T.Format("{0} reguł ({1} aktywnych)  •  {2}",
                _glossary.Rules.Count, _glossary.Rules.Count(r => r.Enabled), Glossary.RulesPath));
    }

    /// <summary>
    /// Wiping a glossary is irreversible from the UI, so it is confirmed first. While a
    /// translation runs the buttons are disabled: the job reads the glossary between
    /// batches, and pulling the terms out mid-run would silently change the translation
    /// half-way through a book.
    /// </summary>
    private void ApplyBusyState()
    {
        var busy = BusyState.IsBusy;
        _clearEntriesButton.IsEnabled = !busy;
        _clearRulesButton.IsEnabled = !busy;
    }

    private async Task ClearEntriesAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        var count = _glossary.Entries.Count(e => !string.IsNullOrWhiteSpace(e.Source));
        if (count == 0)
        {
            _setStatus("Słownik jest już pusty.", ok: true);
            return;
        }

        var confirmed = await ConfirmWindow.AskAsync(owner,
            "Wyczyścić słownik?",
            $"Usuniętych zostanie {count} terminów z glossary.csv w folderze danych.\n\n" +
            "Tej operacji nie da się cofnąć z programu. Jeśli chcesz zachować terminy, " +
            "najpierw użyj „Eksport CSV…”. Wczytany zestaw możesz przywrócić w każdej chwili.",
            confirmLabel: "Wyczyść słownik", danger: true);

        if (!confirmed) return;

        _glossary.Entries.Clear();
        try
        {
            _glossary.SaveGlossaryFile();
            Rebuild();
            _setStatus("Słownik wyczyszczony.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Nie można zapisać pustego słownika: " + ex.Message, true);
        }
    }

    private async Task ClearRulesAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        var count = _glossary.Rules.Count(r => !string.IsNullOrWhiteSpace(r.Pattern));
        if (count == 0)
        {
            _setStatus("Lista reguł jest już pusta.", ok: true);
            return;
        }

        var confirmed = await ConfirmWindow.AskAsync(owner,
            "Wyczyścić reguły poprawek?",
            $"Usuniętych zostanie {count} reguł z rules.csv w folderze danych.\n\n" +
            "Tej operacji nie da się cofnąć z programu. Jeśli chcesz je zachować, " +
            "najpierw użyj „Eksport CSV…”. Wczytany zestaw możesz przywrócić w każdej chwili.",
            confirmLabel: "Wyczyść reguły", danger: true);

        if (!confirmed) return;

        _glossary.Rules.Clear();
        try
        {
            _glossary.SaveRulesFile();
            Rebuild();
            _setStatus("Reguły wyczyszczone.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Nie można zapisać pustych reguł: " + ex.Message, true);
        }
    }

    // ---------------------------------------------------------------- layout

    private Control BuildLayout()
    {
        var entriesCard = UiKit.Card(new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                UiKit.H1("Słownik terminów"),
                UiKit.Dim("Terminy idą do modelu w każdym zapytaniu i są podstawiane w gotowym tekście. " +
                          "Plik: glossary.csv (kolumny: zrodlo, tlumaczenie, uwaga, wielkosc_liter)."),
                EntryHeader(),
                Scroll(_entryRows, 330),
                UiKit.Row(8,
                    UiKit.Button("+ Dodaj termin", AddEntry),
                    UiKit.Button("Usuń puste", RemoveEmptyEntries),
                    UiKit.Button("Import CSV…", () => _ = ImportGlossaryAsync()),
                    UiKit.Button("Eksport CSV…", () => _ = ExportGlossaryAsync()),
                    _clearEntriesButton,
                    UiKit.Button("Zapisz", Save, accent: true)),
                _info
            }
        });

        var rulesCard = UiKit.Card(new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                UiKit.H1("Reguły poprawek"),
                UiKit.Dim("Stosowane do każdego przetłumaczonego fragmentu. Plik: rules.csv " +
                          "(kolumny: wzorzec, zamien, uwaga, regex, aktywna). „Regex” włącza wyrażenia .NET."),
                RuleHeader(),
                Scroll(_ruleRows, 250),
                UiKit.Row(8,
                    UiKit.Button("+ Dodaj regułę", AddRule),
                    UiKit.Button("Usuń puste", RemoveEmptyRules),
                    UiKit.Button("Import CSV…", () => _ = ImportRulesAsync()),
                    UiKit.Button("Eksport CSV…", () => _ = ExportRulesAsync()),
                    _clearRulesButton,
                    UiKit.Button("Zapisz", Save, accent: true)),
                _rulesInfo
            }
        });

        // Presets are discovered, not hard-coded: any folder under Presets/ that contains
        // glossary.csv or rules.csv appears in the list. The program knows no set by name.
        _presetBox = new ComboBox { MinWidth = 260 };
        RefreshPresetList();

        var presetButton = UiKit.Button("Wczytaj zestaw", LoadSelectedPreset, accent: true);
        var refreshButton = UiKit.Button("Odśwież listę", RefreshPresetList);
        var presetFolder = UiKit.Button("Otwórz folder zestawów", OpenPresetsFolder);
        var reloadButton = UiKit.Button("Wczytaj ponownie z plików", ReloadFromDisk);
        var openFolder = UiKit.Button("Otwórz folder danych", OpenDataFolder);

        var sourceCard = UiKit.Card(new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                UiKit.H1("Zestawy"),
                UiKit.Dim("Program nie zawiera żadnej terminologii. Każdy folder w „Presets” obok programu, " +
                          "który ma w środku glossary.csv albo rules.csv, pojawia się na tej liście. " +
                          "Własny zestaw to po prostu nowy folder z tymi dwoma plikami."),
                UiKit.FieldRow("Zestaw do wczytania", 8, _presetBox, presetButton, refreshButton, presetFolder),
                UiKit.Separator(),
                UiKit.Dim("Wczytanie zestawu ZASTĘPUJE obecny słownik i reguły. Jeśli chcesz je zachować, najpierw eksportuj CSV."),
                UiKit.Row(8, reloadButton, openFolder)
            }
        });

        entriesCard.Margin = new Thickness(14, 14, 14, 0);
        rulesCard.Margin = new Thickness(14, 10, 14, 0);
        sourceCard.Margin = new Thickness(14, 10, 14, 14);

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Children = { entriesCard, rulesCard, sourceCard }
            }
        };
    }

    /// <summary>
    /// A scroller with room on the right for the scrollbar, so it never covers the delete
    /// buttons at the end of a row. The padding is the fix for the button being hidden
    /// behind the bar.
    /// </summary>
    private static Control Scroll(Control content, double maxHeight) => new ScrollViewer
    {
        Content = content,
        MaxHeight = maxHeight,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        Padding = new Thickness(0, 0, 14, 0),
        Margin = new Thickness(0, 0, 0, 0)
    };

    private static Grid Header(params (string Text, double Width)[] columns)
    {
        var g = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns.Select(c => c.Width + "*"))),
            Margin = new Thickness(0, 2, 0, 2)
        };
        for (var i = 0; i < columns.Length; i++)
        {
            var tb = L10n.Text(new TextBlock
            {
                Text = T.S(columns[i].Text),
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = Palette.TextDimBrush
            }, columns[i].Text);
            Grid.SetColumn(tb, i);
            g.Children.Add(tb);
        }
        return g;
    }

    private static Grid EntryHeader() =>
        Header(("Termin w oryginale", 3), ("Tłumaczenie", 3), ("Uwaga", 2), ("Wielkość liter", 1), ("", 0.4));

    private static Grid RuleHeader() =>
        Header(("Wzorzec", 3), ("Zamień na", 3), ("Uwaga", 2), ("Regex", 0.8), ("", 0.9));

    // ---------------------------------------------------------------- rows

    private void Rebuild()
    {
        RebuildEntryRows();
        RebuildRuleRows();
        RefreshInfo();
    }

    private void RebuildEntryRows()
    {
        _entryRows.Children.Clear();
        foreach (var entry in _glossary.Entries)
            _entryRows.Children.Add(EntryRow(entry));

        if (_glossary.Entries.Count == 0)
            _entryRows.Children.Add(UiKit.Dim("Brak terminów. Dodaj pierwszy, zaimportuj CSV albo wczytaj zestaw z listy poniżej."));
    }

    private Control EntryRow(GlossaryEntry entry)
    {
        var source = new TextBox { Text = entry.Source, Watermark = T.S("Termin w grze") };
        source.TextChanged += (_, _) =>
        {
            entry.Source = source.Text ?? "";
            SettingsAutoSave.Touch();
        };

        var target = new TextBox { Text = entry.Target, Watermark = T.S("Tłumaczenie") };
        target.TextChanged += (_, _) =>
        {
            entry.Target = target.Text ?? "";
            SettingsAutoSave.Touch();
        };

        var note = new TextBox { Text = entry.Note, Watermark = T.S("uwaga") };
        note.TextChanged += (_, _) => entry.Note = note.Text ?? "";

        var caseSensitive = new CheckBox
        {
            IsChecked = entry.CaseSensitive,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        caseSensitive.IsCheckedChanged += (_, _) => entry.CaseSensitive = caseSensitive.IsChecked == true;

        var delete = IconButton("✕", () =>
        {
            _glossary.Entries.Remove(entry);
            RebuildEntryRows();
            RefreshInfo();
        });

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,3*,2*,1*,Auto"), Margin = new Thickness(0, 0, 2, 0) };
        g.Children.Add(source);
        Grid.SetColumn(target, 1);
        g.Children.Add(target);
        Grid.SetColumn(note, 2);
        g.Children.Add(note);
        Grid.SetColumn(caseSensitive, 3);
        g.Children.Add(caseSensitive);
        Grid.SetColumn(delete, 4);
        delete.Margin = new Thickness(8, 0, 0, 0);
        g.Children.Add(delete);

        return g;
    }

    private void RebuildRuleRows()
    {
        _ruleRows.Children.Clear();
        foreach (var rule in _glossary.Rules)
            _ruleRows.Children.Add(RuleRow(rule));

        if (_glossary.Rules.Count == 0)
            _ruleRows.Children.Add(UiKit.Dim("Brak reguł. Dodaj pierwszą, zaimportuj CSV albo wczytaj zestaw z listy poniżej."));
    }

    private Control RuleRow(RepairRule rule)
    {
        var pattern = new TextBox { Text = rule.Pattern, Watermark = T.S("wzorzec lub tekst") };
        pattern.TextChanged += (_, _) => rule.Pattern = pattern.Text ?? "";

        var replacement = new TextBox { Text = rule.Replacement, Watermark = T.S("zamiennik") };
        replacement.TextChanged += (_, _) => rule.Replacement = replacement.Text ?? "";

        var note = new TextBox { Text = rule.Note, Watermark = T.S("uwaga") };
        note.TextChanged += (_, _) => rule.Note = note.Text ?? "";

        var regex = new CheckBox
        {
            IsChecked = rule.IsRegex,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        regex.IsCheckedChanged += (_, _) => rule.IsRegex = regex.IsChecked == true;

        var enabled = new CheckBox
        {
            IsChecked = rule.Enabled,
            Content = "wł.",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        enabled.IsCheckedChanged += (_, _) =>
        {
            rule.Enabled = enabled.IsChecked == true;
            RefreshInfo();
        };

        var delete = IconButton("✕", () =>
        {
            _glossary.Rules.Remove(rule);
            RebuildRuleRows();
            RefreshInfo();
        });

        // The tail column is a bit wider than the delete button so the scrollbar cannot
        // sit on top of it.
        var tail = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { enabled, delete }
        };

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,3*,2*,0.8*,0.9*"), Margin = new Thickness(0, 0, 2, 0) };
        g.Children.Add(pattern);
        Grid.SetColumn(replacement, 1);
        g.Children.Add(replacement);
        Grid.SetColumn(note, 2);
        g.Children.Add(note);

        Grid.SetColumn(regex, 3);
        g.Children.Add(regex);

        Grid.SetColumn(tail, 4);
        tail.Margin = new Thickness(8, 0, 0, 0);
        g.Children.Add(tail);

        return g;
    }

    private static Button IconButton(string glyph, Action onClick)
    {
        var b = UiKit.Button(glyph, onClick, danger: true);
        b.Padding = new Thickness(9, 2);
        b.MinHeight = 26;
        b.MinWidth = 30;
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    private void RefreshInfo()
    {
        var entries = _glossary.Entries.Count(e => !string.IsNullOrWhiteSpace(e.Source));
        // Liczniki wyliczamy w RefreshCounters() — inaczej po zmianie jezyka zostaja stare.
        RefreshCounters();
    }

    // ---------------------------------------------------------------- actions

    private void AddEntry()
    {
        _glossary.Entries.Add(new GlossaryEntry());
        RebuildEntryRows();
        RefreshInfo();
    }

    private void AddRule()
    {
        _glossary.Rules.Add(new RepairRule { Enabled = true });
        RebuildRuleRows();
        RefreshInfo();
    }

    private void RemoveEmptyEntries()
    {
        var removed = _glossary.Entries.RemoveAll(e =>
            string.IsNullOrWhiteSpace(e.Source) && string.IsNullOrWhiteSpace(e.Target));
        RebuildEntryRows();
        RefreshInfo();
        _setStatus($"Usunięto {removed} pustych terminów.", ok: true);
    }

    private void RemoveEmptyRules()
    {
        var removed = _glossary.Rules.RemoveAll(r => string.IsNullOrWhiteSpace(r.Pattern));
        RebuildRuleRows();
        RefreshInfo();
        _setStatus($"Usunięto {removed} pustych reguł.", ok: true);
    }

    private void Save()
    {
        try
        {
            _glossary.SaveAll();
            RefreshInfo();
            _setStatus("Słownik i reguły zapisane.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Nie można zapisać: " + ex.Message, true);
        }
    }

    private void ReloadFromDisk()
    {
        _glossary = Glossary.Load();
        Rebuild();
        _setStatus("Wczytano glossary.csv i rules.csv z dysku.", ok: true);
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

    // ---------------------------------------------------------------- presets

    /// <summary>
    /// Fills the preset drop-down from whatever folders exist under Presets/. Nothing here
    /// knows a set by name — dropping a new folder next to the exe and pressing "Odśwież"
    /// is enough to make it available.
    /// </summary>
    private void RefreshPresetList()
    {
        Presets.Invalidate();
        var names = Presets.List();

        var previous = _presetBox.SelectedItem as string;
        _presetBox.ItemsSource = names;
        _presetBox.SelectedItem = names.FirstOrDefault(n => n == previous) ?? names.FirstOrDefault();

        if (names.Count == 0)
        {
            _setStatus("Brak zestawów w folderze Presets obok programu.", true);
            Logger.Warn($"Nie znaleziono zestawów. Szukano w: {Presets.Root ?? "(brak folderu Presets)"}");
        }
        else
        {
            _setStatus($"Dostępne zestawy: {string.Join(", ", names)}");
        }
    }

    private void LoadSelectedPreset()
    {
        var name = _presetBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(name))
        {
            _setStatus("Najpierw wybierz zestaw z listy.", true);
            return;
        }

        try
        {
            var dir = Presets.Find(name);
            if (dir is null)
            {
                _setStatus($"Nie znaleziono folderu zestawu „{name}”.", true);
                return;
            }

            var target = new Glossary();
            var glossaryFile = Path.Combine(dir, "glossary.csv");
            var rulesFile = Path.Combine(dir, "rules.csv");

            if (File.Exists(glossaryFile)) target.Entries.AddRange(ReadGlossaryFile(glossaryFile));
            if (File.Exists(rulesFile)) target.Rules.AddRange(ReadRulesFile(rulesFile));

            if (target.IsEmpty)
            {
                _setStatus($"Zestaw „{name}” nie zawiera żadnych terminów ani reguł.", true);
                return;
            }

            // Replace rather than merge: a preset is a coherent whole, and merging it with
            // whatever was loaded would leave duplicates with conflicting spellings.
            _glossary = target;
            _glossary.SaveAll();
            Rebuild();

            _setStatus($"Wczytano zestaw „{name}”: {_glossary.Entries.Count} terminów, {_glossary.Rules.Count} reguł.", ok: true);
            Logger.Success(T.Format("Zestaw „{0}” wczytany z {1}", name, dir));
        }
        catch (Exception ex)
        {
            _setStatus("Nie można wczytać zestawu: " + ex.Message, true);
            Logger.Error("Zestaw", ex);
        }
    }

    private void OpenPresetsFolder()
    {
        try
        {
            var root = Presets.Root;
            if (root is null)
            {
                _setStatus("Nie znaleziono folderu Presets obok programu.", true);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = root,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _setStatus("Nie można otworzyć folderu: " + ex.Message, true);
        }
    }

    private static List<GlossaryEntry> ReadGlossaryFile(string path)
    {
        var result = new List<GlossaryEntry>();
        foreach (var row in Csv.ParseFile(path))
        {
            if (row.Count == 0) continue;
            var first = row[0].TrimStart('\uFEFF').Trim();
            if (first.Length == 0 || first.StartsWith("#")) continue;
            if (first.Equals("zrodlo", StringComparison.OrdinalIgnoreCase)) continue;

            result.Add(new GlossaryEntry
            {
                Source = first,
                Target = row.Count > 1 ? row[1].Trim() : "",
                Note = row.Count > 2 ? row[2].Trim() : "",
                CaseSensitive = row.Count > 3 && IsTrue(row[3])
            });
        }
        return result;
    }

    private static List<RepairRule> ReadRulesFile(string path)
    {
        var result = new List<RepairRule>();
        foreach (var row in Csv.ParseFile(path))
        {
            if (row.Count == 0) continue;
            var first = row[0].TrimStart('\uFEFF').Trim();
            if (first.Length == 0 || first.StartsWith("#")) continue;
            if (first.Equals("wzorzec", StringComparison.OrdinalIgnoreCase)) continue;

            result.Add(new RepairRule
            {
                Pattern = first,
                Replacement = row.Count > 1 ? row[1] : "",
                Note = row.Count > 2 ? row[2].Trim() : "",
                IsRegex = row.Count > 3 && IsTrue(row[3]),
                Enabled = row.Count <= 4 || IsTrue(row[4])
            });
        }
        return result;
    }

    private static bool IsTrue(string? v)
    {
        var s = (v ?? "").Trim();
        return s.Equals("tak", StringComparison.OrdinalIgnoreCase)
            || s.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || s.Equals("true", StringComparison.OrdinalIgnoreCase)
            || s == "1";
    }

    // ---------------------------------------------------------------- import / export

    private async Task ImportGlossaryAsync()
    {
        var path = await PickCsvAsync("Import słownika (CSV)");
        if (path is null) return;

        try
        {
            var imported = ReadGlossaryFile(path);
            if (imported.Count == 0)
            {
                _setStatus("Plik nie zawiera żadnych terminów.", true);
                return;
            }

            // Additive: an existing source gets its translation updated, nothing is deleted.
            var existing = _glossary.Entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Source))
                .GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var added = 0;
            var updated = 0;
            foreach (var e in imported)
            {
                if (existing.TryGetValue(e.Source, out var current))
                {
                    current.Target = e.Target;
                    if (e.Note.Length > 0) current.Note = e.Note;
                    current.CaseSensitive = e.CaseSensitive;
                    updated++;
                }
                else
                {
                    _glossary.Entries.Add(e);
                    added++;
                }
            }

            _glossary.SaveAll();
            Rebuild();
            _setStatus($"Import słownika: {added} nowych, {updated} zaktualizowanych.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Błąd importu słownika: " + ex.Message, true);
        }
    }

    private async Task ImportRulesAsync()
    {
        var path = await PickCsvAsync("Import reguł (CSV)");
        if (path is null) return;

        try
        {
            var imported = ReadRulesFile(path);
            if (imported.Count == 0)
            {
                _setStatus("Plik nie zawiera żadnych reguł.", true);
                return;
            }

            var existing = _glossary.Rules
                .Where(r => !string.IsNullOrWhiteSpace(r.Pattern))
                .GroupBy(r => r.Pattern, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var added = 0;
            var updated = 0;
            foreach (var r in imported)
            {
                if (existing.TryGetValue(r.Pattern, out var current))
                {
                    current.Replacement = r.Replacement;
                    current.IsRegex = r.IsRegex;
                    current.Enabled = r.Enabled;
                    if (r.Note.Length > 0) current.Note = r.Note;
                    updated++;
                }
                else
                {
                    _glossary.Rules.Add(r);
                    added++;
                }
            }

            _glossary.SaveAll();
            Rebuild();
            _setStatus($"Import reguł: {added} nowych, {updated} zaktualizowanych.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Błąd importu reguł: " + ex.Message, true);
        }
    }

    private async Task ExportGlossaryAsync()
    {
        var rows = new List<IEnumerable<string>> { new[] { "zrodlo", "tlumaczenie", "uwaga", "wielkosc_liter" } };
        foreach (var e in _glossary.Entries.Where(e => e.Source.Trim().Length > 0 || e.Target.Trim().Length > 0))
            rows.Add(new[] { e.Source, e.Target, e.Note, e.CaseSensitive ? "tak" : "nie" });

        await SaveCsvAsync("Eksport słownika", "glossary.csv", rows, "słownika");
    }

    private async Task ExportRulesAsync()
    {
        var rows = new List<IEnumerable<string>> { new[] { "wzorzec", "zamien", "uwaga", "regex", "aktywna" } };
        foreach (var r in _glossary.Rules.Where(r => r.Pattern.Trim().Length > 0))
            rows.Add(new[] { r.Pattern, r.Replacement, r.Note, r.IsRegex ? "tak" : "nie", r.Enabled ? "tak" : "nie" });

        await SaveCsvAsync("Eksport reguł", "rules.csv", rows, "reguł");
    }

    private async Task<string?> PickCsvAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("CSV") { Patterns = new[] { "*.csv", "*.txt" } },
                new FilePickerFileType("Wszystkie pliki") { Patterns = new[] { "*" } }
            }
        });

        return files.Count == 0 ? null : files[0].Path.LocalPath;
    }

    private async Task SaveCsvAsync(string title, string suggested, List<IEnumerable<string>> rows, string what)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggested,
            DefaultExtension = "csv",
            FileTypeChoices = new[] { new FilePickerFileType("CSV") { Patterns = new[] { "*.csv" } } }
        });

        if (file is null) return;

        try
        {
            Csv.WriteFile(file.Path.LocalPath, rows);
            _setStatus($"Wyeksportowano {rows.Count - 1} {what} do {Path.GetFileName(file.Path.LocalPath)}.", ok: true);
        }
        catch (Exception ex)
        {
            _setStatus("Błąd eksportu: " + ex.Message, true);
        }
    }
}
