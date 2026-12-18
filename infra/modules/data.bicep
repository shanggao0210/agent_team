param suffix string
param ownerUpn string
param ownerObjectId string
param clientIPv4 string
param appPrincipalId string
param appSubnetId string

var location = resourceGroup().location
var hosted = !empty(appPrincipalId)
var principalId = hosted ? appPrincipalId : ownerObjectId
var principalType = hosted ? 'ServicePrincipal' : 'User'
var databaseUser = hosted ? 'agentteam_api' : ownerUpn

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: 'at-pg-${suffix}'
  location: location
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: '16'
    storage: {
      storageSizeGB: 32
    }
    backup: {
      backupRetentionDays: 7
    }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
    network: {
      publicNetworkAccess: 'Enabled'
    }
  }
}

resource admin 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: server
  name: ownerObjectId
  properties: {
    principalName: ownerUpn
    principalType: 'User'
    tenantId: tenant().tenantId
  }
}

resource client 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: server
  name: 'operator'
  properties: {
    startIpAddress: clientIPv4
    endIpAddress: clientIPv4
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: server
  name: 'agentteam'
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'atblob${suffix}'
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: hosted ? [] : [{ value: clientIPv4, action: 'Allow' }]
      virtualNetworkRules: hosted ? [{ id: appSubnetId, action: 'Allow' }] : []
    }
  }
}

resource blobs 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource artifacts 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobs
  name: 'agent-team-artifacts'
  properties: {
    publicAccess: 'None'
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'at-kv-${suffix}'
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: hosted ? [] : [{ value: clientIPv4 }]
      virtualNetworkRules: hosted ? [{ id: appSubnetId }] : []
    }
  }
}

resource bus 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: 'at-bus-${suffix}'
  location: location
  sku: {
    name: 'Standard'
    tier: 'Standard'
  }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
  }
}

resource topic 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' = {
  parent: bus
  name: 'agent-team-events'
}

resource receiver 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2024-01-01' = {
  parent: topic
  name: 'web-bff'
}

resource blobContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: artifacts
  name: guid(artifacts.id, principalId, 'blob-contributor')
  properties: {
    principalId: principalId
    principalType: principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')
  }
}

resource secretsOfficer 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, principalId, 'secrets-officer')
  properties: {
    principalId: principalId
    principalType: principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7')
  }
}

var busRoles = [
  '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39' // Data Sender
  '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0' // Data Receiver
]
resource eventAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for role in busRoles: {
  scope: topic
  name: guid(topic.id, principalId, role)
  properties: {
    principalId: principalId
    principalType: principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role)
  }
}]

output serverId string = server.id
output postgresHost string = server.properties.fullyQualifiedDomainName
output settings object = {
  Resources__Mode: 'Azure'
  Resources__SeedDemoData: 'false'
  AzureResources__Postgres__ConnectionString: 'Host=${server.properties.fullyQualifiedDomainName};Database=${database.name};Username="${replace(databaseUser, '"', '""')}";SSL Mode=VerifyFull'
  AzureResources__Postgres__UseManagedIdentity: 'true'
  AzureResources__BlobStorage__ServiceUri: storage.properties.primaryEndpoints.blob
  AzureResources__BlobStorage__ContainerName: artifacts.name
  AzureResources__KeyVault__VaultUri: vault.properties.vaultUri
  AzureResources__ServiceBus__FullyQualifiedNamespace: '${bus.name}.servicebus.windows.net'
  AzureResources__ServiceBus__TopicName: topic.name
  AzureResources__ServiceBus__SubscriptionName: receiver.name
}
