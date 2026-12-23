# Deploy Agent Team to Azure

Run the deployment scripts from the repository root in **PowerShell 7.4+ on Windows**. For UI/UX fixes to an existing site use [frontend only](#frontend-only). For initial setup or coordinated API and infrastructure changes, [deploy.ps1](scripts/deploy.ps1) previews and deploys [FullStack](#fullstack).
**No PC IP allowlist, local PostgreSQL client, direct database connection, local Docker or stored application passwords are required.** Your PC still needs HTTPS access to Azure and the build services.

FullStack hosts the UI on Static Web Apps Free and the Entra-protected API on Container Apps. It provisions ACR Basic, managed identity, Application Insights, Log Analytics, a VNet, PostgreSQL Flexible Server (B1ms, 32 GB) with Private Link and DNS, a private Blob container (Standard LRS), Key Vault, Service Bus Standard and RBAC.

The `dev` and `prod` environments use separate resource groups and databases, e.g. `rg-agentteam-dev-fullstack`. Each incurs costs, including one always-on API replica. `prod` is a separate naming scope, not a high-availability configuration. Hosted runs use **simulation**; real `agency copilot` runs require the [local API](../backend/README.md). Local workspace data is not migrated.

## Copilot deployment skills

These skills are scoped to this repository. Use a prompt like:

| Skill | Example prompt |
| --- | --- |
| [deploy-agent-team](../.github/skills/deploy-agent-team/SKILL.md) | "Check the Agent Team Bicep templates offline." |
| [deploy-frontend](../.github/skills/deploy-frontend/SKILL.md) | "Deploy frontend after my UI fix." |
| [deploy-full-stack](../.github/skills/deploy-full-stack/SKILL.md) | "Check the Entra prerequisites and preview FullStack in eastus2." |

Previews do not provision resources. For a live deployment, explicitly ask to deploy and enter the subscription ID yourself in the interactive terminal.

## Frontend only

Use [deploy-frontend.ps1](scripts/deploy-frontend.ps1) when the UI works with the **already deployed API**. It publishes the entire current `web` working tree as a hosted build, including uncommitted UI changes. It does not provision resources, build an API image, run a database job or modify Entra registrations.

Sign in to Azure CLI as the existing workspace owner and select the intended public Azure subscription. You need read access to the subscription deployment, site and SPA registration, plus permission to list the site's deployment token for publication. Install Node.js and run `npm.cmd --prefix .\web ci` on a fresh checkout. For publication install the [Static Web Apps CLI](https://learn.microsoft.com/azure/static-web-apps/static-web-apps-cli-deploy) (`npm.cmd install -g @azure/static-web-apps-cli`). No .NET SDK, Bicep, region or client ID arguments are needed.

```powershell
$sub = '<subscription-guid>'
git --no-pager status --short -- web
.\infra\scripts\deploy-frontend.ps1 -SubscriptionId $sub -Environment dev -WhatIf
.\infra\scripts\deploy-frontend.ps1 -SubscriptionId $sub -Environment dev
```

`-WhatIf` reads the existing `agentteam-<environment>-fullstack` release, checks the site hostname, SPA redirect and anonymous API `401`, and builds locally in a temporary directory without requesting a deployment token. Missing or incomplete releases must be resolved separately. The live command repeats these checks and requires you to type the subscription ID before uploading. Each environment has its own site: the production slot of `dev` (default) is **not** the `prod` environment.

After upload the script compares the live root HTML with the build. If verification fails, inspect the site before retrying; the upload may already be live. Sign in separately to check the UI.

## Before deploying FullStack

1. Install Azure CLI with `az containerapp job start` and `az containerapp job execution list`, and Bicep 0.45.6 or later (`az bicep upgrade` for `@retryOn()`). Sign in as an Entra **user** in public Azure. Use the same owner on redeployments.
2. Check permissions to deploy resources, assign roles, run ACR Tasks, start and read Container Apps jobs, and list the static site's deployment token. Check Azure Policy, provider registrations (including `Microsoft.App` and `Microsoft.AlertsManagement` for smart alerts) and regional SKU availability.
3. Select a region supported by all requested services, including Container Apps jobs and Static Web Apps. Keep the same location for subsequent deployments of that name.

```powershell
az login
$sub = '<subscription-guid>'
az account set --subscription $sub
$target = @{
    SubscriptionId = $sub
    Environment = 'dev'  # dev or prod
    Location = 'eastus2'
}
```

The script checks the selected subscription, compiles [main.bicep](main.bicep), runs an ARM what-if, and asks you to type the subscription ID before making changes. `-WhatIf` stops before confirmation. ARM preview does not run the database job, update app registrations, build images or publish the app. Resources that depend on managed identity IDs can appear as unsupported until deployment.

## FullStack

### One-time prerequisites

- Install .NET 10 SDK, Node.js compatible with the frontend and the [Static Web Apps CLI](https://learn.microsoft.com/azure/static-web-apps/static-web-apps-cli-deploy) (`npm install -g @azure/static-web-apps-cli`). Run `npm --prefix .\web ci` on a fresh checkout.
- In [Microsoft Entra app registrations](https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade), create **two dedicated single-tenant app registrations** in the subscription's tenant. No client secrets or implicit grants are needed.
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

The wrapper performs three incremental ARM passes:

1. Provision the registry, private database, Private Link, DNS and identities. The wrapper publishes the Linux API locally and sends only runtime files and the [Dockerfile](Dockerfile) to ACR for a uniquely tagged build.
2. Deploy the manual [database job](modules/database-job.bicep) with that image. The job runs [the SQL grants](../backend/src/AgentTeam.Infrastructure.Azure/Database/AzurePostgresBootstrap.cs) inside the Container Apps network instead of starting the web server or scheduler. The wrapper waits up to 15 minutes for **that execution** to succeed.
3. Release the API with the same image, check anonymous access returns `401`, configure the SPA redirect and publish the UI to the production slot.

If initialization fails or times out, the wrapper stops before releasing the new API. Check **Container Apps Jobs → agentteam-db-init → Execution history** for the printed execution name and inspect its logs before retrying the same command. Initialization is repeatable but rejects an existing role mapped to a different identity or an administrator. Failed releases can leave billable resources; ARM success alone does not confirm application publication.

Open the printed web URL. Static assets are public; MSAL requires Entra sign-in before rendering the workspace. The API validates the tenant, audience, SPA client, signed-in owner and delegated scope on **every** endpoint, including downloads and SSE. No tokens are placed in URLs. A different tenant user cannot access the workspace.

To smoke-test, select **Execution Environments → Add hosted simulator** and onboard an agent. Check that the wizard shows the hosted simulator and that **Task Context** starts empty in **Assign Task** from both the dashboard and Work Center. Enter sample data instead of a PC path, run the task and download the simulated report. Refresh to verify the run persists and appears in team metrics. The simulator does not probe the container for Agency or execute CLI commands.

For real execution, [publish and pair a Windows PC or Dev Box](../backend/README.md#pair-a-windows-pc-or-dev-box) separately. Keep the hosted API on `HostedSimulation` and one replica. The gateway uses the existing HTTPS ingress, PostgreSQL JSON records and Blob Storage; deployment does not enroll machines. Only the authenticated owner can approve invitations and decide [development actions](../backend/README.md#development-permissions-and-action-profiles). Device credentials only authorize that runner's heartbeat, progress and approval request/poll routes. Legacy hosted simulator bindings are migrated at startup without reassigning agents to real devices.

### Network and access

- PostgreSQL uses Entra-only authentication, Private Link and TLS hostname verification. Deployment disables public network access, including on an existing server. Incremental deployment can leave older firewall rules present but inactive; existing administrator assignments are not deleted.
- Only the job uses the dedicated PostgreSQL administrator identity. Restrict job start/update and identity assignment permissions to trusted deployment operators. The API has a separate identity mapped to the non-admin `agentteam_api` role, granted `CONNECT` on `agentteam` and `USAGE, CREATE` on its `public` schema.
- Blob Storage and Key Vault deny traffic by default and allow the Container Apps subnet via service endpoints. Storage account keys and public blobs are disabled.
- Service Bus Standard uses a public endpoint with local/SAS authentication disabled. Data-plane roles are scoped to the artifact container, vault and event topic. ACR admin credentials are disabled.
- Keep the hosted API at one replica for the in-process scheduler and event subscription. Allow time for Entra, DNS, firewall and role changes to propagate. If authentication fails, check the SPA redirect URI, consent and v2 access token settings.

For an offline template check use `az bicep build --file .\infra\main.bicep --stdout | Out-Null`. For teardown, review the environment's resource group before removing it; removal destroys its workspace. Clean up obsolete SPA redirects separately. Soft-deleted vault names may require recovery before reuse.
