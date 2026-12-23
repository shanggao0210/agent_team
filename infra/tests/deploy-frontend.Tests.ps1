Describe 'Frontend-only deployment' {
    BeforeEach {
        $scriptPath = Join-Path $PSScriptRoot '..\scripts\deploy-frontend.ps1'
        $sub = [guid]::NewGuid()
        $tenant = [guid]::NewGuid()
        $user = [guid]::NewGuid()
        $fixture = @{
            state = 'Succeeded'; environment = 'dev'; group = 'rg-agentteam-dev-fullstack'
            owner = $user; apiId = [guid]::NewGuid(); spaId = [guid]::NewGuid()
            site = 'test-site'; origin = 'https://test.azurestaticapps.net'
            api = 'https://ca-agentteam-api.test.azurecontainerapps.io/api'
        }
        $events = [Collections.Generic.List[string]]::new()
        $answer = $sub.ToString()
        $apiStatus = 401
        $liveIndex = '<html>new</html>'
        $originalHosted = $env:VITE_HOSTED
        $originalToken = $env:SWA_CLI_DEPLOYMENT_TOKEN
        Mock Test-Path { $true } -ParameterFilter { $Path -like '*\node_modules\.bin\vite.cmd' }
        function az {
            switch -Wildcard ($args -join ' ') {
                'account show *' { return @{ id = $sub; cloud = 'AzureCloud'; type = 'user'; tenant = $tenant } | ConvertTo-Json }
                'deployment sub show *--name agentteam-dev-fullstack *' { return $fixture | ConvertTo-Json }
                'ad signed-in-user show *' { return $user.ToString() }
                'staticwebapp show *' { return 'test.azurestaticapps.net' }
                'ad app show *' { return '["https://test.azurestaticapps.net/"]' }
                'staticwebapp secrets list *--resource-group rg-agentteam-dev-fullstack --name test-site *' {
                    $events.Add('token')
                    return 'test-only'
                }
                default { throw 'Unexpected Azure operation.' }
            }
        }
        function npm.cmd {
            if ($env:VITE_APP_MODE -ne 'remote' -or $env:VITE_HOSTED -ne 'true' -or
                $env:VITE_REMOTE_API_BASE_URL -ne $fixture.api -or $env:VITE_ENTRA_TENANT_ID -ne $tenant -or
                $env:VITE_ENTRA_API_CLIENT_ID -ne $fixture.apiId -or $env:VITE_ENTRA_SPA_CLIENT_ID -ne $fixture.spaId) {
                throw 'Incorrect hosted build configuration.'
            }
            $events.Add('build')
            $directory = New-Item -ItemType Directory -Path $args[-1]
            Set-Content (Join-Path $directory 'index.html') '<html>new</html>'
        }
        function Read-Host { $events.Add('confirm'); return $answer }
        function swa.cmd {
            if ($env:SWA_CLI_DEPLOYMENT_TOKEN -ne 'test-only' -or ($args -join ' ') -notlike 'deploy * --env production') {
                throw 'Unexpected publication target.'
            }
            $events.Add('publish')
        }
        function Start-Sleep { param($Seconds) }
        function Invoke-WebRequest {
            param($Uri)
            if ($Uri -eq "$($fixture.api)/providers") { return @{ StatusCode = $apiStatus } }
            if ($Uri -ne "$($fixture.origin)/") { throw 'Unexpected HTTP request.' }
            $events.Add('verify')
            return @{ StatusCode = 200; Content = $liveIndex }
        }
    }

    It 'builds a preview without prompting, retrieving credentials or publishing' {
        & $scriptPath -SubscriptionId $sub -WhatIf
        ($events -join ',') | Should Be 'build'
        ($env:VITE_HOSTED -eq $originalHosted) | Should Be $true
    }

    It 'rejects an incomplete FullStack pass even when ARM succeeded' {
        $fixture.api = ''
        { & $scriptPath -SubscriptionId $sub } | Should Throw 'No complete FullStack release'
        $events.Count | Should Be 0
    }

    It 'stops when the signed-in user is not the workspace owner' {
        $fixture.owner = [guid]::NewGuid()
        { & $scriptPath -SubscriptionId $sub } | Should Throw 'not the owner'
        $events.Count | Should Be 0
    }

    It 'rejects an API that accepts anonymous requests' {
        $apiStatus = 200
        { & $scriptPath -SubscriptionId $sub } | Should Throw 'Expected 401'
        $events.Count | Should Be 0
    }

    It 'does not fetch a deployment token on cancellation' {
        $answer = 'cancel'
        { & $scriptPath -SubscriptionId $sub } | Should Throw 'deployment cancelled'
        ($events -join ',') | Should Be 'build,confirm'
    }

    It 'publishes only to the existing site after confirmation and verifies the build' {
        & $scriptPath -SubscriptionId $sub
        ($events -join ',') | Should Be 'build,confirm,token,publish,verify'
        ($env:SWA_CLI_DEPLOYMENT_TOKEN -eq $originalToken) | Should Be $true
    }

    It 'does not report success or repeat the upload when the site still serves the old build' {
        $liveIndex = '<html>old</html>'
        { & $scriptPath -SubscriptionId $sub } | Should Throw 'did not serve the built index.html'
        ($events | Where-Object { $_ -eq 'publish' }).Count | Should Be 1
    }
}
