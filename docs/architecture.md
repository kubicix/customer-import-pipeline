# Architecture and technical decisions

## Components

```mermaid
flowchart LR
    client["Client (curl, Scalar)"] -->|"HTTP + JWT"| api["Api"]
    browser["Browser"] -->|"Blazor circuit (SignalR)"| web["Web"]
    web -->|"HTTP + JWT: list, details, error page"| api
    browser -->|"HTTP + JWT: upload, CSV download (CORS)"| api
    api -->|"streams the file to disk"| uploads[("uploads volume")]
    api -->|"EF Core: job record, reads"| pg[("PostgreSQL")]
    worker["Worker (1..N replicas)"] -->|"job claim, COPY, counters"| pg
    worker -->|"reads the file"| uploads
    migrator["Migrator (one-shot)"] -->|"migrations, demo users"| pg
```

There are three backend processes. **Api** accepts uploads and serves the read endpoints. **Worker** claims jobs from
the queue and processes the file. **Migrator** sets up the schema and exits; in compose, `api` and `worker` start only
after the migrator has finished successfully. Migrations never run on application startup. `postgres`, `api` and
`worker` use `restart: unless-stopped`, so they come back on their own after a crash or a Docker restart; a crashed
worker's job is picked up again once its lease expires. The migrator is one-shot (`restart: "no"`). The optional
**Web** UI is a separate container; it talks to the API over HTTP only and has no database access.

## Lifecycle of a file

```mermaid
sequenceDiagram
    participant C as Client
    participant A as Api
    participant D as uploads
    participant P as PostgreSQL
    participant W as Worker
    C->>A: POST /api/v1/imports (multipart)
    A->>D: stream to disk, compute SHA-256 and size
    A->>D: validate the header row
    A->>P: import_jobs row (Pending)
    A-->>C: 202 Accepted, Location
    W->>P: claim job (FOR UPDATE SKIP LOCKED), lease
    W->>D: count records
    W->>P: total_rows
    loop each batch (5,000 rows)
        W->>D: read and validate
        W->>P: single transaction - fence, COPY, INSERT ON CONFLICT, errors, counters, checkpoint
    end
    W->>P: Completed or PartiallyCompleted
    C->>A: GET /api/v1/imports/{id}
    A-->>C: status, counters, progress
```

## Layers and dependency direction

```text
Domain  <-  Application  <-  Infrastructure  <-  Api / Worker / Migrator
```

- **Domain** (`CustomerImport.Domain`): `ImportJob`, `ImportStatus`, `ImportStatusPolicy`, error codes, `User`.
  Depends on no other project or package.
- **Application**: use cases (`UploadImportService`, `ImportProcessor`, `ImportQueryService`,
  `ErrorReportService`, `AuthService`), validation rules and the outward-facing interfaces (`IImportJobQueue`,
  `IImportBatchWriter`, `ICsvCustomerReader`, `IFileStorage` …). Does not depend on EF Core, Npgsql, CsvHelper or
  ASP.NET Core.
- **Infrastructure**: implementations of those interfaces using PostgreSQL, CsvHelper, local disk and JWT.
- **Hosts** do the composition (`ApiServiceCollectionExtensions`, `WorkerServiceCollectionExtensions`) and carry their
  own transport layer: endpoints, multipart reading, error handling, authentication and rate limiting in the Api;
  queue loops in the Worker. Hosts contain no business rules.

`CustomerImport.Web` depends on none of the layers; it redefines the DTOs as its own records.

The direction is enforced by NetArchTest tests in `tests/CustomerImport.UnitTests/Architecture/LayerDependencyTests.cs`
(including `Web_talks_to_the_Api_over_http_only`).
Validation rules implement `ICustomerFieldRule`; a new rule is added to DI without changing the validator.

## Business rule decisions

| Topic | Decision |
|---|---|
| Duplicate key | A match on `customer_no` **or** `national_id` is a duplicate (two separate unique indexes). `national_id` holds the Turkish national ID number (TCKN). Email and phone are not keys. |
| Who wins | Within a file, the lowest row number; across files, whichever commits first. The later row is rejected as `Duplicate`; the existing record is not updated. |
| Re-uploading the same file | Not rejected; a new job is created and every valid row becomes `Duplicate`. The SHA-256 is stored for record-keeping only. |
| Row number | Header = 1, first data record = 2. Fully blank lines do not consume a number. Checkpoints and the error report use the same definition. |
| Counter invariant | `processed_rows = success_rows + failed_rows + duplicate_rows` (`CHECK` constraint). |
| `Completed` | The file was processed to the end, `failed = 0` and `duplicate = 0`. |
| `PartiallyCompleted` | The file was processed to the end, `failed + duplicate > 0` (even if there are 0 successful rows). |
| `Failed` | The file could not be processed to the end: invalid header, a file with no data rows, invalid UTF-8, a record over 1 MB, a missing file, or `MaxAttempts` exhausted. Committed batches are not rolled back. |
| Delimiter | Taken from the header row: `,` or `;`. |
| Encoding | Strict UTF-8 (with or without BOM); an invalid byte is `INVALID_ENCODING`. Because the reader picks the encoding from the BOM, UTF-16/UTF-32 files with a BOM are also read. |
| Dates | Birth date: `yyyy-MM-dd`, `dd.MM.yyyy`. Registration date: those plus `yyyy-MM-ddTHH:mm:ss[K]`, `dd.MM.yyyy HH:mm:ss`; UTC if there is no offset. |
| Phone | `+90 5xx…`, `05xx…`, `5xx…` are accepted and stored as `+905XXXXXXXXX`. Turkish mobile numbers only. |
| Authorization | JWT Bearer. `Admin` sees all jobs, `Operator` sees only their own; another user's job returns 404. |
| File storage | Local disk; in compose, the `uploads` volume (`/data/uploads`) shared by Api and Worker. Processed files are not deleted (audit trail). |
| Limits | Files up to 500 MB; batches of 5,000 rows (rationale: [performance.md, "Batch size comparison"](performance.md#batch-size-comparison)); 2 concurrent jobs per worker; 2 min lease; at most 3 attempts. |

## Decision records

### 1. Queue: a PostgreSQL table

- **Chosen:** The `import_jobs` table is itself the queue (`Importing/PostgresImportJobQueue.cs`). A worker claims
  the oldest eligible job with `FOR UPDATE SKIP LOCKED` and writes `locked_by`, `lease_expires_at` and
  `attempt_count`. An eligible job is either `Pending` or `Processing` with an expired lease. The partial index
  `ix_import_jobs_queue` contains only active jobs. Lease times are computed with the database clock, `now()`.
- **Rejected:** RabbitMQ, Redis, Hangfire.
- **Why:** The job record and the queue entry are the same row, created in the same transaction; there is no "record
  written but message not sent" case (dual write) and no extra system to operate. The cost: with an empty queue, each
  worker loop runs a short query every `PollInterval` (2 s). This load was not measured. If the number of jobs, the
  number of workers or a need for low latency makes this query a problem, or if other services need to listen to the
  same events, the system moves to a broker; the `IImportJobQueue` interface keeps that change inside Infrastructure.

### 2. Write path: binary COPY + staging + ON CONFLICT DO NOTHING

- **Chosen:** `Importing/PostgresImportBatchWriter.cs`. Valid rows are written with Npgsql binary `COPY` into the
  `ON COMMIT DROP` temporary table `tmp_batch`, and from there into `customers` with
  `INSERT … SELECT … ORDER BY row_number ON CONFLICT DO NOTHING RETURNING`. Every row that was not inserted is a
  duplicate; a separate query finds which key matched.
- **Rejected:** EF `AddRange`/`SaveChanges`, row-by-row `INSERT`, in-memory deduplication with a `HashSet`, a
  pre-check `SELECT`.
- **Why:** Memory stays O(batch). The unique indexes are the sole arbiter of duplicates, so this is also correct for
  files running at the same time and for separate worker processes. A `HashSet` only sees its own process. The column
  types of `tmp_batch` match `customers` (`varchar(50)`, `char(11)`); with `text`, the comparison could not use the
  index. The plans are in [performance.md](performance.md).

### 3. Consistency: one transaction per batch + checkpoint

- **Chosen:** Each batch is a single `READ COMMITTED` transaction: lock the job row, insert the rows, write the
  duplicate and validation errors, increment the four counters in a single `UPDATE`, advance the `last_committed_row`
  checkpoint and the lease. If the worker crashes, the half-written batch is rolled back; the next attempt resumes
  from the checkpoint.
- **Rejected:** One transaction per file (locks held for minutes, growing WAL, restarting from scratch after a crash)
  and writing without a transaction (partial writes, counters drift from the data).
- **Why:** Every row is written exactly once. This was measured on 1M rows by killing and restarting the worker
  ([performance.md](performance.md), scenario c). If the commit itself fails, the batch is not retried, because the
  server may have committed it; once the lease expires, the job resumes from whichever checkpoint was committed.

### 4. Locking: fencing + FOR UPDATE on the job row

- **Chosen:** Every `UPDATE` in the queue methods (`SetTotalRows`, `Complete`, `Fail`, `Release`) carries the
  conditions `id`, `status = 'Processing'`, `locked_by` and `attempt_count`. The batch writer locks the job row with
  `SELECT … FOR UPDATE` under the same conditions and holds it until commit; the counter and checkpoint updates happen
  under this lock. On a worker that has lost its lease, the `UPDATE` affects 0 rows or the lock query returns no row;
  the worker stops with `LeaseLostException` and writes nothing.
- **Rejected:** Advisory locks.
- **Why:** An advisory lock is tied to a connection; with connection pooling and crashed processes it becomes unclear
  when ownership ends. Fencing values live in the row, so ownership can be queried at any time.

### 5. Isolation level: READ COMMITTED

- **Chosen:** Batch and queue transactions use `READ COMMITTED`. On a deadlock (`40P01`), a serialization failure
  (`40001`) or a transient error, the batch is rewritten from the start; at most three attempts in total, after which
  the error propagates and the job is picked up again once the lease expires.
- **Rejected:** `REPEATABLE READ` / `SERIALIZABLE`.
- **Why:** Correctness relies on the unique indexes, not on isolation: if two transactions insert the same key, one
  waits on the index, and when the other commits, `ON CONFLICT` skips the row. A higher level adds no guarantee, only
  more retries. Since the batch is in memory and a rollback undoes everything, retrying is safe.

### 6. Read and write separation

- **Chosen:** Job record creation (`ImportJobRepository.AddAsync`, `SaveChanges`), the read endpoints
  (`AsNoTracking`) and migrations use EF Core; row writes and the queue use raw Npgsql. The error list and the export
  are read with keyset pagination on the `(job_id, row_number)` index; the export streams into the response in
  1,000-row chunks.
- **Rejected:** MediatR, AutoMapper, Dapper.
- **Why:** MediatR brings a commercial license and a layer of indirection; services are called directly. The DTO
  mapping is a few lines in `ImportJobDto.From`. What Dapper would do is already done by EF's `SqlQueryRaw` and raw
  Npgsql; a third data access path is not needed.

### 7. Api and Worker as separate processes

- **Chosen:** Two separate hosts and containers.
- **Rejected:** A `BackgroundService` inside the Api.
- **Why:** Upload traffic and processing CPU scale independently (`--scale worker=N`); the CPU and memory used by
  processing do not affect the API process, and worker memory is capped separately (`mem_limit: 512m`). Both
  processes use the same PostgreSQL, so the database load is shared. The cost: files are seen through a shared volume.
  In production, S3 or Blob Storage would replace it; that is why `IFileStorage` exists.

### 8. Status semantics and re-uploads

- **Chosen:** If the file was processed to the end, the result is `Completed` or `PartiallyCompleted`
  (`ImportStatusPolicy`); `Failed` only says the end was not reached, and the reason is in `failureCode`. If the file
  is malformed (`INVALID_HEADER`, `INVALID_ENCODING`, `RECORD_TOO_LARGE` …), the job closes without retrying; on an
  unexpected error the job stays `Processing`, is picked up again once the lease expires, and closes with
  `MAX_ATTEMPTS_EXCEEDED` when `MaxAttempts` runs out. The same file can be uploaded again.
- **Rejected:** Counting a file that only has rejected rows as `Failed`; putting a unique index on the content digest
  (SHA-256) and rejecting re-uploads.
- **Why:** A rejected row is not a system failure. Since there is no retry endpoint, the way to continue a file that
  closed with `MAX_ATTEMPTS_EXCEEDED` is to upload it again: committed rows count as `Duplicate`, and the rest are
  inserted. For a job that closed because of a defect in the file, the file must be fixed first; the fixed file
  already has a different digest. Duplicate detection lives in the row-level unique indexes.

### 9. Security

- **Chosen:** the controls below. **Rejected:** cookie sessions and ASP.NET Core Identity (only `PasswordHasher` is
  used). **Why:** The API is stateless, the clients are curl and Scalar, and two fixed roles are enough.
- **Identity and ownership:** JWT HS256; issuer, audience, lifetime and algorithm are validated; the Api refuses to
  start if the signing key is shorter than 32 bytes. A fallback policy requires authentication on every endpoint; only
  login, health and documentation are anonymous. The ownership check lives in one place
  (`ImportQueryService.GetAuthorizedAsync`); another user's job and a nonexistent job get the same 404. Login also
  performs a hash verification for unknown users and returns the same response in both cases.
- **Rate limiting:** login is limited to 5 per minute per username + IP, uploads to 10 per minute per user; exceeding
  the limit returns 429 with `Retry-After`.
- **Path traversal:** files are written to disk under a generated name (`{uuid}.csv`); on read, the name is checked
  against this pattern. The name sent by the user is only displayed.
- **Size:** the request size limit is raised only on the upload endpoint; bytes are counted while the file is written
  to disk, and when the limit is exceeded the partial file is deleted and 413 is returned. A 1 MB per-record limit and
  a 64K-character header limit prevent an unclosed quote from filling memory.
- **CSV injection:** in the error report, cells starting with `=`, `+`, `-`, `@`, a tab or CR are prefixed with `'`
  (`CsvCellSanitizer`).
- **Personal data:** row contents and TCKN values are not written to logs; the request log does not read the query
  string, headers or body; CsvHelper exceptions carry no values. Raw rows are returned only from the error endpoints,
  to the job's owner or an Admin. No masking is applied on these endpoints.
- **Other:** `X-Content-Type-Options: nosniff` on every response; CORS only for configured origins; OpenAPI and Scalar
  are off by default; 500 responses contain no internal details.
- **To add for production:** refresh tokens and token revocation, column-level encryption for TCKN and masking in the
  error report, antivirus scanning of uploaded files, reading secrets from a secret store.

### 10. Deliberately left out

- **Chosen:** no cancel/retry endpoint, no table partitioning, no upsert.
- **Rejected:** adding any of these three.
- **Why:** Retrying is already automatic (lease + `MaxAttempts`); a failed file is uploaded again. At the measured
  volumes the indexes are sufficient ([performance.md](performance.md)); if `import_row_errors` grows very large it can
  be partitioned by `job_id` or by time. An existing customer is never updated; a later record is reported as a
  duplicate.

### 11. UI: Blazor Interactive Server

- **Chosen:** .NET 10 Blazor Web App, Interactive Server, `prerender: false`, MudBlazor. The JWT is stored encrypted
  in the tab's sessionStorage via `ProtectedSessionStorage` and kept in the circuit; for uploads and downloads it is
  passed to the browser JS only as an argument at call time.
- **Rejected:** a React/Angular SPA (a second language and build toolchain), Blazor WebAssembly (larger initial load,
  and the API calls stay the same anyway).
- **Why:** One language and one solution; the typed `ImportApiClient` tracks the API contract with C# records. Files
  do not pass through the circuit: `upload.js` sends the file from the browser straight to the API, and `download.js`
  downloads the report with `fetch` + Bearer (the token is only passed as an argument at call time and is not stored).
  The list polls every 2 s while there are active jobs; the details page polls only `GET /imports/{id}`; the costly
  `/summary` is called once at the start and once at the end of a job. The error table fetches 50 rows at a time with
  a cursor. When the Web container is recreated, open sessions are dropped and users must sign in again, because the
  Data Protection keys are not persisted.
