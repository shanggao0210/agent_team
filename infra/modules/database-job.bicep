param serverName string
param registryName string
param environmentId string
param identity object
param apiPrincipalId string
param imageTag string

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' existing = {
  name: serverName
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' existing = {
  name: registryName
}

resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, identity.id, 'acr-pull')
  properties: {
    principalId: identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  }
}

// The server can finish provisioning before Entra principal operations are available.
@onlyIfNotExists()
@retryOn(['AadAuthOperationCannotBePerformedWhenServerIsNotAccessible'], 5)
resource admin 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: server
  name: identity.principalId
  properties: {
    principalName: identity.name
    principalType: 'ServicePrincipal'
    tenantId: tenant().tenantId
  }
}

resource job 'Microsoft.App/jobs@2025-01-01' = if (!empty(imageTag)) {
  name: 'agentteam-db-init'
  location: resourceGroup().location
  dependsOn: [pull]
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 180
      replicaRetryLimit: 2
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: [
        {
          server: registry.properties.loginServer
          identity: identity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'db-init'
          image: '${registry.properties.loginServer}/agentteam-api:${imageTag}'
          args: ['--initialize-database']
          env: [
            { name: 'AZURE_CLIENT_ID', value: identity.clientId }
            { name: 'POSTGRES_HOST', value: server.properties.fullyQualifiedDomainName }
            { name: 'POSTGRES_ADMIN', value: admin.properties.principalName }
            { name: 'API_PRINCIPAL_ID', value: apiPrincipalId }
          ]
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
        }
      ]
    }
  }
}

output jobName string = !empty(imageTag) ? job.name : ''
