targetScope = 'subscription'

param environmentName 'dev' | 'prod' = 'dev'
param location string = deployment().location
param ownerObjectId string
param apiClientId string
param spaClientId string
@description('Empty during the infrastructure pass, before ACR contains the API image.')
param imageTag string = ''
@description('Release the API only after the database job succeeds for this image.')
param deployApi bool = false

var release = deployApi && !empty(imageTag)
var name = 'agentteam-${environmentName}-fullstack'
var suffix = uniqueString(subscription().id, name)

resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${name}'
  location: location
  tags: {
    application: 'AgentTeam'
    profile: 'FullStack'
    environment: environmentName
  }
}

module hosting 'modules/hosting.bicep' = {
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
    appPrincipalId: hosting.outputs.principalId
    appSubnetId: hosting.outputs.appSubnetId
  }
}

module link 'modules/postgres-link.bicep' = {
  scope: group
  name: 'postgres-link'
  params: {
    serverId: data.outputs.serverId
    networkId: hosting.outputs.networkId
  }
}

module bootstrap 'modules/database-job.bicep' = {
  scope: group
  name: 'database-job'
  dependsOn: [link]
  params: {
    serverName: data.outputs.serverName
    registryName: hosting.outputs.registryName
    environmentId: hosting.outputs.settings.environmentId
    identity: hosting.outputs.databaseIdentitySettings
    apiPrincipalId: hosting.outputs.principalId
    imageTag: imageTag
  }
}

module api 'modules/api.bicep' = if (release) {
  scope: group
  name: 'api'
  dependsOn: [bootstrap]
  params: {
    imageTag: imageTag
    apiClientId: apiClientId
    spaClientId: spaClientId
    ownerObjectId: ownerObjectId
    hosting: hosting.outputs.settings
    dataSettings: data.outputs.settings
  }
}

output resourceGroupName string = group.name
output databaseJobName string = bootstrap.outputs.jobName
output registryName string = hosting.outputs.registryName
output webName string = hosting.outputs.webName
output webOrigin string = hosting.outputs.settings.webOrigin
output apiUrl string = release ? api!.outputs.apiUrl : ''
