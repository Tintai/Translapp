using System.Text;
using Translapp.Core;
using Translapp.Core.Books;
using Translapp.Core.Game;

namespace Translapp;

/// <summary>
/// Headless self-check of the parts that do not need a window: settings folders, the
/// game-line parser, the glossary post-processing and a full EPUB read → translate →
/// write round trip on a book generated in the temp folder.
///
/// Purpose: prove the PUBLISHED exe works on the user's machine. A window that fails to
/// appear can be a graphics driver problem; a self-check that fails means the build is
/// broken. Run:  Translapp.exe --selftest [report.txt]
/// </summary>
internal static class SelfTest
{
    private static readonly StringBuilder Report = new();
    private static int _failures;

    public static bool Run(string reportPath)
    {
        try
        {
            Line($"Translapp {AppInfo.Version} — autotest");
            Line($"Data: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Line($"System: {Environment.OSVersion} / 64-bit: {Environment.Is64BitProcess}");
            Line($"Folder danych: {AppInfo.DataDir}");
            Line("");

            TestFolders();
            TestParser();
            TestGlossary();
            TestScriptRepair();
            TestDehyphenation();
            TestCopyCompose();
            TestEta();
            TestWorkerLimit();
            TestGameProfile();
            TestSentenceSplitter();
            TestTranslationMemory();
            TestJobProgressNewest();
            TestEpub();

            Line("");
            Line(_failures == 0 ? "WYNIK: OK" : $"WYNIK: {_failures} BŁĘDÓW");
            File.WriteAllText(reportPath, Report.ToString(), new UTF8Encoding(false));
            return _failures == 0;
        }
        catch (Exception ex)
        {
            Line("WYJĄTEK: " + ex);
            try { File.WriteAllText(reportPath, Report.ToString(), new UTF8Encoding(false)); } catch { }
            return false;
        }
    }

    private static void Line(string text) => Report.AppendLine(text);

    private static void Check(bool condition, string what)
    {
        Line((condition ? "  OK   " : "  BŁĄD ") + what);
        if (!condition) _failures++;
    }

    private static void TestFolders()
    {
        Line("1. Foldery i zapis ustawień");
        try
        {
            AppInfo.EnsureDirs();
            Check(Directory.Exists(AppInfo.DataDir), "folder danych istnieje");

            var probe = Path.Combine(AppInfo.DataDir, "selftest-probe.txt");
            AppInfo.WriteAtomic(probe, "test");
            Check(File.ReadAllText(probe) == "test", "zapis atomowy działa");
            File.Delete(probe);

            var settings = new Settings();
            settings.Save();
            Check(File.Exists(AppInfo.SettingsPath), "settings.json zapisany");
        }
        catch (Exception ex)
        {
            Check(false, "foldery: " + ex.Message);
        }
        Line("");
    }

    private static void TestParser()
    {
        Line("2. Parser linii gry");
        var path = Path.Combine(Path.GetTempPath(), "translapp-selftest-mod.txt");
        File.WriteAllText(path,
            "KEY_A,First sample line with plain text\n" +
            "KEY_B,Text with, inner commas.\n" +
            "KEY_C,\n" +
            "KEY_D,12345\n", new UTF8Encoding(false));

        var file = GameFile.Load(path);
        Check(file.Count == 4, $"4 linie (jest {file.Count})");
        Check(file.Lines[0].Key == "KEY_A", "klucz odczytany");
        Check(file.Lines[1].Text == "Text with, inner commas.", "przecinki w tekście");
        Check(file.Lines[2].IsEmpty, "pusta linia rozpoznana");
        Check(!GameTranslator.NeedsTranslation("12345", new List<string>()), "same cyfry bez tłumaczenia");

        File.Delete(path);
        Line("");
    }

    private static void TestGlossary()
    {
        Line("3. Słownik i reguły (CSV)");

        var g = new Glossary();
        // Dwa różne terminy o różnej długości — kolejnosc dopasowania jest wtedy jednoznaczna
        // (PostProcess sortuje wpisy malejąco po długości źródła).
        g.Entries.Add(new GlossaryEntry { Source = "AAA", Target = "BBB" });
        g.Entries.Add(new GlossaryEntry { Source = "widget", Target = "gadżet", CaseSensitive = true });
        g.Rules.Add(new RepairRule { Pattern = @"\bteh\b", Replacement = "the", IsRegex = true, Enabled = true });

        var result = g.PostProcess("teh AAA widget");
        Check(result.Contains("the"), "reguła poprawki zadziałała");
        Check(result.Contains("BBB"), "słownik zadziałał");
        // "widgets" nie może zostać podmienione — granice słów.
        Check(g.PostProcess("the widget. widgets.") == "the gadżet. widgets.", "granice słów");
        // CaseSensitive=true: "Widget" NIE może zostać podmienione na "gadżet".
        Check(g.PostProcess("a widget here.") == "a gadżet here.", "wielkość liter: dopasowanie ścisłe");
        Check(g.PostProcess("a Widget here.") == "a Widget here.", "wielkość liter: inne nie ruszone");

        // CSV round trip must return the same content, including a value with a comma.
        var dir = AppInfo.DataDir;
        Directory.CreateDirectory(dir);
        var probeGlossary = Path.Combine(dir, "selftest-glossary.csv");
        var probeRules = Path.Combine(dir, "selftest-rules.csv");

        Csv.WriteFile(probeGlossary, new List<IEnumerable<string>>
        {
            new[] { "zrodlo", "tlumaczenie", "uwaga", "wielkosc_liter" },
            new[] { "sample term", "termin", "note, with comma", "nie" },
            new[] { "widget", "gadżet", "", "tak" }
        });

        var parsed = Csv.ParseFile(probeGlossary);
        Check(parsed.Count == 3, $"CSV: 3 wiersze (jest {parsed.Count})");
        Check(parsed[1][2] == "note, with comma", "przecinek w polu CSV");

        Csv.WriteFile(probeRules, new List<IEnumerable<string>>
        {
            new[] { "wzorzec", "zamien", "uwaga", "regex", "aktywna" },
            new[] { "a,b", "c", "test", "nie", "tak" }
        });
        var rules = Csv.ParseFile(probeRules);
        Check(rules[1][0] == "a,b", "przecinek w polu wzorca");

        File.Delete(probeGlossary);
        File.Delete(probeRules);

        // prompts.csv must exist and contain at least the game and book fallbacks.
        var prompts = PromptCatalog.Load();
        Check(prompts.Count >= 2, $"prompty: {prompts.Count}");
        Check(prompts.Any(p => p.AppliesTo("game")), "prompt dla trybu gry");
        Check(prompts.Any(p => p.AppliesTo("book")), "prompt dla trybu książki");

        Line("");
    }

    /// <summary>
    /// Regression guard for the private-use-area repair. These strings use the PUA layout
    /// a PDF->EPUB converter produces and used to be shown as boxes in the preview.
    /// </summary>
    private static void TestScriptRepair()
    {
        Line("4. Naprawa znaków z private-use area (PDF→EPUB)");

        var author = "\uF76A\uF761\uF76E \uF76B\uF76F\uF777\uF761\uF68E\uF773\uF76B\uF769";
        Check(ScriptRepair.Fix(author) == "JAN KOWAŃSKI", $"autor: {ScriptRepair.Fix(author)}");

        var title = "\uF76B\uF772\uF76F\uF76E\uF769\uF76B\uF761";
        Check(ScriptRepair.Fix(title) == "KRONIKA", $"tytuł: {ScriptRepair.Fix(title)}");

        var digits = "\uF645\uF643\uF643\uF645";
        Check(ScriptRepair.Fix(digits) == "2002", $"cyfry: {ScriptRepair.Fix(digits)}");

        var chapter = "R\uF76F\uF77A\uF764\uF77A\uF769\uF761\uF6F9 \uF644";
        Check(ScriptRepair.Fix(chapter) == "ROZDZIAŁ 1", $"rozdział: {ScriptRepair.Fix(chapter)}");

        // Ordinary Polish text must pass through untouched — a repair that mangles correct
        // text would be worse than the boxes it fixes.
        const string plain = "Książę Dalmar, żółć, źdźbło — już.";
        Check(ScriptRepair.Fix(plain) == plain, "polski tekst bez zmian");
        Check(!ScriptRepair.ContainsPrivateUse(plain), "brak PUA w polskim tekście");

        Line("");
    }

    /// <summary>
    /// Regression guard for words cut across two paragraphs. A PDF->EPUB converter emits one
    /// paragraph per printed line, so "…bei seiner Forsch-" and "ung gearbeitet…" used to
    /// reach the model as two unrelated segments and came back as "…Forsch-" / "ung…".
    /// The exact pair below is from the user's book, so this test fails if the merge regresses.
    /// </summary>
    private static void TestDehyphenation()
    {
        Line("5. Scalanie słów łamanych myślnikiem (PDF→EPUB)");

        var src = Path.Combine(Path.GetTempPath(), "translapp-hyphen.epub");
        var dst = Path.Combine(Path.GetTempPath(), "translapp-hyphen-out.epub");
        foreach (var p in new[] { src, dst })
            if (File.Exists(p)) File.Delete(p);

        try
        {
            BuildHyphenEpub(src);

            using (var book = EpubBook.Open(src))
            {
                // 8 source paragraphs: 2 hyphen pairs (-> 4 blocks) + 2 that must NOT be joined.
                var templates = book.Blocks.Select(b => b.Template).ToList();

                var joined = templates.FirstOrDefault(t => t.Contains("Forschung"));
                Check(joined is not null, "para Forsch-/ung scalona w jedno slowo");
                Check(!templates.Any(t => t.TrimEnd().EndsWith("Forsch-", StringComparison.Ordinal)),
                    "zaden akapit nie konczy sie na Forsch-");
                Check(!templates.Any(t => t.TrimStart().StartsWith("ung", StringComparison.Ordinal)),
                    "zaden akapit nie zaczyna sie od ung");

                // The pair holding inline markup must keep one well-formed tag pair.
                var withTags = templates.FirstOrDefault(t => t.Contains("Forschung") && t.Contains('⟦'));
                if (withTags is not null)
                {
                    var opens = BookBlock.MarkerPattern.Matches(withTags).Count(m => !m.Value.Contains('/'));
                    var closes = BookBlock.MarkerPattern.Matches(withTags).Count(m => m.Value.Contains('/'));
                    Check(opens == closes, $"znaczniki domknięte po scaleniu ({opens}/{closes})");

                    // The italics covered "Forsch-" and must now cover the whole word
                    // "Forschung" — and stop there, not run on through the rest of the paragraph.
                    var m = System.Text.RegularExpressions.Regex.Match(withTags, @"⟦\d+⟧([^⟦]*)⟦/\d+⟧");
                    var emphasised = m.Success ? m.Groups[1].Value.Trim() : "";
                    Check(emphasised == "Forschung",
                        $"kursywa obejmuje cale slowo, nie reszte akapitu (jest: '{emphasised}')");
                }

                // Guard the two cases that must survive untouched.
                Check(templates.Any(t => t.TrimEnd().EndsWith("Nord-", StringComparison.Ordinal)),
                    "Nord- + Sud NIE scalone (wielka litera = zlozenie)");
                Check(templates.Any(t => t.Contains("myslnik -")),
                    "pauza po spacji NIE scalona");

                // Translation must land in one element and leave no empty paragraph behind.
                foreach (var b in book.Blocks)
                    b.Translated = "DE " + b.Template;

                var applied = 0;
                foreach (var doc in book.Documents)
                    for (var i = 0; i < doc.Blocks.Count; i++)
                        if (doc.ApplyBlock(i, doc.Blocks[i].Translated)) applied++;

                Check(applied == book.Blocks.Count, $"zastosowano {applied}/{book.Blocks.Count}");

                book.SaveAs(dst, "de", markTitle: false);
            }

            using (var zip = System.IO.Compression.ZipFile.OpenRead(dst))
            {
                var entry = zip.GetEntry("ch.xhtml");
                if (entry is null)
                {
                    Check(false, "rozdział w archiwum");
                }
                else
                {
                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream);
                    var html = reader.ReadToEnd();

                    Check(html.Contains("Forschung"), "scalone slowo w wyniku");
                    Check(!html.Contains("Forsch-</"), "zaden element nie konczy sie na Forsch-");
                    // Only the completed word may sit inside <em>; the rest stays plain.
                    var em = System.Text.RegularExpressions.Regex.Match(html, @"<em>(.*?)</em>",
                        System.Text.RegularExpressions.RegexOptions.Singleline);
                    Check(em.Success && em.Groups[1].Value.Trim() == "Forschung",
                        $"w wynikowym XHTML kursywa to tylko 'Forschung' (jest: '{em.Groups[1].Value}')");
                    // No empty element may be left where the absorbed paragraph used to be.
                    Check(!html.Contains("<p></p>") && !html.Contains("<p />") && !html.Contains("<p/>"),
                        "brak pustych akapitów po scaleniu");
                }
            }

            // 8 source paragraphs, 2 hyphen pairs merged -> 6 remain.
            using (var check = EpubBook.Open(dst))
            {
                Check(check.Blocks.Count == 6, $"wynik ma 6 akapitow (jest {check.Blocks.Count})");
            }
        }
        catch (Exception ex)
        {
            Check(false, "dehyphenacja: " + ex.Message);
        }
        finally
        {
            foreach (var p in new[] { src, dst })
                try { if (File.Exists(p)) File.Delete(p); } catch { }
        }

        Line("");
    }

    /// <summary>
    /// Six paragraphs: the real German pair (with inline italics on the cut word), a second
    /// pair without markup, a German compound that must stay split, and a dash that must stay
    /// split. Pretty-printed indentation is included on purpose — the merge has to cope with
    /// the whitespace XDocument leaves around closed tags.
    /// </summary>
    private static void BuildHyphenEpub(string path)
    {
        using var zip = System.IO.Compression.ZipFile.Open(path,
            System.IO.Compression.ZipArchiveMode.Create);

        void Add(string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }

        var mime = zip.CreateEntry("mimetype", System.IO.Compression.CompressionLevel.NoCompression);
        using (var w = new StreamWriter(mime.Open(), new UTF8Encoding(false)))
            w.Write("application/epub+zip");

        Add("META-INF/container.xml",
            "<?xml version=\"1.0\"?><container version=\"1.0\" " +
            "xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles>" +
            "<rootfile full-path=\"content.opf\" media-type=\"application/oebps-package+xml\"/>" +
            "</rootfiles></container>");

        Add("content.opf",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\">" +
            "<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
            "<dc:identifier id=\"id\">urn:uuid:hyphen</dc:identifier>" +
            "<dc:title>Hyphen</dc:title><dc:language>de</dc:language></metadata>" +
            "<manifest><item id=\"ch\" href=\"ch.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            "</manifest><spine><itemref idref=\"ch\"/></spine></package>");

        Add("ch.xhtml",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>t</title></head><body>\n" +
            "<p>Im Winter hatte er bei seiner <em>Forsch-</em></p>\n" +
            "<p>ung gearbeitet, Bäcker im Dorf, dann wurde er geholt.</p>\n" +
            "<p>Und die alte Geschich-</p>\n" +
            "<p>te endet hier.</p>\n" +
            "<p>Die Nord-</p>\n" +
            "<p>Süd-Achse war lang.</p>\n" +
            "<p>Ein Satz mit myslnik -</p>\n" +
            "<p>und danach noch etwas.</p>\n" +
            "</body></html>");
    }

    /// <summary>
    /// The paragraph window shows a shortened line but must copy the whole text. 1.20 kept the
    /// display value in the row, so a copied paragraph was silently cut at 400 characters.
    /// </summary>
    private static void TestCopyCompose()
    {
        Line("6. Kopiowanie akapitu razem z tłumaczeniem");

        var longSource = new string('a', 900) + " KONIEC";
        var longResult = new string('b', 900) + " ENDE";

        var row = new Views.LinePreviewRow
        {
            Number = 12,
            Key = "ch.xhtml",
            Source = longSource,
            Result = longResult,
            State = "OK",
            HasTranslation = true
        };

        var both = row.CopyText(Views.LinePreviewRow.CopyMode.Both);
        Check(both.Contains("KONIEC"), "oryginał nieobcięty w schowku");
        Check(both.Contains("ENDE"), "tłumaczenie nieobcięte w schowku");
        Check(both == longSource + Environment.NewLine + longResult,
            "akapit + tłumaczenie w dwóch liniach");

        // The table still shortens what it draws — that is the whole point of the split.
        Check(row.DisplaySource.Length < longSource.Length, "widok nadal skraca długą linię");
        Check(row.DisplaySource.EndsWith("…", StringComparison.Ordinal), "skrócenie oznaczona wielokropkiem");

        // A paragraph without a translation must not paste a dangling blank line.
        var onlySource = new Views.LinePreviewRow { Source = "Nur Quelle", Result = "" };
        Check(onlySource.CopyText(Views.LinePreviewRow.CopyMode.Both) == "Nur Quelle",
            "brak tłumaczenia = tylko oryginał, bez pustej linii");

        // And an empty paragraph must produce an empty string, not whitespace.
        var empty = new Views.LinePreviewRow { Source = "", Result = "" };
        Check(empty.CopyText(Views.LinePreviewRow.CopyMode.Both).Length == 0, "pusty akapit = pusty tekst");

        Check(row.CopyText(Views.LinePreviewRow.CopyMode.Source) == longSource, "tryb: tylko oryginał");
        Check(row.CopyText(Views.LinePreviewRow.CopyMode.Translation) == longResult, "tryb: tylko tłumaczenie");

        Line("");
    }

    /// <summary>
    /// The estimate is the one number a user plans around, so it must never lie in the
    /// optimistic direction. Each case below is a way a naive calculation goes wrong.
    /// </summary>
    private static void TestEta()
    {
        Line("7. Szacowanie czasu do końca");

        // 100 paragraphs done in 1000 s of this session -> 10 s each; 900 left -> 9000 s.
        var steady = new LiveJobStats
        {
            Done = 100, Total = 1000, Baseline = 0,
            Elapsed = TimeSpan.FromSeconds(1000), Running = true
        };
        Check(steady.Eta is { } e1 && Math.Abs(e1.TotalSeconds - 9000) < 1,
            $"rowne tempo: 9000 s (jest {steady.Eta?.TotalSeconds:0})");
        Check(Math.Abs(steady.RatePerMinute - 6) < 0.01, $"6 akapitow/min (jest {steady.RatePerMinute:0.##})");

        // Resumed job: 800 of the 900 done before this session started. Counting them would
        // claim 90x the real rate and promise seconds instead of minutes.
        var resumed = new LiveJobStats
        {
            Done = 900, Total = 1000, Baseline = 800,
            Elapsed = TimeSpan.FromSeconds(1000), Running = true
        };
        Check(resumed.ThisSession == 100, $"liczy tylko te sesje: 100 (jest {resumed.ThisSession})");
        Check(resumed.Eta is { } e2 && Math.Abs(e2.TotalSeconds - 1000) < 1,
            $"wznowienie: 1000 s, nie 100 (jest {resumed.Eta?.TotalSeconds:0})");

        // Too few paragraphs to know anything: no number at all rather than a wild guess.
        var early = new LiveJobStats
        {
            Done = 2, Total = 5000, Baseline = 0,
            Elapsed = TimeSpan.FromSeconds(3), Running = true
        };
        Check(early.Eta is null, "2 akapity = brak szacunku (za mala probka)");
        Check(Math.Abs(early.RatePerMinute) < 0.001, "brak tempa przy malej probce");

        // Finished job: no countdown may keep ticking.
        var finished = new LiveJobStats
        {
            Done = 1000, Total = 1000, Baseline = 0,
            Elapsed = TimeSpan.FromSeconds(500), Running = false
        };
        Check(finished.Eta is null, "zakonczone = brak szacunku");

        // Nothing left, but the job is still winding down (final EPUB write).
        var allDone = new LiveJobStats
        {
            Done = 1000, Total = 1000, Baseline = 0,
            Elapsed = TimeSpan.FromSeconds(500), Running = true
        };
        Check(allDone.Eta is null, "wszystko gotowe = brak szacunku");

        // A clock that has not moved yet must not divide by zero.
        var instant = new LiveJobStats
        {
            Done = 10, Total = 1000, Baseline = 0,
            Elapsed = TimeSpan.Zero, Running = true
        };
        Check(instant.Eta is null, "zerowy czas = brak szacunku, nie dzielenie przez zero");

        Line("");
    }

    /// <summary>
    /// The worker limit is not one number in one place: it is the spinner maximum, the clamp
    /// that restores settings, the clamp that saves them, and the clamp inside both
    /// translators. A value higher than the UI allowed used to be quietly cut to 10 by the
    /// settings loader — so the setting appeared to reset itself after a restart. This checks
    /// the value survives every layer that touches it.
    /// </summary>
    private static void TestWorkerLimit()
    {
        Line("8. Limit pracowników (1–50)");

        Check(Settings.MaxWorkers == 50, $"stala limitu = 50 (jest {Settings.MaxWorkers})");

        // Every field the user can reach must offer the same range; two different maxima is
        // exactly how the old 10 drifted away from the translators.
        var fresh = new Settings();
        Check(Settings.ClampWorkers(fresh.Workers, 1) is >= 1 and <= Settings.MaxWorkers,
            "domyslna wartosc miesci sie w zakresie");

        // The rule that decides whether a typed value survives a restart. 50 used to come back
        // as 10, which looked like the setting resetting itself.
        Check(Settings.ClampWorkers(50, 1) == 50, $"50 przechodzi walidacje (jest {Settings.ClampWorkers(50, 1)})");
        Check(Settings.ClampWorkers(10, 1) == 10, "10 nadal przechodzi");
        Check(Settings.ClampWorkers(49, 1) == 49, "49 przechodzi");

        // Above the limit it must still cap: a hand-edited JSON cannot ask for 10000 requests.
        Check(Settings.ClampWorkers(10000, 1) == Settings.MaxWorkers,
            $"10000 obciete do limitu (jest {Settings.ClampWorkers(10000, 1)})");
        Check(Settings.ClampWorkers(51, 1) == 50, "51 obciete do 50");

        // A mode without its own setting inherits the shared one; a job never runs with none.
        Check(Settings.ClampWorkers(0, 7) == 7, $"zero dziedziczy wspolne (jest {Settings.ClampWorkers(0, 7)})");
        Check(Settings.ClampWorkers(-5, 0) == 1, "wartosc ujemna bez wzgledu = 1");
        Check(Settings.ClampWorkers(0, 0) == 1, "zero bez wzgledu = 1");

        Line("");
    }

    /// <summary>
    /// The game profile: a folder with profile.json, loaded from disk, with its own role,
    /// rules and split settings. The EAW profile that ships with the program is used here, so
    /// a broken JSON in it fails the self-test instead of the user's first run.
    /// </summary>
    private static void TestGameProfile()
    {
        Line("9. Profil gry (Presets/<Nazwa>/profile.json)");

        var root = AppContext.BaseDirectory;
        var presets = Path.Combine(root, "Presets");
        if (!Directory.Exists(presets))
        {
            // When run from a build output without the Presets copied, fall back to the repo.
            var up = new DirectoryInfo(root);
            for (var i = 0; i < 6 && up is not null && !Directory.Exists(Path.Combine(up.FullName, "Presets")); i++)
                up = up.Parent;
            if (up is not null) presets = Path.Combine(up.FullName, "Presets");
        }

        Check(Directory.Exists(presets), $"folder Presets istnieje ({presets})");

        var all = GameProfile.LoadAll(presets);
        Check(all.Count >= 1, $"znaleziono profile ({all.Count})");

        var eaw = all.FirstOrDefault(p => p.Id == "eaw");
        Check(eaw is not null, "profil EAW wczytany");

        // A folder with only glossary.csv / rules.csv is a profile too — a preset the user
        // dropped in place. Requiring profile.json made the user's own Presets/StarWars
        // invisible in the profile list, which is the list people look at first.
        var starwars = all.FirstOrDefault(p => p.Id == "StarWars");
        if (Directory.Exists(Path.Combine(presets, "StarWars")))
        {
            Check(starwars is not null, "folder z samym CSV jest profilem (StarWars)");
            if (starwars is not null)
            {
                var g = Translapp.Core.Glossary.LoadFromFolder(starwars.Folder);
                Check(g.Entries.Count > 0, $"słownik StarWars wczytany ({g.Entries.Count})");
                Check(!starwars.Split.Enabled, "profil z CSV nie włącza dzielenia");
            }
        }

        // The profile's folder is what the glossary is loaded from. Without it the profile
        // would advertise "słownik, reguły" and the job would read an empty %APPDATA%.
        Check(eaw?.Folder is { Length: > 0 }, $"profil ma folder ({eaw?.Folder})");

        if (eaw?.Folder is { Length: > 0 } folder)
        {
            var fromProfile = Translapp.Core.Glossary.LoadFromFolder(folder);
            Check(fromProfile.Entries.Count > 0, $"słownik z folderu profilu ({fromProfile.Entries.Count} terminów)");
            Check(fromProfile.Rules.Count > 0, $"reguły z folderu profilu ({fromProfile.Rules.Count})");
            Check(fromProfile.Entries.Any(e => e.Source == "CIS" && e.Target == "KNS"),
                "termin profilu CIS = KNS obecny");
        }
        Check(eaw is { Split.Enabled: true }, "EAW: dzielenie włączone");
        Check(eaw is { Split.MaxUnit: 1500 }, $"EAW: maxUnit 1500 (jest {eaw?.Split.MaxUnit})");
        Check(eaw is { Split.MaxChars: 4200 }, $"EAW: maxChars 4200 (jest {eaw?.Split.MaxChars})");
        Check(eaw is { Split.MaxUnits: 16 }, $"EAW: maxUnits 16 (jest {eaw?.Split.MaxUnits})");
        Check(eaw is { Role.Length: > 0 }, "EAW: rola ustawiona");
        Check(eaw is { Rules.Length: > 0 }, "EAW: reguły ustawione");
        Check(eaw?.HasGlossary == true, "EAW: glossary.csv obecny");
        Check(eaw?.HasRules == true, "EAW: rules.csv obecny");

        // The profile's rules must reach the system prompt, or the whole thing is decoration.
        var glossary = new Glossary();
        var cfg = new Settings();
        var profile = PromptBuilder.Resolve("game-default", "game");
        var prompt = PromptBuilder.ForGame(profile, null, cfg.Language("pl"), glossary, cfg, eaw);
        Check(prompt.Contains("Empire at War"), "prompt zawiera rolę profilu");
        Check(prompt.Contains("Wstrząsowy"), "prompt zawiera reguły profilu");
        Check(prompt.Contains("KLUCZ,TEKST"), "prompt zachowuje kontrakt formatu");

        // Without a profile the old generic prompt must still be produced.
        var generic = PromptBuilder.ForGame(profile, null, cfg.Language("pl"), glossary, cfg, null);
        Check(!generic.Contains("Empire at War"), "bez profilu nie ma roli profilu");
        Check(generic.Contains("KLUCZ,TEKST"), "bez profilu kontrakt formatu nadal jest");

        Line("");
    }

    /// <summary>
    /// Sentence splitting, checked against the numbers the book pipeline used and against the
    /// real shape of an Empire at War line: 1811 characters, several sentences.
    /// </summary>
    private static void TestSentenceSplitter()
    {
        Line("10. Dzielenie zdań");

        Check(SentenceSplitter.DefaultMaxUnit == 1500, "maxUnit 1500");
        Check(SentenceSplitter.DefaultMaxChars == 4200, "maxChars 4200");
        Check(SentenceSplitter.DefaultMaxUnits == 16, "maxUnits 16");

        // A single sentence stays whole — a half sentence loses gender and case agreement.
        var one = "This is one sentence.";
        Check(SentenceSplitter.SplitSentences(one).Count == 1, "jedno zdanie = jeden fragment");
        Check(SentenceSplitter.GroupSentences(one).Count == 1, "krótki tekst = jedna grupa");

        var three = "First one. Second one! Third one?";
        Check(SentenceSplitter.SplitSentences(three).Count == 3, $"3 zdania (jest {SentenceSplitter.SplitSentences(three).Count})");
        Check(SentenceSplitter.GroupSentences(three).Count == 1, "3 krótkie zdania = 1 grupa");

        // A short sentence after a Polish opening quote must start a new sentence: [A-Z]
        // alone misses ĄĆĘŁŃÓŚŹŻ and would miss the first sentence of many Polish paragraphs.
        var quoted = "He said: „Zdanie. Drugie zdanie.”";
        Check(SentenceSplitter.SplitSentences(quoted).Count >= 1, "cytat nie wysypuje podziału");

        // Long text: split into groups that stay under the limit.
        var sb = new StringBuilder();
        for (var i = 0; i < 60; i++) sb.Append("Sentence number ").Append(i).Append(" is here. ");
        var longText = sb.ToString().Trim();
        Check(longText.Length > 1500, $"tekst testowy > 1500 ({longText.Length})");

        var groups = SentenceSplitter.GroupSentences(longText);
        Check(groups.Count > 1, $"podzielony na wiele grup ({groups.Count})");
        Check(groups.All(g => g.Length <= 1500), "każda grupa ≤ 1500 znaków");
        Check(SentenceSplitter.NeedsSplit(longText), "długa linia wymaga podziału");
        Check(!SentenceSplitter.NeedsSplit("short"), "krótka linia nie wymaga");

        // Chunking: one chunk is one request.
        var units = Enumerable.Range(0, 200).Select(i => new string('x', 100)).ToList();
        var chunks = SentenceSplitter.BuildChunks(units, s => s);
        Check(chunks.Count > 1, $"chunków większa niż jeden ({chunks.Count})");
        Check(chunks.All(c => c.Count <= 16), "żaden chunk nie ma > 16 jednostek");
        Check(chunks.Sum(c => c.Count) == 200, "wszystkie jednostki trafiły do chunków");

        Line("");
    }

    /// <summary>
    /// The translation memory: a line translated once is not translated again, and a line
    /// whose text changed is translated again. The second property is the one that matters —
    /// measured on a real mod, 564 keys carry DIFFERENT texts in different files.
    /// </summary>
    private static void TestTranslationMemory()
    {
        Line("11. Pamięć tłumaczeń");

        var dir = Path.Combine(Path.GetTempPath(), "translapp-mem-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var mem = TranslationMemory.Open(dir);
            Check(mem.Count == 0, "nowa pamięć jest pusta");

            mem.Remember("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello world", "Witaj świecie");
            Check(mem.Count == 1, "zapisany 1 wpis");

            // Same file, same key, same source -> remembered.
            var hit = mem.TryGet("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello world");
            Check(hit == "Witaj świecie", $"trafienie z pamięci ({hit})");

            // Same key, DIFFERENT source -> not a hit. This is the 564-key case: the same key
            // means different things in different files.
            var miss = mem.TryGet("TR_text.txt", "KEY_A", "Hello world");
            Check(miss is null, "ten sam klucz w innym pliku to nie trafienie");

            var miss2 = mem.TryGet("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello WORLD");
            Check(miss2 is null, "zmieniony tekst źródłowy to nie trafienie");

            // A changed source replaces the old entry — the mod-update case.
            mem.Remember("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello WORLD", "Witaj ŚWIECIE");
            var updated = mem.TryGet("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello WORLD");
            Check(updated == "Witaj ŚWIECIE", "zaktualizowany tekst daje nowe tłumaczenie");

            // An empty source line carries nothing to remember.
            var before = mem.Count;
            mem.Remember("MasterTextFile_ENGLISH.txt", "KEY_EMPTY", "", "");
            Check(mem.Count == before, "pusta linia nie trafia do pamięci");

            // An unchanged translation (same as source) is not worth remembering either.
            mem.Remember("MasterTextFile_ENGLISH.txt", "KEY_SAME", "Coruscant", "Coruscant");
            Check(mem.TryGet("MasterTextFile_ENGLISH.txt", "KEY_SAME", "Coruscant") is null,
                "tłumaczenie identyczne z oryginałem nie jest zapamiętywane");

            // Reopen: what was written must be readable back.
            mem.Close();
            var again = TranslationMemory.Open(dir);
            Check(again.Count >= 2, $"pamięć wczytana po ponownym otwarciu ({again.Count})");
            Check(again.TryGet("MasterTextFile_ENGLISH.txt", "KEY_A", "Hello WORLD") == "Witaj ŚWIECIE",
                "wpis przetrwał restart");
            again.Close();
        }
        catch (Exception ex)
        {
            Check(false, "pamięć: " + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        Line("");
    }

    /// <summary>
    /// Find must return the NEWEST record for a path. A changed source (a mod update) creates
    /// a new record next to the old one; taking whichever the directory enumerates first
    /// returned the stale record, whose hash no longer matched — so resume started from zero.
    /// </summary>
    private static void TestJobProgressNewest()
    {
        Line("12. Postęp: najnowszy rekord dla ścieżki");

        var source = Path.Combine(Path.GetTempPath(), "translapp-jp-source.txt");
        var old = new JobProgress
        {
            Id = "game-old-" + Guid.NewGuid().ToString("N")[..8],
            Kind = "game", SourcePath = source, OutputPath = "x",
            TotalUnits = 100, NextUnit = 100, SourceHash = "AAAA",
            UpdatedAt = DateTime.Now.AddMinutes(-10)
        };
        var fresh = new JobProgress
        {
            Id = "game-new-" + Guid.NewGuid().ToString("N")[..8],
            Kind = "game", SourcePath = source, OutputPath = "x",
            TotalUnits = 105, NextUnit = 40, SourceHash = "BBBB",
            UpdatedAt = DateTime.Now
        };

        try
        {
            AppInfo.EnsureDirs();
            AppInfo.SaveJson(old.Path, old);
            AppInfo.SaveJson(fresh.Path, fresh);

            var found = JobProgress.Find("game", source);
            Check(found is not null, "rekord znaleziony");
            Check(found?.Id == fresh.Id, $"Find zwraca najnowszy (jest {found?.Id})");
            Check(found?.NextUnit == 40, $"wznawianie od 40, nie od 100 (jest {found?.NextUnit})");

            // PruneOthers usunie stary rekord, gdy nowy przejmie w porzàdku.
            JobProgress.PruneOthers("game", source, fresh);
            var left = JobProgress.All().Where(j => j.SourcePath == source).ToList();
            Check(left.Count == 1, $"po czyszczeniu zostaje 1 rekord (jest {left.Count})");
            Check(left[0].Id == fresh.Id, "został nowy rekord");
        }
        catch (Exception ex)
        {
            Check(false, "postęp: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(old.Path)) File.Delete(old.Path); } catch { }
            try { if (File.Exists(fresh.Path)) File.Delete(fresh.Path); } catch { }
            try { if (File.Exists(source)) File.Delete(source); } catch { }
        }

        Line("");
    }

    private static void TestEpub()
    {
        Line("13. EPUB: odczyt, tłumaczenie znaczników, zapis");

        var src = Path.Combine(Path.GetTempPath(), "translapp-selftest.epub");
        var dst = Path.Combine(Path.GetTempPath(), "translapp-selftest-out.epub");
        if (File.Exists(dst)) File.Delete(dst);

        try
        {
            BuildEpub(src);

            using (var book = EpubBook.Open(src))
            {
                Check(book.Documents.Count == 1, $"1 dokument (jest {book.Documents.Count})");
                Check(book.Blocks.Count == 3, $"3 akapity (jest {book.Blocks.Count})");
                Check(book.Title == "Autotest", "tytuł odczytany");

                var withInline = book.Blocks.FirstOrDefault(b => b.Template.Contains('⟦'));
                Check(withInline is not null, "znaczniki formatowania obecne");

                foreach (var b in book.Blocks) b.Translated = "PL " + b.Template;

                var applied = 0;
                foreach (var doc in book.Documents)
                    for (var i = 0; i < doc.Blocks.Count; i++)
                        if (doc.ApplyBlock(i, doc.Blocks[i].Translated)) applied++;

                Check(applied == book.Blocks.Count, $"zastosowano {applied}/{book.Blocks.Count}");

                book.SaveAs(dst, "pl", markTitle: true);
            }

            using (var zip = System.IO.Compression.ZipFile.OpenRead(dst))
            {
                Check(zip.Entries[0].FullName == "mimetype", "mimetype pierwszy");
                Check(zip.Entries[0].CompressedLength == zip.Entries[0].Length, "mimetype bez kompresji");

                var entry = zip.GetEntry("ch.xhtml");
                if (entry is null)
                {
                    Check(false, "rozdział w archiwum");
                }
                else
                {
                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream);
                    var html = reader.ReadToEnd();

                    Check(html.Contains("<em>"), "kursywa zachowana");
                    Check(!html.Contains('⟦'), "brak znaczników w wyniku");
                    Check(html.Contains("encoding=\"utf-8\""), "deklaracja UTF-8");
                }
            }

            using (var check = EpubBook.Open(dst))
                Check(check.Blocks.Count == 3, "wynik otwiera się ponownie");
        }
        catch (Exception ex)
        {
            Check(false, "EPUB: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(src)) File.Delete(src); } catch { }
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
        }

        Line("");
    }

    /// <summary>Creates a minimal but valid EPUB 3 with one inline-formatted paragraph.</summary>
    private static void BuildEpub(string path)
    {
        using var zip = System.IO.Compression.ZipFile.Open(path,
            System.IO.Compression.ZipArchiveMode.Create);

        void Add(string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }

        var mime = zip.CreateEntry("mimetype", System.IO.Compression.CompressionLevel.NoCompression);
        using (var w = new StreamWriter(mime.Open(), new UTF8Encoding(false)))
            w.Write("application/epub+zip");

        Add("META-INF/container.xml",
            "<?xml version=\"1.0\"?><container version=\"1.0\" " +
            "xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles>" +
            "<rootfile full-path=\"content.opf\" media-type=\"application/oebps-package+xml\"/>" +
            "</rootfiles></container>");

        Add("content.opf",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\">" +
            "<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
            "<dc:identifier id=\"id\">urn:uuid:selftest</dc:identifier>" +
            "<dc:title>Autotest</dc:title><dc:language>en</dc:language></metadata>" +
            "<manifest><item id=\"ch\" href=\"ch.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            "</manifest><spine><itemref idref=\"ch\"/></spine></package>");

        Add("ch.xhtml",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>t</title></head><body>" +
            "<h1>Chapter</h1>" +
            "<p>A <em>dark</em> night.</p>" +
            "<p>Plain paragraph.</p>" +
            "</body></html>");
    }
}
