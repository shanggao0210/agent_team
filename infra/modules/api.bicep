param hosting object
param dataSettings object
@minLength(1)
param imageTag string
@minLength(36)
param apiClientId string
@minLength(36)
param spaClientId string
param ownerObjectId string

resource insights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: hosting.insightsName
}

var settings = union(dataSettings, {
  ASPNETCORE_ENVIRONMENT: 'Hosted'
  URLS: 'http://+:8080'
  Runner__ExecutionMode: 'HostedSimulation'
  AZURE_CLIENT_ID: hosting.identityClientId
  Entra__TenantId: tenant().tenantId
  Entra__OwnerObjectId: ownerObjectId
  Entra__ApiClientId: apiClientId
  Entra__SpaClientId: spaClientId
  Entra__WebOrigin: hosting.webOrigin
})

resource api 'Microsoft.App/containerApps@2025-01-01' = {
  name: 'ca-agentteam-api'
  location: resourceGroup().location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${hosting.identityId}': {}
    }
  }
  properties: {
    environmentId: hosting.environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        allowInsecure: false
        targetPort: 8080
        transport: 'http'
      }
      registries: [
        {
          server: hosting.registryHost
          identity: hosting.identityId
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: '${hosting.registryHost}/agentteam-api:${imageTag}'
          env: concat(map(items(settings), setting => {
            name: setting.key
            value: setting.value
          }), [
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              value: insights.properties.ConnectionString
            }
          ])
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
        }
      ]
      // The in-process scheduler and SSE subscription require one always-on replica.
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
    }
  }
}

output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}/api'
