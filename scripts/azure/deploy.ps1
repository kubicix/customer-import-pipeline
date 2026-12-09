<#
.SYNOPSIS
  Azure deployment of the customer import stack: plain az CLI steps, plus one Bicep file for the Key Vault.

.DESCRIPTION
  Creates one resource group and, inside it:
    - PostgreSQL Flexible Server (Burstable B1ms)      the database
    - Container Registry (Basic)                       the four images, built locally and pushed
    - User-assigned managed identity with AcrPull      how every service pulls its image (no registry password)
    - Key Vault (keyvault.bicep)                       the connection string, the JWT key and the demo passwords;
                                                       the identity above reads them (Key Vault Secrets User)
    - Storage account + file share "uploads"           the directory the Api and the Worker share
    - Container Apps environment with                  Api and Web (public HTTPS ingress), Worker (no ingress) and
      three container apps and one job                 Migrator (manual job, run once per deployment)

  Why Container Apps for everything: a new subscription starts with an App Service quota of 0 in every region, and
  the Worker and the Migrator have no HTTP endpoint for App Service to probe anyway.

  Passwords and the JWT key are generated on the first run and kept in scripts/azure/.env (ignored by git), so a
  second run or a rebuild after a teardown uses the same values. They are never printed. From there they go into
  the Key Vault; the container apps and the job hold only a reference to each secret, not its value.
  The script can be run again: existing resources are kept and the images are rebuilt from the current commit.
  The Key Vault step was added to a running environment; a run from an empty subscription has not been tried with
  it, so the wait for the new role assignment (see the Key Vault step) is untested there.

  Known shortcuts:
    - The database connection still uses a password; it is only stored in the Key Vault.
    - One identity pulls the images and reads every secret in the vault.
    - PostgreSQL accepts connections from any Azure service (firewall rule 0.0.0.0); TLS and the password protect it.
    - The file share is mounted with the storage account key.

.EXAMPLE
  # From anywhere, Docker Desktop running and `az login` done:
  powershell -File scripts\azure\deploy.ps1
  powershell -File scripts\azure\deploy.ps1 -Location germanywestcentral

  # Remove everything and stop all charges:
  az group delete --name rg-customerimport-demo --yes --no-wait
  # A deleted vault keeps its name for 7 days. To deploy again sooner, purge it once the group is gone
  # (the name is kv-custimp-<NAME_SUFFIX from scripts/azure/.env>):
  az keyvault purge --name <vault name>
#>
param(
    [string]$Location = 'northeurope',
    [string]$ResourceGroup = 'rg-customerimport-demo'
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$stateFile = Join-Path $PSScriptRoot '.env'

$azCmd = (Get-Command az.cmd -ErrorAction SilentlyContinue).Source
if (-not $azCmd) { $azCmd = Join-Path $env:ProgramFiles 'Microsoft SDKs\Azure\CLI2\wbin\az.cmd' }
if (-not (Test-Path $azCmd)) { throw 'Azure CLI not found. Install it: winget install Microsoft.AzureCLI' }

function Write-Step([string]$text) {
    Write-Host "`n== $text"
}

# Runs az and stops the script when it fails. The error shows only the command words: arguments may hold secrets.
function Invoke-Az {
    $ErrorActionPreference = 'Continue'
    & $azCmd @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args[0..2] -join ' ') failed (exit code $LASTEXITCODE)." }
}

# True when an `az ... show` command finds its resource.
function Test-Az {
    $ErrorActionPreference = 'Continue'
    & $azCmd @args --only-show-errors -o none 2>$null
    return $LASTEXITCODE -eq 0
}

function Invoke-Docker {
    $ErrorActionPreference = 'Continue'
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "docker $($args[0]) failed (exit code $LASTEXITCODE)." }
}

function Test-Docker {
    $ErrorActionPreference = 'Continue'
    & docker info 2>$null | Out-Null
    return $LASTEXITCODE -eq 0
}

# Lowercase hex only: safe inside a connection string, a YAML value and a cmd.exe argument.
function New-Hex([int]$bytes) {
    $buffer = New-Object byte[] $bytes
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($buffer) } finally { $rng.Dispose() }
    return -join ($buffer | ForEach-Object { $_.ToString('x2') })
}

# ---------------------------------------------------------------------------------------------------------------
Write-Step 'Checks'
$subscription = & $azCmd account show --query name -o tsv
if ($LASTEXITCODE -ne 0) { throw 'Not logged in to Azure. Run: az login' }
if (-not (Test-Docker)) { throw 'Docker is not running. Start Docker Desktop: the images are built on this machine.' }
Write-Host "Subscription: $subscription"
Write-Host "Resource group: $ResourceGroup ($Location)"

# ---------------------------------------------------------------------------------------------------------------
Write-Step 'Secrets and name suffix (scripts/azure/.env)'
$state = @{}
if (Test-Path $stateFile) {
    foreach ($line in Get-Content $stateFile) {
        # -cmatch, not -match: case-insensitive matching follows the Windows culture, and under tr-TR "I" is not
        # in [A-Z], so NAME_SUFFIX and every other key with an I would be dropped and generated again.
        if ($line -cmatch '^([A-Z_]+)=(.*)$') { $state[$Matches[1]] = $Matches[2] }
    }
}
# Registry, storage and database names must be unique across Azure, hence the random suffix.
if (-not $state.NAME_SUFFIX) { $state.NAME_SUFFIX = New-Hex 3 }
# PostgreSQL wants three character classes in the admin password; "Pg" adds the uppercase letter.
if (-not $state.POSTGRES_PASSWORD) { $state.POSTGRES_PASSWORD = 'Pg' + (New-Hex 16) }
if (-not $state.JWT_SIGNING_KEY) { $state.JWT_SIGNING_KEY = New-Hex 32 }
if (-not $state.SEED_ADMIN_PASSWORD) { $state.SEED_ADMIN_PASSWORD = New-Hex 12 }
if (-not $state.SEED_OPERATOR_PASSWORD) { $state.SEED_OPERATOR_PASSWORD = New-Hex 12 }
[IO.File]::WriteAllLines($stateFile, [string[]]($state.Keys | Sort-Object | ForEach-Object { "$_=$($state[$_])" }))

$suffix = $state.NAME_SUFFIX
$pgServer = "psql-custimp-$suffix"
$pgDatabase = 'customer_import'
$pgUser = 'customer_import'
$registry = "crcustimp$suffix"
$registryServer = "$registry.azurecr.io"
$identity = 'id-custimp'
$vault = "kv-custimp-$suffix"
$storageAccount = "stcustimp$suffix"
$shareName = 'uploads'
$uploadsPath = '/data/uploads'
$logWorkspace = 'log-custimp'
$containerEnv = 'cae-custimp'
$workerApp = 'ca-custimp-worker'
$migratorJob = 'caj-custimp-migrator'
$apiApp = 'ca-custimp-api'
$webApp = 'ca-custimp-web'

# ---------------------------------------------------------------------------------------------------------------
Write-Step 'Resource providers (first use of each service in a subscription)'
$providers = 'Microsoft.DBforPostgreSQL', 'Microsoft.ContainerRegistry', 'Microsoft.ManagedIdentity',
    'Microsoft.Storage', 'Microsoft.OperationalInsights', 'Microsoft.App', 'Microsoft.KeyVault'
foreach ($namespace in $providers) {
    $registration = Invoke-Az provider show --namespace $namespace --query registrationState -o tsv
    if ($registration -ne 'Registered') {
        Write-Host "Registering $namespace"
        Invoke-Az provider register --namespace $namespace --wait --only-show-errors
    }
}

# Only when missing: a second run with another -Location must not fail on the group's own location.
Write-Step 'Resource group'
if ((Invoke-Az group exists --name $ResourceGroup) -ne 'true') {
    Invoke-Az group create --name $ResourceGroup --location $Location -o none
}

# The services a subscription may be refused in a region come first, so that fails before the slow steps.
Write-Step 'PostgreSQL Flexible Server (takes a few minutes)'
if (-not (Test-Az postgres flexible-server show -g $ResourceGroup -n $pgServer)) {
    # -o none: the command's normal output contains the password.
    Invoke-Az postgres flexible-server create -g $ResourceGroup -n $pgServer --location $Location `
        --tier Burstable --sku-name Standard_B1ms --storage-size 32 --version 17 `
        --admin-user $pgUser --admin-password $state.POSTGRES_PASSWORD `
        --public-access 0.0.0.0 --yes --only-show-errors -o none
}
Invoke-Az postgres flexible-server db create -g $ResourceGroup --server-name $pgServer --name $pgDatabase `
    --only-show-errors -o none

Write-Step 'Container Apps environment'
Invoke-Az monitor log-analytics workspace create -g $ResourceGroup -n $logWorkspace --location $Location -o none
if (-not (Test-Az containerapp env show -g $ResourceGroup -n $containerEnv)) {
    $logCustomerId = Invoke-Az monitor log-analytics workspace show -g $ResourceGroup -n $logWorkspace `
        --query customerId -o tsv
    $logKey = Invoke-Az monitor log-analytics workspace get-shared-keys -g $ResourceGroup -n $logWorkspace `
        --query primarySharedKey -o tsv
    Invoke-Az containerapp env create -g $ResourceGroup -n $containerEnv --location $Location `
        --logs-workspace-id $logCustomerId --logs-workspace-key $logKey --only-show-errors -o none
}
$containerEnvId = Invoke-Az containerapp env show -g $ResourceGroup -n $containerEnv --query id -o tsv

Write-Step 'Container registry and the identity that pulls from it'
Invoke-Az acr create -g $ResourceGroup -n $registry --location $Location --sku Basic --admin-enabled false `
    --only-show-errors -o none
Invoke-Az identity create -g $ResourceGroup -n $identity --location $Location -o none
$identityId = Invoke-Az identity show -g $ResourceGroup -n $identity --query id -o tsv
$identityPrincipalId = Invoke-Az identity show -g $ResourceGroup -n $identity --query principalId -o tsv
$registryId = Invoke-Az acr show -g $ResourceGroup -n $registry --query id -o tsv
Invoke-Az role assignment create --assignee-object-id $identityPrincipalId --assignee-principal-type ServicePrincipal `
    --role AcrPull --scope $registryId --only-show-errors -o none

# Before the images on purpose: a new role assignment takes a few minutes to reach the vault, and the first thing
# that reads a secret is the Migrator job, after the build.
Write-Step 'Key Vault: the vault, its secrets and read access for the identity (keyvault.bicep)'
$vaultParameters = @{
    '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
    contentVersion = '1.0.0.0'
    parameters     = @{
        vaultName            = @{ value = $vault }
        location             = @{ value = $Location }
        identityName         = @{ value = $identity }
        postgresHost         = @{ value = "$pgServer.postgres.database.azure.com" }
        postgresDatabase     = @{ value = $pgDatabase }
        postgresUser         = @{ value = $pgUser }
        postgresPassword     = @{ value = $state.POSTGRES_PASSWORD }
        jwtSigningKey        = @{ value = $state.JWT_SIGNING_KEY }
        seedAdminPassword    = @{ value = $state.SEED_ADMIN_PASSWORD }
        seedOperatorPassword = @{ value = $state.SEED_OPERATOR_PASSWORD }
    }
}
$vaultParametersPath = Join-Path ([IO.Path]::GetTempPath()) "customerimport-keyvault-$(New-Hex 4).json"
try {
    [IO.File]::WriteAllText($vaultParametersPath, ($vaultParameters | ConvertTo-Json -Depth 4))
    # Only the vault's address is read back; a deployment never returns its @secure() parameters.
    $vaultUri = Invoke-Az deployment group create -g $ResourceGroup --name keyvault `
        --template-file (Join-Path $PSScriptRoot 'keyvault.bicep') --parameters "@$vaultParametersPath" `
        --query properties.outputs.vaultUri.value -o tsv --only-show-errors
}
finally {
    # The file holds the secrets.
    Remove-Item $vaultParametersPath -ErrorAction SilentlyContinue
}

# A secret of the job, in the form `az containerapp job create --secrets` takes: read from the vault as the identity.
function Get-VaultSecretReference([string]$name) {
    return "$name=keyvaultref:${vaultUri}secrets/$name,identityref:$identityId"
}

Write-Step 'Images (docker build + push)'
$tag = (& git -C $repoRoot rev-parse --short HEAD)
if ($LASTEXITCODE -ne 0) { throw 'git rev-parse failed: the image tag is the current commit.' }
Invoke-Az acr login -n $registry --only-show-errors
$images = @{}
foreach ($service in 'Api', 'Worker', 'Migrator', 'Web') {
    $image = "$registryServer/$($service.ToLowerInvariant()):$tag"
    Invoke-Docker build --file (Join-Path $repoRoot "src/CustomerImport.$service/Dockerfile") --tag $image $repoRoot
    Invoke-Docker push $image
    $images[$service] = $image
}

Write-Step 'Storage account and the "uploads" file share'
Invoke-Az storage account create -g $ResourceGroup -n $storageAccount --location $Location --sku Standard_LRS `
    --kind StorageV2 --min-tls-version TLS1_2 --allow-blob-public-access false --only-show-errors -o none
Invoke-Az storage share-rm create -g $ResourceGroup --storage-account $storageAccount --name $shareName --quota 5 `
    --only-show-errors -o none
$storageKey = Invoke-Az storage account keys list -g $ResourceGroup -n $storageAccount --query '[0].value' -o tsv

# The share as the Container Apps environment sees it; the Api and the Worker mount it by this name.
Invoke-Az containerapp env storage set -g $ResourceGroup -n $containerEnv --storage-name $shareName `
    --azure-file-account-name $storageAccount --azure-file-account-key $storageKey `
    --azure-file-share-name $shareName --access-mode ReadWrite --only-show-errors -o none

# The schema must exist before the Api and the Worker start, as `depends_on: migrator` does in docker-compose.yml.
Write-Step 'Migrator job: apply migrations and seed the demo users'
Invoke-Az containerapp job create -g $ResourceGroup -n $migratorJob --environment $containerEnv `
    --trigger-type Manual --replica-timeout 600 --replica-retry-limit 0 `
    --image $images.Migrator --cpu 0.25 --memory 0.5Gi `
    --mi-user-assigned $identityId --registry-server $registryServer --registry-identity $identityId `
    --secrets (Get-VaultSecretReference 'postgres-connection') (Get-VaultSecretReference 'seed-admin-password') `
        (Get-VaultSecretReference 'seed-operator-password') `
    --env-vars 'ConnectionStrings__Postgres=secretref:postgres-connection' `
        'Seed__AdminPassword=secretref:seed-admin-password' 'Seed__OperatorPassword=secretref:seed-operator-password' `
    --only-show-errors -o none
$execution = Invoke-Az containerapp job start -g $ResourceGroup -n $migratorJob --query name -o tsv
$deadline = (Get-Date).AddMinutes(10)
do {
    Start-Sleep -Seconds 10
    $status = Invoke-Az containerapp job execution show -g $ResourceGroup -n $migratorJob `
        --job-execution-name $execution --query properties.status -o tsv
    Write-Host "Migrator: $status"
} while ($status -in 'Running', 'Processing', 'Unknown' -and (Get-Date) -lt $deadline)
if ($status -ne 'Succeeded') {
    throw "Migrator execution $execution ended as '$status'. Its log is in the portal: $migratorJob > Execution history."
}

# A container app described in YAML (the shape of the ARM resource), because a volume mount has no command-line flag.
# -Settings maps an environment variable to its value; "secretref:<name>" points at an entry of -VaultSecrets, the
# same convention as `az containerapp create --env-vars`. -VaultSecrets names secrets of the Key Vault: the app
# stores the address of each one and reads its value as the managed identity.
# One replica each: the Worker polls PostgreSQL for jobs, the Api counts its rate limits in memory, and the Web
# keeps its Blazor circuits and data-protection keys in memory.
function Publish-ContainerApp {
    param(
        [string]$Name,
        [string]$Image,
        [System.Collections.IDictionary]$Settings,
        [string[]]$VaultSecrets = @(),
        [switch]$Public,
        [switch]$MountUploads,
        [int]$GracePeriodSeconds = 30
    )

    $yaml = @(
        "location: $Location"
        'identity:'
        '  type: UserAssigned'
        '  userAssignedIdentities:'
        "    `"$identityId`": {}"
        'properties:'
        "  environmentId: $containerEnvId"
        '  configuration:'
        '    activeRevisionsMode: Single'
        '    registries:'
        "      - server: $registryServer"
        "        identity: $identityId"
    )
    if ($Public) {
        $yaml += '    ingress:', '      external: true', '      targetPort: 8080', '      allowInsecure: false'
    }
    if ($VaultSecrets.Count -gt 0) {
        $yaml += '    secrets:'
        foreach ($secret in $VaultSecrets) {
            $yaml += "      - name: $secret", "        keyVaultUrl: ${vaultUri}secrets/$secret",
                "        identity: $identityId"
        }
    }
    $yaml += '  template:', "    terminationGracePeriodSeconds: $GracePeriodSeconds", '    containers:',
        '      - name: app', "        image: $Image", '        resources:', '          cpu: 0.25',
        '          memory: 0.5Gi', '        env:'
    foreach ($key in $Settings.Keys) {
        $value = [string]$Settings[$key]
        $yaml += "          - name: $key"
        if ($value.StartsWith('secretref:')) { $yaml += "            secretRef: $($value.Substring(10))" }
        else { $yaml += "            value: '$value'" }
    }
    if ($MountUploads) {
        $yaml += '        volumeMounts:', '          - volumeName: uploads', "            mountPath: $uploadsPath"
    }
    $yaml += '    scale:', '      minReplicas: 1', '      maxReplicas: 1'
    if ($MountUploads) {
        $yaml += '    volumes:', '      - name: uploads', '        storageType: AzureFile', "        storageName: $shareName"
    }

    $yamlPath = Join-Path ([IO.Path]::GetTempPath()) "customerimport-$Name-$(New-Hex 4).yaml"
    try {
        [IO.File]::WriteAllLines($yamlPath, [string[]]$yaml)
        Invoke-Az containerapp create -g $ResourceGroup -n $Name --yaml $yamlPath --only-show-errors -o none
    }
    finally {
        Remove-Item $yamlPath -ErrorAction SilentlyContinue
    }
}

# A public app's address is <app name>.<environment domain>, so both are known before either app exists.
$environmentDomain = Invoke-Az containerapp env show -g $ResourceGroup -n $containerEnv `
    --query properties.defaultDomain -o tsv
$apiHost = "$apiApp.$environmentDomain"
$webHost = "$webApp.$environmentDomain"

# The grace period is longer than the host's 30 s ShutdownTimeout, so a stopped Worker can release its job lease.
Write-Step 'Worker (no ingress)'
Publish-ContainerApp -Name $workerApp -Image $images.Worker -MountUploads -GracePeriodSeconds 35 `
    -VaultSecrets 'postgres-connection' `
    -Settings ([ordered]@{
        ConnectionStrings__Postgres = 'secretref:postgres-connection'
        Import__StoragePath         = $uploadsPath
    })

# ASPNETCORE_FORWARDEDHEADERS_ENABLED: the ingress ends TLS in front of the container, so the app reads the caller's
# address and scheme from X-Forwarded-*; the login rate limit is per client address.
Write-Step 'Api (public ingress)'
Publish-ContainerApp -Name $apiApp -Image $images.Api -Public -MountUploads `
    -VaultSecrets 'postgres-connection', 'jwt-signing-key' `
    -Settings ([ordered]@{
        ConnectionStrings__Postgres         = 'secretref:postgres-connection'
        Jwt__SigningKey                     = 'secretref:jwt-signing-key'
        Api__ExposeDocs                     = 'false'
        Cors__AllowedOrigins__0             = "https://$webHost"
        Import__StoragePath                 = $uploadsPath
        ASPNETCORE_FORWARDEDHEADERS_ENABLED = 'true'
    })

# The browser uploads to and downloads from the Api directly, so both URLs are the Api's public address.
Write-Step 'Web (public ingress)'
Publish-ContainerApp -Name $webApp -Image $images.Web -Public `
    -Settings ([ordered]@{
        Api__InternalBaseUrl                = "https://$apiHost"
        Api__PublicBaseUrl                  = "https://$apiHost"
        ASPNETCORE_FORWARDEDHEADERS_ENABLED = 'true'
    })

# ---------------------------------------------------------------------------------------------------------------
Write-Step 'Waiting for the Api to report ready (database and storage reachable)'
$deadline = (Get-Date).AddMinutes(8)
$ready = $false
while (-not $ready -and (Get-Date) -lt $deadline) {
    try {
        $response = Invoke-WebRequest -Uri "https://$apiHost/health/ready" -UseBasicParsing -TimeoutSec 30
        $ready = $response.StatusCode -eq 200
    }
    catch {
        Write-Host 'Not ready yet'
        Start-Sleep -Seconds 15
    }
}
if (-not $ready) {
    throw "The Api did not become ready. Log: az containerapp logs show -g $ResourceGroup -n $apiApp"
}

Write-Host "`nDeployed commit $tag."
Write-Host "Web: https://$webHost"
Write-Host "Api: https://$apiHost"
Write-Host 'Sign in as "admin" or "operator"; the passwords are SEED_ADMIN_PASSWORD and SEED_OPERATOR_PASSWORD in scripts/azure/.env.'
Write-Host "Remove everything: az group delete --name $ResourceGroup --yes --no-wait"
