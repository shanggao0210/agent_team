---
name: deploy-full-stack
description: Preview, deploy, redeploy or verify Agent Team FullStack on Azure Container Apps and Static Web Apps with Entra sign-in. Use for coordinated API, UI and data tier deployments, not frontend-only releases or local PC runner pairing.
---

# Deploy Agent Team FullStack

For a UI-only change to an existing site, use [deploy-frontend](../deploy-frontend/SKILL.md) instead. Do not run FullStack for "deploy frontend".

Follow the [shared deployment safeguards](../deploy-agent-team/SKILL.md#preview-and-apply) and [FullStack guide](../../../infra/README.md#fullstack). Run from the repository root using PowerShell 7.4+ on Windows. The deployment creates a data tier and an always-on API replica. It uses `HostedSimulation`, not a connection to the user's PC.

## Preflight and preview

1. Verify the selected subscription and signed-in owner. Collect the target environment, region and two distinct **application (client) IDs** in the subscription tenant. Never collect a client secret or look up an operator IP. If registrations are missing, provide the guide's setup steps rather than creating them or granting consent.
2. Check the single-tenant API exposes `api://<api-client-id>/access_as_user` with v2 access tokens. Confirm the SPA has delegated access and required consent. The wrapper may add the deployed site as a SPA redirect URI.
3. Preview with the confirmed values:

   ```powershell
   .\infra\scripts\deploy.ps1 -Profile FullStack -SubscriptionId $sub `
     -Environment $envName -Location $region `
     -ApiClientId $apiClientId -SpaClientId $spaClientId -WhatIf
   ```

Stop for preview-only requests. Before a live release check .NET 10 SDK, Node.js, `npm.cmd`, `swa.cmd`, installed frontend dependencies and Azure CLI support for `az containerapp job start` and `az containerapp job execution list`. Confirm rights for RBAC, ACR builds, job execution, Static Web Apps deployment and the SPA redirect update. No database client or direct PostgreSQL connection is needed on the PC.

## Publish and verify

Only for an explicit deployment request, remove `-WhatIf` and let the user confirm the subscription ID interactively. The wrapper provisions private infrastructure, builds the image, deploys and runs `agentteam-db-init`, then releases the API only after that execution succeeds. It checks anonymous access, updates the redirect if needed and publishes the frontend. Do not run these phases separately.

Check `agentteam-<environment>-fullstack` using the shared status query. An empty API URL can mean only the infrastructure or job pass finished. Check the named execution in the job's execution history; never rely on a previous success. Verify the site loads and anonymous access to the returned API URL plus `/providers` returns `401`. Report the web URL and API URL, not tokens. Leave interactive Entra sign-in to the owner. Do not create simulator data unless requested. On failure report the last completed phase, the blocker and any potentially billable resources; do not assume rollback.

## Example Prompts

- "Check prerequisites and preview the FullStack dev deployment."
- "Redeploy the hosted Agent Team UI and API to FullStack in eastus2."
- "Verify the FullStack deployment and check that the API requires sign-in."
