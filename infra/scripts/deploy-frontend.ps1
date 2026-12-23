#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][guid]$SubscriptionId,
    [ValidateSet('dev', 'prod')][string]$Environment = 'dev',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path $PSScriptRoot 'web-release.ps1')

$Environment = $Environment.ToLowerInvariant()
$deployment = "agentteam-$Environment-fullstack"
Get-Command az, npm.cmd -ErrorAction Stop | Out-Null
if (!$WhatIf) { Get-Command swa.cmd -ErrorAction Stop | Out-Null }
if (!(Test-Path (Join-Path $PSScriptRoot '..\..\web\node_modules\.bin\vite.cmd'))) { throw 'Run npm ci in web first.' }

$account = az account show --query '{id:id,cloud:environmentName,type:user.type,tenant:tenantId}' -o json | ConvertFrom-Json
if ($account.id -ne $SubscriptionId.ToString() -or $account.cloud -ne 'AzureCloud' -or $account.type -ne 'user' -or !$account.tenant) {
    throw "Sign in as the workspace owner and select the target public Azure subscription $SubscriptionId first."
}

$query = 'properties.{state:provisioningState,environment:parameters.environmentName.value,owner:parameters.ownerObjectId.value,' +
    'apiId:parameters.apiClientId.value,spaId:parameters.spaClientId.value,group:outputs.resourceGroupName.value,' +
    'site:outputs.webName.value,origin:outputs.webOrigin.value,api:outputs.apiUrl.value}'
$release = az deployment sub show --subscription $SubscriptionId --name $deployment --query $query -o json | ConvertFrom-Json
if ($release.state -ne 'Succeeded' -or $release.environment -ne $Environment -or $release.group -ne "rg-$deployment" -or
    !$release.site -or !$release.origin -or $release.api -notmatch '^https://[a-z0-9.-]+\.azurecontainerapps\.io/api$') {
    throw "No complete FullStack release for $deployment. Check the existing deployment before publishing the frontend."
}
$owner = az ad signed-in-user show --query id -o tsv
if (!$owner -or $owner -ne $release.owner) { throw "The signed-in user is not the owner of $deployment." }
$apiId = [guid]$release.apiId
$spaId = [guid]$release.spaId
if ($apiId -eq [guid]::Empty -or $spaId -eq [guid]::Empty -or $apiId -eq $spaId) {
    throw 'The release must have distinct API and SPA client IDs.'
}

$hostname = az staticwebapp show --subscription $SubscriptionId --resource-group $release.group `
    --name $release.site --query defaultHostname -o tsv
if (!$hostname -or $release.origin -ne "https://$hostname") { throw 'Static Web App hostname does not match the release.' }
$redirects = az ad app show --id $spaId --query spa.redirectUris -o json | ConvertFrom-Json
$root = "$($release.origin)/"
if ($root -notin $redirects) { throw "Missing SPA redirect $root. Frontend-only deployment cannot change Entra registrations." }
Assert-HostedApi -ApiUrl $release.api

Write-Host "Frontend only: $deployment in subscription $SubscriptionId, group $($release.group)."
Write-Host "Static Web App: $($release.site) (production slot) at $root`nExisting API: $($release.api)"
Write-Host 'Building the current web working tree, including uncommitted UI changes. No API, database, infrastructure or Entra changes.'
$work = [System.IO.Directory]::CreateTempSubdirectory('agentteam-web-')
try {
    $dist = Join-Path $work.FullName 'site'
    Build-HostedWeb -Dist $dist -ApiUrl $release.api -TenantId $account.tenant -ApiClientId $apiId -SpaClientId $spaId
    $index = Get-Content -LiteralPath (Join-Path $dist 'index.html') -Raw
    if (!$index) { throw 'The frontend build produced an empty index.html.' }
    if ($WhatIf) {
        Write-Host 'Preview complete. No deployment token requested or site published.'
        return
    }
    if ((Read-Host "Type the subscription ID to publish the $Environment frontend") -ne $SubscriptionId.ToString()) {
        throw 'Frontend deployment cancelled.'
    }

    Publish-HostedWeb -Dist $dist -SubscriptionId $SubscriptionId -ResourceGroup $release.group -WebName $release.site
    # The edge may briefly serve the previous build after a successful upload.
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        $page = Invoke-WebRequest $root -Headers @{ 'Cache-Control' = 'no-cache' } `
            -SkipHttpErrorCheck -MaximumRedirection 0 -TimeoutSec 30
        if ($page.StatusCode -eq 200 -and $page.Content.Trim() -ceq $index.Trim()) {
            Write-Host "Verified frontend: $root"
            return
        }
        if ($attempt -lt 6) { Start-Sleep -Seconds 5 }
    }
    throw "Upload finished but $root did not serve the built index.html. Check the live site before retrying."
} finally {
    $work.Delete($true)
}
