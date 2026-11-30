#Requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Inventory')]
param(
    [Parameter(ParameterSetName = 'Payer')][switch] $WalletPayment,
    [Parameter(ParameterSetName = 'Recipient')][switch] $WalletRecipientOnly
)

$ErrorActionPreference = 'Stop'
$previousBackend = $env:SSFF_ECONOMY_BACKEND
$previousHandoff = $env:SSFF_FORCED_STOP_HANDOFF
$output = Join-Path $PSScriptRoot ('bin/forced-stop-' + [Guid]::NewGuid().ToString('N'))
$env:SSFF_FORCED_STOP_HANDOFF = Join-Path $output 'forced-stop.txt'
$project = Join-Path $PSScriptRoot 'EconomyJournal.Prototype.Tests.csproj'
try {
    dotnet build $project -c Release --no-restore -p:PackagedJournalCheck=true -p:ForcedStopCheck=true -p:OutDir="$output/"
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the forced-stop tests.' }

    $tests = Join-Path $output 'EconomyJournal.Prototype.Tests.dll'
    $env:SSFF_ECONOMY_BACKEND = 'journal'
    $writer = switch ($PSCmdlet.ParameterSetName) {
        'Payer' { 'LeaveOnlyTheWalletPayerSavedAndExitWithoutShutdown' }
        'Recipient' { 'LeaveOnlyTheWalletRecipientSavedAndExitWithoutShutdown' }
        default { 'LeaveNativePlayerReceiptsAheadOfTheWorldAndExitWithoutShutdown' }
    }
    dotnet test $tests --filter "FullyQualifiedName~$writer" --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE -eq 0 -or ![IO.File]::Exists($env:SSFF_FORCED_STOP_HANDOFF)) {
        throw 'The isolated test host did not reach the expected abrupt exit.'
    }

    $data, $world = Get-Content -LiteralPath $env:SSFF_FORCED_STOP_HANDOFF
    if (![IO.File]::Exists($world) -or ([IO.File]::Exists("$world-wal") -and [IO.FileInfo]::new("$world-wal").Length -gt 0)) {
        throw 'The crash test did not leave its expected native SQLite fixture.'
    }
    $seed = Join-Path $output 'PackagedForcedStopSeed'
    Copy-Item -LiteralPath $world -Destination (Join-Path $seed 'atlas.vcdbs')
    foreach ($name in @('ModConfig', 'Playerdata', 'playerdata.json', 'playergroups.json', 'FactionFrameworkJournalInventory')) {
        $source = Join-Path $data $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $seed 'data') -Recurse }
    }
    $env:SSFF_ECONOMY_BACKEND = $null
    $reader = 'FullyQualifiedName~ReopenTheCrashedWorldAndRestoreTheExactInventoryWithoutChangingTheLedger|FullyQualifiedName~PackagedJournalForcedStopConflict'
    if ($WalletPayment -or $WalletRecipientOnly) {
        Copy-Item -LiteralPath (Join-Path $output 'wallet-crash-evidence.json') -Destination (Join-Path $seed 'data')
        $reader = if ($WalletRecipientOnly) { 'FullyQualifiedName~RecipientOnlyWalletSaveRequiresReviewAndPreservesInventories' }
            else { 'FullyQualifiedName~WalletSplitSave' }
    }
    dotnet test $tests --filter $reader --logger 'console;verbosity=minimal' --logger 'trx;LogFileName=forced-stop-restart.trx' --results-directory (Join-Path $output 'TestResults')
    if ($LASTEXITCODE -ne 0) { throw 'Forced-stop recovery verification failed.' }
} finally {
    $env:SSFF_ECONOMY_BACKEND = $previousBackend
    $env:SSFF_FORCED_STOP_HANDOFF = $previousHandoff
}
