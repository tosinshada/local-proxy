# Compatible with Windows PowerShell 5.1; no SDK or test framework needed.
param([string]$PackageDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $PackageDirectory).Path
$appPath = Join-Path $packagePath 'LocalApiProxy.App.exe'
$cliPath = Join-Path $packagePath 'LocalApiProxy.Cli.exe'
if (-not (Test-Path -LiteralPath $appPath)) { throw 'Choose the extracted portable release folder.' }
$workPath = Join-Path ([IO.Path]::GetTempPath()) ('LocalApiProxy-verification-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workPath | Out-Null
$databasePath = Join-Path $workPath 'acceptance.db'
$fixture = $null
$application = $null
$second = $null
try {
    $fixture = Start-Job -ScriptBlock {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        $listener.Start()
        Write-Output $listener.LocalEndpoint.Port
        try {
            while ($true) {
                # Keep the fixture interruptible by Stop-Job even when no client is connected.
                if (-not $listener.Pending()) { Start-Sleep -Milliseconds 50; continue }
                $connection = $listener.AcceptTcpClient()
                try {
                    $stream = $connection.GetStream()
                    $stream.ReadTimeout = 2000
                    $reader = [IO.StreamReader]::new($stream)
                    $request = $reader.ReadLine()
                    while ($reader.ReadLine()) { }
                    if ($request -like 'GET /v1/verify *') { $status = '200 OK'; $body = '{"fixture":"portable"}' }
                    else { $status = '501 Not Implemented'; $body = '{}' }
                    $bytes = [Text.Encoding]::UTF8.GetBytes($body)
                    $headers = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Type: application/json`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n")
                    $stream.Write($headers, 0, $headers.Length); $stream.Write($bytes, 0, $bytes.Length); $stream.Flush()
                }
                finally { $connection.Dispose() }
            }
        }
        finally { $listener.Stop() }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $upstreamPort = $null
    while ([DateTime]::UtcNow -lt $deadline -and -not $upstreamPort) {
        if ($fixture.State -eq 'Failed') { throw 'Local fixture failed to start.' }
        $upstreamPort = Receive-Job -Job $fixture
        if (-not $upstreamPort) { Start-Sleep -Milliseconds 100 }
    }
    if (-not $upstreamPort) { throw 'Fixture startup timed out.' }
    $reservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $reservation.Start(); $localPort = $reservation.LocalEndpoint.Port; $reservation.Stop()
    & $cliPath profiles add 'Portable validation' "http://127.0.0.1:$upstreamPort/v1" --http --autostart --port $localPort --database $databasePath
    if ($LASTEXITCODE -ne 0) { throw 'Packaged CLI could not initialize its temporary settings.' }
    $arguments = @('--database', ('"' + $databasePath + '"'))
    $application = Start-Process -FilePath $appPath -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    $forwarded = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($application.HasExited) { throw 'The packaged desktop exited during startup.' }
        try {
            $response = Invoke-RestMethod -Uri "http://localhost:$localPort/verify" -TimeoutSec 1
            if ($response.fixture -eq 'portable') { $forwarded = $true; break }
        }
        catch { Start-Sleep -Milliseconds 100 }
    }
    if (-not $forwarded) { throw 'The desktop did not forward the verification request.' }
    $application.Refresh()
    $coreclr = @($application.Modules | Where-Object { $_.ModuleName -ieq 'coreclr.dll' })
    $sqlite = @($application.Modules | Where-Object { $_.ModuleName -ieq 'e_sqlite3.dll' })
    if ($coreclr.Count -ne 1 -or -not $coreclr[0].FileName.StartsWith($packagePath + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Runtime was not loaded from the portable folder.' }
    if ($sqlite.Count -ne 1 -or -not $sqlite[0].FileName.StartsWith($packagePath + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'SQLite was not loaded from the portable folder.' }
    $second = Start-Process -FilePath $appPath -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not $second.WaitForExit(10000) -or $second.ExitCode -ne 0) { throw 'Single-instance activation failed.' }
    if (-not $application.CloseMainWindow() -or -not $application.WaitForExit(15000)) { throw 'Normal window shutdown failed.' }
    if ($application.ExitCode -ne 0) { throw 'The desktop exited with an error.' }
    $reclaimed = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $localPort)
    $reclaimed.Start(); $reclaimed.Stop()
    $reportPath = Join-Path $workPath 'verification.json'
    @{ verifiedUtc = [DateTime]::UtcNow.ToString('O'); package = $packagePath; forwarding = $true; bundledRuntime = $coreclr[0].FileName;
       bundledSqlite = $sqlite[0].FileName; singleInstance = $true; normalShutdown = $true; windowsTrustChanged = $false } |
        ConvertTo-Json | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Output "Portable verification passed. Report: $reportPath"
}
finally {
    if ($null -ne $second -and -not $second.HasExited) { Stop-Process -Id $second.Id -Force }
    if ($null -ne $application -and -not $application.HasExited) { Stop-Process -Id $application.Id -Force }
    if ($null -ne $fixture) { Stop-Job -Job $fixture; Remove-Job -Job $fixture }
}
