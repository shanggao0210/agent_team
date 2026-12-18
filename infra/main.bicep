targetScope = 'subscription'

param profile 'DataOnly' | 'FullStack'
param environmentName 'dev' | 'prod' = 'dev'
param location string = deployment().location
param clientIPv4 string
param ownerObjectId string
param ownerUpn string
param apiClientId string = ''
param spaClientId string = ''
@description('Empty during the infrastructure pass, before ACR contains the API image.')
param imageTag string = ''

var hosted = profile == 'FullStack'
var release = hosted && !empty(imageTag)
var name = 'agentteam-${environmentName}-${toLower(profile)}'
var suffix = uniqueString(subscription().id, name)

// A hosted scheduler must never pick up the local runner's scheduled tasks.
resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${name}'
  location: location
  tags: {
    application: 'AgentTeam'
    profile: profile
    environment: environmentName
  }
}

module hosting 'modules/hosting.bicep' = if (hosted) {
  scope: group
  name: 'hosting'
  params: {
    suffix: suffix
  }
}

module data 'modules/data.bicep' = {
  scope: group
  name: 'data'
  params: {
    suffix: suffix
    ownerUpn: ownerUpn
    ownerObjectId: ownerObjectId
    clientIPv4: clientIPv4
    appPrincipalId: hosted ? hosting!.outputs.principalId : ''
    appSubnetId: hosted ? hosting!.outputs.appSubnetId : ''
  }
}

module link 'modules/postgres-link.bicep' = if (hosted) {
  scope: group
  name: 'postgres-link'
  params: {
    serverId: data.outputs.serverId
    networkId: hosting!.outputs.networkId
  }
}

module api 'modules/api.bicep' = if (release) {
  scope: group
  name: 'api'
  dependsOn: [link]
  params: {
    imageTag: imageTag
    apiClientId: apiClientId
    spaClientId: spaClientId
    ownerObjectId: ownerObjectId
    hosting: hosting!.outputs.settings
    dataSettings: data.outputs.settings
  }
}

output resourceGroupName string = group.name
output postgresHost string = data.outputs.postgresHost
output dataSettings object = data.outputs.settings
output registryName string = hosted ? hosting!.outputs.registryName : ''
output identityObjectId string = hosted ? hosting!.outputs.principalId : ''
output webName string = hosted ? hosting!.outputs.webName : ''
output webOrigin string = hosted ? hosting!.outputs.settings.webOrigin : ''
output apiUrl string = release ? api!.outputs.apiUrl : ''
