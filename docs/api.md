# API reference

Base address: `http://localhost:5080` (compose; override with `API_PORT`). All business endpoints live under `/api/v1`.

- **OpenAPI JSON:** `GET /openapi/v1.json`
- **Scalar UI:** `GET /scalar/v1`

Both are served only when `Api:ExposeDocs=true` (compose enables it) and are anonymous: the page loads first, and you
enter the token afterwards.

## Common rules

**Authentication.** Every `/api/v1` endpoint except `POST /api/v1/auth/login` requires `Authorization: Bearer <token>`.
A request with no token or an invalid token gets 401. This applies to non-existent paths too: an unauthenticated
request cannot discover which paths exist, while an authenticated request to a non-existent path gets 404 `NOT_FOUND`.

**Roles.** `Admin` sees all jobs. `Operator` sees only the jobs they uploaded; a request using another user's job ID
returns 404 `JOB_NOT_FOUND`, just like a job that does not exist. No endpoint returns 403 based on role.

**JSON.** Field names are camelCase. Timestamps are UTC, ISO 8601 (`2026-11-30T19:40:50.338813+00:00`). `status` values:
`Pending`, `Processing`, `Completed`, `PartiallyCompleted`, `Failed`.

**Error body.** Every error is an RFC 9457 ProblemDetails (`application/problem+json`) and always carries `code` (a
machine-readable code) and `traceId`. For errors produced by the application, `title` and `detail` are in Turkish.
Bodies produced by the framework (404 for an unmatched path, 405, and validation 400s such as an empty login) keep the
default English `title` and most have no `detail`. The stable contract is the `code` field.

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "İş bulunamadı.",
  "status": 404,
  "detail": "Bu kimliğe sahip bir içe aktarma işi yok.",
  "instance": "/api/v1/imports/00000000-0000-0000-0000-000000000000",
  "code": "JOB_NOT_FOUND",
  "traceId": "00-db1fb788b7406c8615e43342ba358f4c-efd91c2999110642-00"
}
```

(`title`: "Job not found."; `detail`: "No import job exists with this ID.")

Errors without an endpoint-specific code get the default code for their status (`ApiErrorCodes.ForStatus`):

| HTTP | `code` | When |
|---|---|---|
| 400 | `BAD_REQUEST` | Unreadable request (e.g. malformed JSON) |
| 401 | `UNAUTHORIZED` | Missing, invalid or expired token; failed login |
| 404 | `NOT_FOUND` | Non-existent path (authenticated request) |
| 405 | `METHOD_NOT_ALLOWED` | Path exists, method does not (authenticated request; an unauthenticated one gets 401) |
| 429 | `TOO_MANY_REQUESTS` | Rate limit exceeded; `Retry-After` header in seconds |
| 500 | `INTERNAL_ERROR` | Unexpected error; the body contains no internal details, the exception is written only to the log |

## Endpoints

| Method | Path | Access |
|---|---|---|
| `POST` | `/api/v1/auth/login` | Anonymous |
| `POST` | `/api/v1/imports` | Authenticated user |
| `GET` | `/api/v1/imports` | Authenticated user (Operator: own jobs) |
| `GET` | `/api/v1/imports/{id}` | Job owner or Admin |
| `GET` | `/api/v1/imports/{id}/summary` | Job owner or Admin |
| `GET` | `/api/v1/imports/{id}/errors` | Job owner or Admin |
| `GET` | `/api/v1/imports/{id}/errors/export` | Job owner or Admin |
| `GET` | `/health/live`, `/health/ready` | Anonymous |

`{id}` is a GUID; a non-GUID value does not match the route and returns 404 `NOT_FOUND`.

### POST /api/v1/auth/login

Exchanges a username and password for an access token. Token lifetime is `Jwt:Lifetime` (default 1 hour).

Request:

```json
{ "userName": "operator", "password": "<SEED_OPERATOR_PASSWORD from .env>" }
```

Response `200 OK`:

```json
{ "accessToken": "<jwt>", "expiresAt": "2026-11-30T20:40:50+00:00", "role": "Operator" }
```

| HTTP | `code` | Reason |
|---|---|---|
| 400 | `CREDENTIALS_REQUIRED` | Username or password is empty (`errors.credentials` in the body) |
| 400 | `BAD_REQUEST` | Body could not be read |
| 401 | `UNAUTHORIZED` | Unknown user, wrong password, or invalid input: username longer than 64 characters or containing control characters, password longer than 1024 characters (all get the same response) |
| 429 | `TOO_MANY_REQUESTS` | More than `RateLimit:LoginPerMinute` (5) attempts per minute for the same username + IP |

### POST /api/v1/imports

Uploads a CSV file and queues it for processing. The body is `multipart/form-data`, the file field is named `file`, and
the file name must end in `.csv`. The file is streamed to disk, then the header row is checked; rows are processed in
the background by the worker. Limit: `RateLimit:UploadPerMinute` (10) uploads per minute per user.

```bash
curl -s -X POST http://localhost:5080/api/v1/imports \
  -H "Authorization: Bearer $TOKEN" -F "file=@samples/customers_10k.csv"
```

Response `202 Accepted`, `Location: /api/v1/imports/{id}`:

```json
{
  "id": "01a22df9-6b28-77a3-9301-146a07d57482",
  "jobNumber": "IMP-20261130-000002",
  "fileName": "customers_10k.csv",
  "fileSizeBytes": 1021361,
  "status": "Pending",
  "totalRows": null,
  "processedRows": 0,
  "successRows": 0,
  "failedRows": 0,
  "duplicateRows": 0,
  "progressPercent": 0,
  "failureCode": null,
  "failureReason": null,
  "uploadedAt": "2026-11-30T19:40:50.3388135+00:00",
  "startedAt": null,
  "completedAt": null
}
```

| HTTP | `code` | Reason |
|---|---|---|
| 400 | `FILE_REQUIRED` | The body has no `file` field carrying a file name |
| 400 | `UNSUPPORTED_FILE_TYPE` | File name does not end in `.csv` |
| 400 | `EMPTY_FILE` | File is 0 bytes or contains no non-empty line |
| 400 | `INVALID_HEADER` | An expected column is missing from the header, or the header is longer than 64K (65,536) characters |
| 400 | `INVALID_ENCODING` | Header is not valid UTF-8 |
| 400 | `INVALID_MULTIPART` | Body is not valid multipart content or was cut off |
| 401 | `UNAUTHORIZED` | Missing or invalid token |
| 413 | `FILE_TOO_LARGE` | File exceeds `Import:MaxFileSizeBytes` (500 MB) |
| 415 | `UNSUPPORTED_MEDIA_TYPE` | Content type is not `multipart/form-data`, or the boundary is invalid |
| 429 | `TOO_MANY_REQUESTS` | Upload limit exceeded |

A rejected upload leaves no file on disk and creates no job record. A file with no data rows after the header is
accepted; the worker then marks the job `Failed (EMPTY_FILE)`.

Expected columns (any order, case-insensitive, delimiter `,` or `;`):
`Customer ID, First Name, Last Name, National ID, Email, Phone, Birth Date, Created Date`.

#### Note on 413

There are two separate limits. (1) Application limit: `LocalFileStorage` counts bytes while writing the file to disk,
and once `MaxFileSizeBytes` is exceeded it deletes the partial file and throws `FileTooLargeException`;
`GlobalExceptionHandler` maps this to a 413 `FILE_TOO_LARGE` ProblemDetails. The integration test
(`File_over_size_limit_returns_413`) covers this path. (2) Server limit: the request body limit of the upload endpoint
is `MaxFileSizeBytes + 1 MB`. If that is exceeded, Kestrel raises `BadHttpRequestException` (413); the handler has a
413 ProblemDetails branch for this case too, but that branch has never been observed in tests. With real Kestrel the
client sees the connection reset instead of a ProblemDetails response.

### GET /api/v1/imports

Lists jobs, newest first. An Operator sees only their own jobs.

| Parameter | Default | Rule |
|---|---|---|
| `status` | (all) | `Pending`, `Processing`, `Completed`, `PartiallyCompleted`, `Failed` (case-insensitive) |
| `page` | 1 | ≥ 1 |
| `pageSize` | 20 | 1–100 |

An empty value (`?page=`) is treated as not provided. Response `200 OK`:

```json
{
  "items": [ { "id": "01a22df9-…", "jobNumber": "IMP-20261130-000002", "status": "PartiallyCompleted", "…": "…" } ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

Each element of `items` has the same shape as the `POST /api/v1/imports` response.

| HTTP | `code` | Reason |
|---|---|---|
| 400 | `INVALID_PAGE` | `page` is not an integer, is < 1, or `(page - 1) * pageSize` exceeds 2147483647 |
| 400 | `INVALID_PAGE_SIZE` | `pageSize` is not an integer or is outside 1–100 |
| 400 | `INVALID_STATUS` | Unknown status name |
| 401 | `UNAUTHORIZED` | Missing or invalid token |

### GET /api/v1/imports/{id}

Returns a job with its progress counters. Response `200 OK`; the body is the job object shown above. During
processing, `processedRows` increases with every batch commit; `progressPercent = processedRows / totalRows × 100`
(one decimal place). `totalRows` is `null` until the worker has counted the file. For a failed job, `failureCode` and
`failureReason` are set (see "Job failure codes" below).

The example responses in this section come from uploading `samples/customers_10k.csv` a **second time**: the 9,500
successful rows from the first upload are already stored, so this time they are all duplicates (0 / 300 / 9,700). The
expected result of a first upload into an empty database is 9,500 / 300 / 200 (see `samples/README.md`).

```json
{
  "id": "01a22e00-19d4-7a89-ac15-3342b60c1b2b",
  "jobNumber": "IMP-20261130-000003",
  "fileName": "customers_10k.csv",
  "fileSizeBytes": 1021361,
  "status": "PartiallyCompleted",
  "totalRows": 10000,
  "processedRows": 10000,
  "successRows": 0,
  "failedRows": 300,
  "duplicateRows": 9700,
  "progressPercent": 100,
  "failureCode": null,
  "failureReason": null,
  "uploadedAt": "2026-11-30T19:48:08.273717+00:00",
  "startedAt": "2026-11-30T19:48:08.356066+00:00",
  "completedAt": "2026-11-30T19:48:08.768448+00:00"
}
```

| HTTP | `code` | Reason |
|---|---|---|
| 401 | `UNAUTHORIZED` | Missing or invalid token |
| 404 | `JOB_NOT_FOUND` | Job does not exist or does not belong to the caller |

### GET /api/v1/imports/{id}/summary

Summarizes the job's outcome in numbers. `durationSeconds` and `rowsPerSecond` are `null` until the job has started
and finished; `successRatePercent = successRows / processedRows × 100`. `errorBreakdown` gives the number of failed
rows per error code; a row with two codes counts toward both.

Response `200 OK` (the job above; the `job` field is abbreviated):

```json
{
  "job": { "id": "01a22e00-19d4-7a89-ac15-3342b60c1b2b", "status": "PartiallyCompleted", "…": "…" },
  "durationSeconds": 0.412382,
  "rowsPerSecond": 24249.361029336877,
  "successRatePercent": 0,
  "errorBreakdown": [
    { "code": "DUPLICATE_CUSTOMER_ID", "count": 9662 },
    { "code": "DUPLICATE_NATIONAL_ID", "count": 9661 },
    { "code": "BIRTH_DATE_INVALID", "count": 50 },
    { "code": "COLUMN_COUNT_MISMATCH", "count": 50 },
    { "code": "EMAIL_INVALID", "count": 50 },
    { "code": "NATIONAL_ID_INVALID", "count": 50 },
    { "code": "PHONE_INVALID", "count": 50 },
    { "code": "REQUIRED_FIELD_MISSING", "count": 50 }
  ]
}
```

`errorBreakdown` is sorted by count descending, then by code. Durations depend on the machine.

Error codes: 401 `UNAUTHORIZED`, 404 `JOB_NOT_FOUND`.

### GET /api/v1/imports/{id}/errors

Lists rejected rows page by page, ordered by row number (keyset pagination). Omit `cursor` for the first page; for the
next page, send the `nextCursor` value from the previous response. If `nextCursor` is `null`, there are no more pages.

| Parameter | Default | Rule |
|---|---|---|
| `type` | (all) | `Validation` or `Duplicate` |
| `cursor` | 0 | ≥ 0; errors after this row number |
| `limit` | 50 | 1–500 |

```bash
curl -s "http://localhost:5080/api/v1/imports/$ID/errors?limit=1" -H "Authorization: Bearer $TOKEN"
```

Response `200 OK` (from the second upload of the same file; the rows are duplicates because they were stored by the
first upload):

```json
{
  "items": [
    {
      "rowNumber": 2,
      "errorType": "Duplicate",
      "errorCodes": ["DUPLICATE_CUSTOMER_ID", "DUPLICATE_NATIONAL_ID"],
      "errorMessage": "Customer ID ve National ID daha önce kaydedilmiş bir müşteriye ait.",
      "rawData": "CUST-0000001,Şule,Çelik,70129581902,customer1@example.com,05515129227,1956-11-15,22.09.2020 00:00:00"
    }
  ],
  "nextCursor": 2
}
```

(`errorMessage`: "Customer ID and National ID belong to an already stored customer.")

`rawData` is the raw line from the file (at most 4,000 characters). If a row has more than one validation error,
`errorCodes` contains all of them and `errorMessage` joins the messages with ` | `.

| HTTP | `code` | Reason |
|---|---|---|
| 400 | `INVALID_ERROR_TYPE` | `type` is not `Validation` or `Duplicate` |
| 400 | `INVALID_CURSOR` | `cursor` is not an integer or is negative |
| 400 | `INVALID_LIMIT` | `limit` is not an integer or is outside 1–500 |
| 401 | `UNAUTHORIZED` | Missing or invalid token |
| 404 | `JOB_NOT_FOUND` | Job does not exist or does not belong to the caller |

### GET /api/v1/imports/{id}/errors/export

Downloads all of the job's failed rows as CSV. `Content-Type: text/csv; charset=utf-8`,
`Content-Disposition: attachment; filename="<jobNumber>-errors.csv"`. The file starts with a UTF-8 BOM (so Excel opens
Turkish characters correctly) and uses CRLF line endings. The report is not buffered in memory on the server: it is
read from the database in chunks of 1,000 rows and written straight to the response.

| Query parameter | Default | Description |
|---|---|---|
| `delimiter` | `comma` | `comma` (`,`) or `semicolon` (`;`, the delimiter used by Turkish-locale Excel). Case-insensitive; an empty value is treated as not provided. The header, cells and quoting follow the chosen delimiter. |

```text
Row Number,Error Type,Error Codes,Error Message,Raw Data
2,Duplicate,DUPLICATE_CUSTOMER_ID;DUPLICATE_NATIONAL_ID,Customer ID ve National ID daha önce kaydedilmiş bir müşteriye ait.,"CUST-0000001,Şule,Çelik,70129581902,customer1@example.com,05515129227,1956-11-15,22.09.2020 00:00:00"
```

Codes are separated by `;`; with `delimiter=semicolon` that cell is quoted. Cells starting with `=`, `+`, `-`, `@`, tab
or CR get a leading `'` so spreadsheet programs do not evaluate them as formulas. In the Raw Data cell, the same rule is
also applied to each segment following a `,`, `;` or line break inside the cell (a leading `"` on the segment is
skipped), because if Excel splits the file on its own delimiter those segments become separate cells. As a result, Raw
Data is not byte-for-byte identical to the line in the file (e.g. `C1;=1+1` → `C1;'=1+1`, `,+90…` → `,'+90…`). The
`rawData` in the JSON list is unchanged.

| HTTP | `code` | Reason |
|---|---|---|
| 400 | `INVALID_DELIMITER` | `delimiter` is not `comma` or `semicolon` |
| 401 | `UNAUTHORIZED` | Missing or invalid token |
| 404 | `JOB_NOT_FOUND` | Job does not exist or does not belong to the caller |

### GET /health/live, GET /health/ready

Anonymous. `live` only reports that the process is responding (it runs no checks). `ready` checks the PostgreSQL
connection and that the upload directory is writable. The body is plain text: `Healthy` (200) or `Unhealthy` (503).

## Job failure codes

When a job ends up `Failed`, `failureCode` and a Turkish `failureReason` are set (`CustomerImport.Domain/Imports/ImportFailureCodes.cs`).
Batches committed earlier are not rolled back; the counters reflect the state up to that point.

| `failureCode` | Description |
|---|---|
| `INVALID_HEADER` | An expected column is missing from the header row, or the row is longer than 64K (65,536) characters. |
| `EMPTY_FILE` | The file has no records after the header row. |
| `INVALID_ENCODING` | The file is not valid UTF-8. |
| `RECORD_TOO_LARGE` | A record exceeds the 1 MB limit; usually an unclosed quote. |
| `FILE_MISSING` | The uploaded file could not be found in storage. |
| `MAX_ATTEMPTS_EXCEEDED` | The job did not complete within `Import:MaxAttempts` (3) attempts (e.g. the worker died on every attempt). |

For the first five, the file itself is the problem, so the job is closed without retrying.

## Row error codes

Each rejected row carries one or more codes (`CustomerImport.Domain/Imports/RowErrorCodes.cs`). Messages are in Turkish.

| Code | Type | Description |
|---|---|---|
| `REQUIRED_FIELD_MISSING` | Validation | Field is empty or whitespace only. Message: "`<Alan>` zorunludur." ("`<Field>` is required.") |
| `COLUMN_COUNT_MISMATCH` | Validation | The row's column count does not match the header row. In this case no other rules run. |
| `CUSTOMER_ID_INVALID` | Validation | Customer ID may contain only letters, digits, `_` and `-`, up to 50 characters. |
| `NAME_INVALID` | Validation | First Name / Last Name may contain only letters, spaces, `'`, `-` and `.`, up to 100 characters. |
| `NATIONAL_ID_INVALID` | Validation | Not a valid Turkish national ID (T.C. kimlik no): 11 digits, first digit not 0, and the 10th and 11th check digits must match. |
| `EMAIL_INVALID` | Validation | Not a valid email address (at most 254 characters, at most 64 before the `@`). |
| `PHONE_INVALID` | Validation | Not a valid Turkish mobile number. `+90 5xx…`, `05xx…` and `5xx…` are accepted; spaces, `-` and parentheses are ignored. |
| `BIRTH_DATE_INVALID` | Validation | Not `yyyy-MM-dd` or `dd.MM.yyyy`, or not between 1900-01-01 and today. |
| `CREATED_DATE_INVALID` | Validation | Not `yyyy-MM-dd`, `dd.MM.yyyy`, `yyyy-MM-ddTHH:mm:ss[K]` or `dd.MM.yyyy HH:mm:ss`, later than tomorrow, or earlier than the birth date. Without an offset, UTC is assumed. |
| `DUPLICATE_CUSTOMER_ID` | Duplicate | Customer ID belongs to an already stored customer. |
| `DUPLICATE_NATIONAL_ID` | Duplicate | National ID belongs to an already stored customer. |

Duplicate checks apply only to rows that pass validation. A row that matches on both keys carries both `DUPLICATE_*`
codes. An existing customer is never updated; within a file the lowest row number wins, across files the one that
commits first wins.

## End-to-end flow (curl)

```bash
API=http://localhost:5080
PASSWORD=$(grep '^SEED_OPERATOR_PASSWORD=' .env | cut -d= -f2-)

# 1. Log in
TOKEN=$(curl -s -X POST "$API/api/v1/auth/login" -H "Content-Type: application/json" \
  -d "{\"userName\":\"operator\",\"password\":\"$PASSWORD\"}" | sed -E 's/.*"accessToken":"([^"]+)".*/\1/')

# 2. Upload (202 Accepted)
ID=$(curl -s -X POST "$API/api/v1/imports" -H "Authorization: Bearer $TOKEN" \
  -F "file=@samples/customers_10k.csv" | sed -E 's/.*"id":"([^"]+)".*/\1/')

# 3. Status: Pending -> Processing -> PartiallyCompleted
curl -s "$API/api/v1/imports/$ID" -H "Authorization: Bearer $TOKEN"

# 4. Summary
curl -s "$API/api/v1/imports/$ID/summary" -H "Authorization: Bearer $TOKEN"

# 5. Failed rows, validation errors only, 20 at a time
curl -s "$API/api/v1/imports/$ID/errors?type=Validation&limit=20" -H "Authorization: Bearer $TOKEN"
# next page: ...&cursor=<nextCursor>

# 6. CSV error report
curl -s -o errors.csv "$API/api/v1/imports/$ID/errors/export" -H "Authorization: Bearer $TOKEN"

# 7. History
curl -s "$API/api/v1/imports?page=1&pageSize=20" -H "Authorization: Bearer $TOKEN"
```

For the PowerShell equivalent, see the [README](../README.md#quick-start).
