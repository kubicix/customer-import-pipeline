<#
.SYNOPSIS
  Deploys main.bicep in its three passes: foundation, images + Migrator, apps.

.DESCRIPTION
  Passwords, the JWT key and the name suffix are generated on the first run and kept in infra/bicep/.env (ignored by
  git), so a second run uses the same values. They reach Azure only as @secure() parameters, through a temporary
  parameters file that is deleted at once.

.EXAMPLE
  # Docker Desktop running and `az login` done:
  powershell -File infra\bicep\deploy.ps1

  # Remove everything (the vault is soft-deleted for 7 days; purge it to reuse the name):
  az group delete --name rg-custimp-bicep --yes --no-wait
#>
param(
    [string]$Location = 'northeurope',
    [string]$ResourceGroup = 'rg-custimp-bicep'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$stateFile = Join-Path $PSScriptRoot '.env'
$scripts = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts'

function Invoke-Az {
    $ErrorActionPreference = 'Continue'
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args[0..2] -join ' ') failed (exit code $LASTEXITCODE)." }
    return $output
}

function New-Hex([int]$bytes) {
    $buffer = New-Object byte[] $bytes
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($buffer) } finally { $rng.Dispose() }
    return -join ($buffer | ForEach-Object { $_.ToString('x2') })
}

$state = @{}
if (Test-Path $stateFile) {
    foreach ($line in Get-Content $stateFile) {
        # -cmatch: under tr-TR a case-insensitive [A-Z] does not match "I".
        if ($line -cmatch '^([A-Z_]+)=(.*)$') { $state[$Matches[1]] = $Matches[2] }
    }
}
if (-not $state.NAME_SUFFIX) { $state.NAME_SUFFIX = New-Hex 3 }
if (-not $state.POSTGRES_PASSWORD) { $state.POSTGRES_PASSWORD = 'Pg' + (New-Hex 16) }
if (-not $state.JWT_SIGNING_KEY) { $state.JWT_SIGNING_KEY = New-Hex 32 }
if (-not $state.SEED_ADMIN_PASSWORD) { $state.SEED_ADMIN_PASSWORD = New-Hex 12 }
if (-not $state.SEED_OPERATOR_PASSWORD) { $state.SEED_OPERATOR_PASSWORD = New-Hex 12 }
[IO.File]::WriteAllLines($stateFile, [string[]]($state.Keys | Sort-Object | ForEach-Object { "$_=$($state[$_])" }))

$tag = (& git -C $repoRoot rev-parse --short HEAD)
if ($LASTEXITCODE -ne 0) { throw 'git rev-parse failed: the image tag is the current commit.' }

# One deployment of main.bicep; returns its outputs.
function Deploy-Stack([string]$imageTag, [bool]$deployApps) {
    $parameters = @{
        '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters     = @{
            location             = @{ value = $Location }
            suffix               = @{ value = $state.NAME_SUFFIX }
            imageTag             = @{ value = $imageTag }
            deployApps           = @{ value = $deployApps }
            postgresPassword     = @{ value = $state.POSTGRES_PASSWORD }
            jwtSigningKey        = @{ value = $state.JWT_SIGNING_KEY }
            seedAdminPassword    = @{ value = $state.SEED_ADMIN_PASSWORD }
            seedOperatorPassword = @{ value = $state.SEED_OPERATOR_PASSWORD }
        }
    }
    $path = Join-Path ([IO.Path]::GetTempPath()) "customerimport-bicep-$(New-Hex 4).json"
    try {
        [IO.File]::WriteAllText($path, ($parameters | ConvertTo-Json -Depth 4))
        $json = Invoke-Az deployment group create -g $ResourceGroup --name main `
            --template-file (Join-Path $PSScriptRoot 'main.bicep') --parameters "@$path" `
            --query properties.outputs -o json --only-show-errors
        return ($json -join "`n") | ConvertFrom-Json
    }
    finally {
        Remove-Item $path -ErrorAction SilentlyContinue
    }
}

Write-Host "`n== Resource group $ResourceGroup ($Location)"
Invoke-Az group create --name $ResourceGroup --location $Location --tags stack=bicep -o none

Write-Host "`n== Pass 1: foundation (PostgreSQL takes a few minutes)"
$outputs = Deploy-Stack '' $false

# The build also gives the new role assignments time to reach the registry and the vault.
Write-Host "`n== Images $tag"
& (Join-Path $scripts 'push-images.ps1') -Registry $outputs.registryName.value -Tag $tag

Write-Host "`n== Pass 2: Migrator job, then run it"
$outputs = Deploy-Stack $tag $false
& (Join-Path $scripts 'run-migrator.ps1') -ResourceGroup $ResourceGroup -Job $outputs.migratorJob.value

Write-Host "`n== Pass 3: Worker, Api, Web"
$outputs = Deploy-Stack $tag $true

Write-Host "`nWeb: $($outputs.webUrl.value)"
Write-Host "Api: $($outputs.apiUrl.value)"
Write-Host 'Sign in as "admin" or "operator"; the passwords are in infra/bicep/.env.'
