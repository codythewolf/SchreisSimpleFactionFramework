#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$backendBefore = $env:SSFF_ECONOMY_BACKEND
$scratchBefore = $env:ATLAS_KEEP_SCRATCH
$handoffBefore = $env:SSFF_BACKUP_REHEARSAL_HANDOFF
$reportBefore = $env:SSFF_PACKAGED_JOURNAL_REPORT
$timeoutBefore = $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT
$output = Join-Path $PSScriptRoot ('bin/backup-restore-' + [Guid]::NewGuid().ToString('N'))
$install = [IO.Path]::GetFullPath($env:VINTAGE_STORY)
$server = Join-Path $install 'VintagestoryServer.dll'
if (![IO.File]::Exists($server)) { throw 'Set VINTAGE_STORY to the installed game directory.' }
$dotnet = (Get-Command dotnet -CommandType Application).Path
$project = Join-Path $PSScriptRoot 'EconomyJournal.Prototype.Tests.csproj'
$results = Join-Path $output 'TestResults'

function Copy-Data([string] $From, [string] $To, [string[]] $Exclude = @()) {
    [void][IO.Directory]::CreateDirectory($To)
    foreach ($entry in Get-ChildItem -LiteralPath $From -Force) {
        if ($entry.Name -notin $Exclude) { Copy-Item -LiteralPath $entry.FullName -Destination $To -Recurse }
    }
}

function Set-LocalServerConfig([string] $Data, [string] $RelativeSave) {
    $configPath = Join-Path $Data 'serverconfig.json'
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json -AsHashtable -Depth 100
    $config.WorldConfig.SaveFileLocation = Join-Path $Data $RelativeSave
    $config.ModPaths = @('Mods', (Join-Path $Data 'Mods'))
    $config.Ip = '127.0.0.1'
    $config.AdvertiseServer = $false
    $config.Upnp = $false
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $config.Port = $listener.LocalEndpoint.Port
    } finally { $listener.Stop() }
    $config | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $configPath
}

function Invoke-CleanServerStop([string] $Data, [string] $ExpectedSave) {
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.WorkingDirectory = $install
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in @($server, '--dataPath', $Data)) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $pidOfTestServer = $process.Id
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $logPath = Join-Path $Data 'Logs/server-main.log'
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        $running = $false
        while (!$process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
            if ([IO.File]::Exists($logPath)) {
                $log = Get-Content -LiteralPath $logPath -Raw
                if ($log -match '\[FactionFramework\] (Journal startup refused|Economy startup refused):') {
                    throw "Faction Framework refused startup. See $logPath."
                }
                $running = $log.Contains("Savegame $ExpectedSave loaded") -and $log.Contains('[FactionFramework] Started the economy journal') -and $log.Contains('Starting server threads')
                if ($running) { break }
            }
            Start-Sleep -Milliseconds 200
        }
        if (!$running) { throw "The standalone server did not open the expected journal world. See $logPath." }
        $process.StandardInput.WriteLine('/stop')
        $process.StandardInput.Flush()
        if (!$process.WaitForExit(45000) -or $process.ExitCode -ne 0) {
            throw "The standalone server did not stop cleanly. See $logPath."
        }
        $log = Get-Content -LiteralPath $logPath -Raw
        if (!$log.Contains('Stopped the server!')) { throw "The clean stop is missing from $logPath." }
        return $pidOfTestServer
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        [IO.File]::WriteAllText((Join-Path $Data 'rehearsal-console.log'), $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult())
        $process.Dispose()
    }
}

try {
    $env:SSFF_ECONOMY_BACKEND = $null
    $env:ATLAS_KEEP_SCRATCH = '1'
    $env:SSFF_BACKUP_REHEARSAL_HANDOFF = Join-Path $output 'backup-rehearsal.json'
    $env:SSFF_PACKAGED_JOURNAL_REPORT = $null
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
    dotnet build $project -c Release --no-restore -p:PackagedJournalCheck=true -p:OutDir="$output/"
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the backup rehearsal.' }
    $tests = Join-Path $output 'EconomyJournal.Prototype.Tests.dll'
    dotnet test $tests --filter 'FullyQualifiedName~S01_PackagedJournalRunsOneWriterWith24ConcurrentPlayers' --logger 'console;verbosity=minimal' --logger 'trx;LogFileName=backup-seed.trx' --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed the journal world.' }
    $handoff = Get-Content -LiteralPath $env:SSFF_BACKUP_REHEARSAL_HANDOFF -Raw | ConvertFrom-Json
    $relativeSave = [IO.Path]::GetRelativePath($handoff.DataDirectory, $handoff.SaveFile)
    if ($relativeSave -ne (Join-Path 'Saves' 'atlas.vcdbs') -or ![IO.File]::Exists($handoff.SaveFile)) {
        throw 'Atlas did not retain the expected scratch world.'
    }

    # Boot a detached copy with the standalone server for the same shutdown used by operators.
    $source = Join-Path $output 'standalone-source'
    Copy-Data $handoff.DataDirectory $source @('Backups', 'BackupSaves', 'Cache', 'BridgeMod', 'TestMods', 'Logs')
    $mods = Join-Path $source 'Mods'
    [void][IO.Directory]::CreateDirectory($mods)
    Copy-Item -LiteralPath (Join-Path $output 'packaged-mod/SchreisSimpleFactionFramework') -Destination $mods -Recurse
    Set-LocalServerConfig $source $relativeSave
    $sourcePid = Invoke-CleanServerStop $source (Join-Path $source $relativeSave)
    $backupTool = Join-Path $PSScriptRoot '../../Tools/Backup-StoppedServer.ps1'
    $snapshot = & $backupTool -DataDirectory $source -BackupDirectory (Join-Path $output 'snapshots') -StoppedServerPid $sourcePid

    # Retain the snapshot as produced. Operators restore a working copy and rebase its paths.
    $restore = Join-Path $output 'PackagedBackupRestoreSeed/data'
    Copy-Data $snapshot $restore @('Logs')
    Set-LocalServerConfig $restore $relativeSave
    $restoredPid = Invoke-CleanServerStop $restore (Join-Path $restore $relativeSave)
    Write-Host "Snapshot $snapshot"
    Write-Host "Restored world reopened and stopped cleanly at $restore (PID $restoredPid)."
    Copy-Item -LiteralPath $env:SSFF_BACKUP_REHEARSAL_HANDOFF -Destination $restore
    $env:SSFF_BACKUP_REHEARSAL_HANDOFF = $null
    dotnet test $tests --filter 'FullyQualifiedName~PackagedBackupRestoreScenarios' --logger 'console;verbosity=minimal' --logger 'trx;LogFileName=backup-restore.trx' --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw 'The restored-world verification failed.' }
} finally {
    $env:SSFF_ECONOMY_BACKEND = $backendBefore
    $env:ATLAS_KEEP_SCRATCH = $scratchBefore
    $env:SSFF_BACKUP_REHEARSAL_HANDOFF = $handoffBefore
    $env:SSFF_PACKAGED_JOURNAL_REPORT = $reportBefore
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = $timeoutBefore
}
