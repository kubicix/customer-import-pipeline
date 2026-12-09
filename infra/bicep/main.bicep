// The customer import stack on Azure Container Apps, as Bicep. Same shape as scripts/azure/deploy.ps1 and
// infra/terraform, in its own resource group with its own database, registry, identity, vault and storage. The one
// shared piece is the Container Apps environment: a trial subscription may hold only one, and the az CLI stack has it.
//
// Bicep cannot build images or run a job, so deploy.ps1 next to this file deploys it in three passes:
//   1. no imageTag            the foundation: database, registry, identity, vault, storage
//   2. imageTag, no apps      + the Migrator job (the images are in the registry by then); deploy.ps1 runs it
//   3. imageTag, deployApps   + the Worker, the Api and the Web
// Each pass is incremental: what an earlier pass created is kept.

param location string = resourceGroup().location

@description('Tag of the four images in the registry. Empty: deploy the foundation only.')
param imageTag string = ''

@description('Deploy the Worker, the Api and the Web (after the Migrator has run).')
param deployApps bool = false

@description('The shared Container Apps environment, owned by the az CLI stack.')
param environmentName string = 'cae-custimp'
param environmentResourceGroup string = 'rg-customerimport-demo'

@description('Random suffix for the names that must be unique across Azure.')
param suffix string

@secure()
param postgresPassword string

@secure()
param jwtSigningKey string

@secure()
param seedAdminPassword string

@secure()
param seedOperatorPassword string

var tags = {
  stack: 'bicep'
}
var postgresDatabase = 'customer_import'
var postgresUser = 'customer_import'
var uploadsShare = 'uploads'
var uploadsPath = '/data/uploads'
var identityName = 'id-custimp-bicep'

// --- Database --------------------------------------------------------------------------------------------------

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: 'psql-custimp-bicep-${suffix}'
  location: location
  tags: tags
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: '17'
    administratorLogin: postgresUser
    administratorLoginPassword: postgresPassword
    storage: {
      storageSizeGB: 32
    }
    network: {
      publicNetworkAccess: 'Enabled'
    }
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: postgresDatabase
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
}

// 0.0.0.0 - 0.0.0.0: any Azure service may connect; TLS and the password protect it (as in the az CLI stack).
resource azureServices 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAllAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// --- Registry and the identity every app runs as ---------------------------------------------------------------

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'crcustimpbicep${suffix}'
  location: location
  tags: tags
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
  }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: identityName
  location: location
  tags: tags
}

// Built-in role "AcrPull"; its id is the same in every subscription.
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, identity.id, acrPullRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// --- Key Vault: the module the az CLI stack already uses --------------------------------------------------------

module vault '../../scripts/azure/keyvault.bicep' = {
  name: 'keyvault'
  params: {
    vaultName: 'kv-custimp-bcp-${suffix}'
    location: location
    identityName: identity.name
    postgresHost: postgres.properties.fullyQualifiedDomainName
    postgresDatabase: postgresDatabase
    postgresUser: postgresUser
    postgresPassword: postgresPassword
    jwtSigningKey: jwtSigningKey
    seedAdminPassword: seedAdminPassword
    seedOperatorPassword: seedOperatorPassword
  }
}

// --- Uploads share ---------------------------------------------------------------------------------------------

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'stcustimpbcp${suffix}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
  }
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource share 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: fileService
  name: uploadsShare
  properties: {
    shareQuota: 5
  }
}

// --- Container Apps environment (shared) -----------------------------------------------------------------------

// Owned by the az CLI stack; this file only reads it.
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
  scope: resourceGroup(environmentResourceGroup)
}

// This stack's own share, as the shared environment sees it: the one thing this stack adds to the environment,
// under a name of its own. A module, because the environment lives in another resource group.
module environmentStorage 'environment-storage.bicep' = {
  name: 'environment-storage'
  scope: resourceGroup(environmentResourceGroup)
  params: {
    environmentName: environmentName
    storageName: 'uploads-bicep'
    accountName: storage.name
    accountKey: storage.listKeys().keys[0].value
    shareName: share.name
  }
}

// --- Migrator and apps (passes 2 and 3) ------------------------------------------------------------------------

module apps 'apps.bicep' = if (!empty(imageTag)) {
  name: 'apps'
  params: {
    location: location
    tags: tags
    imageTag: imageTag
    deployApps: deployApps
    environmentId: environment.id
    environmentDomain: environment.properties.defaultDomain
    registryServer: registry.properties.loginServer
    identityId: identity.id
    vaultUri: vault.outputs.vaultUri
    uploadsStorageName: environmentStorage.outputs.storageName
    uploadsPath: uploadsPath
  }
  dependsOn: [
    acrPull
    database
    azureServices
  ]
}

output registryName string = registry.name
output migratorJob string = 'caj-bcp-migrator'
output webUrl string = deployApps ? 'https://ca-bcp-web.${environment.properties.defaultDomain}' : ''
output apiUrl string = deployApps ? 'https://ca-bcp-api.${environment.properties.defaultDomain}' : ''
