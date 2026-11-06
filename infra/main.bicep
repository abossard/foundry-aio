targetScope = 'subscription'

@minLength(1)
param environmentName string
param location string
@description('Azure AI Search region; some regions lack Search capacity.')
param searchLocation string = 'francecentral'
@secure()
@metadata({ azd: { type: 'generate', config: { length: 64, noSpecial: true } } })
param showcaseAccessKey string
@secure()
@metadata({ azd: { type: 'generate', config: { length: 64, noSpecial: true } } })
param mcpApiKey string
param webImage string
param skipSetup string = ''

resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${environmentName}'
  location: location
  tags: { 'azd-env-name': environmentName }
}

module resources 'resources.bicep' = {
  scope: group
  params: {
    environmentName: environmentName
    location: location
    searchLocation: searchLocation
    showcaseAccessKey: showcaseAccessKey
    mcpApiKey: mcpApiKey
    webImage: webImage
    skipSetup: skipSetup
  }
}

output AZURE_RESOURCE_GROUP string = group.name
output AZURE_CONTAINER_REGISTRY_ENDPOINT string = resources.outputs.registryEndpoint
output FOUNDRY_PROJECT_ENDPOINT string = resources.outputs.projectEndpoint
output SHOWCASE_URL string = resources.outputs.url
