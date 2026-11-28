param(
    [int]$BasePort = 5220,
    [switch]$SkipE2E
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$script:Failures = @()
$script:Processes = @()

function Step {
    param([string]$Name, [scriptblock]$Body)
    Write-Host ""
    Write-Host "==> $Name" -ForegroundColor Cyan
    try {
        & $Body
        Write-Host "[PASS] $Name" -ForegroundColor Green
    }
    catch {
        Write-Host "[FAIL] $Name : $($_.Exception.Message)" -ForegroundColor Red
        $script:Failures += $Name
    }
}

function Clean-Runtime {
    Remove-Item -Recurse -Force demo-repo, data, samples\demo-repo -ErrorAction SilentlyContinue
    Remove-Item -Force autofix.db, autofix.db-shm, autofix.db-wal, autofix-remote.db, autofix-remote.db-shm, autofix-remote.db-wal -ErrorAction SilentlyContinue
    Remove-Item -Force samples\autofix.db, samples\autofix.db-shm, samples\autofix.db-wal -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force "$env:TEMP\autofix-verify-worktrees", "$env:TEMP\autofix-verify-remote-worktrees" -ErrorAction SilentlyContinue
    Remove-Item -Force "$env:TEMP\autofix-*.json*", "$env:TEMP\autofix-*.log", "$env:TEMP\autofix-publish-marker.txt" -ErrorAction SilentlyContinue
}

function Stop-Tree {
    param($Process)
    if ($Process -and -not $Process.HasExited) {
        taskkill /PID $Process.Id /T /F | Out-Null
    }
}

function Start-Server {
    param([int]$Port, [string]$Config = "")
    $env:ASPNETCORE_URLS = "http://localhost:$Port"
    $args = @('run', '--project', 'src\Autofix.Server', '--no-build', '-c', 'Release', '--')
    if ($Config) { $args += @('--config', $Config) }
    $out = Join-Path $env:TEMP "autofix-verify-server-$Port.out.log"
    $err = Join-Path $env:TEMP "autofix-verify-server-$Port.err.log"
    Remove-Item $out, $err -ErrorAction SilentlyContinue
    $process = Start-Process dotnet -ArgumentList $args -WorkingDirectory $root -RedirectStandardOutput $out -RedirectStandardError $err -PassThru -WindowStyle Hidden
    $script:Processes += $process

    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Seconds 1
        try {
            $response = Invoke-WebRequest -Uri "http://localhost:$Port/healthz" -UseBasicParsing -TimeoutSec 2
            if ($response.StatusCode -eq 200) { return $process }
        }
        catch {
        }
    }

    $tail = (Get-Content $out -Tail 20 -ErrorAction SilentlyContinue) -join "`n"
    throw "server on port $Port did not become healthy. $tail"
}

function Invoke-Cli {
    param([string[]]$Arguments)
    $cliArgs = @('run', '--project', 'src\Autofix.Cli', '--no-build', '-c', 'Release', '--') + $Arguments
    $output = & dotnet $cliArgs 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "CLI failed: $($output -join "`n")"
    }

    return $output
}

function Wait-TaskStatus {
    param([string]$Server, [Guid]$TaskId, [string[]]$Expected, [int]$TimeoutSeconds = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $task = Invoke-RestMethod "$Server/api/tasks/$TaskId"
        if ($Expected -contains [string]$task.status) { return $task }
        Start-Sleep -Seconds 1
    }

    throw "task $TaskId did not reach [$($Expected -join ',')]"
}

function Invoke-SseCheck {
    param([string]$Server)
    $outFile = Join-Path $env:TEMP 'autofix-verify-sse.txt'
    Remove-Item $outFile -ErrorAction SilentlyContinue
    $curlError = Join-Path $env:TEMP 'autofix-verify-sse.err.log'
    Remove-Item $curlError -ErrorAction SilentlyContinue
    $curl = Start-Process curl.exe -ArgumentList '-sS', '-N', '--max-time', '8', "$Server/api/events" -RedirectStandardOutput $outFile -RedirectStandardError $curlError -PassThru -WindowStyle Hidden
    $script:Processes += $curl
    Start-Sleep -Seconds 1
    return $outFile
}

Clean-Runtime

Step 'Release build' {
    $output = & dotnet build -c Release 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
}

Step 'Unit and integration tests' {
    $output = & dotnet test -c Release --no-build 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
}

if (-not $SkipE2E) {
    $localPort = $BasePort
    $localServer = $null
    try {
        Step 'Local end-to-end + publish + rollback' {
            Clean-Runtime
            $localServer = Start-Server -Port $localPort
            $server = "http://localhost:$localPort"
            Invoke-Cli @('demo', '--server', $server) | Out-Null

            $task = Wait-TaskStatus -Server $server -TaskId ((Invoke-RestMethod "$server/api/tasks")[0].id) -Expected @('Merged', 'Review', 'NeedsInput')
            if ($task.status -eq 'NeedsInput') { throw 'local demo asked for input unexpectedly' }

            $metrics = (Invoke-WebRequest "$server/metrics" -UseBasicParsing -TimeoutSec 5).Content
            if ($metrics -notmatch 'autofix_tasks' -or $metrics -notmatch 'autofix_sse_subscribers') {
                throw 'metrics endpoint did not return expected gauges'
            }

            $detail = Invoke-RestMethod "$server/api/tasks/$($task.id)"
            $diffRepo = $detail.repos | Where-Object { $_.hasDiff } | Select-Object -First 1
            if (-not $diffRepo) { throw 'task has no stored diff' }
            $diff = Invoke-RestMethod "$server/api/tasks/$($task.id)/diff/$($diffRepo.id)"
            if ([string]::IsNullOrWhiteSpace($diff.diffText)) { throw 'diff endpoint returned an empty patch' }

            $events = @(Invoke-RestMethod "$server/api/tasks/$($task.id)/events?limit=5")
            if ($events.Count -eq 0) { throw 'event log endpoint returned no events' }
            if ($events.Count -gt 5) { throw 'event log endpoint ignored limit' }
            $eventsPage = @(Invoke-RestMethod "$server/api/tasks/$($task.id)/events?limit=2&offset=0")
            if ($eventsPage.Count -gt 2) { throw 'event log endpoint ignored offset/limit' }

            $orders = @()
            for ($i = 0; $i -lt 20; $i++) {
                $orders = @(Invoke-RestMethod "$server/api/publish-orders")
                if ($orders.Count -gt 0) { break }
                Start-Sleep -Seconds 1
            }
            if ($orders.Count -eq 0) { throw 'no publish order was created' }

            $orderFile = Join-Path $env:TEMP 'autofix-verify-order.json'
            $orders[0] | ConvertTo-Json -Depth 12 | Set-Content $orderFile -Encoding UTF8
            $execute = Invoke-Cli @('publish', 'execute', '--order', $orderFile, '--server', $server)
            if (($execute -join "`n") -match 'Signature verification failed') { throw 'publish signature failed' }

            $demoOrder = Join-Path $env:TEMP 'autofix-verify-demo-order.json'
            Invoke-Cli @('publish', 'prepare', [string]$task.id, '--server', $server, '--skill', 'publish-demo', '--env', 'test', '--platform', 'windows', '--output', $demoOrder) | Out-Null
            Invoke-Cli @('publish', 'execute', '--order', $demoOrder, '--offline') | Out-Null
            $marker = Get-Content "$env:TEMP\autofix-publish-marker.txt" -Raw
            if ($marker -notmatch 'published') { throw 'publish marker missing' }
            Invoke-Cli @('publish', 'rollback', '--order', $demoOrder, '--offline') | Out-Null
            $marker = Get-Content "$env:TEMP\autofix-publish-marker.txt" -Raw
            if ($marker -notmatch 'rolled back') { throw 'rollback marker missing' }
        }
    }
    finally {
        Stop-Tree $localServer
    }

    $remotePort = $BasePort + 1
    $remoteServer = $null
    $runner = $null
    try {
        Step 'Remote runner claim/complete' {
            Clean-Runtime
            $config = Join-Path $root 'samples\autofix.remote-demo.yaml'
            $remoteServer = Start-Server -Port $remotePort -Config $config
            $runnerArgs = @('run', '--project', 'src\Autofix.Runner', '--no-build', '-c', 'Release', '--',
                '--server', "http://localhost:$remotePort", '--name', 'verify-runner',
                '--workspace', "$env:TEMP\autofix-verify-remote-worktrees", '--auto-accept', '--interval', '2')
            $runner = Start-Process dotnet -ArgumentList $runnerArgs -WorkingDirectory $root -PassThru -WindowStyle Hidden
            $script:Processes += $runner
            Start-Sleep -Seconds 4

            $server = "http://localhost:$remotePort"
            Invoke-Cli @('demo', '--server', $server) | Out-Null
            $task = Wait-TaskStatus -Server $server -TaskId ((Invoke-RestMethod "$server/api/tasks")[0].id) -Expected @('Review', 'Failed')
            if ($task.status -ne 'Review') { throw "remote task ended as $($task.status)" }
            $detail = Invoke-RestMethod "$server/api/tasks/$($task.id)"
            if ($detail.runs[0].summary -ne 'Runner job completed.') { throw 'remote runner summary mismatch' }
        }
    }
    finally {
        Stop-Tree $runner
        Stop-Tree $remoteServer
    }

    $rbacPort = $BasePort + 2
    $rbacServer = $null
    $oldTokens = @{}
    try {
        Step 'RBAC token and role gates' {
            Clean-Runtime
            $keys = @('AUTOFIX_SECRET_USER_ZHANGSAN', 'AUTOFIX_SECRET_USER_WANGWU', 'AUTOFIX_SECRET_USER_VIEWER')
            foreach ($key in $keys) { $oldTokens[$key] = [Environment]::GetEnvironmentVariable($key) }
            $env:AUTOFIX_SECRET_USER_ZHANGSAN = 'verify-maint'
            $env:AUTOFIX_SECRET_USER_WANGWU = 'verify-dev'
            $env:AUTOFIX_SECRET_USER_VIEWER = 'verify-view'

            $rbacServer = Start-Server -Port $rbacPort -Config (Join-Path $root 'samples\autofix.multirepo.yaml')
            $server = "http://localhost:$rbacPort"

            $noToken = 0
            try { Invoke-WebRequest "$server/api/tasks" -UseBasicParsing -TimeoutSec 3 | Out-Null } catch { $noToken = $_.Exception.Response.StatusCode.value__ }
            if ($noToken -ne 401) { throw "expected 401 without token, got $noToken" }

            $viewer = (Invoke-WebRequest "$server/api/tasks" -Headers @{ 'X-Autofix-Token' = 'verify-view' } -UseBasicParsing).StatusCode
            if ($viewer -ne 200) { throw "viewer expected 200, got $viewer" }

            $mergeViewer = 0
            try {
                Invoke-WebRequest "$server/api/tasks/00000000-0000-0000-0000-000000000001/merge" -Method Post -Headers @{ 'X-Autofix-Token' = 'verify-view' } -ContentType 'application/json' -Body '{}' -UseBasicParsing | Out-Null
            }
            catch {
                $mergeViewer = $_.Exception.Response.StatusCode.value__
            }
            if ($mergeViewer -ne 403) { throw "viewer merge expected 403, got $mergeViewer" }
        }
    }
    finally {
        Stop-Tree $rbacServer
        foreach ($key in $oldTokens.Keys) {
            [Environment]::SetEnvironmentVariable($key, $oldTokens[$key])
        }
    }

    $ssePort = $BasePort + 3
    $sseServer = $null
    try {
        Step 'SSE event stream' {
            Clean-Runtime
            $sseServer = Start-Server -Port $ssePort
            $sseFile = Invoke-SseCheck -Server "http://localhost:$ssePort"
            Invoke-Cli @('demo', '--server', "http://localhost:$ssePort") | Out-Null
            Start-Sleep -Seconds 3
            if (-not (Test-Path $sseFile)) { throw 'SSE output file missing' }
            $content = Get-Content $sseFile -Raw
            if ($content -notmatch 'event: entity.changed') { throw 'SSE did not emit entity.changed' }
        }
    }
    finally {
        Stop-Tree $sseServer
    }
}

foreach ($process in $script:Processes) { Stop-Tree $process }
Clean-Runtime

Step 'Working tree is clean' {
    $status = git status --porcelain
    if ($status) { throw "uncommitted changes: $($status -join '; ')" }
}

Write-Host ""
if ($script:Failures.Count -gt 0) {
    Write-Host "FAILED: $($script:Failures -join ', ')" -ForegroundColor Red
    exit 1
}

Write-Host "ALL VERIFICATIONS PASSED" -ForegroundColor Green
