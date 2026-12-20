#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('FullStack')][string]$Profile = 'FullStack',
    [Parameter(Mandatory)][guid]$SubscriptionId,
    [ValidateSet('dev', 'prod')][string]$Environment = 'dev',
    [ValidatePattern('^[a-z0-9]+$')][string]$Location = 'eastus2',
    [Parameter(Mandatory)][guid]$ApiClientId,
    [Parameter(Mandatory)][guid]$SpaClientId,
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$infra = Split-Path $PSScriptRoot
$repo = Split-Path $infra
$Environment = $Environment.ToLowerInvariant()
$deployment = "agentteam-$Environment-$($Profile.ToLowerInvariant())"
$template = Join-Path $infra 'main.bicep'

function Publish-ApiImage($registry, $tag, $work) {
    $context = New-Item -ItemType Directory -Path (Join-Path $work 'image')
    $publish = New-Item -ItemType Directory -Path (Join-Path $context 'publish')
    $output = Join-Path $work 'output'
    dotnet publish (Join-Path $repo 'backend\src\AgentTeam.Api') -c Release -r linux-x64 `
        --no-self-contained '-p:UseAppHost=false' --artifacts-path (Join-Path $work 'artifacts') -o $output
    # The Web SDK can publish local data and appsettings. Only send runtime binaries and manifests to ACR.
    Get-ChildItem -LiteralPath $output -File |
        Where-Object { $_.Extension -in '.dll', '.so' -or $_.Name -in 'AgentTeam.Api.deps.json', 'AgentTeam.Api.runtimeconfig.json' } |
        Copy-Item -Destination $publish
    Copy-Item (Join-Path $infra 'Dockerfile') $context
    az acr build --subscription $SubscriptionId --registry $registry --platform linux/amd64 `
        --image "agentteam-api:$tag" $context.FullName
}

function Publish-Web($outputs, $work) {
    $origin = $outputs.webOrigin.value
    $api = $outputs.apiUrl.value
    if (!$origin -or !$api) { throw 'Missing hosted endpoint outputs.' }
    $response = Invoke-WebRequest "$api/providers" -SkipHttpErrorCheck -MaximumRedirection 0 -TimeoutSec 30
    if ($response.StatusCode -ne 401) { throw "Expected 401 from the anonymous API check; got $($response.StatusCode)." }

    $redirect = "$origin/"
    if ($redirect -notin $spa.spa.redirectUris) {
        $body = Join-Path $work 'redirect.json'
        @{ spa = @{ redirectUris = @($spa.spa.redirectUris + $redirect) } } |
            ConvertTo-Json -Depth 4 | Set-Content $body
        az rest --method patch --url "https://graph.microsoft.com/v1.0/applications/$($spa.id)" --body "@$body" -o none
    }

    $web = Join-Path $repo 'web'
    $dist = Join-Path $work 'site'
    $buildEnv = @{
        VITE_APP_MODE = 'remote'
        VITE_HOSTED = 'true'
        VITE_REMOTE_API_BASE_URL = $api
        VITE_ENTRA_TENANT_ID = $account.tenantId
        VITE_ENTRA_API_CLIENT_ID = $ApiClientId.ToString()
        VITE_ENTRA_SPA_CLIENT_ID = $SpaClientId.ToString()
    }
    $saved = @{}
    try {
        foreach ($key in $buildEnv.Keys) {
            $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
            [Environment]::SetEnvironmentVariable($key, $buildEnv[$key], 'Process')
        }
        npm.cmd --prefix $web run build -- --outDir $dist
    } finally {
        foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
    }
    $previousToken = $env:SWA_CLI_DEPLOYMENT_TOKEN
    try {
        $env:SWA_CLI_DEPLOYMENT_TOKEN = az staticwebapp secrets list --subscription $SubscriptionId `
            --resource-group $outputs.resourceGroupName.value --name $outputs.webName.value --query properties.apiKey -o tsv
        if (!$env:SWA_CLI_DEPLOYMENT_TOKEN) { throw 'No Static Web Apps deployment token.' }
        swa.cmd deploy $dist --env production
    } finally {
        $env:SWA_CLI_DEPLOYMENT_TOKEN = $previousToken
    }
    Write-Host "Web: $origin`nAPI: $api (Entra required)"
}

if ($ApiClientId -eq $SpaClientId -or $ApiClientId -eq [guid]::Empty -or $SpaClientId -eq [guid]::Empty) {
    throw 'FullStack needs separate -ApiClientId and -SpaClientId Entra registrations.'
}
az bicep build --file $template --stdout | Out-Null

$account = az account show -o json | ConvertFrom-Json
if ($account.id -ne $SubscriptionId.ToString() -or $account.environmentName -ne 'AzureCloud') {
    throw "Select the target public Azure subscription first: az account set --subscription $SubscriptionId"
}
$ownerId = az ad signed-in-user show --query id -o tsv
if (!$ownerId) { throw 'Sign in with an Entra user for this subscription.' }
$common = @('--subscription', $SubscriptionId.ToString(), '--location', $Location, '--name', $deployment, '--template-file', $template)
$parameters = @("environmentName=$Environment", "apiClientId=$ApiClientId", "spaClientId=$SpaClientId", "ownerObjectId=$ownerId")
$apiRegistration = az ad app show --id $ApiClientId -o json | ConvertFrom-Json
$spa = az ad app show --id $SpaClientId -o json | ConvertFrom-Json
$scope = $apiRegistration.api.oauth2PermissionScopes | Where-Object { $_.isEnabled -and $_.value -ceq 'access_as_user' }
if ($apiRegistration.appId -ne $ApiClientId.ToString() -or $spa.appId -ne $SpaClientId.ToString() -or
    $apiRegistration.signInAudience -ne 'AzureADMyOrg' -or $spa.signInAudience -ne 'AzureADMyOrg' -or
    $apiRegistration.api.requestedAccessTokenVersion -ne 2 -or "api://$ApiClientId" -notin $apiRegistration.identifierUris -or !$scope) {
    throw 'Check the single-tenant Entra registrations, v2 API audience and access_as_user scope (see infra README).'
}

Write-Host "Preview: $deployment in $Location, subscription $SubscriptionId. PostgreSQL: private access, dedicated job identity."
$tag = [guid]::NewGuid().ToString('N')
$jobParameters = $parameters + "imageTag=$tag"
$plan = $jobParameters + 'deployApi=true'
az deployment sub what-if @common --parameters @plan
if ($WhatIf) { return }
Get-Command dotnet, npm.cmd, swa.cmd -ErrorAction Stop | Out-Null
az containerapp job start --help | Out-Null
az containerapp job execution list --help | Out-Null
if (!(Test-Path (Join-Path $repo 'web\node_modules\.bin\vite.cmd'))) { throw 'Run npm ci in web first.' }
Write-Host "Also build the image, run the private SQL grant job, publish API/UI, and add the site redirect to SPA $SpaClientId."
if ((Read-Host "Type the subscription ID to deploy $Profile") -ne $SubscriptionId.ToString()) { throw 'Deployment cancelled.' }

$outputs = az deployment sub create @common --parameters @parameters --query properties.outputs -o json | ConvertFrom-Json
Write-Host "Resource group: $($outputs.resourceGroupName.value)"
$work = [System.IO.Directory]::CreateTempSubdirectory('agentteam-')
try {
    Publish-ApiImage $outputs.registryName.value $tag $work.FullName
    $outputs = az deployment sub create @common --parameters @jobParameters --query properties.outputs -o json | ConvertFrom-Json
    & (Join-Path $PSScriptRoot 'run-database-job.ps1') -SubscriptionId $SubscriptionId `
        -ResourceGroup $outputs.resourceGroupName.value -JobName $outputs.databaseJobName.value
    $outputs = az deployment sub create @common --parameters @plan --query properties.outputs -o json | ConvertFrom-Json
    Publish-Web $outputs $work.FullName
} finally {
    $work.Delete($true)
}
