#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $DataDirectory,
    [Parameter(Mandatory)] [string] $BackupDirectory,
    [Parameter(Mandatory)] [ValidateRange(1, 2147483647)] [int] $StoppedServerPid,
    [string] $LogPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-FullPath([string] $Path) {
    [IO.Path]::TrimEndingDirectorySeparator($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path))
}

function Test-ChildPath([string] $Parent, [string] $Child) {
    $relative = [IO.Path]::GetRelativePath($Parent, $Child)
    return $relative -ne '.' -and $relative -ne '..' -and ![IO.Path]::IsPathRooted($relative) `
        -and !$relative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal)
}

function Assert-LocalPath([string] $Path) {
    # Refuse filesystem links so the snapshot is self-contained and the destination cannot alias its source.
    for ($entry = [IO.DirectoryInfo]::new($Path); $null -ne $entry; $entry = $entry.Parent) {
        if ($null -ne $entry.LinkTarget -or ($entry.Exists -and ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw "Backup paths cannot pass through a filesystem link. Use the physical path for '$($entry.FullName)'."
        }
    }
}

function Assert-ServerExited {
    if (Get-Process -Id $StoppedServerPid -ErrorAction SilentlyContinue) {
        throw "The server process with PID $StoppedServerPid still exists. Wait for the graceful stop to finish."
    }
}

function Get-CleanShutdownWorld([string] $Path) {
    $world = $null
    $shuttingDown = $saved = $stopped = $fault = $false
    foreach ($line in [IO.File]::ReadLines($Path)) {
        switch -Regex ($line) {
            '\] Launching server\.\.\.$' {
                $world = $null
                $shuttingDown = $saved = $stopped = $fault = $false
            }
            '\] Savegame (.+) loaded$' { $world = $Matches[1] }
            '\] Entering runphase Shutdown$' { $shuttingDown = $true }
            '\] Saved savegamedata\.\.\.2$' { $saved = $shuttingDown }
            '\] Stopped the server!$' { $stopped = $saved }
            '\] \[FactionFramework\] (Economy startup refused|Journal startup refused|Journal save requires review|Final journal publication requires review|Could not save parcel register)[:.]' { $fault = $true }
            '\[(Server )?Error\]' { if ($shuttingDown) { $fault = $true } }
        }
    }
    if (!$stopped -or $fault -or !$world) {
        throw "The latest server session in '$Path' has no verified clean final save."
    }
    return $world
}

function Copy-SnapshotContents([string] $Source, [string] $Destination, [string[]] $Exclude = @()) {
    foreach ($entry in [IO.DirectoryInfo]::new($Source).EnumerateFileSystemInfos()) {
        if ($entry.Name -in $Exclude) { continue }
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "The snapshot cannot include a filesystem link at '$($entry.FullName)'."
        }
        $target = Join-Path $Destination $entry.Name
        if ($entry -is [IO.DirectoryInfo]) {
            [void] [IO.Directory]::CreateDirectory($target)
            Copy-SnapshotContents $entry.FullName $target
        } else {
            [IO.File]::Copy($entry.FullName, $target)
        }
    }
}

$source = Get-FullPath $DataDirectory
$backupRoot = Get-FullPath $BackupDirectory
Assert-LocalPath $source
Assert-LocalPath $backupRoot
if (![IO.Directory]::Exists($source)) { throw "Data directory does not exist at '$source'." }
if ([IO.Path]::GetRelativePath($source, $backupRoot) -eq '.' -or (Test-ChildPath $source $backupRoot)) {
    throw 'Choose a backup directory outside the server data directory.'
}

Assert-ServerExited
$shutdownLog = if ($LogPath) { Get-FullPath $LogPath } else { Join-Path $source 'Logs/server-main.log' }
$logBefore = [IO.FileInfo]::new($shutdownLog)
$logStamp = $logBefore.LastWriteTimeUtc
$logLength = $logBefore.Length
$world = Get-FullPath (Get-CleanShutdownWorld $shutdownLog)
if (!(Test-ChildPath $source $world) -or ![IO.File]::Exists($world)) {
    throw "The logged world save '$world' must exist inside the data directory."
}

[void] [IO.Directory]::CreateDirectory($backupRoot)
$id = [DateTimeOffset]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'") + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$snapshot = Join-Path $backupRoot "vintagestory-$id"
$staging = "$snapshot.partial"
if (!(Test-ChildPath $backupRoot $staging) -or !(Test-ChildPath $backupRoot $snapshot)) {
    throw 'Invalid snapshot destination.'
}
[void] [IO.Directory]::CreateDirectory($staging)
Copy-SnapshotContents $source $staging @('Backups', 'BackupSaves', 'Cache')

Assert-ServerExited
$logAfter = [IO.FileInfo]::new($shutdownLog)
if ($logAfter.LastWriteTimeUtc -ne $logStamp -or $logAfter.Length -ne $logLength) {
    throw 'The server log changed during the backup. The snapshot was left unpublished.'
}
[IO.Directory]::Move($staging, $snapshot)
Write-Output $snapshot
