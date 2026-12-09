<#
.SYNOPSIS
  Load test for the customer import stack: upload CSV files, wait for the jobs, report speed and peak memory.

.DESCRIPTION
  1. Logs in as admin (password = SEED_ADMIN_PASSWORD from .env; it is never printed).
  2. Uploads every -File with curl.exe (streams from disk; the file is never read into PowerShell memory).
     -Parallel N uploads up to N files at the same time.
  3. Polls GET /api/v1/imports/{id} every -PollSeconds until every job is terminal (or -TimeoutMinutes passes).
  4. Meanwhile a background job samples `docker stats` for the customer-import-* containers and keeps the peak
     memory per container. Containers that vanish (worker killed and restarted) and API errors are tolerated.
  5. Prints per-job results, the counter invariant check (OK/FAIL), peak memory, and one final `RESULT {json}` line.

.EXAMPLE
  # From the repo root, compose stack running:
  powershell -File scripts\load-test.ps1 -File $env:TEMP\customers_1m.csv
  powershell -File scripts\load-test.ps1 -File a.csv,b.csv -Parallel 2
#>
param(
    [Parameter(Mandatory = $true)][string[]]$File,
    [int]$Parallel = 1,
    [string]$BaseUrl = '',
    [int]$PollSeconds = 1,
    [int]$TimeoutMinutes = 30
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$terminalStatuses = 'Completed', 'PartiallyCompleted', 'Failed'

if (-not $BaseUrl) {
    $port = 5080
    if ($env:API_PORT) { $port = $env:API_PORT }
    $BaseUrl = "http://localhost:$port"
}
if ($Parallel -lt 1) { $Parallel = 1 }

function Format-Num([double]$value, [int]$digits = 1) {
    return $value.ToString("F$digits", $inv)
}

function Get-Rounded($value, [int]$digits) {
    if ($null -eq $value) { return $null }
    return [math]::Round([double]$value, $digits)
}

# "56.94MiB / 512MiB" -> 56.94 (MiB). Returns $null when the value cannot be parsed (e.g. "--").
function ConvertTo-MiB([string]$memUsage) {
    $used = ($memUsage -split '/')[0].Trim()
    if ($used -notmatch '^([0-9.]+)\s*([KMG]i?B|B)$') { return $null }
    $number = [double]::Parse($Matches[1], $inv)
    switch ($Matches[2]) {
        'B'   { return $number / 1MB }
        'KiB' { return $number / 1024 }
        'KB'  { return $number / 1024 }
        'MiB' { return $number }
        'MB'  { return $number }
        'GiB' { return $number * 1024 }
        'GB'  { return $number * 1024 }
    }
    return $null
}

# API timestamps arrive as ISO strings (PS 5.1) or DateTime objects; normalise to DateTimeOffset or $null.
function ConvertTo-Timestamp($value) {
    if ($null -eq $value -or "$value" -eq '') { return $null }
    if ($value -is [datetime]) { return [DateTimeOffset]$value }
    return [DateTimeOffset]::Parse("$value", $inv)
}

# ---- 1. Files and login -----------------------------------------------------------------------------------
# `powershell -File script.ps1 -File a.csv,b.csv` passes one string "a.csv,b.csv"; split it so both call styles work.
# Paths are resolved before login so a typo fails fast without spending a login (rate limited to 5/min).
$jobs = @()
$index = 0
foreach ($path in @($File | ForEach-Object { $_ -split ',' } | Where-Object { $_ })) {
    $index++
    $jobs += [pscustomobject]@{
        Index = $index; Path = (Resolve-Path $path.Trim()).Path; Process = $null; UploadStartSec = $null
        UploadSeconds = $null; UploadDoneSec = $null; HttpCode = $null; Id = $null; State = 'Queued'
        TerminalSec = $null; Job = $null; PollErrors = 0; LastPollSec = -1000
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$envLine = Get-Content (Join-Path $repoRoot '.env') | Where-Object { $_ -like 'SEED_ADMIN_PASSWORD=*' } | Select-Object -First 1
if (-not $envLine) { throw 'SEED_ADMIN_PASSWORD not found in .env' }
$password = ($envLine -split '=', 2)[1]
$login = Invoke-RestMethod -Method Post "$BaseUrl/api/v1/auth/login" -ContentType 'application/json' `
    -Body (@{ userName = 'admin'; password = $password } | ConvertTo-Json)
$password = $null
$headers = @{ Authorization = "Bearer $($login.accessToken)" }

# ---- 2. Memory sampler (background job, so a ~2 s docker stats call never blocks polling) ------------------
$sampler = Start-Job -ScriptBlock {
    while ($true) {
        try {
            docker stats --no-stream --format '{{.Name}};{{.MemUsage}}' 2>$null |
                Where-Object { $_ -like 'customer-import-*' }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
}
$peakMiB = @{}
$sampleCount = 0
function Update-Peaks {
    foreach ($line in @(Receive-Job $sampler -ErrorAction SilentlyContinue)) {
        $parts = "$line" -split ';', 2
        if ($parts.Count -ne 2) { continue }
        $mib = ConvertTo-MiB $parts[1]
        if ($null -eq $mib) { continue }
        $script:sampleCount++
        $name = $parts[0]
        if (-not $script:peakMiB.ContainsKey($name) -or $mib -gt $script:peakMiB[$name]) { $script:peakMiB[$name] = $mib }
    }
}

# ---- 3. Upload + poll loop ---------------------------------------------------------------------------------
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("load-test-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempDir | Out-Null

function Start-Upload($item) {
    $body = Join-Path $tempDir "upload-$($item.Index).json"
    $timing = Join-Path $tempDir "upload-$($item.Index).txt"
    $curlArgs = "-s -o `"$body`" -w `"%{http_code} %{time_total}`" " +
        "-H `"Authorization: $($headers.Authorization)`" " +
        "-F `"file=@$($item.Path);type=text/csv`" `"$BaseUrl/api/v1/imports`""
    $item.UploadStartSec = $clock.Elapsed.TotalSeconds
    $item.Process = Start-Process curl.exe -ArgumentList $curlArgs -NoNewWindow -PassThru -RedirectStandardOutput $timing
    $null = $item.Process.Handle   # PS 5.1: keep the handle so ExitCode is available after exit
    $item.State = 'Uploading'
    Write-Host ("[{0,7}s] upload {1} started: {2}" -f (Format-Num $item.UploadStartSec), $item.Index, $item.Path)
}

function Complete-Upload($item) {
    $timingText = (Get-Content (Join-Path $tempDir "upload-$($item.Index).txt") -Raw).Trim()
    $timingParts = $timingText -split ' '
    $item.HttpCode = $timingParts[0]
    $item.UploadSeconds = [double]::Parse($timingParts[1], $inv)
    $item.UploadDoneSec = $item.UploadStartSec + $item.UploadSeconds
    $bodyPath = Join-Path $tempDir "upload-$($item.Index).json"
    if ($item.Process.ExitCode -eq 0 -and $item.HttpCode -like '2*') {
        $item.Id = (Get-Content $bodyPath -Raw | ConvertFrom-Json).id
        $item.State = 'Polling'
    } else {
        $item.State = 'UploadFailed'
        $bodyText = ''
        if (Test-Path $bodyPath) { $bodyText = Get-Content $bodyPath -Raw -Encoding UTF8 }
        Write-Warning "upload $($item.Index) failed: curl exit $($item.Process.ExitCode), HTTP $($item.HttpCode) $bodyText"
    }
    Write-Host ("[{0,7}s] upload {1} done in {2}s (HTTP {3})" -f (Format-Num $clock.Elapsed.TotalSeconds), $item.Index, (Format-Num $item.UploadSeconds 2), $item.HttpCode)
}

$deadlineSec = $TimeoutMinutes * 60
$lastProgressSec = -10
while ($true) {
    # Start queued uploads while there is a free slot.
    $uploading = @($jobs | Where-Object { $_.State -eq 'Uploading' })
    foreach ($item in @($jobs | Where-Object { $_.State -eq 'Queued' })) {
        if ($uploading.Count -ge $Parallel) { break }
        Start-Upload $item
        $uploading += $item
    }
    foreach ($item in $uploading) {
        if ($item.Process.HasExited) { Complete-Upload $item }
    }

    # Poll every job that has been accepted and is not terminal yet. Errors (API restart, 5xx) are counted, not fatal.
    $pollNow = @($jobs | Where-Object { $_.State -eq 'Polling' -and $_.LastPollSec + $PollSeconds -le $clock.Elapsed.TotalSeconds })
    foreach ($item in $pollNow) {
        $item.LastPollSec = $clock.Elapsed.TotalSeconds
        try {
            $item.Job = Invoke-RestMethod "$BaseUrl/api/v1/imports/$($item.Id)" -Headers $headers -TimeoutSec 10
            if ($terminalStatuses -contains $item.Job.status) {
                $item.TerminalSec = $clock.Elapsed.TotalSeconds
                $item.State = 'Done'
                Write-Host ("[{0,7}s] {1} -> {2}" -f (Format-Num $item.TerminalSec), $item.Job.jobNumber, $item.Job.status)
            }
        } catch {
            $item.PollErrors++
            Write-Warning "poll $($item.Id) failed (will retry): $($_.Exception.Message)"
        }
    }

    Update-Peaks

    $elapsed = $clock.Elapsed.TotalSeconds
    $progress = @($jobs | Where-Object { $_.Job } | ForEach-Object { "$($_.Job.jobNumber) $($_.Job.status) $($_.Job.processedRows)/$($_.Job.totalRows)" }) -join ' | '
    if ($progress -and $elapsed - $lastProgressSec -ge 10) {
        $lastProgressSec = $elapsed
        Write-Host ("[{0,7}s] {1}" -f (Format-Num $elapsed), $progress)
    }

    $open = @($jobs | Where-Object { $_.State -in 'Queued', 'Uploading', 'Polling' })
    if ($open.Count -eq 0) { break }
    if ($elapsed -ge $deadlineSec) { Write-Warning "timeout after $TimeoutMinutes min"; break }
    # While an upload runs, check it every 200 ms so its end (and the next upload) is not delayed by a full poll tick.
    if (@($jobs | Where-Object { $_.State -eq 'Uploading' }).Count -gt 0) { Start-Sleep -Milliseconds 200 }
    else { Start-Sleep -Seconds $PollSeconds }
}
$wallSeconds = $clock.Elapsed.TotalSeconds

# Give the sampler one more round so the last seconds are included, then stop it.
Start-Sleep -Seconds 3
Update-Peaks
Stop-Job $sampler
Update-Peaks
Remove-Job $sampler -Force
Remove-Item $tempDir -Recurse -Force

# ---- 4. Report ---------------------------------------------------------------------------------------------
Write-Host ''
Write-Host '==== Jobs ===='
$jobResults = @()
foreach ($item in $jobs) {
    $j = $item.Job
    $result = [ordered]@{
        file = $item.Path; uploadSeconds = Get-Rounded $item.UploadSeconds 2; httpCode = $item.HttpCode; state = $item.State
        pollErrors = $item.PollErrors
    }
    if ($j) {
        $processingSeconds = $null
        if ($item.TerminalSec) { $processingSeconds = $item.TerminalSec - $item.UploadDoneSec }
        $startedAt = ConvertTo-Timestamp $j.startedAt
        $completedAt = ConvertTo-Timestamp $j.completedAt
        $apiSeconds = $null
        if ($startedAt -and $completedAt) { $apiSeconds = ($completedAt - $startedAt).TotalSeconds }
        $rowsPerSecond = $null
        if ($processingSeconds -gt 0 -and $j.totalRows) { $rowsPerSecond = $j.totalRows / $processingSeconds }

        $countersAddUp = $j.processedRows -eq ($j.successRows + $j.failedRows + $j.duplicateRows)
        $allProcessed = $true
        if ($j.status -in 'Completed', 'PartiallyCompleted') { $allProcessed = $j.processedRows -eq $j.totalRows }
        $invariant = 'FAIL'
        if ($countersAddUp -and $allProcessed) { $invariant = 'OK' }

        $result.jobNumber = $j.jobNumber; $result.status = $j.status
        $result.totalRows = $j.totalRows; $result.processedRows = $j.processedRows; $result.successRows = $j.successRows
        $result.failedRows = $j.failedRows; $result.duplicateRows = $j.duplicateRows
        $result.processingSeconds = Get-Rounded $processingSeconds 2; $result.rowsPerSecond = Get-Rounded $rowsPerSecond 0
        $result.startedAt = "$($j.startedAt)"; $result.completedAt = "$($j.completedAt)"; $result.apiSeconds = Get-Rounded $apiSeconds 2
        $result.failureCode = $j.failureCode; $result.invariant = $invariant

        Write-Host ("{0}  {1}  file={2}" -f $j.jobNumber, $j.status, $item.Path)
        Write-Host ("  rows: total={0} processed={1} success={2} failed={3} duplicate={4}" -f $j.totalRows, $j.processedRows, $j.successRows, $j.failedRows, $j.duplicateRows)
        $procText = 'n/a'; if ($null -ne $processingSeconds) { $procText = (Format-Num $processingSeconds 1) + 's' }
        $apiText = 'n/a'; if ($null -ne $apiSeconds) { $apiText = (Format-Num $apiSeconds 1) + 's' }
        $rateText = 'n/a'; if ($null -ne $rowsPerSecond) { $rateText = Format-Num $rowsPerSecond 0 }
        Write-Host ("  upload={0}s  processing (upload done -> terminal, script clock)={1}  rows/s={2}" -f (Format-Num $item.UploadSeconds 2), $procText, $rateText)
        Write-Host ("  api: startedAt={0} completedAt={1} (={2})  pollErrors={3}" -f $j.startedAt, $j.completedAt, $apiText, $item.PollErrors)
        Write-Host ("  invariant processed == success+failed+duplicate{0}: {1}" -f $(if ($j.status -in 'Completed', 'PartiallyCompleted') { ' and == total' } else { '' }), $invariant)
    } else {
        Write-Host ("upload {0}  {1}  file={2}" -f $item.Index, $item.State, $item.Path)
    }
    $jobResults += $result
}
Write-Host '(attempt count: not exposed by the API job DTO)'

Write-Host ''
Write-Host '==== Peak memory (docker stats) ===='
$workerPeak = $null
$apiPeak = $null
foreach ($name in ($peakMiB.Keys | Sort-Object)) {
    Write-Host ("  {0,-30} {1} MiB" -f $name, (Format-Num $peakMiB[$name] 1))
    if ($name -like 'customer-import-worker-*' -and ($null -eq $workerPeak -or $peakMiB[$name] -gt $workerPeak)) { $workerPeak = $peakMiB[$name] }
    if ($name -like 'customer-import-api-*' -and ($null -eq $apiPeak -or $peakMiB[$name] -gt $apiPeak)) { $apiPeak = $peakMiB[$name] }
}
$workerText = 'n/a'; if ($null -ne $workerPeak) { $workerText = Format-Num $workerPeak 1 }
$apiPeakText = 'n/a'; if ($null -ne $apiPeak) { $apiPeakText = Format-Num $apiPeak 1 }
Write-Host ("  worker peak (max over workers) = {0} MiB, api peak = {1} MiB, samples = {2}" -f $workerText, $apiPeakText, $sampleCount)
Write-Host ("  wall time = {0}s" -f (Format-Num $wallSeconds 1))

$containerPeaks = [ordered]@{}
foreach ($name in ($peakMiB.Keys | Sort-Object)) { $containerPeaks[$name] = [math]::Round($peakMiB[$name], 1) }
$summary = [ordered]@{
    wallSeconds = [math]::Round($wallSeconds, 1); parallel = $Parallel; jobs = $jobResults
    workerPeakMiB = Get-Rounded $workerPeak 1; apiPeakMiB = Get-Rounded $apiPeak 1; containerPeakMiB = $containerPeaks; samples = $sampleCount
}
Write-Host ''
Write-Host ('RESULT ' + ($summary | ConvertTo-Json -Compress -Depth 5))
