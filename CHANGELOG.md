## 1.22.1

Game profile visibility and live preview fix.

### Fixed

- **The game profile was not restored after a restart** (and so the list looked empty even
  with `Presets/EAW` in place). The combo holds display names (`Star Wars: Empire at War`)
  while settings stores the id (`eaw`) — the restore compared the two and never matched, so
  the tab always landed on `(bez profilu)`. It now resolves the stored id to the profile and
  then to its name, and re-applies the profile on startup.
- **A profile's glossary and rules were never loaded.** Choosing the profile showed
  "słownik, reguły" while the job actually read `%APPDATA%\Translapp\glossary.csv`, which
  on a fresh install is empty. `Glossary.LoadFromFolder` now reads `glossary.csv` and
  `rules.csv` from the profile folder (58 terms and 13 rules for EAW), falling back to the
  global file only for the half a profile does not ship.
- **No live preview in the game tab.** The preview only read the output file from disk and
  opened as a modal dialog, so nothing was visible until the job ended. `GameTranslator`
  now exposes `LiveFiles` (set before the first request, kept after the job ends) and the
  preview window follows the job the same way the book tab does — rows fill in while the
  job runs, and the window stays open and populated after Cancel.
- **The preview button was disabled while a job ran**, which is exactly when watching the
  lines is the point. It is now available during the job.
- The profile, queue and memory switches are frozen while a job runs, together with the
  other settings that define the run.

### Verification

- 123/123 `--selftest` (4 new checks: profile folder present, glossary loaded from it,
  rules loaded from it, the CIS = KNS term is there).
- Profile restored on startup from a saved id: the tab shows `Star Wars: Empire at War`
  with "dzielenie: tak (>1500 znaków, grup max 16, znaków max 4200), słownik, reguły,
  partia 10".
- Live list measured while a 30-line job ran: `translated lines so far` 0 → 10 → 20 with
  `running=True`, and 30 after the end.

