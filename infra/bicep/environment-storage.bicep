// A file share entry in the shared Container Apps environment, deployed into the environment's resource group.

param environmentName string
param storageName string
param accountName string

@secure()
param accountKey string

param shareName string

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}

resource storage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: environment
  name: storageName
  properties: {
    azureFile: {
      accountName: accountName
      accountKey: accountKey
      shareName: shareName
      accessMode: 'ReadWrite'
    }
  }
}

output storageName string = storage.name
