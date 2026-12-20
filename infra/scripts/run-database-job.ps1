#requires -Version 7.4
param(
    [Parameter(Mandatory)][guid]$SubscriptionId,
    [Parameter(Mandatory)][string]$ResourceGroup,
    [Parameter(Mandatory)][string]$JobName
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$target = @('--subscription', $SubscriptionId.ToString(), '--resource-group', $ResourceGroup, '--name', $JobName)
$execution = az containerapp job start @target --query name -o tsv
if (!$execution) { throw "Azure did not return an execution name for $JobName." }

Write-Host "Waiting for database initialization: $execution"
$deadline = (Get-Date -AsUTC).AddMinutes(15)
while ((Get-Date -AsUTC) -lt $deadline) {
    # New executions can take a moment to appear. Never accept an earlier run's success.
    $runs = az containerapp job execution list @target --query '[].{name:name,status:properties.status}' -o json | ConvertFrom-Json
    $run = $runs | Where-Object name -ceq $execution
    if ($run) {
        if ($run.status -eq 'Succeeded') {
            Write-Host "Database initialization succeeded: $execution"
            return
        }
        if ($run.status -notin 'Processing', 'Running', 'Unknown') {
            throw "Database job $execution ended with status '$($run.status)'. Check execution logs for $JobName in $ResourceGroup."
        }
    }
    Start-Sleep -Seconds 10
}
throw "Timed out waiting for database job $execution. Check execution history for $JobName in $ResourceGroup before retrying."
