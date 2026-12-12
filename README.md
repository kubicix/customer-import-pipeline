# Customer CSV Import

A high-volume CSV import pipeline for customer records, built with .NET 10, PostgreSQL and Blazor.

Users upload CSV files of up to 1,000,000 rows through a REST API. A separate worker process validates each row in the
background, bulk-writes the valid records to PostgreSQL, and stores duplicate and invalid rows in their own table with
the reason they were rejected. Progress, the error list, a summary and a downloadable CSV error report are all served
by the API, and a Blazor UI sits on top of it.

![Imports page](docs/images/ui-imports.png)

## Highlights

- **Streaming end to end.** The upload is streamed to disk and the file is streamed through the parser; at most one
  batch is held in memory. 1M rows import in about 70 seconds with the worker peaking at **~58 MiB**.
- **Fast bulk writes.** Npgsql binary `COPY` into a temp table, then `INSERT … ON CONFLICT DO NOTHING` into
  `customers`; unique indexes are the single source of truth for duplicates, even across concurrent files.
- **A queue on PostgreSQL.** Jobs are claimed with `FOR UPDATE SKIP LOCKED`, held by a renewable lease with fencing,
  and resumed from the last committed checkpoint if a worker dies. Workers scale out with `--scale worker=N`.
- **Consistent counters.** Each batch commits data, counters and checkpoint in one transaction;
  `processed = success + failed + duplicate` is enforced by a `CHECK` constraint.
- **Clean architecture.** Domain / Application / Infrastructure / Api / Worker / Web projects, with layer rules
  enforced by architecture tests (NetArchTest).
- **Production concerns.** JWT auth with Admin/Operator roles and per-owner access, rate limiting, RFC 9457
  ProblemDetails errors, structured JSON logs, health checks, OpenAPI + Scalar docs, CI.
- **Deployed to Azure.** The same images run on Azure Container Apps with PostgreSQL Flexible Server, Key Vault and
  managed identity, defined in Terraform and Bicep ([architecture diagram](#deploying-to-azure)), and on Azure App
  Service, also with Terraform ([App Service](#app-service)).

## Documentation

- [Architecture and design decisions](docs/architecture.md)
- [API reference](docs/api.md)
- [Performance measurements](docs/performance.md) and [raw benchmark records](docs/benchmarks/README.md)
- [Sample data](samples/README.md)
- [Infrastructure as code (Terraform, Bicep)](infra/README.md)
- [Azure App Service deployment (Terraform)](docs/azure-app-service.md)

## Tech stack

| Area | Choice |
|---|---|
| Backend | .NET 10, ASP.NET Core minimal APIs, background `Worker` service |
| Database | PostgreSQL 17, EF Core (migrations, queries), Npgsql binary `COPY` (bulk writes) |
| CSV | CsvHelper, streaming reader with delimiter detection (`,` / `;`) and strict UTF-8 |
| UI | Blazor (Interactive Server), MudBlazor |
| Auth | JWT bearer (HS256), ASP.NET Core `PasswordHasher` |
| Tests | xUnit, Testcontainers (PostgreSQL), NetArchTest |
| Ops | Docker Compose, GitHub Actions, Azure Container Apps, Terraform, Bicep |

> The domain targets Turkish customer data: it validates the Turkish national ID number (TCKN) checksum and Turkish
> mobile numbers, and the UI and row-level validation messages are in Turkish. Code, API contracts and error codes
> are in English.

## Prerequisites

- Docker with Docker Compose v2 (`docker compose`). Nothing else is needed to run the system.
- .NET 10 SDK, only for running the tests and developing. `global.json` asks for SDK `10.0.100` or a later 10.0
  feature band.

## Quick start

Run the commands from the repository root.

**1. Environment file.** `.env.example` holds values generated for local development only; `.env` is git-ignored.

```powershell
Copy-Item .env.example .env      # PowerShell
```

```bash
cp .env.example .env             # bash
```

**2. Start the system.**

```bash
docker compose up --build -d
```

`postgres` becomes healthy, `migrator` applies the migrations, creates the demo users and exits with code 0, then
`api`, `worker` and `web` start. Check with `docker compose ps` that `api` and `web` are `healthy`.

- Web UI: <http://localhost:5081> (change with `WEB_PORT` in `.env`)
- API: <http://localhost:5080> (change with `API_PORT` in `.env`)
- API docs (Scalar): <http://localhost:5080/scalar/v1>
- OpenAPI JSON: <http://localhost:5080/openapi/v1.json>

The docs pages are off by default; the compose file turns them on with `Api__ExposeDocs=true`.

**3. Demo users.** The migrator creates two users. Their passwords are in `.env`:

| User | Role | Password (`.env` key) | Can see |
|---|---|---|---|
| `admin` | `Admin` | `SEED_ADMIN_PASSWORD` | All jobs |
| `operator` | `Operator` | `SEED_OPERATOR_PASSWORD` | Only the jobs they uploaded |

**4. Upload the sample file.** `samples/customers_10k.csv` contains 10,000 rows of synthetic data. On an empty
database the expected result is 9,500 imported, 300 invalid and 200 duplicate rows, with status
`PartiallyCompleted` (see [samples/README.md](samples/README.md)).

PowerShell (in Windows PowerShell 5.1 `curl` is an alias of `Invoke-WebRequest`, hence `curl.exe`):

```powershell
$api = "http://localhost:5080"
$password = (Select-String -Path .env -Pattern '^SEED_OPERATOR_PASSWORD=(.*)$').Matches[0].Groups[1].Value
$login = Invoke-RestMethod -Method Post -Uri "$api/api/v1/auth/login" -ContentType "application/json" `
    -Body (@{ userName = "operator"; password = $password } | ConvertTo-Json)
$headers = @{ Authorization = "Bearer $($login.accessToken)" }

$job = curl.exe -s -X POST "$api/api/v1/imports" -H "Authorization: Bearer $($login.accessToken)" `
    -F "file=@samples/customers_10k.csv" | ConvertFrom-Json
$job.jobNumber

# A few seconds later:
Invoke-RestMethod -Uri "$api/api/v1/imports/$($job.id)" -Headers $headers
Invoke-RestMethod -Uri "$api/api/v1/imports/$($job.id)/summary" -Headers $headers
Invoke-WebRequest -Uri "$api/api/v1/imports/$($job.id)/errors/export" -Headers $headers -OutFile errors.csv
```

bash:

```bash
API=http://localhost:5080
PASSWORD=$(grep '^SEED_OPERATOR_PASSWORD=' .env | cut -d= -f2-)
TOKEN=$(curl -s -X POST "$API/api/v1/auth/login" -H "Content-Type: application/json" \
  -d "{\"userName\":\"operator\",\"password\":\"$PASSWORD\"}" | sed -E 's/.*"accessToken":"([^"]+)".*/\1/')

ID=$(curl -s -X POST "$API/api/v1/imports" -H "Authorization: Bearer $TOKEN" \
  -F "file=@samples/customers_10k.csv" | sed -E 's/.*"id":"([^"]+)".*/\1/')

# A few seconds later:
curl -s "$API/api/v1/imports/$ID" -H "Authorization: Bearer $TOKEN"
curl -s "$API/api/v1/imports/$ID/errors?limit=5" -H "Authorization: Bearer $TOKEN"
curl -s -o errors.csv "$API/api/v1/imports/$ID/errors/export" -H "Authorization: Bearer $TOKEN"
```

Every endpoint, with sample responses and error codes, is documented in [docs/api.md](docs/api.md).

**Stopping.** `docker compose down` stops the containers; `docker compose down -v` also deletes the database and
upload volumes. The worker scales horizontally: `docker compose up -d --scale worker=3`.

## How it works

```text
            upload (streamed)                   claim (SKIP LOCKED + lease)
Browser/API ───────────────► Api ──► file store ◄──────────────── Worker ×N
                              │                                    │
                              └─► import_jobs (Pending) ◄──────────┤ counters + checkpoint per batch
                                                                   ├─► customers         (binary COPY → ON CONFLICT DO NOTHING)
                                                                   └─► import_row_errors (invalid + duplicate rows, with reasons)
```

1. `POST /api/v1/imports` streams the multipart body to storage, checks size, extension, encoding and the header
   row, and records an `import_jobs` row with a job number such as `IMP-20261130-000001`.
2. A worker claims the job, reads the file row by row and validates each row (required fields, TCKN checksum, email,
   phone, dates, customer number). All errors of a row are reported together.
3. Every 5,000 rows it writes one transaction: valid rows go to `customers`, rejected and duplicate rows go to
   `import_row_errors`, and the counters and checkpoint move forward.
4. The job ends as `Completed`, `PartiallyCompleted` or `Failed`. The error list (keyset-paginated), summary and CSV
   error report are available from the API and the UI.

## Feature map

| Feature | Where |
|---|---|
| Streaming upload with size and format checks | `POST /api/v1/imports`: `Endpoints/ImportEndpoints.cs`, `Upload/MultipartFileReader.cs`, `Application/Imports/UploadImportService.cs`. 413 `FILE_TOO_LARGE`, 415, `UNSUPPORTED_FILE_TYPE`, `EMPTY_FILE`, `INVALID_HEADER`, `INVALID_ENCODING` |
| Upload audit record | `import_jobs` (`Domain/Imports/ImportJob.cs`): original name, size, SHA-256, uploader, time |
| Unique job number | `IMP-yyyyMMdd-NNNNNN` from a sequence + unique index (`Persistence/ImportJobRepository.cs`); UUID v7 `id` |
| Job history | `GET /api/v1/imports?status=&page=&pageSize=`, newest first |
| Streaming CSV reader | `Importing/CsvHelperCustomerReader.cs`, `CsvDelimiterDetector.cs` |
| Row validation | `Validation/CustomerRowValidator.cs`, `Validation/Rules/*.cs`, `Validation/NationalIdChecksum.cs` |
| Duplicate detection | `ux_customers_customer_no` and `ux_customers_national_id` + `ON CONFLICT DO NOTHING` (`Importing/PostgresImportBatchWriter.cs`); codes `DUPLICATE_CUSTOMER_ID`, `DUPLICATE_NATIONAL_ID` |
| Background processing | `Worker/ImportWorker.cs`, queue in `Importing/PostgresImportJobQueue.cs` |
| Job status and progress | `GET /api/v1/imports/{id}`: counters, `progressPercent`, `startedAt`, `completedAt`; statuses `Pending`, `Processing`, `Completed`, `PartiallyCompleted`, `Failed` |
| Error list | `GET /api/v1/imports/{id}/errors?type=&cursor=&limit=` (`Persistence/ImportErrorStore.cs`): row number, type, codes, message, raw row |
| CSV error report | `GET /api/v1/imports/{id}/errors/export` (`Application/Imports/ErrorReportService.cs`), streamed, protected against formula injection |
| Summary | `GET /api/v1/imports/{id}/summary`: duration, rows/sec, success rate, error code breakdown |
| Error handling and logging | `ErrorHandling/GlobalExceptionHandler.cs` (every error carries `code` and `traceId`), one log line per request (`Logging/RequestSummaryMiddleware.cs`), row contents are never logged |

Paths are relative to the matching project under `src/` (for example `Endpoints/ImportEndpoints.cs` →
`src/CustomerImport.Api/Endpoints/ImportEndpoints.cs`).

## User interface

The Blazor UI at <http://localhost:5081> (Interactive Server, MudBlazor) uses the same REST API. Sign in with a demo
user; an Operator sees only their own jobs, an Admin sees all of them.

- **Imports:** upload a CSV with drag and drop or a file picker. The file goes from the browser straight to the API
  (`upload.js`, XHR) with an upload percentage. The job list refreshes every 2 seconds while a job is active and every
  15 seconds otherwise, with a status filter and live progress bars.
- **Job detail:** counter cards (total, processed, imported, invalid, duplicate, duration, rows/sec), a timeline,
  errors grouped by code, an error table filterable by type ("load more", at most 50 rows per request) and a CSV
  error report download (default delimiter `;`). The page refreshes every 2 seconds while the job runs.
- The session is per tab (`ProtectedSessionStorage`); an expired session returns to the login page. Opening another
  user's job shows a "job not found" page.

![Job detail page](docs/images/ui-import-detail.png)

## Deploying to Azure

The system has been deployed to Microsoft Azure and tested end to end there: the 10,000-row sample imported with the
same result as locally (9,500 / 300 / 200). Azure runs the same four images as Docker Compose. The Container Apps
stacks needed no application code changes; for App Service the Worker gained a `GET /health/live` endpoint
([below](#app-service)).

![Azure architecture](docs/images/azure-architecture.png)

| Component | Azure service |
|---|---|
| Api, Web | Azure Container Apps (public HTTPS ingress) |
| Worker | Azure Container Apps (no ingress, 1 replica) |
| Migrator | Azure Container Apps Job (triggered manually) |
| Database | Azure Database for PostgreSQL Flexible Server 17 |
| Uploaded files | Azure Files share mounted into Api and Worker |
| Images | Azure Container Registry, pulled with a managed identity (no registry password) |
| Secrets | Azure Key Vault; apps hold a vault reference and read it with the managed identity |
| Logs | Log Analytics workspace attached to the Container Apps environment |

**No secrets in config.** One user-assigned managed identity holds two roles, `AcrPull` on the registry and
`Key Vault Secrets User` on the vault. The connection string, JWT key and seed passwords exist only in Key Vault;
the apps reference them by URI.

### Infrastructure as code

The same stack is defined with both Terraform and Bicep (each was deployed to its own resource group), plus a
step-by-step `az` CLI script. On a Free Trial subscription only one Container Apps environment is allowed, so the
Terraform and Bicep stacks attach to the environment created by the CLI script; everything else is their own.

| Tool | Where | Notes |
|---|---|---|
| Terraform | [infra/terraform](infra/terraform) | `azurerm` 4.x + `azapi` 2.x; passwords from `random_password`, images and Migrator run via `terraform_data` in dependency order |
| Bicep | [infra/bicep](infra/bicep) | Incremental three-pass deployment: infrastructure, Migrator job, then the apps |
| `az` CLI | [scripts/azure/deploy.ps1](scripts/azure/deploy.ps1) | Imperative version, with [keyvault.bicep](scripts/azure/keyvault.bicep) for the vault and role |

Deploying with Terraform:

```powershell
cd infra\terraform
$env:ARM_SUBSCRIPTION_ID = az account show --query id -o tsv
terraform init
terraform plan -var "image_tag=$(git rev-parse --short HEAD)" -out tfplan
terraform apply tfplan
terraform output web_url
```

Generated passwords stay in the local Terraform state or a git-ignored `.env`, never in the repository. Details,
Bicep steps and teardown are in [infra/README.md](infra/README.md). The diagram is generated from
[docs/diagrams/azure_architecture.py](docs/diagrams/azure_architecture.py) with the
[diagrams](https://diagrams.mingrammer.com/) library.

### App Service

The same application also runs on **Azure App Service**, deployed with one `terraform apply` from
[infra/terraform-appservice](infra/terraform-appservice): Api, Web and Worker as container web apps on one Linux
`B2` plan, the Migrator as a one-off Azure Container Instances run, and the images built inside the registry with
`az acr build`, so the deploying machine needs no Docker. App Service restarts a container that answers no HTTP
request, so the Worker now serves `GET /health/live`. The 10,000-row sample imported with the same 9,500 / 300 / 200
result.

![Customer CSV import on Azure App Service](docs/diagrams/azure-app-service-architecture.svg)

Architecture, the four deployment steps, why the apps and the database ended up in different regions, and the
known shortcuts: [docs/azure-app-service.md](docs/azure-app-service.md).

## Tests

Integration tests start a throwaway `postgres:17-alpine` container with Testcontainers, so Docker must be running.

```bash
dotnet test -c Release
```

| Project | Covers |
|---|---|
| `tests/CustomerImport.UnitTests` | Validation rules, TCKN algorithm, CSV reader and delimiter detection, status policy, `ImportProcessor` (with test doubles), file storage, sample data generator, layer dependency rules (NetArchTest), UI services |
| `tests/CustomerImport.IntegrationTests` | Schema, queue (claim races, lease, fencing), batch writer (concurrent files, deadlock retry), resume from checkpoint, worker, API endpoints and error contract, end-to-end flow |

CI (`.github/workflows/ci.yml`) runs restore, a Release build, `dotnet format --verify-no-changes`, the tests and
`docker compose build` on every push and pull request.

## Project layout

```text
src/
  CustomerImport.Domain/          Business rules: ImportJob, statuses, error codes, User. No dependencies.
  CustomerImport.Application/     Use cases and abstractions: upload, processing, queries, validation rules.
  CustomerImport.Infrastructure/  PostgreSQL (EF Core + Npgsql COPY), queue, CSV reader, file storage, JWT.
  CustomerImport.Api/             REST API (minimal APIs), authentication, error handling, health checks, OpenAPI.
  CustomerImport.Worker/          Background processor: claims jobs and imports files in batches.
  CustomerImport.Migrator/        Applies migrations, creates the demo users, exits.
  CustomerImport.Web/             Blazor UI (Interactive Server, MudBlazor); talks to the API over HTTP only.
tools/CustomerImport.SampleData/  Deterministic sample CSV generator.
tests/                            Unit and integration tests.
samples/customers_10k.csv         10,000-row sample file.
db/schema.sql                     Idempotent SQL schema generated from the EF migration.
scripts/load-test.ps1             1M-row load test (results in docs/performance.md).
scripts/azure/                    az CLI deployment script and Key Vault Bicep module.
infra/                            Terraform and Bicep definitions of the Azure stack, plus an App Service version.
docker-compose.yml                postgres, migrator, api, worker, web.
```

Migrations live in `src/CustomerImport.Infrastructure/Persistence/Migrations/`.

## Configuration

Settings come from `appsettings.json` and environment variables; in environment variables `:` becomes `__`
(`Import:BatchSize` → `Import__BatchSize`). Secrets (connection string, JWT key, seed passwords) are not in any
appsettings file; compose passes them from `.env`. Api and Worker validate their options at startup
(`ValidateOnStart`), so an invalid value stops the process before it serves anything.

| Key | Default | Used by | Description |
|---|---|---|---|
| `ConnectionStrings:Postgres` | (none, required) | Api, Worker, Migrator | PostgreSQL connection string. Compose builds it from `POSTGRES_PASSWORD`. |
| `Import:MaxFileSizeBytes` | `524288000` (500 MB) | Api | Largest accepted file. Larger uploads get 413 `FILE_TOO_LARGE`. |
| `Import:StoragePath` | `/data/uploads` | Api, Worker | Upload directory. In compose, the `uploads` volume shared by both services; `./.data/uploads` in `Development`. |
| `Import:BatchSize` | `5000` | Worker | Rows written per transaction (1–100,000). |
| `Import:MaxConcurrentJobs` | `2` | Worker | Jobs one worker process handles at the same time (1–64). |
| `Import:LeaseDuration` | `00:02:00` | Worker | How long a job claim stays valid without renewal; every batch commit renews it. |
| `Import:MaxAttempts` | `3` | Worker | Maximum claims per job before `Failed (MAX_ATTEMPTS_EXCEEDED)`. |
| `Import:PollInterval` | `00:00:02` | Worker | Wait between polls while the queue is empty. |
| `Jwt:Issuer` | `customer-import-api` | Api | Token `iss`. |
| `Jwt:Audience` | `customer-import` | Api | Token `aud`. |
| `Jwt:SigningKey` | (none, required) | Api | HS256 signing key, at least 32 bytes. Compose passes `JWT_SIGNING_KEY`. |
| `Jwt:Lifetime` | `01:00:00` | Api | Token lifetime. |
| `RateLimit:LoginPerMinute` | `5` | Api | Login attempts per minute per user name + client IP. |
| `RateLimit:UploadPerMinute` | `10` | Api | Uploads per minute per user. |
| `Api:ExposeDocs` | `false` | Api | When `true`, serves `/openapi/v1.json` and `/scalar/v1`. |
| `Cors:AllowedOrigins` | `[]` | Api | Browser origins allowed to call the API; no CORS policy when empty. Compose sets the UI origin (`http://localhost:${WEB_PORT:-5081}`). |
| `Api:InternalBaseUrl` | `http://localhost:5080` | Web | Address the Web server uses to reach the API; `http://api:8080` in compose. |
| `Api:PublicBaseUrl` | `http://localhost:5080` | Web | API address the browser uses for uploads and downloads; `http://localhost:${API_PORT:-5080}` in compose. |
| `Seed:AdminPassword`, `Seed:OperatorPassword` | (none) | Migrator | Demo user passwords; a user is not created when its password is empty. |

## Known limitations

- **413 at the Kestrel level.** If the body exceeds the server limit (`MaxFileSizeBytes` + 1 MB), Kestrel cuts the
  request and the client may see a reset connection instead of ProblemDetails. The 413 path covered by tests is the
  application-level one (details in [docs/api.md](docs/api.md#note-on-413)).
- **A dead worker's job resumes after the lease expires.** If a worker is killed, its job waits for `LeaseDuration`
  (2 minutes) and then another worker continues from the last checkpoint. On a graceful shutdown
  (`docker compose stop`) the job is released immediately.
- **Duplicate attribution across concurrent files depends on order.** When two files write the same customers in a
  different order, which row counts as "first" depends on commit order. Each key is still stored at most once (see
  scenario b in [docs/performance.md](docs/performance.md)).
- **The raw row is truncated to 4,000 characters** (`rawData`, without splitting a surrogate pair); validation uses
  the full fields. A NUL (U+0000) in the raw row is stored as U+FFFD because PostgreSQL `text` cannot hold it; a NUL
  in one of the eight validated columns rejects the row.
- **Raw Data in the CSV error report** is escaped against formula injection after every `,`/`;` inside a cell, so it
  is not byte-for-byte the original line (the JSON `rawData` is).
- **Header parsing.** A quoted header field containing a line break ends the header early; a whitespace-only first
  line is treated as the header and yields `INVALID_HEADER`. Files with a UTF-16/UTF-32 BOM are also read.
- **Display file names** are stripped of control characters and truncated to 255 characters; Unicode format
  characters (such as U+202E) are not stripped. The name is for display only and never used as a path.
- **A connection dropped mid-upload** shows up in the server log as 400 `INVALID_MULTIPART`.
- **Tokens.** There is no refresh token; because of the default 5-minute clock skew in JWT validation, a token can
  be accepted for up to 5 minutes after it expires.
- **Out of scope:** cancel/retry endpoints, a customer read API, deleting or archiving uploaded files (they are kept
  as an audit trail, so disk usage grows), table partitioning.
- **The error code breakdown in the summary** scans the job's error rows (`error_codes` is not indexed); measured at
  77 ms for a job with 200,000 errors ([docs/performance.md](docs/performance.md)).
