# Performance

Every number in this file was actually measured on this machine; no unmeasured value is reported. Timings are
machine-specific. The goal is to show the order of magnitude and the memory behavior.

## 1 million row load test

**Environment.** Windows 11, Docker Desktop, 12 logical cores. The system was started with `docker compose` (see README):
a single `worker` container with `mem_limit: 512m`, `DOTNET_gcServer=0`; PostgreSQL `postgres:17-alpine` with default settings.
Before each scenario, `docker compose down -v` reset the database and the upload volume, so every measurement starts with an
empty `customers` table.

**Data.** Generated with `tools/CustomerImport.SampleData` and not committed to the repo (stored under `$env:TEMP`):

```powershell
dotnet run --project tools/CustomerImport.SampleData -c Release -- --rows 1000000 --out $env:TEMP\customers_1m.csv --seed 42
```

The file is 104 MB with 1,000,000 data rows; the generator's expected result is `successful=950000, invalid=30000, duplicate=20000`.
For scenario (b), a 1,500,000-row file (same seed) was generated and split in two: A = rows 1–1,000,000,
B = rows 500,001–1,500,000. The two files overlap by 500,000 rows (50%).

**Measurement.** `scripts/load-test.ps1` performs the upload, polls the job every 1 s until it reaches a terminal state, and
meanwhile samples container memory with `docker stats --no-stream` (roughly one sample every 2 s). The memory columns are not process RSS but
the container (cgroup) memory usage reported by `docker stats`; this value includes the file cache (see "API memory"). "Duration" is the
`startedAt` → `completedAt` difference returned by the API (from the moment the worker picks up the job until it finishes); upload time is reported separately.

### Results

| Scenario | Duration | Rows/s | Worker peak memory | API peak memory | Result |
|---|---|---|---|---|---|
| (a) Single 1M file, batch 5,000 — run 1 | 81.2 s | 12,321 | 58.2 MiB | 188.9 MiB | 950,000 / 30,000 / 20,000, `PartiallyCompleted` |
| (a) same, run 2 | 71.7 s | 13,955 | 57.4 MiB | 192.2 MiB | same |
| (a) same, run 3 | 68.7 s | 14,560 | 57.0 MiB | 191.5 MiB | same |
| (b) 2 × 1M concurrently, 50% overlap | 133.3 s and 138.3 s (wall clock 140.4 s) | 14,456 total (2M / 138.35 s) | 59.2 MiB | 305.7 MiB | A: 474,978 / 30,114 / 494,908; B: 950,023 / 30,044 / 19,933 |
| (c) `docker compose kill worker` while processing 1M, then `up -d worker` | 186.9 s (including ~2 min lease wait) | — | 59.3 MiB | 200.7 MiB | 950,000 / 30,000 / 20,000, `attempt_count = 2` |
| Comparison: 10k file (`samples/customers_10k.csv`) | 0.8 s | — | 49.6 MiB | 70.6 MiB | 9,500 / 300 / 200 |

The "Result" column is successful / invalid / duplicate counts. In every job the invariant
`processed = success + failed + duplicate = total` held. The upload (104 MB) took 0.4–0.6 s in every scenario.

**(a) Single file.** Worker memory is 57–58 MiB at 1M rows and 49.6 MiB at 10k rows: the difference is about 8 MiB, i.e. on
the order of one batch, and does not grow with file size. About 11% of the 512 MiB limit was used, with no OOM. Three
runs of the same scenario ranged from 68.7 to 81.2 s. The first run used freshly started containers (cold cache and JIT).

**(b) Two concurrent files.** The two jobs were processed in parallel by two loops of the same worker. Total throughput stayed
on the same order as a single file (the bottleneck is database writes, not the worker), and worker memory did not change (59.2 MiB). At the end
the `customers` table held 1,425,001 rows; this exactly equals the sum of the two jobs' successful counts, so no
row was written twice and none was lost. With sequential processing, the expected successful count for the same 1.5M rows is 1,425,000.
The 1-row difference comes from processing order. A duplicate row in the generator repeats only one of the two keys
(`Customer ID` or `National ID`) of an earlier valid row; its other key is new. If two duplicates of the same original row,
one repeating its `Customer ID` and the other its `National ID`, are committed before the original, both are
inserted and the original counts as a duplicate on both keys: the successful count goes up by 1. If only a single duplicate
arrives before the original, the count does not change (the winner and the duplicate swap places). The order can only change at the
boundary between the part A processes alone and the overlapping part (around row 500,000): B starts with the rows
right after that boundary. The unique indexes guarantee in every case that each key appears at most once in the table.

**(c) Killing the worker.** 35 s after the load script started, progress read from the database was 385,000 rows.
2 s later the worker was killed with `docker compose kill worker` (`SIGKILL`), and 8 s after that it was restarted with `up -d worker`
(shell timestamps 22:20:09, 22:20:11, 22:20:19). Two more batches were committed in those two seconds;
progress stopped at the last committed batch (395,000). Once the dead worker's lease
(`LeaseDuration` 2 min) expired, a loop of the new worker picked up the job with `attempt 2` and resumed from the checkpoint. Final
state:

```text
status=PartiallyCompleted attempt_count=2 processed=1000000 success=950000 failed=30000 duplicate=20000
select count(*) from customers         -> 950000
select count(*) from import_row_errors -> 50000
```

The numbers are identical to an uninterrupted run. The half-finished batch was rolled back and reprocessed; no row was
written twice and no error row was recorded twice. The longer total duration is the lease wait.

**API memory.** `docker stats` also counts the container's file cache. After the 1M upload, the API container's
`/sys/fs/cgroup/memory.stat` values were: `anon` 43 MiB (the application's own memory), `file` 144 MiB (page cache of the upload file
written to disk). So the API does not load the file into memory; it streams it to disk. The 189–306 MiB in the table
is mostly this cache, which the kernel reclaims when needed. The same measurement for the worker: `anon` 41 MiB.

### Batch size comparison

Single 1M file, clean database before each measurement; the batch size was passed to the worker via the `Import__BatchSize` environment variable.

| Batch size | Duration | Rows/s | Worker peak memory |
|---|---|---|---|
| 1,000 | 67.8 s | 14,745 | 51.1 MiB |
| 5,000 (3 runs) | 81.2 / 71.7 / 68.7 s | 12,321 / 13,955 / 14,560 | 58.2 / 57.4 / 57.0 MiB |
| 20,000 | 64.4 s | 15,516 | 61.7 MiB |

On this machine the duration difference is within measurement noise: the spread across the three 5,000 runs (12.5 s) is larger than
the difference between 1,000 and 20,000 (3.4 s). Memory grows slightly with batch size (51 → 62 MiB), but stays far below the 512 MiB limit.

**Chosen value: 5,000.** Since speed was not the deciding factor, the choice was based on other effects:

- Each batch is a single transaction and holds the job row's lock for the duration of the batch. 20,000 makes the transaction and the lock
  roughly four times longer.
- On a deadlock or serialization failure the batch is retried from the start; if the worker dies, the half-finished batch is reprocessed.
  The repeated work is proportional to batch size.
- Progress is updated once per batch: 5,000 rows is a 0.5% step on a 1M file. 1,000 would mean 1,000 commits
  for the same file and brought no measured speed gain.

## Query plans

The `EXPLAIN (ANALYZE, BUFFERS)` output of each query is pasted below exactly as PostgreSQL printed it.
The goal is to show that the queries on the hot path and the read endpoints use the right index and stay
in the millisecond range even on a 1 million row table. The one exception is the single-query export attempt measured in 2c; that is why the code was switched to chunked reads.

**Measurement environment.** A throwaway `postgres:17-alpine` container (`shared_buffers=256MB`, Docker Desktop, Windows 11).
The schema was created from `db/schema.sql`, generated from the EF migration (the same schema the test fixture creates).
Data was generated with `generate_series`, followed by `VACUUM ANALYZE`:

| Table | Rows | Note |
|---|---|---|
| `customers` | 1,000,000 | two unique indexes (`ux_customers_customer_no`, `ux_customers_national_id`) |
| `import_jobs` | 60,000, then 60,040 | 3 users with 20,000 jobs each; at the end 20 `Pending`, 5 expired `Processing`, 3 `Processing` with no attempts left. For plans 1a, 1b and 1c, 40 more jobs were added for a 4th user, followed by `ANALYZE` |
| `import_row_errors` | 1,000,000 | 5 jobs x 200,000 errors (70% `Validation`, 30% `Duplicate`) |

Each query was run once (the cache was not warmed separately; `read=` blocks appear on first runs); timings are
specific to this machine and are given only to illustrate the shape of the plan. 1a, 1b and 1c were taken after the extra 40-job user
was added; the other plans (1d-1f, 2, 3, 4) were taken with the initial 60,000-job data. The queue `UPDATE` queries were measured inside `BEGIN ... ROLLBACK`, so no data changed.

### 1. Job list

`GET /api/v1/imports`: `ORDER BY uploaded_at DESC, id DESC LIMIT 20`. `id` only decides the order among equal `uploaded_at`
values; this way a job never shows up on two pages.

**1a. Operator, user with many jobs (20,000 jobs).**

```text
Limit  (cost=0.51..5.69 rows=20 width=372) (actual time=0.057..0.059 rows=20 loops=1)
  Buffers: shared hit=5
  ->  Incremental Sort  (cost=0.51..5150.55 rows=19887 width=372) (actual time=0.057..0.058 rows=20 loops=1)
        Sort Key: uploaded_at DESC, id DESC
        Presorted Key: uploaded_at
        Full-sort Groups: 1  Sort Method: quicksort  Average Memory: 30kB  Peak Memory: 30kB
        Buffers: shared hit=5
        ->  Index Scan using ix_import_jobs_uploaded on import_jobs j  (cost=0.29..4255.64 rows=19887 width=372) (actual time=0.020..0.043 rows=21 loops=1)
              Filter: (uploaded_by = '00000000-0000-0000-0000-000000000002'::uuid)
              Rows Removed by Filter: 42
              Buffers: shared hit=5
Planning Time: 0.048 ms
Execution Time: 0.099 ms
```

Comment: since new jobs come first, the planner scans the `ix_import_jobs_uploaded` index from the start and finds the user's
first 20 rows (63 rows read); sorting is just a 20-row `Incremental Sort`.

**1b. Operator, user with few jobs (40 jobs).**

```text
Limit  (cost=4.35..80.73 rows=20 width=372) (actual time=0.096..0.098 rows=20 loops=1)
  Buffers: shared hit=14
  ->  Incremental Sort  (cost=4.35..103.65 rows=26 width=372) (actual time=0.095..0.096 rows=20 loops=1)
        Sort Key: uploaded_at DESC, id DESC
        Presorted Key: uploaded_at
        Full-sort Groups: 1  Sort Method: quicksort  Average Memory: 30kB  Peak Memory: 30kB
        Buffers: shared hit=14
        ->  Index Scan using ix_import_jobs_owner on import_jobs j  (cost=0.41..102.48 rows=26 width=372) (actual time=0.025..0.029 rows=21 loops=1)
              Index Cond: (uploaded_by = '00000000-0000-0000-0000-000000000004'::uuid)
              Buffers: shared hit=5
Planning:
  Buffers: shared hit=219
Planning Time: 1.163 ms
Execution Time: 0.155 ms
```

Comment: when the user has few jobs, the planner switches to the `ix_import_jobs_owner (uploaded_by, uploaded_at DESC)` index
and reads only this user's rows.

**1c. Operator, status filter (`status=Completed`).**

```text
Limit  (cost=4.35..80.78 rows=20 width=372) (actual time=0.031..0.032 rows=20 loops=1)
  Buffers: shared hit=5
  ->  Incremental Sort  (cost=4.35..103.71 rows=26 width=372) (actual time=0.030..0.031 rows=20 loops=1)
        Sort Key: uploaded_at DESC, id DESC
        Presorted Key: uploaded_at
        Full-sort Groups: 1  Sort Method: quicksort  Average Memory: 30kB  Peak Memory: 30kB
        Buffers: shared hit=5
        ->  Index Scan using ix_import_jobs_owner on import_jobs j  (cost=0.41..102.54 rows=26 width=372) (actual time=0.015..0.018 rows=21 loops=1)
              Index Cond: (uploaded_by = '00000000-0000-0000-0000-000000000004'::uuid)
              Filter: ((status)::text = 'Completed'::text)
              Buffers: shared hit=5
Planning Time: 0.056 ms
Execution Time: 0.056 ms
```

Comment: the status filter is a cheap `Filter` outside the index; the query reads 5 pages from the same index.

**1d. Admin (all jobs).**

```text
Limit  (cost=0.37..2.63 rows=20 width=372) (actual time=0.026..0.027 rows=20 loops=1)
  Buffers: shared hit=4
  ->  Incremental Sort  (cost=0.37..6777.29 rows=60000 width=372) (actual time=0.025..0.026 rows=20 loops=1)
        Sort Key: uploaded_at DESC, id DESC
        Presorted Key: uploaded_at
        Full-sort Groups: 1  Sort Method: quicksort  Average Memory: 32kB  Peak Memory: 32kB
        Buffers: shared hit=4
        ->  Index Scan using ix_import_jobs_uploaded on import_jobs j  (cost=0.29..4077.29 rows=60000 width=372) (actual time=0.013..0.015 rows=21 loops=1)
              Buffers: shared hit=4
Planning Time: 0.033 ms
Execution Time: 0.064 ms
```

Comment: `ix_import_jobs_uploaded` is read from the start and stops after the first 20 rows.

**1e. Total count (`LongCountAsync`).**

```text
Aggregate  (cost=1129.10..1129.11 rows=1 width=8) (actual time=2.572..2.573 rows=1 loops=1)
  Buffers: shared hit=1 read=179
  ->  Index Only Scan using ix_import_jobs_owner on import_jobs j  (cost=0.41..1078.51 rows=20234 width=0) (actual time=0.064..1.995 rows=20000 loops=1)
        Index Cond: (uploaded_by = '00000000-0000-0000-0000-000000000002'::uuid)
        Heap Fetches: 0
        Buffers: shared hit=1 read=179
Planning:
  Buffers: shared hit=6
Planning Time: 0.057 ms
Execution Time: 2.589 ms
```

Comment: `Index Only Scan`, `Heap Fetches: 0` (the table is vacuumed). Since this counts all of the user's jobs, it grows
linearly with the job count; 2.6 ms for 20,000 jobs.

**1f. Comparison: without `id` as the secondary sort key.**

```text
Limit  (cost=0.29..4.47 rows=20 width=372) (actual time=0.025..0.034 rows=20 loops=1)
  Buffers: shared hit=5
  ->  Index Scan using ix_import_jobs_uploaded on import_jobs j  (cost=0.29..4227.29 rows=20234 width=372) (actual time=0.025..0.032 rows=20 loops=1)
        Filter: (uploaded_by = '00000000-0000-0000-0000-000000000002'::uuid)
        Rows Removed by Filter: 40
        Buffers: shared hit=5
Planning Time: 0.046 ms
Execution Time: 0.052 ms
```

Comment: with only `ORDER BY uploaded_at DESC`, the ordering comes entirely from the index and the `Incremental Sort` disappears.
The cost of adding `id` is just a 20-row sort; it was accepted because it removes the risk of jobs being repeated or lost
at a page boundary.

### 2. Error list and export

`import_row_errors` has a single index: `ux_import_row_errors_job_row (job_id, row_number)` (unique).
Keyset pagination, export order and the "a row is never stored twice" rule all rely on this index.

**2a. Error page (keyset): `job_id = @id AND row_number > @cursor ORDER BY row_number LIMIT 51`.**

```text
Limit  (cost=0.42..55.11 rows=51 width=177) (actual time=0.046..0.065 rows=51 loops=1)
  Buffers: shared hit=7 read=3
  ->  Index Scan using ux_import_row_errors_job_row on import_row_errors e  (cost=0.42..107105.91 rows=99888 width=177) (actual time=0.046..0.062 rows=51 loops=1)
        Index Cond: ((job_id = 'aa95683d-771c-4c25-8899-6ca67e7858b6'::uuid) AND (row_number > 100000))
        Buffers: shared hit=7 read=3
Planning:
  Buffers: shared hit=84
Planning Time: 0.378 ms
Execution Time: 0.075 ms
```

Comment: `Index Scan`, with `Index Cond` covering both `job_id` and `row_number > cursor`; however far the cursor advances,
the time stays constant (51 rows, 0.08 ms). With `OFFSET`, the skipped rows would be read too.

**2b. Error page with a `type=Duplicate` filter.**

```text
Limit  (cost=0.42..185.54 rows=51 width=177) (actual time=0.022..0.079 rows=51 loops=1)
  Buffers: shared hit=26 read=1
  ->  Index Scan using ux_import_row_errors_job_row on import_row_errors e  (cost=0.42..107355.63 rows=29577 width=177) (actual time=0.022..0.075 rows=51 loops=1)
        Index Cond: ((job_id = 'aa95683d-771c-4c25-8899-6ca67e7858b6'::uuid) AND (row_number > 100000))
        Filter: ((error_type)::text = 'Duplicate'::text)
        Rows Removed by Filter: 119
        Buffers: shared hit=26 read=1
Planning Time: 0.038 ms
Execution Time: 0.091 ms
```

Comment: same index, with `error_type` applied as a `Filter`; 170 rows were read for 51 matches. If the type distribution is
skewed (a rare type), the filter reads more rows; in this data set (30% `Duplicate`) it is negligible.

**2c. CSV export, first attempt: a single query `job_id = @id ORDER BY row_number` (all error rows, no chunking).**

```text
Gather Merge  (cost=46330.81..65650.29 rows=165584 width=177) (actual time=62.680..107.966 rows=200000 loops=1)
  Workers Planned: 2
  Workers Launched: 2
  Buffers: shared hit=25638 read=433, temp read=4623 written=4632
  ->  Sort  (cost=45330.78..45537.76 rows=82792 width=177) (actual time=58.484..64.322 rows=66667 loops=3)
        Sort Key: row_number
        Sort Method: external merge  Disk: 13328kB
        Buffers: shared hit=25638 read=433, temp read=4623 written=4632
        Worker 0:  Sort Method: external merge  Disk: 11392kB
        Worker 1:  Sort Method: external merge  Disk: 12264kB
        ->  Parallel Seq Scan on import_row_errors e  (cost=0.00..31207.33 rows=82792 width=177) (actual time=0.015..26.881 rows=66667 loops=3)
              Filter: (job_id = 'aa95683d-771c-4c25-8899-6ca67e7858b6'::uuid)
              Rows Removed by Filter: 266667
              Buffers: shared hit=25566 read=433
Planning Time: 0.034 ms
Execution Time: 115.139 ms
```

Comment: **the index is not used here.** Since the job's 200,000 errors are 20% of the table, the planner chooses a parallel
`Seq Scan` + `Sort` and spills the sort to disk (`external merge`, about 36 MB of temp files; the size grows linearly with the job's error
count). Application memory would stay constant, but the first row would not arrive until the sort finished, and a single reader
would hold a connection for the entire download. That is why `ImportErrorStore.StreamAsync` was not written this way.

**Current code (chunked export).** `StreamAsync` reads the report in chunks of 1,000 rows:
`WHERE job_id = @id AND row_number > @cursor ORDER BY row_number LIMIT 1000`; as long as a chunk comes back full, the cursor becomes the last
`row_number`, and it stops when a short chunk arrives. This query has the same shape as the error page query in 2a (only
`LIMIT 1000` instead of `LIMIT 51`), so its plan is the `Index Scan using ux_import_row_errors_job_row` shown in 2a:
no sort, the first row arrives immediately, and each chunk is a separate short-lived query (the connection returns to the pool between chunks).
At most one chunk (1,000 rows) is held in memory.

**Measured plan of the chunked export query.** The plans were taken on the database from the last load test run (batch 5,000, run 3),
after it finished: `customers` with 950,000 rows, the job's 50,000 errors, after `VACUUM ANALYZE import_row_errors`. First chunk (`row_number > 0`):

```text
Limit  (cost=0.41..132.24 rows=1000 width=249) (actual time=0.029..0.312 rows=1000 loops=1)
  Buffers: shared hit=508
  ->  Index Scan using ux_import_row_errors_job_row on import_row_errors e  (cost=0.41..6590.94 rows=49995 width=249) (actual time=0.029..0.268 rows=1000 loops=1)
        Index Cond: ((job_id = '01a22dee-a25f-756f-84b2-785f4bb4bb5f'::uuid) AND (row_number > 0))
        Buffers: shared hit=508
Planning:
  Buffers: shared hit=160
Planning Time: 0.912 ms
Execution Time: 0.384 ms
```

A chunk from the middle of the file (`row_number > 500000`):

```text
Limit  (cost=0.41..193.48 rows=1000 width=249) (actual time=0.040..0.374 rows=1000 loops=1)
  Buffers: shared hit=473 read=9
  ->  Index Scan using ux_import_row_errors_job_row on import_row_errors e  (cost=0.41..4847.89 rows=25108 width=249) (actual time=0.039..0.329 rows=1000 loops=1)
        Index Cond: ((job_id = '01a22dee-a25f-756f-84b2-785f4bb4bb5f'::uuid) AND (row_number > 500000))
        Buffers: shared hit=473 read=9
Planning:
  Buffers: shared hit=160
Planning Time: 1.076 ms
Execution Time: 0.446 ms
```

Comment: both chunks use `Index Scan using ux_import_row_errors_job_row`; there is no sort, and the time is independent of the cursor
position (about 0.4 ms per 1,000 rows). The full export of the same job was downloaded through the API
(`GET /api/v1/imports/{id}/errors/export`): 50,000 error rows, 10.4 MB, first byte at 46 ms, download took 0.22 s.

**2d. Error code distribution for the summary (`unnest(error_codes) ... GROUP BY`).**

```text
Sort  (cost=34277.45..34277.45 rows=1 width=40) (actual time=76.747..81.107 rows=2 loops=1)
  Sort Key: (count(*)) DESC, code.code
  Sort Method: quicksort  Memory: 25kB
  Buffers: shared hit=25617 read=401
  ->  Finalize GroupAggregate  (cost=34277.18..34277.44 rows=1 width=40) (actual time=76.719..81.079 rows=2 loops=1)
        Group Key: code.code
        Buffers: shared hit=25614 read=401
        ->  Gather Merge  (cost=34277.18..34277.42 rows=2 width=40) (actual time=76.714..81.074 rows=6 loops=1)
              Workers Planned: 2
              Workers Launched: 2
              Buffers: shared hit=25614 read=401
              ->  Sort  (cost=33277.16..33277.16 rows=1 width=40) (actual time=73.340..73.341 rows=2 loops=3)
                    Sort Key: code.code
                    Sort Method: quicksort  Memory: 25kB
                    Buffers: shared hit=25614 read=401
                    Worker 0:  Sort Method: quicksort  Memory: 25kB
                    Worker 1:  Sort Method: quicksort  Memory: 25kB
                    ->  Partial HashAggregate  (cost=33277.14..33277.15 rows=1 width=40) (actual time=73.301..73.302 rows=2 loops=3)
                          Group Key: code.code
                          Batches: 1  Memory Usage: 24kB
                          Buffers: shared hit=25598 read=401
                          Worker 0:  Batches: 1  Memory Usage: 24kB
                          Worker 1:  Batches: 1  Memory Usage: 24kB
                          ->  Nested Loop  (cost=0.00..32863.18 rows=82792 width=32) (actual time=0.022..65.891 rows=66667 loops=3)
                                Buffers: shared hit=25598 read=401
                                ->  Parallel Seq Scan on import_row_errors  (cost=0.00..31207.33 rows=82792 width=40) (actual time=0.014..27.001 rows=66667 loops=3)
                                      Filter: (job_id = 'aa95683d-771c-4c25-8899-6ca67e7858b6'::uuid)
                                      Rows Removed by Filter: 266667
                                      Buffers: shared hit=25598 read=401
                                ->  Function Scan on unnest code  (cost=0.00..0.01 rows=1 width=32) (actual time=0.000..0.000 rows=1 loops=200000)
Planning:
  Buffers: shared hit=106
Planning Time: 0.800 ms
Execution Time: 81.214 ms
```

Comment: since `error_codes` is not in the index, the job's rows are read (parallel `Seq Scan`, 200,000 rows, 77 ms).
This query runs only on the summary endpoint, once per job, and the result of a finished job never changes; if it turns out to be
called often, the result can be cached. It is not on the hot path.

### 3. Queue: claiming a job (`PostgresImportJobQueue.TryClaimAsync`)

The partial index `ix_import_jobs_queue (uploaded_at) WHERE status IN ('Pending','Processing')` contains only active
jobs; even with a history of 60,040 jobs, the worker looks at an index of only 28 rows.

**3a. Step 1: close jobs that have run out of attempts.**

```text
Update on import_jobs  (cost=0.14..14.09 rows=0 width=0) (actual time=0.285..0.285 rows=0 loops=1)
  Buffers: shared hit=51 read=7 dirtied=10
  ->  Index Scan using ix_import_jobs_queue on import_jobs  (cost=0.14..14.09 rows=1 width=428) (actual time=0.021..0.023 rows=3 loops=1)
        Filter: ((attempt_count >= 3) AND ((status)::text = 'Processing'::text) AND (lease_expires_at < now()))
        Rows Removed by Filter: 25
        Buffers: shared hit=2 read=1
Planning Time: 0.069 ms
Execution Time: 0.415 ms
```

Comment: `Index Scan using ix_import_jobs_queue`; past jobs (Completed/Failed) are never touched.

**3b. Step 2: claim the next job with `FOR UPDATE SKIP LOCKED`.**

```text
Update on import_jobs j  (cost=0.98..9.00 rows=1 width=302) (actual time=0.173..0.174 rows=1 loops=1)
  Buffers: shared hit=26 dirtied=3
  InitPlan 1
    ->  Limit  (cost=0.14..0.69 rows=1 width=30) (actual time=0.054..0.054 rows=1 loops=1)
          Buffers: shared hit=4 dirtied=1
          ->  LockRows  (cost=0.14..14.35 rows=26 width=30) (actual time=0.053..0.053 rows=1 loops=1)
                Buffers: shared hit=4 dirtied=1
                ->  Index Scan using ix_import_jobs_queue on import_jobs  (cost=0.14..14.09 rows=26 width=30) (actual time=0.014..0.014 rows=1 loops=1)
                      Filter: (((status)::text = 'Pending'::text) OR (((status)::text = 'Processing'::text) AND (lease_expires_at < now())))
                      Buffers: shared hit=2
  ->  Index Scan using pk_import_jobs on import_jobs j  (cost=0.29..8.32 rows=1 width=302) (actual time=0.082..0.083 rows=1 loops=1)
        Index Cond: (id = (InitPlan 1).col1)
        Buffers: shared hit=7 dirtied=1
Planning:
  Buffers: shared hit=5
Planning Time: 0.131 ms
Execution Time: 0.224 ms
```

Comment: the inner query locks the first eligible row on `ix_import_jobs_queue` with `LockRows` + `LIMIT 1`
(1 row read), and the outer `UPDATE` goes through the primary key. Because the `OR` in the `WHERE` clause is covered by the partial index's
condition (`status IN ('Pending','Processing')`), the planner can choose the partial index.

### 4. Duplicate detection (`PostgresImportBatchWriter`, duplicate classification step)

`tmp_batch` was created with the same column types as `customers` (`varchar(50)`, `char(11)`), as in the real batch writer;
of its 5,000 rows, 2,500 are new and 2,500 already exist in `customers`. `tmp_inserted` contains the first 2,500 rows.
As in the real code, the temp tables were not `ANALYZE`d (autovacuum does not look at temp tables).

```text
Insert on import_row_errors  (cost=80.85..8380.61 rows=0 width=0) (actual time=28.370..28.373 rows=0 loops=1)
  Buffers: shared hit=38947 read=1334 dirtied=97 written=90, local hit=89
  ->  Hash Anti Join  (cost=80.85..8380.61 rows=231 width=166) (actual time=0.775..22.024 rows=2500 loops=1)
        Hash Cond: (b.row_number = i.source_row_number)
        Buffers: shared hit=31184 read=1329 dirtied=1, local hit=89
        ->  Seq Scan on tmp_batch b  (cost=0.00..81.62 rows=462 width=202) (actual time=0.003..0.283 rows=5000 loops=1)
              Buffers: local hit=77
        ->  Hash  (cost=42.60..42.60 rows=3060 width=4) (actual time=0.264..0.265 rows=2500 loops=1)
              Buckets: 4096  Batches: 1  Memory Usage: 120kB
              Buffers: local hit=12
              ->  Seq Scan on tmp_inserted i  (cost=0.00..42.60 rows=3060 width=4) (actual time=0.005..0.088 rows=2500 loops=1)
                    Buffers: local hit=12
        SubPlan 1
          ->  Index Only Scan using ux_customers_customer_no on customers c  (cost=0.42..4.44 rows=1 width=0) (actual time=0.003..0.003 rows=1 loops=2500)
                Index Cond: (customer_no = (b.customer_no)::text)
                Heap Fetches: 0
                Buffers: shared hit=6244 read=1257
        SubPlan 2
          ->  Index Only Scan using ux_customers_national_id on customers c_1  (cost=0.42..4.44 rows=1 width=0) (actual time=0.001..0.001 rows=1 loops=2500)
                Index Cond: (national_id = b.national_id)
                Heap Fetches: 0
                Buffers: shared hit=7431 read=70
        SubPlan 3
          ->  Index Only Scan using ux_customers_customer_no on customers c_2  (cost=0.42..4.44 rows=1 width=0) (actual time=0.001..0.001 rows=1 loops=2500)
                Index Cond: (customer_no = (b.customer_no)::text)
                Heap Fetches: 0
                Buffers: shared hit=7501
        SubPlan 4
          ->  Index Only Scan using ux_customers_national_id on customers c_3  (cost=0.42..4.44 rows=1 width=0) (actual time=0.001..0.001 rows=1 loops=2500)
                Index Cond: (national_id = b.national_id)
                Heap Fetches: 0
                Buffers: shared hit=7501
        SubPlan 5
          ->  Index Only Scan using ux_customers_customer_no on customers c_4  (cost=0.42..4.44 rows=1 width=0) (never executed)
                Index Cond: (customer_no = (b.customer_no)::text)
                Heap Fetches: 0
        SubPlan 6
          ->  Index Only Scan using ux_customers_national_id on customers c_5  (cost=0.42..4.44 rows=1 width=0) (never executed)
                Index Cond: (national_id = b.national_id)
                Heap Fetches: 0
        SubPlan 7
          ->  Index Only Scan using ux_customers_customer_no on customers c_6  (cost=0.42..4.44 rows=1 width=0) (never executed)
                Index Cond: (customer_no = (b.customer_no)::text)
                Heap Fetches: 0
        SubPlan 8
          ->  Index Only Scan using ux_customers_national_id on customers c_7  (cost=0.42..4.44 rows=1 width=0) (never executed)
                Index Cond: (national_id = b.national_id)
                Heap Fetches: 0
Planning:
  Buffers: shared hit=89
Planning Time: 1.126 ms
Trigger for constraint fk_import_row_errors_import_jobs_job_id: time=34.923 calls=2500
Execution Time: 63.571 ms
```

Comment: all eight subqueries are `Index Only Scan using ux_customers_customer_no / ux_customers_national_id`; there is no
`Seq Scan` at all on the 1,000,000-row `customers` table, and `Heap Fetches: 0`. Because the column types match, the comparison has the form
`customer_no = (b.customer_no)::text` (varchar -> text is only a label change) and the index stays usable;
if the staging column were `text`, the cast would land on the table side and the index would be disabled. Total execution for 2,500 duplicate rows
is 64 ms, of which 35 ms is the `import_row_errors` foreign key check.
