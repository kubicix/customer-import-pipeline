# Measurement records

This folder is the raw source of the numbers in `docs/performance.md`. Each line is the output produced during the
measurement itself; only file paths were shortened to the file name.

## `load-test-results.jsonl`

`scripts/load-test.ps1` writes a `RESULT {...}` line at the end of each run. This file contains that line for every
scenario; the `scenario` field identifies the scenario. Before each measurement the database was reset with `docker compose down -v`.

| `scenario` | Description |
|---|---|
| `a` | Single 1M-row file, batch 5,000 (run 1, freshly started containers) |
| `bs5000r1`, `bs5000r2` | Runs 2 and 3 of the same scenario |
| `b` | Two 1M files at the same time (`-Parallel 2`), 50% overlapping customers |
| `c` | Worker killed with `docker compose kill worker` while processing a 1M file, then `up -d worker` |
| `bs1000`, `bs20000` | Single 1M file, batch 1,000 and 20,000 |
| `k10` | `samples/customers_10k.csv`, for memory comparison |

Fields: `apiSeconds` = the API's `startedAt` → `completedAt` difference; `rowsPerSecond` is computed from the script's own
clock; `workerPeakMiB` / `apiPeakMiB` = the highest container memory sampled with `docker stats`.

Additional record for scenario (c) that the API does not show (the job's database row and table counts, after the job finished):

```text
status=PartiallyCompleted attempt_count=2 processed=1000000 success=950000 failed=30000 duplicate=20000
select count(*) from customers         -> 950000
select count(*) from import_row_errors -> 50000
```

At the end of scenario (b), `select count(*) from customers` → 1425001 (the sum of the two jobs' successful counts).

## Docker smoke test

On a clean install (`docker compose down -v`, `docker compose up --build -d`):

```text
customer-import-api-1      Up (healthy)
customer-import-migrator-1 Exited (0)
customer-import-postgres-1 Up (healthy)
customer-import-worker-1   Up
--- run 1
IMP-20261130-000001 status=PartiallyCompleted total=10000 processed=10000 success=9500 failed=300 duplicate=200
--- run 2 (same file)
IMP-20261130-000002 status=PartiallyCompleted total=10000 processed=10000 success=0 failed=300 duplicate=9700
```

With `docker compose up -d --scale worker=3`, 6 files were uploaded back to back; all six finished as `PartiallyCompleted`
(0 / 300 / 9,700) and the jobs were spread across the loops of the three worker containers (6 distinct `WorkerId`s in the worker logs).

## UI (browser verification)

With Playwright against `http://localhost:5081`, while the compose stack was running (2026-12-01):

- Login (admin and operator), session survives F5, logout; a protected page without a session redirects to `/login`; a wrong
  password shows "Kullanıcı adı veya şifre hatalı." (Incorrect username or password.)
- A 10k file was uploaded via the file picker and via drag-and-drop; the list went from "Bekliyor" (Pending) to "Kısmen tamamlandı"
  (Partially completed) without a page refresh. A `.txt` file was rejected on the client; a malformed header returned a Turkish 400 message.
- A 1M file (99.4 MB) was uploaded through the UI; the detail page refreshed every 2 s: "Bekliyor" (Pending) → "İşleniyor" (Processing)
  (175,000 … 850,000) → "Kısmen tamamlandı" (Partially completed) (~50 s). While the job was running, the download button was disabled and showed a hint.
- With the upload throttled to 5 MB/s, progress for a 1M file went from 9% to 93%; web container memory stayed at
  83.8–85.9 MiB (77 MiB idle): the file does not pass through the Blazor circuit.
- Detail of the first `samples/customers_10k.csv` job: 10,000 / 9,500 / 300 / 200 (same as [samples/README.md](../../samples/README.md)).
  "Daha fazla yükle" (Load more) 50 → 100 / 500; the "Mükerrer" (Duplicate) filter 50 / 200 and only duplicate rows.
- "Hata raporunu indir (CSV)" (Download error report): `hatalar-IMP-20261130-000001.csv`, `delimiter=semicolon`, UTF-8 BOM preserved,
  500 records (300 Validation + 200 Duplicate) = invalid + duplicate.
- An operator navigating to the URL of an Admin's job gets the "İş bulunamadı" (Job not found) page (API 404).
- When the export request was given an artificial 401: `/login?expired=True` and "Oturum süresi doldu. Lütfen yeniden giriş yapın."
  (Session expired. Please sign in again.)
- At a width of 390 px, the list and detail pages have `scrollWidth == clientWidth` (no horizontal overflow).
