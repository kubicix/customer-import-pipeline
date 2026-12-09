<#
.SYNOPSIS
  Starts the Migrator job once and waits for it to finish: the schema must exist before the Api and the Worker start.
  Used by both infrastructure-as-code stacks (infra/terraform and infra/bicep).
#>
param(
    [Parameter(Mandatory)][string]$ResourceGroup,
    [Parameter(Mandatory)][string]$Job
)

$ErrorActionPreference = 'Stop'

function Invoke-Az {
    $ErrorActionPreference = 'Continue'
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args[0..2] -join ' ') failed (exit code $LASTEXITCODE)." }
    return $output
}

$execution = Invoke-Az containerapp job start -g $ResourceGroup -n $Job --query name -o tsv
$deadline = (Get-Date).AddMinutes(10)
do {
    Start-Sleep -Seconds 10
    $status = Invoke-Az containerapp job execution show -g $ResourceGroup -n $Job `
        --job-execution-name $execution --query properties.status -o tsv
    Write-Host "Migrator: $status"
} while ($status -in 'Running', 'Processing', 'Unknown' -and (Get-Date) -lt $deadline)

if ($status -ne 'Succeeded') {
    throw "Migrator execution $execution ended as '$status'. Its log is in the portal: $Job > Execution history."
}
