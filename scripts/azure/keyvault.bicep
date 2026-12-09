// Key Vault for the customer import stack: the vault, its four secrets, and read access for the identity the
// container apps and the Migrator job run as. Deployed by deploy.ps1 into the stack's resource group.
// No secret value is written here: they arrive as @secure() parameters, which Azure keeps out of the deployment
// history and the logs.

@description('Vault name: unique across Azure, 3 to 24 characters.')
param vaultName string

param location string = resourceGroup().location

@description('The user-assigned identity of the apps; it may read the secrets and nothing else.')
param identityName string

param postgresHost string
param postgresDatabase string
param postgresUser string

@secure()
param postgresPassword string

@secure()
param jwtSigningKey string

@secure()
param seedAdminPassword string

@secure()
param seedOperatorPassword string

// Built-in role "Key Vault Secrets User": read secret values. Its id is the same in every subscription.
var secretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

// Secret name -> value. The names are the ones the container apps already use for their own secrets.
var secretValues = {
  'postgres-connection': 'Host=${postgresHost};Database=${postgresDatabase};Username=${postgresUser};Password=${postgresPassword};SslMode=Require'
  'jwt-signing-key': jwtSigningKey
  'seed-admin-password': seedAdminPassword
  'seed-operator-password': seedOperatorPassword
}

// Created by deploy.ps1 before this file runs; it already holds AcrPull on the registry.
resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: identityName
}

// enableRbacAuthorization: access to the secrets is decided by Azure roles, not by the vault's own access policies.
// Purge protection stays off, so a deleted demo vault can be purged and its name used again.
resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    softDeleteRetentionInDays: 7
  }
}

resource secrets 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = [
  for secret in items(secretValues): {
    parent: vault
    name: secret.key
    properties: {
      value: secret.value
    }
  }
]

// The name of a role assignment is a GUID; deriving it from its three parts makes a second deployment a no-op.
resource secretsReadAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, secretsUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsUserRoleId)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

output vaultUri string = vault.properties.vaultUri
