## 1.22.2

Game profile visibility.

### Fixed

- **A Presets folder with only glossary.csv and rules.csv was invisible.** The profile list
  required `profile.json`, so a set the user dropped in place — e.g. `Presets/StarWars` with
  53 terms and 13 rules — never appeared, and the tab showed `(bez profilu)`. A folder now
  counts as a profile when it has a `profile.json` OR a glossary/rules CSV; without the json
  it simply keeps the selected prompt and no splitting.
- **A fresh install landed on `(bez profilu)`** even with profiles present: nothing is stored
  yet, so the list fell back to its first entry. It now picks the first profile found.
- The count and ids of the profiles found are written to the log at startup
  (`Profile gier: 2 (eaw, StarWars)`), so an empty list is diagnosable without guessing.

### Verification

- 126/126 `--selftest` (3 new checks: a CSV-only folder is a profile, its glossary loads
  with 53 terms, it does not switch splitting on).
- Startup log on a clean config: `Profile gier: 2 (eaw, StarWars)`, and the tab shows
  `Star Wars: Empire at War` with its description instead of `(bez profilu)`.

