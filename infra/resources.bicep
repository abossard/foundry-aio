param environmentName string
param location string
param searchLocation string
@secure()
param showcaseAccessKey string
@secure()
param mcpApiKey string
param webImage string
param skipSetup string

var suffix = uniqueString(subscription().id, resourceGroup().id)
var prefix = 'showcase-${suffix}'
var tags = { 'azd-env-name': environmentName }
var roles = {
  acrPull: '7f951dda-4ed3-4680-a7ca-43fe172d538d'
  azureAiUser: '53ca6127-db72-4b80-b1b0-d745d6d5456d'
  openAiUser: '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
  searchServiceContributor: '7ca78c08-252a-4471-8644-bb5ff32d4ba0'
  searchIndexDataContributor: '8ebe5a00-799e-43f5-93ac-243d3dce84a7'
  reader: 'acdd72a7-3385-48ef-bd42-f606fba81ae7'
}
var appName = '${prefix}-web'
var appOrigin = 'https://${appName}.${environment.properties.defaultDomain}'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: '${prefix}-app'
  location: location
  tags: tags
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2025-02-01' = {
  name: '${prefix}-logs'
  location: location
  tags: tags
  properties: { sku: { name: 'PerGB2018' }, retentionInDays: 30 }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${prefix}-insights'
  location: location
  tags: tags
  kind: 'web'
  properties: { Application_Type: 'web', WorkspaceResourceId: workspace.id }
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: replace(prefix, '-', '')
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

// The subscription policy forces Cosmos DB to private access, so the app reaches it through this VNet.
resource network 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: '${prefix}-vnet'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: ['10.20.0.0/16'] }
    subnets: [
      {
        name: 'apps'
        properties: {
          addressPrefix: '10.20.0.0/23'
          delegations: [{ name: 'apps', properties: { serviceName: 'Microsoft.App/environments' } }]
        }
      }
      { name: 'endpoints', properties: { addressPrefix: '10.20.2.0/24' } }
    ]
  }
}

resource cosmosZone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: 'privatelink.documents.azure.com'
  location: 'global'
  tags: tags
}

resource cosmosZoneLink 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: cosmosZone
  name: network.name
  location: 'global'
  properties: { registrationEnabled: false, virtualNetwork: { id: network.id } }
}

resource cosmosEndpoint 'Microsoft.Network/privateEndpoints@2024-05-01' = {
  name: '${prefix}-cosmos-pe'
  location: location
  tags: tags
  properties: {
    subnet: { id: '${network.id}/subnets/endpoints' }
    privateLinkServiceConnections: [{ name: 'cosmos', properties: { privateLinkServiceId: cosmos.id, groupIds: ['Sql'] } }]
  }
}

resource cosmosEndpointDns 'Microsoft.Network/privateEndpoints/privateDnsZoneGroups@2024-05-01' = {
  parent: cosmosEndpoint
  name: 'cosmos'
  properties: { privateDnsZoneConfigs: [{ name: 'cosmos', properties: { privateDnsZoneId: cosmosZone.id } }] }
}

resource cosmos 'Microsoft.DocumentDB/databaseAccounts@2025-04-15' = {
  name: '${prefix}-cosmos'
  location: location
  tags: tags
  kind: 'GlobalDocumentDB'
  properties: {
    databaseAccountOfferType: 'Standard'
    disableLocalAuth: true
    publicNetworkAccess: 'Disabled'
    capabilities: [{ name: 'EnableServerless' }]
    locations: [{ locationName: location, failoverPriority: 0 }]
  }
}

resource database 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases@2025-04-15' = {
  parent: cosmos
  name: 'showcase'
  properties: { resource: { id: 'showcase' } }
}

resource visitorSessions 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2025-04-15' = {
  parent: database
  name: 'visitor-sessions'
  properties: { resource: { id: 'visitor-sessions', partitionKey: { paths: ['/visitorId'], kind: 'Hash' } } }
}

resource search 'Microsoft.Search/searchServices@2025-05-01' = {
  name: '${prefix}-search'
  location: searchLocation
  tags: tags
  sku: { name: 'basic' }
  properties: { disableLocalAuth: true, semanticSearch: 'free' }
}

resource foundry 'Microsoft.CognitiveServices/accounts@2026-09-01' = {
  name: '${prefix}-foundry'
  location: location
  tags: tags
  kind: 'AIServices'
  sku: { name: 'S0' }
  identity: { type: 'SystemAssigned' }
  properties: {
    allowProjectManagement: true
    customSubDomainName: '${prefix}-foundry'
    disableLocalAuth: true
  }
}

resource model 'Microsoft.CognitiveServices/accounts/deployments@2026-09-01' = {
  parent: foundry
  name: 'chat'
  sku: { name: 'GlobalStandard', capacity: 100 }
  properties: { model: { format: 'OpenAI', name: 'gpt-5-mini', version: '2025-08-07' } }
}

resource hostingEnvironment 'Microsoft.CognitiveServices/accounts/capabilityHosts@2026-09-01' = {
  parent: foundry
  name: 'agents'
  properties: { capabilityHostKind: 'Agents', enablePublicHostingEnvironment: true }
  dependsOn: [model]
}

resource project 'Microsoft.CognitiveServices/accounts/projects@2026-09-01' = {
  parent: foundry
  name: 'showcase'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: { displayName: 'Foundry showcase' }
  dependsOn: [hostingEnvironment]
}

resource searchConnection 'Microsoft.CognitiveServices/accounts/projects/connections@2026-09-01' = {
  parent: project
  name: 'synthetic-search'
  properties: {
    category: 'CognitiveSearch'
    target: 'https://${search.name}.search.windows.net'
    authType: 'AAD'
    metadata: { ApiType: 'Azure', ResourceId: search.id, location: searchLocation }
  }
}

resource mcpConnection 'Microsoft.CognitiveServices/accounts/projects/connections@2026-09-01' = {
  parent: project
  name: 'catalog-mcp'
  properties: {
    category: 'RemoteTool'
    target: '${appOrigin}/mcp'
    authType: 'CustomKeys'
    credentials: { keys: { Authorization: 'Bearer ${mcpApiKey}' } }
    metadata: { type: 'mcp' }
  }
}

resource a2aConnection 'Microsoft.CognitiveServices/accounts/projects/connections@2026-09-01' = {
  parent: project
  name: 'catalog-a2a'
  properties: {
    category: 'RemoteTool'
    target: appOrigin
    authType: 'CustomKeys'
    credentials: { keys: { Authorization: 'Bearer ${mcpApiKey}' } }
    metadata: { type: 'a2a' }
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' = {
  name: '${prefix}-env'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: { customerId: workspace.properties.customerId, sharedKey: workspace.listKeys().primarySharedKey }
    }
    vnetConfiguration: { infrastructureSubnetId: '${network.id}/subnets/apps', internal: false }
    workloadProfiles: [{ name: 'Consumption', workloadProfileType: 'Consumption' }]
  }
}

resource app 'Microsoft.App/containerApps@2025-07-01' = {
  name: appName
  location: location
  tags: union(tags, { 'azd-service-name': 'web' })
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identity.id}': {} } }
  properties: {
    managedEnvironmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'http' }
      registries: [{ server: registry.properties.loginServer, identity: identity.id }]
      secrets: [
        { name: 'showcase-access-key', value: showcaseAccessKey }
        { name: 'mcp-api-key', value: mcpApiKey }
        { name: 'insights-connection-string', value: insights.properties.ConnectionString }
      ]
    }
    template: {
      containers: [{
        name: 'web'
        image: webImage
        resources: { cpu: json('1.0'), memory: '2Gi' }
        env: [
          { name: 'AZURE_CLIENT_ID', value: identity.properties.clientId }
          { name: 'SHOWCASE_ACCESS_KEY', secretRef: 'showcase-access-key' }
          { name: 'SHOWCASE_SKIP_SETUP', value: skipSetup }
          { name: 'FOUNDRY_PROJECT_ENDPOINT', value: 'https://${foundry.name}.services.ai.azure.com/api/projects/${project.name}' }
          { name: 'MODEL_DEPLOYMENT', value: model.name }
          { name: 'COSMOS_ENDPOINT', value: cosmos.properties.documentEndpoint }
          { name: 'COSMOS_DATABASE', value: database.name }
          { name: 'COSMOS_CONTAINER', value: visitorSessions.name }
          { name: 'SEARCH_ENDPOINT', value: 'https://${search.name}.search.windows.net' }
          { name: 'SEARCH_CONNECTION_ID', value: searchConnection.id }
          { name: 'MCP_ENDPOINT', value: '${appOrigin}/mcp' }
          { name: 'MCP_CONNECTION_ID', value: mcpConnection.id }
          { name: 'MCP_API_KEY', secretRef: 'mcp-api-key' }
          { name: 'A2A_ENDPOINT', value: appOrigin }
          { name: 'A2A_CONNECTION_ID', value: a2aConnection.id }
          { name: 'HOSTED_RAI_POLICY_ID', value: '${foundry.id}/raiPolicies/Microsoft.DefaultV2' }
          { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', secretRef: 'insights-connection-string' }
          { name: 'APPLICATIONINSIGHTS_APP_ID', value: insights.properties.AppId }
        ]
      }]
      // Setup state and reports live in memory, so one replica owns them.
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [appPull, cosmosEndpointDns, cosmosZoneLink]
}

resource appPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, identity.id, roles.acrPull)
  properties: { principalId: identity.properties.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.acrPull) }
}

resource appFoundry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, identity.id, roles.azureAiUser)
  properties: { principalId: identity.properties.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.azureAiUser) }
}

// Hosted agent code runs as the project identity and calls the Toolbox and agents data plane.
resource projectFoundry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, project.id, roles.azureAiUser)
  properties: { principalId: project.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.azureAiUser) }
}

resource projectModel 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, project.id, roles.openAiUser)
  properties: { principalId: project.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.openAiUser) }
}

var searchRoles = [roles.searchServiceContributor, roles.searchIndexDataContributor]

resource appSearch 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for role in searchRoles: {
  scope: search
  name: guid(search.id, identity.id, role)
  properties: { principalId: identity.properties.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role) }
}]

resource projectSearch 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for role in searchRoles: {
  scope: search
  name: guid(search.id, project.id, role)
  properties: { principalId: project.identity.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role) }
}]

resource traceReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: insights
  name: guid(insights.id, identity.id, roles.reader)
  properties: { principalId: identity.properties.principalId, principalType: 'ServicePrincipal', roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.reader) }
}

resource cosmosData 'Microsoft.DocumentDB/databaseAccounts/sqlRoleAssignments@2025-04-15' = {
  parent: cosmos
  name: guid(cosmos.id, identity.id, 'data-contributor')
  properties: {
    principalId: identity.properties.principalId
    roleDefinitionId: '${cosmos.id}/sqlRoleDefinitions/00000000-0000-0000-0000-000000000002'
    scope: cosmos.id
  }
}

output registryEndpoint string = registry.properties.loginServer
output projectEndpoint string = 'https://${foundry.name}.services.ai.azure.com/api/projects/${project.name}'
output url string = 'https://${app.properties.configuration.ingress.fqdn}'
