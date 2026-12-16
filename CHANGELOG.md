## 1.22.3

Workers actually parallel, resume actually resumes.

### Fixed

- **30 workers did not mean 30 requests.** Parallelism lived only between files: the
  semaphore allowed `workers` FILES at once, and inside a file the batches ran one after
  another. With five Empire at War files that meant five tasks and 25 idle workers — and
  the largest file (11 488 lines) still went batch by batch. Batches are now translated in
  waves inside the file, with one gate for the whole job so the number the user sets is
  the number of requests in flight (5 files x 30 workers was briefly 150 — the gate caps
  it at 30). Measured on a 600-line file against a mock with a 0.3 s delay:
  `workers=1` 18 388 ms -> `workers=4` 4 612 ms (4,0x) -> `workers=10` 1 870 ms (9,8x)
  -> `workers=30` 635 ms (29,0x), `max_inflight=30`. Output order verified intact for
  every setting.
- **Resume could restart from zero after a mod update.** `JobProgress.Find` took the first
  record the directory happened to enumerate, and a changed source leaves the old record
  next to the new one. The stale record's hash no longer matched, so the file was
  translated from scratch. `Find` now returns the newest record for the path, and the
  stale ones are pruned when a new one takes over.
- **A cancelled job left the wave half-written.** Batches now run in a wave; the wave is
  written only up to the last contiguous finished batch, so no line is lost and none is
  written twice on resume. Verified: cancel at 280/400 lines -> resume finished the
  remaining 120 with 12 requests, both files contiguous.
- A mod update with 5 new lines on a 400-line file costs one request (the 5 new lines),
  the other 400 come from the translation memory.

### Verification

- 131/131 `--selftest` (5 new checks: Find returns the newest record, resumes from its
  NextUnit, and the stale record is pruned).
- Measured speedup and `max_inflight` above; output order checked on 5 files x 200 lines
  with `workers=30` — all five ordered, `max_inflight=30`.

