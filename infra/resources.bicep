// Creates only the quotes-api-azd (Day 5 piece1) and quotes-api-day5 (Day 5 piece3)
// container apps. Everything else is `existing`.

param location string = resourceGroup().location
param tags object = {}
param quotesApiAzdExists bool

@secure()
param jwtSigningKey string

param containerAppsEnvironmentName string
param containerRegistryName string
param registryPullIdentityName string
param containerAppName string
param quotesApiDay5Exists bool
param quotesApiDay5AppName string
param applicationInsightsName string

// ---- Existing shared infrastructure (referenced, never created or changed) ----

resource containerAppsEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: containerAppsEnvironmentName
}

resource containerRegistry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: containerRegistryName
}

resource registryPullIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: registryPullIdentityName
}

// Existing Application Insights resource (also used by the quotes-api app).
resource applicationInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: applicationInsightsName
}

// ---- The Day 5 Quotes API (new app) ----

// On re-provision, keep the image azd deployed instead of resetting to the placeholder.
module quotesApiAzdFetchLatestImage './modules/fetch-container-image.bicep' = {
  name: 'quotesApiAzd-fetch-image'
  params: {
    exists: quotesApiAzdExists
    name: containerAppName
  }
}

resource quotesApiAzd 'Microsoft.App/containerApps@2024-03-01' = {
  name: containerAppName
  location: location
  // azd finds the app to deploy to by this tag (service name in azure.yaml).
  tags: union(tags, { 'azd-service-name': 'quotes-api-azd' })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${registryPullIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: containerAppsEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: containerRegistry.properties.loginServer
          identity: registryPullIdentity.id
        }
      ]
      secrets: [
        {
          name: 'jwt-signing-key'
          value: jwtSigningKey
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'main'
          // Placeholder until the first `azd deploy` pushes the real image.
          image: quotesApiAzdFetchLatestImage.outputs.?containers[?0].?image ?? 'mcr.microsoft.com/azuredocs/containerapps-helloworld:latest'
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              // Key value lives only in the Container Apps secret above.
              name: 'Jwt__SigningKey'
              secretRef: 'jwt-signing-key'
            }
            {
              // /app is read-only for the non-root user; /tmp is writable.
              // Ephemeral: data is lost when the replica restarts or scales to zero.
              name: 'ConnectionStrings__QuotesDb'
              value: 'Data Source=/tmp/quotes.db'
            }
          ]
        }
      ]
      scale: {
        // SQLite is a local file per replica: keep a single replica so every
        // request sees the same database.
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
}

// ---- Day 5 piece3: Quotes API exporting telemetry to Application Insights ----

module quotesApiDay5FetchLatestImage './modules/fetch-container-image.bicep' = {
  name: 'quotesApiDay5-fetch-image'
  params: {
    exists: quotesApiDay5Exists
    name: quotesApiDay5AppName
  }
}

resource quotesApiDay5 'Microsoft.App/containerApps@2024-03-01' = {
  name: quotesApiDay5AppName
  location: location
  tags: union(tags, { 'azd-service-name': 'quotes-api-day5' })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${registryPullIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: containerAppsEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: containerRegistry.properties.loginServer
          identity: registryPullIdentity.id
        }
      ]
      secrets: [
        {
          name: 'jwt-signing-key'
          value: jwtSigningKey
        }
        {
          // Read from the existing resource at deploy time; stored only as a
          // Container Apps secret, never output or written to the azd env.
          name: 'applicationinsights-connection-string'
          value: applicationInsights.properties.ConnectionString
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'main'
          image: quotesApiDay5FetchLatestImage.outputs.?containers[?0].?image ?? 'mcr.microsoft.com/azuredocs/containerapps-helloworld:latest'
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              name: 'Jwt__SigningKey'
              secretRef: 'jwt-signing-key'
            }
            {
              name: 'ConnectionStrings__QuotesDb'
              value: 'Data Source=/tmp/quotes.db'
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              secretRef: 'applicationinsights-connection-string'
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
}

output AZURE_CONTAINER_REGISTRY_ENDPOINT string = containerRegistry.properties.loginServer
output AZURE_RESOURCE_QUOTES_API_AZD_ID string = quotesApiAzd.id
output SERVICE_QUOTES_API_AZD_ENDPOINT_URL string = 'https://${quotesApiAzd.properties.configuration.ingress.fqdn}'
output AZURE_RESOURCE_QUOTES_API_DAY5_ID string = quotesApiDay5.id
output SERVICE_QUOTES_API_DAY5_ENDPOINT_URL string = 'https://${quotesApiDay5.properties.configuration.ingress.fqdn}'
