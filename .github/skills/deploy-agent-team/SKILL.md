---
name: deploy-agent-team
description: Check Agent Team Azure templates and deployment status or deploy the hosted FullStack environment with Bicep and Azure CLI. For frontend-only releases use deploy-frontend. Not for local processes or switching the UI to Remote mode.
---

# Deploy Agent Team to Azure

Use the [deployment guide](../../../infra/README.md) from the repository root in Windows PowerShell 7.4+. Do not deploy individual modules or replace the wrappers with a direct ARM deployment.

## Select the operation

- For UI-only updates to an existing site follow [deploy-frontend](../deploy-frontend/SKILL.md) instead of the FullStack steps below.
- For new environments or coordinated API/UI releases follow the [FullStack workflow](../deploy-full-stack/SKILL.md). The hosted simulator cannot run Copilot on the user's PC.
- For a local template check only, run `az bicep build --file .\infra\main.bicep --stdout | Out-Null` and check the exit code. For status only, go directly to **Verify**. Neither operation requires app IDs.

## Preview and apply

1. Collect the subscription GUID, environment (`dev` by default; `prod` only when explicit) and region (`eastus2` by default; preserve the original on redeploy). Do not request or look up the PC's public IP. PostgreSQL initialization runs inside Azure.
2. Verify `az bicep version` and `az account show --query '{subscription:id,cloud:environmentName,type:user.type}' -o json`. Require a signed-in Entra user in `AzureCloud` on the requested subscription. Stop on mismatch; do not silently switch accounts. The deployer is the authorized workspace owner; a separate job identity administers PostgreSQL.
3. Build `$target` as in the guide with `SubscriptionId`, `Environment` and `Location`. Build `$apps` with distinct single-tenant `ApiClientId` and `SpaClientId` GUIDs. Check the guide's application prerequisites before applying. Never request or print credentials, tokens, full deployment outputs or connection strings.
4. Default to **preview**, defining the splats in the same shell:

   ```powershell
   .\infra\scripts\deploy.ps1 -Profile FullStack @target @apps -WhatIf
   ```

5. Report the target, planned changes, potential charges, and any skipped or unresolved resources. Report any transition to private-only PostgreSQL access. ARM what-if does not run the database job, build images, update SPA redirects or publish the app. Stop for preview-only requests, failures, unexpected deletions or replacements.
6. Only for an explicitly requested live deployment, run the matching command without `-WhatIf` in a user-interactive terminal. The wrapper previews again. **The user must type the subscription ID** at its prompt; never pipe or automate confirmation. If the terminal cannot accept user input, give the user the exact runnable command with values and report deployment as pending. Never retry a partial deployment or delete resources without approval.

## Verify

For the requested subscription, set `$envName` to `dev` or `prod`. Use a read-only query:

```powershell
$name = "agentteam-$envName-fullstack"
az deployment sub show --subscription $sub --name $name `
  --query '{state:properties.provisioningState,group:properties.outputs.resourceGroupName.value,web:properties.outputs.webOrigin.value,api:properties.outputs.apiUrl.value}' -o json
```

Report the actual state and resource group. `Succeeded` describes the ARM pass only. Check that the release returned an API URL, anonymous `/api/providers` returns `401`, and the published site loads. Do not claim successful sign-in or a working run without testing those separately.

## Example Prompts

- "Check the Agent Team Bicep templates offline."
- "Preview a hosted Agent Team deployment."
- "Check the deployment status of Agent Team FullStack in dev."
