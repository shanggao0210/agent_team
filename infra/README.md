# Deploy Agent Team to Azure

Run [deploy.ps1](scripts/deploy.ps1) from the repository root in **PowerShell 7.4+ on Windows**.
One invocation previews and then deploys a profile. No EV2 onboarding, local Docker or stored application passwords are required.

| Profile | Azure resources | Where work runs |
| --- | --- | --- |
| `DataOnly` | PostgreSQL Flexible Server (B1ms, 32 GB), private Blob container (Standard LRS), Key Vault (Standard), Service Bus (Standard, topic and subscription), RBAC | UI and API on your PC. Supports real `agency copilot`. |
| `FullStack` | Its own data tier plus ACR Basic, managed identity, Container Apps environment and API, Static Web Apps Free, Application Insights, Log Analytics, VNet, PostgreSQL private endpoint and private DNS | Entra-protected API and browser UI. Opt-in **hosted simulation**, not a PC connection. |

Each profile has an independent resource group and database, e.g. `rg-agentteam-dev-dataonly` and `rg-agentteam-dev-fullstack`. This prevents simultaneous schedulers from running the same tasks. Switching profiles **does not migrate or delete data**. Deploying both incurs costs for both, including an always-on API replica in FullStack. `prod` is a separate naming scope, not a high-availability configuration.

## Copilot deployment skills

These skills are scoped to this repository. Use a prompt like:

| Skill | Example prompt |
| --- | --- |
| [deploy-agent-team](../.github/skills/deploy-agent-team/SKILL.md) | "Check the Agent Team Bicep templates offline, then explain which profile fits my setup." |
| [deploy-data-only](../.github/skills/deploy-data-only/SKILL.md) | "Preview DataOnly in dev for my local Copilot runner." |
| [deploy-full-stack](../.github/skills/deploy-full-stack/SKILL.md) | "Check the Entra prerequisites and preview FullStack in eastus2." |

Previews do not provision resources. For a live deployment, explicitly ask to deploy and enter the subscription ID yourself in the interactive terminal.

## Before deploying

1. Install Azure CLI and Bicep (`az bicep install` if needed). Sign in as an Entra **user** in public Azure. Use the same owner on redeployments. You need subscription deployment/resource group creation permissions, resource creation permissions and role assignment rights. Check Azure Policy, provider registration and regional SKU availability first. FullStack also needs permission to run ACR Tasks and list the static site's deployment token.
2. Use your **public outbound IPv4**, not your LAN address. The deployment machine must be able to reach PostgreSQL over TCP 5432. Re-run the same profile to update the firewall if your IP changes.
3. Select a region supported by all requested services (including Static Web Apps for FullStack). Keep the same location for subsequent deployments of that name.

```powershell
az login
$sub = '<subscription-guid>'
az account set --subscription $sub
$target = @{
    SubscriptionId = $sub
    ClientIPv4 = '<your-public-ipv4>'
    Environment = 'dev'  # dev or prod
    Location = 'eastus2'
}
```

The script checks the selected subscription, compiles [main.bicep](main.bicep), runs an ARM what-if, and asks you to type the subscription ID before making changes. `-WhatIf` stops before confirmation. ARM preview does not simulate SQL grants, app registration updates, builds or publishing. Nested resources that depend on new outputs can be absent from the preview.

## DataOnly

```powershell
.\infra\scripts\deploy.ps1 -Profile DataOnly @target -WhatIf
.\infra\scripts\deploy.ps1 -Profile DataOnly @target
```

The signed-in user is the Entra PostgreSQL administrator for this personal development server. The script imports provider settings into the **current shell** and sets `AZURE_TOKEN_CREDENTIALS=AzureCliCredential` there. No access tokens are saved to configuration files. Use a dedicated shell. In a new shell after deployment, select the same subscription and run:

```powershell
.\infra\scripts\deploy.ps1 -Profile DataOnly -SubscriptionId $sub -Environment dev -LoadSettings
```

After RBAC propagates, start from that shell with the [project launcher](../.github/skills/start-agent-team/scripts/manage-dev.ps1):

```powershell
.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Remote -RunnerMode AgencyCopilot
Invoke-RestMethod http://localhost:5080/api/providers
```

Check for Azure providers and `AgencyCopilot`. Keep the unauthenticated local backend on loopback. Use **Remote** in the UI with the local `/api` proxy, then register a runner in this new workspace. Local SQLite registrations are not imported.

## FullStack

### One-time prerequisites

- Install .NET 10 SDK, Node.js compatible with the frontend and the [Static Web Apps CLI](https://learn.microsoft.com/azure/static-web-apps/static-web-apps-cli-deploy) (`npm install -g @azure/static-web-apps-cli`). Run `npm --prefix .\web ci` on a fresh checkout.
- Install `psql` 17+ on PATH. The wrapper uses `verify-full` with the system trust store; set `PGSSLROOTCERT` to a trusted CA bundle if required by your installation.
- Create **two dedicated single-tenant app registrations** in the subscription's Entra tenant. No client secrets or implicit grants are needed.
  1. **API:** under *Expose an API*, use `api://<API-application-client-ID>` and enable a delegated scope named `access_as_user`. Set `api.requestedAccessTokenVersion` to `2` in the manifest.
  2. **SPA:** under *API permissions*, add the API's delegated `access_as_user` permission. Obtain tenant consent if required. Use an account allowed to update this SPA registration. The wrapper adds the generated `https://<site-host>/` redirect URI under *Single-page application*, retaining existing redirects. Use separate registrations for different trust environments.
  3. Use the **Application (client) IDs**, not object IDs. The signed-in deployer's user object ID is the only user authorized to access this personal workspace.

```powershell
$apps = @{
    ApiClientId = '<api-application-client-guid>'
    SpaClientId = '<spa-application-client-guid>'
}
.\infra\scripts\deploy.ps1 -Profile FullStack @target @apps -WhatIf
.\infra\scripts\deploy.ps1 -Profile FullStack @target @apps
```

The first ARM pass creates the infrastructure and registry. The wrapper [grants database access](scripts/grant-api.sql) to the managed identity, publishes the Linux API locally, and sends only its runtime files and [Dockerfile](Dockerfile) to ACR for a uniquely tagged build. The second incremental pass deploys that image. The script checks that anonymous API access returns `401`, configures the SPA redirect, builds the hosted UI, and publishes to the static site's production slot. Re-run the same command after fixing an error; the steps are not an atomic transaction. Failed runs can leave billable resources.

Open the printed web URL. Static assets are public; MSAL requires Entra sign-in before rendering the workspace. The API validates the tenant, audience, SPA client, signed-in owner and delegated scope on **every** endpoint, including downloads and SSE. No tokens are placed in URLs. A different tenant user cannot access the workspace.

To smoke-test, select **Execution Environments → Add hosted simulator**, onboard an agent, run a task and download the simulated report. Refresh to verify persistence. The simulator does not probe the container for Agency or execute CLI commands. Real workstation pairing is not implemented.

### Network and access

- PostgreSQL uses Entra-only authentication; the operator firewall rule permits one IPv4 address. FullStack's managed identity connects via Private Link as a non-admin database role with permission to create tables in the public schema.
- Blob Storage and Key Vault deny traffic by default. They allow the operator IP for DataOnly or the Container Apps subnet via service endpoints for FullStack. Storage account keys and public blobs are disabled.
- Service Bus Standard uses a public endpoint with local/SAS authentication disabled. Data-plane roles are scoped to the artifact container, vault and event topic. ACR admin credentials are disabled.
- Keep the hosted API at one replica for the in-process scheduler and event subscription. Allow time for Entra, DNS, firewall and role changes to propagate. If authentication fails, check the SPA redirect URI, consent and v2 access token settings.

For an offline template check use `az bicep build --file .\infra\main.bicep --stdout | Out-Null`. For teardown, review the profile's resource group before removing it; removal destroys its workspace. Clean up obsolete SPA redirects separately. Soft-deleted vault names may require recovery before reuse.
