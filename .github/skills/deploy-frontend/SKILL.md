---
name: deploy-frontend
description: Preview or deploy only the Agent Team frontend to an existing Azure Static Web App. Use for "deploy frontend", "publish the UI", and UI/UX-only releases without rebuilding the API, running database jobs or changing infrastructure. Not for starting Vite locally.
---

# Deploy the Agent Team frontend

Use the [frontend-only wrapper](../../../infra/scripts/deploy-frontend.ps1) from the repository root in PowerShell 7.4+ on Windows. This is a site update, not a FullStack deployment. For a new environment or coordinated API changes, see [deploy-full-stack](../deploy-full-stack/SKILL.md); never switch to it automatically. For local development use [start-frontend](../start-frontend/SKILL.md).

## Preview

1. Confirm the target subscription and environment (`dev` unless `prod` is explicit). Check `az account show --query '{subscription:id,cloud:environmentName,type:user.type}' -o json`. Stop on a mismatch; do not switch accounts. The signed-in user must own the existing workspace.
2. Check `git --no-pager status --short -- web` and the [prerequisites](../../../infra/README.md#frontend-only). The build includes all current frontend edits, not just the last fix. Flag unexpected changes or dependencies on unreleased API changes before publishing. Never stash, revert or deploy the backend to resolve them.
3. Run a preview first, substituting the confirmed subscription and environment:

   ```powershell
   .\infra\scripts\deploy-frontend.ps1 -SubscriptionId '<subscription-guid>' -Environment dev -WhatIf
   ```

The wrapper discovers the site, API and Entra IDs from the existing FullStack release, validates the target, SPA redirect and anonymous API response, and builds a temporary hosted bundle. No publication token or Azure writes are needed. Report the site, environment, API and build result. Stop for preview-only requests, failures or an unexpected target. Never request or print tokens, client secrets or full deployment outputs.

## Publish and verify

Only on an explicit publish request, run the same command without `-WhatIf` in an interactive terminal. **The user must type the subscription ID** at the prompt. Never pipe or automate it. If interactive input is unavailable, give the user the exact command with the confirmed values and report publication as pending.

The wrapper uploads only the built site to the selected environment's production slot and checks that the live root serves the built HTML. Report the verified URL; leave Entra sign-in to the owner. If verification fails after upload, report that the site may already have changed. Do not retry a partial release, patch Entra, or invoke an infrastructure deployment without approval.

## Examples

- "Preview the frontend deployment for dev." Run only with `-WhatIf`.
- "Deploy frontend after my sidebar fix." Publish the existing site's UI only, not the API.
