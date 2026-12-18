---
name: deploy-agent-team
description: Choose, preview, deploy, redeploy, or check the status of Agent Team Azure infrastructure using Bicep and Azure CLI. Use for Azure deployment requests covering DataOnly or FullStack, not for starting local processes or switching the UI to Remote mode.
---

# Deploy Agent Team to Azure

Use the [deployment guide](../../../infra/README.md) and [existing wrapper](../../../infra/scripts/deploy.ps1) from the repository root in Windows PowerShell 7.4+. Do not deploy individual modules or replace the wrapper with a direct ARM deployment.

## Select the operation

- **DataOnly:** Azure data services; the API, UI and real `agency copilot` stay on the PC. Use `-LoadSettings` to reconnect to an existing deployment without provisioning.
- **FullStack:** Azure data services, hosted API and UI, Entra sign-in, and a hosted simulator. It cannot run Copilot on the user's PC.
- If the profile is unclear, ask. The profiles have separate databases, schedulers, resource groups and charges. Deploying both is not an upgrade or migration.
- For a local template check only, run `az bicep build --file .\infra\main.bicep --stdout | Out-Null` and check the exit code. For status only, go directly to **Verify**. Neither operation requires a firewall IP or app IDs.

## Preview and apply

1. Collect the subscription GUID, environment (`dev` by default; `prod` only when explicit), region (`eastus2` by default; preserve the original on redeploy), and one user-provided public outbound IPv4. Never guess the IP, use `0.0.0.0`, or query an external IP service without permission.
2. Verify `az bicep version` and `az account show --query '{subscription:id,cloud:environmentName,type:user.type}' -o json`. Require a signed-in Entra user in `AzureCloud` on the requested subscription. Stop on mismatch; do not silently switch accounts. The deployer becomes PostgreSQL administrator and, for FullStack, the authorized workspace owner.
3. Build `$target` as in the guide with `SubscriptionId`, `Environment`, `Location` and `ClientIPv4`. For FullStack also build `$apps` with distinct single-tenant `ApiClientId` and `SpaClientId` GUIDs. Check the guide's application prerequisites before applying. Never request or print credentials, tokens, full deployment outputs or connection strings.
4. Default to **preview**. Execute only the matching line, defining the splats in the same shell:

   ```powershell
   .\infra\scripts\deploy.ps1 -Profile DataOnly @target -WhatIf
   .\infra\scripts\deploy.ps1 -Profile FullStack @target @apps -WhatIf
   ```

5. Report the target, planned changes, potential charges, and any skipped or unresolved resources. ARM what-if does not cover SQL grants, image builds, SPA redirects or publishing. Stop for preview-only requests, failures, unexpected deletions or replacements.
6. Only for an explicitly requested live deployment, run the matching command without `-WhatIf` in a user-interactive terminal. The wrapper previews again. **The user must type the subscription ID** at its prompt; never pipe or automate confirmation. If the terminal cannot accept user input, give the user the exact runnable command with values and report deployment as pending. Never retry a partial deployment or delete resources without approval.

## Verify

For the requested subscription, set `$envName` to `dev` or `prod` and `$profileName` to `DataOnly` or `FullStack`. Use a read-only query:

```powershell
$name = "agentteam-$envName-$($profileName.ToLowerInvariant())"
az deployment sub show --subscription $sub --name $name `
  --query '{state:properties.provisioningState,group:properties.outputs.resourceGroupName.value,web:properties.outputs.webOrigin.value,api:properties.outputs.apiUrl.value}' -o json
```

Report the actual state and resource group. `Succeeded` describes the ARM pass only. For DataOnly distinguish loaded settings from a running backend. For FullStack check that the release returned an API URL, anonymous `/api/providers` returns `401`, and the published site loads. Do not claim successful sign-in or a working run without testing those separately.

## Example Prompts

- "Check the Agent Team Bicep templates offline."
- "Preview an Agent Team Azure deployment for my local Copilot runner."
- "Check the deployment status of Agent Team FullStack in dev."
