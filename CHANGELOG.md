## 1.22.0

Game profiles, sentence splitting, translation memory, queue.

### Added

- **Game profiles.** A profile is a folder under `Presets/` with `profile.json` (role, rules,
  split settings) plus optional `glossary.csv` and `rules.csv`. Choosing one in the game tab
  swaps in that game's own instructions — the ones its translation pipeline was written
  with — and its splitting settings. Nothing is hard-coded: adding a game means adding a
  folder. Ships with **Star Wars: Empire at War**, reconstructed from the original
  `translate_eaw_mod.py` (role, terminology rules, `CIS → KNS`, `Concussion → Wstrząsowy`,
  grammatical gender fixes) and 58 glossary terms.
- **Sentence splitting for long lines.** Measured: one Empire at War planetary history line
  is 1811 characters. Sent whole it is truncated by the model and comes back half
  translated, with no error anywhere. A line longer than the threshold is cut into sentence
  groups (`maxUnit` 1500) — never inside a sentence, because half a sentence loses gender
  and case agreement — and groups are packed into requests of `maxChars` 4200 and
  `maxUnits` 16. Numbers taken from the book pipeline that was proven on 20 000 lines.
  A group that comes back missing is retried alone once; if it still fails the whole line
  is marked failed and keeps its source text rather than being written half translated.
- **Translation memory** (`translapp-memory.jsonl` next to the output). Every finished line
  is remembered under **(file, key, source hash)** — not the key alone, because 564 keys in
  one real mod carry different texts in different files. A mod update with ten new lines
  costs ten translations, not twenty thousand. A line whose source text changed gets a new
  hash and is translated again, replacing the old entry.
- **Queue all files** checkbox: every scanned file goes into one job, ignoring the list
  selection.
- **Split preview** button: how many lines of the current scan exceed the limit, how they
  would be cut, and a sample cut — computed on the real files, not described in prose.
- Game profile, queue and memory switches are remembered between runs.

### Verification

- 119/119 `--selftest`, including 16 profile checks (the shipped EAW profile loads, its role
  and rules reach the system prompt, the format contract is still there, and without a
  profile the generic prompt is unchanged), 15 sentence-splitting checks and 10 memory checks.
- End-to-end against a mock API on a file shaped like a real mod: 4 lines in, a 1800-char
  line split into groups and rejoined (2909 chars out), `TEXT_EMPTY,` kept with its comma.
- **Mod update measured:** change one line -> `fromMemory=1, translated=1`; run again ->
  `fromMemory=2`, zero requests to the model.

# Changelog

## 1.21.4

Game tab layout fix.

### Fixed

- **The workers field in the game tab stretched across the whole row and painted over the
  prompt combo.** The field sat in an `Auto` grid column together with its hint: a wrapping
  `TextBlock` in an `Auto` column is measured at infinite width, so the hint took one very
  long line and dragged the column with it — the spinner then expanded to that width. It now
  has a fixed 132 px width and left alignment, exactly like the book tab, and the hint moved
  below the row where it wraps against the real window width. The book tab was unaffected
  because its hint lives in a `*` column.

## 1.21.3

Neutralised test data.

### Changed

- **All book-derived examples in tests and docs were replaced with invented ones.** The
  private-use-area decoder was documented with a real author name and book title from a
  converted EPUB, the hyphen-merge test used a real sentence from the same book, and both
  the README and the CHANGELOG quoted it. A regression test is supposed to prove the
  mechanism works, not carry somebody's reading material — the fixtures are now
  `JAN KOWAŃSKI` / `KRONIKA` / `Forsch-` + `ung`, which exercise the exact same code paths.
  Behaviour is unchanged: the same 77 checks pass against the new fixtures.

## 1.21.2

Worker limit raised to 50, worker field widened.

### Changed

- **The worker limit is now 50 instead of 10**, and it lives in one constant
  (`Settings.MaxWorkers`) instead of the literal `10` that was copied into eleven places: the
  spinner maximums, three clamps in `Settings.Load`, two clamps in the views, and both
  translators. Raising it in the UI alone would have been undone silently — `Load` cut any
  stored value above 10, so a typed 50 came back as 10 after a restart and looked like the
  setting resetting itself.
- **The worker field was too narrow for two digits.** `NumericUpDown` is now 132 px wide, so
  a two-digit value is not clipped by the spinner buttons.
- Labels now read `Pracownicy (1–50)` in all 10 interface languages. The Polish text in the
  views still said `(1–10)` even after the key changed — the key is the Polish string, so
  both had to move together or the label would have been right in nine languages and wrong
  in the one it is written in.

### Added

- **The hint under the field warns about the real limit**: above roughly 10 workers it only
  helps with several API keys, because providers count requests per key — one key at 50
  workers produces a queue of 429s, not speed. Raising a maximum without saying that is a
  trap.
- Validation moved into `Settings.ClampWorkers(value, fallback)`, which the test can call:
  a rule that decides whether a typed value survives a restart has to be verifiable, not
  re-implemented inside the test.

### Verification

- 77/77 `--selftest`, including ten worker-limit cases (50 accepted, 51 and 10000 capped,
  zero inheriting the shared value, negative falling back to one).

## 1.21.1

Preview window: autoscroll, estimate, copy, column width.

### Added

- **Autoscroll to the latest translated paragraph** — a checkbox, on by default while
  following a live job. It scrolls once per newly finished paragraph, not once per tick:
  a `ScrollIntoView` every 700 ms would pin the view and make reading an earlier paragraph
  impossible. Turning it off is a deliberate choice that stays off.
- **Estimated time to the end** — `Pozostało około 3 min 20 s • 6,2 akapitów/min • koniec
  około 23:41`, refreshed with the live view. Two decisions make the number trustworthy: the
  rate counts only paragraphs finished **in this session** (a resumed book would otherwise
  claim a rate it never had), and nothing is shown until five paragraphs are done, because
  one slow request at the start would otherwise set the rate for the whole book.
- **Copy a paragraph together with its translation** — a button, `Ctrl+C`, and a context menu
  with `Kopiuj akapit` / `Kopiuj oryginał` / `Kopiuj tłumaczenie`. The clipboard gets the
  **whole** text: the table shortens lines for display, and copying used to take a display
  value, so a long paragraph was silently cut. A paragraph without a translation pastes as
  its original alone, with no dangling blank line.
- Autoscroll, estimate and copy strings in all 10 interface languages.

### Changed

- **The file-name column in the preview no longer swallows the width.** It was a fixed 70 px:
  too narrow for `index_split_000.html`, and in a mod preview a wide empty box next to short
  keys. It is now measured from the longest key in the file and clamped, so it fits its
  content and leaves the two text columns the rest of the window. Header and rows share one
  measured width — sizing each grid with `Auto` would have put the `Oryginał`/`Tłumaczenie`
  labels at different positions than their own data.

### Verification

- 67/67 `--selftest`, including nine estimate cases (steady rate, resumed job, too-small
  sample, finished job, zero elapsed) and the copy tests proving a 900-character paragraph
  survives intact.

## 1.21.0

Paragraph integrity release.

### Fixed

- **Words cut across two paragraphs are now translated whole.** A PDF→EPUB converter emits
  one `<p>` per printed line, so a word broken at the right margin arrived as two unrelated
  segments: `…bei seiner <em>Forsch-</em>` and `ung gearbeitet, Bäcker im Dorf…`. Each was sent
  to the model on its own, and the reader got `…Forsch-` / `ung…` — a fragment nobody
  can read, in every language. `BookDocument` now glues such a pair back into one block at
  load time, before the text reaches the model, and the second element is removed from the
  DOM when the joined translation is written back.
  The rule is deliberately narrow, because a wrong merge is worse than a visible hyphen:
  the earlier block must end with a hyphen that is not preceded by a space (a dash is not a
  line break) and must contain at least one letter, and the later block must start with a
  **lowercase** letter. `Nord-` / `Süd-Achse` therefore stays split, and so does `myślnik -`.
  Inline markup is handled: markers of the absorbed block are renumbered so the two cannot
  share tag ids, and closing markers move behind the joined word so emphasis covers the
  whole word instead of its first half.
- **Resume refuses a progress file from the old segmentation.** Gluing changes paragraph
  numbering, and the sidecar is keyed by index — a stale one would have dropped translated
  text into the wrong paragraphs, silently and only in the output file. A different unit
  count now discards the old progress and says so in the log.
- **The paragraph preview no longer flashes while it refreshes.** The live timer replaced
  the whole `ItemsSource` every 700 ms, which rebuilt every container and visibly repainted
  the table. The list now binds to an `ObservableCollection` that is synced per item
  (removals, moves, insertions only), and each row raises `PropertyChanged`, so a finished
  paragraph repaints one cell.
- **A sorted or filtered preview no longer loses the row under the cursor.** The selection is
  restored by row identity, and a row that gains a translation leaves the „only missing”
  view without reshuffling the rest.

### Added

- **Copy a paragraph together with its translation**: a button, `Ctrl+C`, and a context menu
  with `Kopiuj akapit` / `Kopiuj oryginał` / `Kopiuj tłumaczenie`. The clipboard gets the
  **whole** text — the table shortens lines for display, and copying used to be a display
  value, so a long paragraph was silently cut. A paragraph without a translation pastes as
  its original alone, with no dangling blank line.
- **Autoscroll to the latest translated paragraph.** A checkbox, on by default while
  following a live job. It scrolls once per newly finished paragraph, not once per tick —
  a `ScrollIntoView` every 700 ms would pin the view and make reading an earlier paragraph
  impossible. Turning it off is a deliberate choice that stays off.
- **Estimated time to the end.** `Pozostało około 3 min 20 s • 6,2 akapitów/min • koniec
  około 23:41`, refreshed with the live view. Two decisions make the number trustworthy:
  the rate counts only paragraphs finished **in this session** (a resumed book would
  otherwise claim a rate it never had), and no estimate is shown until five paragraphs are
  done — one slow request at the start would otherwise set the rate for a whole book.
- `Paragraph copy`, autoscroll and estimate strings in all 10 interface languages.

### Changed

- **The file-name column in the preview no longer swallows the width.** It was a fixed 70 px:
  too narrow for `index_split_000.html`, and in a mod preview a wide empty box next to
  short keys. It is now measured from the longest key in the file and clamped, so it fits
  its content and leaves the two text columns the rest of the window. The header and the
  rows share one measured width — sizing each grid with `Auto` would have put the
  `Oryginał`/`Tłumaczenie` labels at different positions than their own data.

### Verification

- 67/67 `--selftest`, including a new dehyphenation case built from the pair that started
  this (two hyphen pairs merged, a German compound and a dash left alone, markup balanced,
  no empty `<p>` left behind) and a copy test proving an 900-character paragraph survives
  intact.

## 1.20.0

Multilingual interface release.

### Fixed

- **Prompt combo boxes refresh immediately after a language change.** The cause was that
  `RefreshCounters()` in `SettingsView`, `GameView` and `BookView` existed and was called
  through `T.Changed` -> `ReapplyTexts`, but its body was empty, so the chain ran and did
  nothing. The refresh now happens directly in those three methods.
- **Hard list reload in `PromptBox.Fill`**: `ItemsSource = null` -> `SelectedItem = null`
  -> `UpdateLayout()` -> new list. Without it Avalonia kept the old containers and showed
  names in the previous language despite the new collection.
- **`ItemTemplate` replaced by `ToString()`** (`PromptChoice`): a `FuncDataTemplate`
  creates a control once and caches it per item, so changing `ItemsSource` did not refresh
  the rendered text.
- **Built-in prompts reload at startup**, after `EnsureFile`/`SanitizeFile` and before the
  main window. Previously an installation whose `prompts.csv` was in a different language
  than the interface showed stale names until the language was switched by hand.
- **Preview window title follows the interface language** instead of freezing at the value
  it had when the window opened.

### Added

- Git repository with `.gitignore` (`bin`, `obj`, `publish`, `backup`, `Presets`) and
  `.gitattributes`.
- `crash.log` records the full stack trace of every unhandled exception.

### Verification

- 36/36 `--selftest`, 202/202 interface strings and 58/58 format patterns in 10 languages.
- Three startup scenarios: fresh install, Polish CSV with a German UI, English CSV with a
  Polish UI.
