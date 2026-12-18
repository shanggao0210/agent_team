---
name: deploy-data-only
description: Preview, provision or redeploy the Agent Team DataOnly Azure profile, or load existing DataOnly settings for a local API. Use for Azure PostgreSQL, Blob Storage, Key Vault and Service Bus with the UI and Copilot runner on the user's PC.
---

# Deploy Agent Team DataOnly

Follow the [shared deployment safeguards](../deploy-agent-team/SKILL.md) and [DataOnly guide](../../../infra/README.md#dataonly). Use PowerShell 7.4+ on Windows from the repository root. This profile does not publish the app or require Entra app registrations.

## Preview or provision

Use the confirmed subscription, environment, region and operator public IPv4. Verify the active Azure CLI subscription first. The signed-in user receives data access and is the PostgreSQL administrator. The firewall permits the specified IP; changing it on redeploy can disconnect the previous client.

```powershell
.\infra\scripts\deploy.ps1 -Profile DataOnly -SubscriptionId $sub `
  -Environment $envName -Location $region -ClientIPv4 $ip -WhatIf
```

Stop after preview unless deployment was explicitly requested. For a live deployment remove only `-WhatIf` and let the user enter the subscription ID interactively. Verify `agentteam-<environment>-dataonly` as described in the shared safeguards. Do not reset or copy the local SQLite workspace.

## Connect without deploying

For an existing deployment, use only the subscription and environment. Do not combine `-LoadSettings` with `-WhatIf` or run a create operation to recover missing settings.

```powershell
.\infra\scripts\deploy.ps1 -Profile DataOnly -SubscriptionId $sub -Environment $envName -LoadSettings
```

Settings are **process-local**. For settings alone, provide the command for the user's own shell. If startup is also requested, load settings and run the [project launcher](../start-agent-team/SKILL.md) in the **same PowerShell process**, stopping if loading fails. Use `-Mode Remote` with `-RunnerMode Simulated` unless real `AgencyCopilot` execution was requested. Verify all four Azure providers and the requested runner mode via the local `/api/providers`. Never dump environment values.

## Example Prompts

- "Preview DataOnly in eastus2 for dev. Don't deploy."
- "Deploy DataOnly to my selected Azure subscription and keep Copilot on my PC."
- "Load my existing DataOnly dev settings and start Agent Team with real agency copilot."
