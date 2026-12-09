<#
.SYNOPSIS
  Builds the four images on this machine and pushes them to a container registry, tagged with one tag.
  Used by both infrastructure-as-code stacks (infra/terraform and infra/bicep): neither tool builds images itself.

.EXAMPLE
  powershell -File infra\scripts\push-images.ps1 -Registry crcustimptf1a2b3c -Tag 5d5afdf
#>
param(
    [Parameter(Mandatory)][string]$Registry,
    [Parameter(Mandatory)][string]$Tag
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Invoke-Native {
    $ErrorActionPreference = 'Continue'
    & $args[0] @($args | Select-Object -Skip 1)
    if ($LASTEXITCODE -ne 0) { throw "$($args[0]) $($args[1]) failed (exit code $LASTEXITCODE)." }
}

Invoke-Native az acr login -n $Registry --only-show-errors
foreach ($service in 'Api', 'Worker', 'Migrator', 'Web') {
    $image = "$Registry.azurecr.io/$($service.ToLowerInvariant()):$Tag"
    Invoke-Native docker build --file (Join-Path $repoRoot "src/CustomerImport.$service/Dockerfile") --tag $image $repoRoot
    Invoke-Native docker push $image
}
