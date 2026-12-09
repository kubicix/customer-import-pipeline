// The Migrator job (pass 2) and the three container apps (pass 3) of main.bicep. One replica each: the Worker polls
// PostgreSQL for jobs, the Api counts its rate limits in memory, and the Web keeps its Blazor circuits and
// data-protection keys in memory.

param location string
param tags object
param imageTag string
param deployApps bool
param environmentId string
param environmentDomain string
param registryServer string
param identityId string
param vaultUri string
param uploadsStorageName string
param uploadsPath string

// A public app's address is <app name>.<environment domain>, so both are known before either app exists.
var apiHost = 'ca-bcp-api.${environmentDomain}'
var webHost = 'ca-bcp-web.${environmentDomain}'

var identity = {
  type: 'UserAssigned'
  userAssignedIdentities: {
    '${identityId}': {}
  }
}
var registries = [
  {
    server: registryServer
    identity: identityId
  }
]
var uploadsVolume = {
  name: 'uploads'
  storageType: 'AzureFile'
  storageName: uploadsStorageName
}
var uploadsMount = {
  volumeName: 'uploads'
  mountPath: uploadsPath
}
var resources = {
  cpu: json('0.25')
  memory: '0.5Gi'
}
var ingress = {
  external: true
  targetPort: 8080
  allowInsecure: false
}

// A secret of an app: the vault address of the value, read as the identity.
func vaultSecret(name string, vaultUri string, identityId string) object => {
  name: name
  keyVaultUrl: '${vaultUri}secrets/${name}'
  identity: identityId
}

resource migrator 'Microsoft.App/jobs@2024-03-01' = {
  name: 'caj-bcp-migrator'
  location: location
  tags: tags
  identity: identity
  properties: {
    environmentId: environmentId
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 600
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
      secrets: [
        vaultSecret('postgres-connection', vaultUri, identityId)
        vaultSecret('seed-admin-password', vaultUri, identityId)
        vaultSecret('seed-operator-password', vaultUri, identityId)
      ]
    }
    template: {
      containers: [
        {
          name: 'app'
          image: '${registryServer}/migrator:${imageTag}'
          resources: resources
          env: [
            { name: 'ConnectionStrings__Postgres', secretRef: 'postgres-connection' }
            { name: 'Seed__AdminPassword', secretRef: 'seed-admin-password' }
            { name: 'Seed__OperatorPassword', secretRef: 'seed-operator-password' }
          ]
        }
      ]
    }
  }
}

resource worker 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: 'ca-bcp-worker'
  location: location
  tags: tags
  identity: identity
  properties: {
    environmentId: environmentId
    configuration: {
      activeRevisionsMode: 'Single'
      registries: registries
      secrets: [
        vaultSecret('postgres-connection', vaultUri, identityId)
      ]
    }
    template: {
      // Longer than the host's 30 s ShutdownTimeout, so a stopped Worker can release its job lease.
      terminationGracePeriodSeconds: 35
      containers: [
        {
          name: 'app'
          image: '${registryServer}/worker:${imageTag}'
          resources: resources
          env: [
            { name: 'ConnectionStrings__Postgres', secretRef: 'postgres-connection' }
            { name: 'Import__StoragePath', value: uploadsPath }
          ]
          volumeMounts: [uploadsMount]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: [uploadsVolume]
    }
  }
}

// ASPNETCORE_FORWARDEDHEADERS_ENABLED: the ingress ends TLS in front of the container, so the app reads the caller's
// address and scheme from X-Forwarded-*; the login rate limit is per client address.
resource api 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: 'ca-bcp-api'
  location: location
  tags: tags
  identity: identity
  properties: {
    environmentId: environmentId
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: ingress
      registries: registries
      secrets: [
        vaultSecret('postgres-connection', vaultUri, identityId)
        vaultSecret('jwt-signing-key', vaultUri, identityId)
      ]
    }
    template: {
      terminationGracePeriodSeconds: 30
      containers: [
        {
          name: 'app'
          image: '${registryServer}/api:${imageTag}'
          resources: resources
          env: [
            { name: 'ConnectionStrings__Postgres', secretRef: 'postgres-connection' }
            { name: 'Jwt__SigningKey', secretRef: 'jwt-signing-key' }
            { name: 'Api__ExposeDocs', value: 'false' }
            { name: 'Cors__AllowedOrigins__0', value: 'https://${webHost}' }
            { name: 'Import__StoragePath', value: uploadsPath }
            { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          ]
          volumeMounts: [uploadsMount]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: [uploadsVolume]
    }
  }
}

// The browser uploads to and downloads from the Api directly, so both URLs are the Api's public address.
resource web 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: 'ca-bcp-web'
  location: location
  tags: tags
  identity: identity
  properties: {
    environmentId: environmentId
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: ingress
      registries: registries
    }
    template: {
      terminationGracePeriodSeconds: 30
      containers: [
        {
          name: 'app'
          image: '${registryServer}/web:${imageTag}'
          resources: resources
          env: [
            { name: 'Api__InternalBaseUrl', value: 'https://${apiHost}' }
            { name: 'Api__PublicBaseUrl', value: 'https://${apiHost}' }
            { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          ]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
    }
  }
}
