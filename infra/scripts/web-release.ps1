#requires -Version 7.4

function Assert-HostedApi([string]$ApiUrl) {
    $response = Invoke-WebRequest "$ApiUrl/providers" -SkipHttpErrorCheck -MaximumRedirection 0 -TimeoutSec 30
    if ($response.StatusCode -ne 401) { throw "Expected 401 from the anonymous API check; got $($response.StatusCode)." }
}

function Build-HostedWeb([string]$Dist, [string]$ApiUrl, [guid]$TenantId, [guid]$ApiClientId, [guid]$SpaClientId) {
    $web = Join-Path $PSScriptRoot '..\..\web'
    $buildEnv = @{
        VITE_APP_MODE = 'remote'
        VITE_HOSTED = 'true'
        VITE_REMOTE_API_BASE_URL = $ApiUrl
        VITE_ENTRA_TENANT_ID = $TenantId.ToString()
        VITE_ENTRA_API_CLIENT_ID = $ApiClientId.ToString()
        VITE_ENTRA_SPA_CLIENT_ID = $SpaClientId.ToString()
    }
    $saved = @{}
    try {
        foreach ($key in $buildEnv.Keys) {
            $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
            Set-Item -Path "Env:$key" -Value $buildEnv[$key]
        }
        npm.cmd --prefix $web run build -- --outDir $Dist
    } finally {
        foreach ($key in $saved.Keys) { Set-Item -Path "Env:$key" -Value $saved[$key] }
    }
}

function Publish-HostedWeb([string]$Dist, [guid]$SubscriptionId, [string]$ResourceGroup, [string]$WebName) {
    $previousToken = $env:SWA_CLI_DEPLOYMENT_TOKEN
    try {
        $env:SWA_CLI_DEPLOYMENT_TOKEN = az staticwebapp secrets list --subscription $SubscriptionId `
            --resource-group $ResourceGroup --name $WebName --query properties.apiKey -o tsv
        if (!$env:SWA_CLI_DEPLOYMENT_TOKEN) { throw 'No Static Web Apps deployment token.' }
        swa.cmd deploy $Dist --env production
    } finally {
        $env:SWA_CLI_DEPLOYMENT_TOKEN = $previousToken
    }
}
