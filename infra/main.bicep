// Day 5 - Piece 3: azd infrastructure for the Day 5 Quotes API only.
//
// Resource-group scoped (azd reads AZURE_RESOURCE_GROUP), so azd does NOT create
// a resource group. Shared infrastructure already in thinkschool-rg is referenced
// as `existing` and is never created or modified:
//   - Container Apps environment  thinkschool-env   (one allowed per region)
//   - Container registry          thinkschoolacr6357
//   - User-assigned identity      thinkschool-acr-identity (already has AcrPull)
//   - Application Insights        quotes-api-insights
// The only resources this template creates are the container apps
// quotes-api-azd (Day 5 piece1) and quotes-api-day5 (Day 5 piece3), both
// separate from the existing quotes-api app.
targetScope = 'resourceGroup'

@minLength(1)
@maxLength(64)
@description('azd environment name, used for tagging')
param environmentName string

@description('Region; must match the existing Container Apps environment')
@allowed([ 'centralindia' ])
param location string

@description('True after the first deploy, so re-provisioning keeps the deployed image')
param quotesApiAzdExists bool = false

@secure()
@minLength(32)
@description('HS256 signing key for the API\'s own JWTs (at least 32 bytes). Supplied at deploy time from the azd environment; stored only as a Container Apps secret.')
param jwtSigningKey string

@description('Existing Container Apps environment to deploy into')
param containerAppsEnvironmentName string = 'thinkschool-env'

@description('Existing Azure Container Registry (name, not login server)')
param containerRegistryName string = 'thinkschoolacr6357'

@description('Existing user-assigned identity with AcrPull on the registry')
param registryPullIdentityName string = 'thinkschool-acr-identity'

@description('Name of the container app to create; must differ from the existing quotes-api app')
param containerAppName string = 'quotes-api-azd'

@description('True after the first deploy of quotes-api-day5, so re-provisioning keeps its image')
param quotesApiDay5Exists bool = false

@description('Name of the Day 5 piece3 container app')
param quotesApiDay5AppName string = 'quotes-api-day5'

@description('Existing Application Insights resource that receives Day 5 piece3 telemetry')
param applicationInsightsName string = 'quotes-api-insights'

var tags = {
  'azd-env-name': environmentName
}

module resources 'resources.bicep' = {
  name: 'resources'
  params: {
    location: location
    tags: tags
    quotesApiAzdExists: quotesApiAzdExists
    jwtSigningKey: jwtSigningKey
    containerAppsEnvironmentName: containerAppsEnvironmentName
    containerRegistryName: containerRegistryName
    registryPullIdentityName: registryPullIdentityName
    containerAppName: containerAppName
    quotesApiDay5Exists: quotesApiDay5Exists
    quotesApiDay5AppName: quotesApiDay5AppName
    applicationInsightsName: applicationInsightsName
  }
}

// azd pushes images to this registry during `azd deploy`.
output AZURE_CONTAINER_REGISTRY_ENDPOINT string = resources.outputs.AZURE_CONTAINER_REGISTRY_ENDPOINT
output AZURE_CONTAINER_ENVIRONMENT_NAME string = containerAppsEnvironmentName
output AZURE_RESOURCE_QUOTES_API_AZD_ID string = resources.outputs.AZURE_RESOURCE_QUOTES_API_AZD_ID
output SERVICE_QUOTES_API_AZD_ENDPOINT_URL string = resources.outputs.SERVICE_QUOTES_API_AZD_ENDPOINT_URL
output AZURE_RESOURCE_QUOTES_API_DAY5_ID string = resources.outputs.AZURE_RESOURCE_QUOTES_API_DAY5_ID
output SERVICE_QUOTES_API_DAY5_ENDPOINT_URL string = resources.outputs.SERVICE_QUOTES_API_DAY5_ENDPOINT_URL
