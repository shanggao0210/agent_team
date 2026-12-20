Describe 'FullStack database initialization' {
    BeforeEach {
        $scriptPath = Join-Path $PSScriptRoot '..\scripts\run-database-job.ps1'
        $params = @{ SubscriptionId = [guid]::NewGuid(); ResourceGroup = 'test'; JobName = 'db-init' }
        $executionName = 'db-init-current'
        $history = [Collections.Generic.Queue[string]]::new()
        function Start-Sleep { param($Seconds) }
        function az {
            switch -Wildcard ($args -join ' ') {
                'containerapp job start *' { return $executionName }
                'containerapp job execution list *' { return $history.Dequeue() }
                default { throw 'Unexpected Azure operation.' }
            }
        }
    }

    It 'waits for the new execution even when an older one already succeeded' {
        $history.Enqueue('[{"name":"db-init-previous","status":"Succeeded"}]')
        $history.Enqueue('[{"name":"db-init-current","status":"Running"}]')
        $history.Enqueue('[{"name":"db-init-current","status":"Succeeded"}]')
        & $scriptPath @params
        $history.Count | Should Be 0
    }

    It 'stops the release when the current execution fails' {
        $history.Enqueue('[{"name":"db-init-previous","status":"Succeeded"},{"name":"db-init-current","status":"Failed"}]')
        { & $scriptPath @params } | Should Throw 'db-init-current ended with status'
    }

    It 'rejects a missing execution name before reading job history' {
        $executionName = $null
        { & $scriptPath @params } | Should Throw 'did not return an execution name'
    }

    It 'times out if the new execution never appears in history' {
        $start = [datetime]::UtcNow
        $history.Enqueue('[]')
        function Get-Date {
            param([switch]$AsUTC)
            if ($history.Count) { return $start }
            return $start.AddMinutes(15)
        }
        { & $scriptPath @params } | Should Throw 'Timed out waiting for database job db-init-current'
    }
}
