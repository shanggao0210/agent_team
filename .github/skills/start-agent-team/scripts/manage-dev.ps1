<#
.SYNOPSIS
    Start, stop, restart, or inspect Agent Team frontend and/or backend in any resource & runner mode.

.EXAMPLE
    .\manage-dev.ps1 -Action start -Target all -ResourceMode Local -RunnerMode Simulated
    .\manage-dev.ps1 -Action start -Target all -ResourceMode Local -RunnerMode AgencyCopilot
    .\manage-dev.ps1 -Action start -Target backend -ResourceMode Azure -RunnerMode AgencyCopilot
    .\manage-dev.ps1 -Action start -Target backend -ResourceMode Local -Storage Azure
    .\manage-dev.ps1 -Action start -Target frontend
    .\manage-dev.ps1 -Action status
    .\manage-dev.ps1 -Action stop -Target all
#>
[CmdletBinding()]
param(
    [ValidateSet('start', 'stop', 'status', 'restart')]
    [string]$Action = 'start',

    [ValidateSet('all', 'frontend', 'backend')]
    [string]$Target = 'all',

    [ValidateSet('Local', 'Azure')]
    [string]$ResourceMode = 'Local',

    [ValidateSet('', 'Local', 'Azure')]
    [string]$Database = '',

    [ValidateSet('', 'Local', 'Azure')]
    [string]$Storage = '',

    [ValidateSet('', 'Local', 'Azure')]
    [string]$Secrets = '',

    [ValidateSet('', 'Local', 'Azure')]
    [string]$EventBus = '',

    [ValidateSet('Simulated', 'AgencyCopilot')]
    [string]$RunnerMode = 'Simulated',

    [int]$BackendPort = 5080,
    [int]$FrontendPort = 5173,
    [string]$DataDir = '',
    [switch]$NoBuild,
    [switch]$BypassViteLock
)

$ErrorActionPreference = 'Stop'

# Resolve repo root relative to .github/skills/start-agent-team/scripts/manage-dev.ps1
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')
$BackendDir = Join-Path $RepoRoot 'backend'
$BackendProject = Join-Path $BackendDir 'src\AgentTeam.Api\AgentTeam.Api.csproj'
$FrontendDir = Join-Path $RepoRoot 'web'

$RuntimeDir = Join-Path $env:TEMP 'agent-team-dev'
New-Item -ItemType Directory -Force -Path $RuntimeDir | Out-Null
$StateFile = Join-Path $RuntimeDir 'state.json'

function Read-DevState {
    if (Test-Path $StateFile) {
        try {
            $raw = Get-Content -Path $StateFile -Raw
            if ($raw) { return ($raw | ConvertFrom-Json -AsHashtable) }
        } catch {
            return @{}
        }
    }
    return @{}
}

function Write-DevState([hashtable]$State) {
    $State | ConvertTo-Json -Depth 5 | Set-Content -Path $StateFile -Encoding UTF8
}

function Stop-ProcessTreeByPid([int]$RootPid) {
    if ($RootPid -le 0) { return }
    try {
        $children = Get-CimInstance Win32_Process -Filter "ParentProcessId = $RootPid" -ErrorAction SilentlyContinue
        foreach ($child in $children) {
            Stop-ProcessTreeByPid -RootPid ([int]$child.ProcessId)
        }
    } catch {
        # Best-effort child discovery
    }
    try {
        $proc = Get-Process -Id $RootPid -ErrorAction SilentlyContinue
        if ($proc) {
            Stop-Process -Id $RootPid -Force -ErrorAction SilentlyContinue
        }
    } catch {
        # Already exited
    }
}

function Stop-Target([string]$Which) {
    $state = Read-DevState
    $keys = if ($Which -eq 'all') { @('backend', 'frontend') } else { @($Which) }
    foreach ($key in $keys) {
        if ($state.ContainsKey($key) -and $state[$key] -and $state[$key]['pid']) {
            $targetPid = [int]$state[$key]['pid']
            Write-Host "Stopping $key (PID $targetPid)..." -ForegroundColor Yellow
            Stop-ProcessTreeByPid -RootPid $targetPid
            $state.Remove($key)
        } else {
            Write-Host "$key is not tracked as running." -ForegroundColor DarkGray
        }
    }
    Write-DevState $state
}

function Wait-HttpReady([string]$Url, [System.Diagnostics.Process]$Process = $null, [int]$TimeoutSeconds = 30) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($Process -and $Process.HasExited) {
            return $false
        }
        try {
            $resp = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3 -ErrorAction Stop
            if ($resp.StatusCode -ge 200 -and $resp.StatusCode -lt 500) {
                return $true
            }
        } catch {
            Start-Sleep -Milliseconds 400
        }
    }
    return $false
}

function Start-Backend {
    $state = Read-DevState
    if ($state.ContainsKey('backend') -and $state['backend']['pid']) {
        $existing = Get-Process -Id ([int]$state['backend']['pid']) -ErrorAction SilentlyContinue
        if ($existing) {
            Write-Host "Stopping existing backend instance (PID $($existing.Id)) before restart..." -ForegroundColor Yellow
            Stop-ProcessTreeByPid -RootPid $existing.Id
        }
    }

    $effDb = if ($Database) { $Database } else { $ResourceMode }
    $effStorage = if ($Storage) { $Storage } else { $ResourceMode }
    $effSecrets = if ($Secrets) { $Secrets } else { $ResourceMode }
    $effBus = if ($EventBus) { $EventBus } else { $ResourceMode }

    # Warn early if Azure providers are enabled without required env/config
    if ($effDb -eq 'Azure' -and -not $env:AzureResources__Postgres__ConnectionString) {
        Write-Warning "Database=Azure selected and AzureResources__Postgres__ConnectionString is not set in env (ensure appsettings.Azure.json or env vars provide it)."
    }
    if ($effStorage -eq 'Azure' -and -not ($env:AzureResources__BlobStorage__ServiceUri -or $env:AzureResources__BlobStorage__ConnectionString)) {
        Write-Warning "Storage=Azure selected and no Blob ServiceUri/ConnectionString env var is set."
    }
    if ($effSecrets -eq 'Azure' -and -not $env:AzureResources__KeyVault__VaultUri) {
        Write-Warning "Secrets=Azure selected and AzureResources__KeyVault__VaultUri is not set in env."
    }
    if ($effBus -eq 'Azure' -and -not ($env:AzureResources__ServiceBus__FullyQualifiedNamespace -or $env:AzureResources__ServiceBus__ConnectionString)) {
        Write-Warning "EventBus=Azure selected and no ServiceBus namespace/ConnectionString env var is set."
    }

    $outLog = Join-Path $RuntimeDir 'backend.out.log'
    $errLog = Join-Path $RuntimeDir 'backend.err.log'
    Remove-Item -Force -ErrorAction SilentlyContinue $outLog, $errLog

    $envMap = @{
        'ASPNETCORE_URLS'       = "http://localhost:$BackendPort"
        'Resources__Mode'       = $ResourceMode
        'Runner__ExecutionMode' = $RunnerMode
    }
    if ($ResourceMode -eq 'Azure') { $envMap['ASPNETCORE_ENVIRONMENT'] = 'Azure' }
    if ($Database) { $envMap['Resources__Database'] = $Database }
    if ($Storage) { $envMap['Resources__Storage'] = $Storage }
    if ($Secrets) { $envMap['Resources__Secrets'] = $Secrets }
    if ($EventBus) { $envMap['Resources__EventBus'] = $EventBus }
    if ($DataDir) { $envMap['LocalResources__DataDirectory'] = $DataDir }

    $runArgs = @('run', '--no-launch-profile', '--project', $BackendProject)
    if ($NoBuild) { $runArgs += '--no-build' }
    $runArgs += @('--', '--urls', "http://localhost:$BackendPort")

    # Apply env vars only to the spawned process via Start-Process after saving/restoring current shell env
    $savedEnv = @{}
    foreach ($k in $envMap.Keys) {
        $savedEnv[$k] = [Environment]::GetEnvironmentVariable($k, 'Process')
        [Environment]::SetEnvironmentVariable($k, $envMap[$k], 'Process')
    }

    try {
        $proc = Start-Process -FilePath 'dotnet' `
            -ArgumentList $runArgs `
            -WorkingDirectory $BackendDir `
            -RedirectStandardOutput $outLog `
            -RedirectStandardError $errLog `
            -WindowStyle Hidden `
            -PassThru
    } finally {
        foreach ($k in $savedEnv.Keys) {
            [Environment]::SetEnvironmentVariable($k, $savedEnv[$k], 'Process')
        }
    }

    $state['backend'] = @{
        pid          = $proc.Id
        port         = $BackendPort
        url          = "http://localhost:$BackendPort"
        resourceMode = $ResourceMode
        runnerMode   = $RunnerMode
        outLog       = $outLog
        errLog       = $errLog
        startedAt    = (Get-Date).ToString('O')
    }
    Write-DevState $state

    Write-Host "Starting backend (PID $($proc.Id)) on http://localhost:$BackendPort ..." -ForegroundColor Cyan
    $ready = Wait-HttpReady -Url "http://localhost:$BackendPort/api/health" -Process $proc -TimeoutSeconds 45
    if (-not $ready) {
        Write-Host "Backend did not become healthy within timeout. Recent logs:" -ForegroundColor Red
        if (Test-Path $errLog) { Get-Content $errLog -Tail 30 }
        if (Test-Path $outLog) { Get-Content $outLog -Tail 30 }
        exit 1
    }

    $providers = Invoke-RestMethod -Uri "http://localhost:$BackendPort/api/providers" -Method Get
    Write-Host "Backend READY at http://localhost:$BackendPort (PID $($proc.Id))" -ForegroundColor Green
    Write-Host "  Mode: $($providers.defaultMode) | Runner: $($providers.runnerExecutionMode)"
    Write-Host "  DB: $($providers.database)"
    Write-Host "  Storage: $($providers.storage)"
    Write-Host "  Secrets: $($providers.secrets)"
    Write-Host "  EventBus: $($providers.eventBus)"
    Write-Host "  Logs: $outLog"
}

function Start-Frontend {
    $state = Read-DevState
    if ($state.ContainsKey('frontend') -and $state['frontend']['pid']) {
        $existing = Get-Process -Id ([int]$state['frontend']['pid']) -ErrorAction SilentlyContinue
        if ($existing) {
            Write-Host "Stopping existing frontend instance (PID $($existing.Id)) before restart..." -ForegroundColor Yellow
            Stop-ProcessTreeByPid -RootPid $existing.Id
        }
    }

    $outLog = Join-Path $RuntimeDir 'frontend.out.log'
    $errLog = Join-Path $RuntimeDir 'frontend.err.log'
    Remove-Item -Force -ErrorAction SilentlyContinue $outLog, $errLog

    $savedTarget = [Environment]::GetEnvironmentVariable('VITE_API_TARGET', 'Process')
    [Environment]::SetEnvironmentVariable('VITE_API_TARGET', "http://localhost:$BackendPort", 'Process')

    $viteCmd = "npx vite --port $FrontendPort --strictPort"
    if ($BypassViteLock -or $FrontendPort -ne 5173) {
        $viteCmd += " --bypass-lock"
    }

    try {
        $proc = Start-Process -FilePath 'cmd.exe' `
            -ArgumentList @('/c', $viteCmd) `
            -WorkingDirectory $FrontendDir `
            -RedirectStandardOutput $outLog `
            -RedirectStandardError $errLog `
            -WindowStyle Hidden `
            -PassThru
    } finally {
        [Environment]::SetEnvironmentVariable('VITE_API_TARGET', $savedTarget, 'Process')
    }

    $state['frontend'] = @{
        pid         = $proc.Id
        port        = $FrontendPort
        url         = "http://localhost:$FrontendPort"
        apiTarget   = "http://localhost:$BackendPort"
        outLog      = $outLog
        errLog      = $errLog
        startedAt   = (Get-Date).ToString('O')
    }
    Write-DevState $state

    Write-Host "Starting frontend (PID $($proc.Id)) on http://localhost:$FrontendPort ..." -ForegroundColor Cyan
    $ready = Wait-HttpReady -Url "http://localhost:$FrontendPort/" -Process $proc -TimeoutSeconds 30
    if (-not $ready) {
        Write-Host "Frontend did not start within timeout. Recent logs:" -ForegroundColor Red
        if (Test-Path $errLog) { Get-Content $errLog -Tail 30 }
        if (Test-Path $outLog) { Get-Content $outLog -Tail 30 }
        exit 1
    }

    Write-Host "Frontend READY at http://localhost:$FrontendPort (PID $($proc.Id), API proxy -> http://localhost:$BackendPort)" -ForegroundColor Green
    Write-Host "  Logs: $outLog"
}

function Show-Status {
    $state = Read-DevState
    Write-Host "=== Agent Team Dev Status ===" -ForegroundColor Cyan

    foreach ($key in @('backend', 'frontend')) {
        if ($state.ContainsKey($key) -and $state[$key]) {
            $entry = $state[$key]
            $proc = Get-Process -Id ([int]$entry['pid']) -ErrorAction SilentlyContinue
            $alive = $null -ne $proc
            $statusLabel = if ($alive) { "RUNNING (PID $($entry['pid']))" } else { "STOPPED (stale PID $($entry['pid']))" }
            $color = if ($alive) { 'Green' } else { 'Yellow' }
            Write-Host "$($key.ToUpper()): $statusLabel — $($entry['url'])" -ForegroundColor $color
            if ($key -eq 'backend' -and $alive) {
                try {
                    $p = Invoke-RestMethod -Uri "$($entry['url'])/api/providers" -TimeoutSec 3
                    Write-Host "  Providers: Mode=$($p.defaultMode) | DB=$($p.database) | Storage=$($p.storage) | Runner=$($p.runnerExecutionMode)"
                } catch {
                    Write-Host "  Providers: endpoint unreachable" -ForegroundColor Yellow
                }
            }
        } else {
            Write-Host "$($key.ToUpper()): NOT RUNNING" -ForegroundColor DarkGray
        }
    }
}

switch ($Action) {
    'stop' {
        Stop-Target -Which $Target
    }
    'status' {
        Show-Status
    }
    'restart' {
        Stop-Target -Which $Target
        if ($Target -in @('all', 'backend')) { Start-Backend }
        if ($Target -in @('all', 'frontend')) { Start-Frontend }
    }
    'start' {
        if ($Target -in @('all', 'backend')) { Start-Backend }
        if ($Target -in @('all', 'frontend')) { Start-Frontend }
    }
}
