#Requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Inventory')]
param(
    [Parameter(ParameterSetName = 'Payer')][switch] $WalletPayment,
    [Parameter(ParameterSetName = 'Recipient')][switch] $WalletRecipientOnly,
    [Parameter(ParameterSetName = 'Both')][switch] $WalletBothSaved,
    [Parameter(ParameterSetName = 'Payer')][Parameter(ParameterSetName = 'Recipient')][Parameter(ParameterSetName = 'Both')][switch] $StopDuringRecovery
)

$ErrorActionPreference = 'Stop'
$previousBackend = $env:SSFF_ECONOMY_BACKEND
$previousHandoff = $env:SSFF_FORCED_STOP_HANDOFF
$previousRecoveryHandoff = $env:SSFF_FORCED_STOP_RECOVERY_HANDOFF
$output = Join-Path $PSScriptRoot ('bin/forced-stop-' + [Guid]::NewGuid().ToString('N'))
$env:SSFF_FORCED_STOP_HANDOFF = Join-Path $output 'forced-stop.txt'
$project = Join-Path $PSScriptRoot 'EconomyJournal.Prototype.Tests.csproj'
$seed = Join-Path $output 'PackagedForcedStopSeed'

function Invoke-ForcedStop([string] $scenario, [string] $handoff) {
    dotnet test $tests --filter "FullyQualifiedName~$scenario" --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE -eq 0 -or ![IO.File]::Exists($handoff)) {
        throw "The isolated test host did not reach the expected abrupt exit in $scenario."
    }
}

function Copy-ForcedStopSeed([string] $handoff) {
    $data, $world = Get-Content -LiteralPath $handoff
    if (![IO.File]::Exists($world) -or ([IO.File]::Exists("$world-wal") -and [IO.FileInfo]::new("$world-wal").Length -gt 0)) {
        throw 'The crash test did not leave its expected native SQLite fixture.'
    }
    Copy-Item -LiteralPath $world -Destination (Join-Path $seed 'atlas.vcdbs') -Force
    foreach ($name in @('ModConfig', 'Playerdata', 'playerdata.json', 'playergroups.json', 'FactionFrameworkJournalInventory')) {
        $source = Join-Path $data $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $seed 'data') -Recurse -Force }
    }
}

try {
    dotnet build $project -c Release --no-restore -p:PackagedJournalCheck=true -p:ForcedStopCheck=true -p:OutDir="$output/"
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the forced-stop tests.' }

    $tests = Join-Path $output 'EconomyJournal.Prototype.Tests.dll'
    $env:SSFF_ECONOMY_BACKEND = 'journal'
    $writer = switch ($PSCmdlet.ParameterSetName) {
        'Payer' { 'LeaveOnlyTheWalletPayerSavedAndExitWithoutShutdown' }
        'Recipient' { 'LeaveOnlyTheWalletRecipientSavedAndExitWithoutShutdown' }
        'Both' { 'LeaveBothWalletPlayersSavedAndExitWithoutShutdown' }
        default { 'LeaveNativePlayerReceiptsAheadOfTheWorldAndExitWithoutShutdown' }
    }
    Invoke-ForcedStop $writer $env:SSFF_FORCED_STOP_HANDOFF
    Copy-ForcedStopSeed $env:SSFF_FORCED_STOP_HANDOFF
    $env:SSFF_ECONOMY_BACKEND = $null
    $reader = 'FullyQualifiedName~ReopenTheCrashedWorldAndRestoreTheExactInventoryWithoutChangingTheLedger|FullyQualifiedName~ChangedSlotPreventsLoginAndPreservesTheInventoryAndLedger'
    if ($PSCmdlet.ParameterSetName -ne 'Inventory') {
        Copy-Item -LiteralPath (Join-Path $output 'wallet-crash-evidence.json') -Destination (Join-Path $seed 'data')
        $reader = switch ($PSCmdlet.ParameterSetName) {
            'Payer' { 'FullyQualifiedName~WalletSplitSave' }
            'Recipient' { 'FullyQualifiedName~RecipientOnlyWalletSave|FullyQualifiedName~ChangedWalletRecipientSlotPreventsRollbackAndPreservesTheCredit' }
            'Both' { 'FullyQualifiedName~RecoveredWalletCompletion' }
        }
    }
    if ($WalletBothSaved) {
        $evidence = Get-Content -LiteralPath (Join-Path $output 'wallet-crash-evidence.json') -Raw | ConvertFrom-Json
        $intent = Get-ChildItem -LiteralPath (Join-Path $seed 'data/FactionFrameworkJournalInventory') -Recurse -File -Filter "$($evidence.TransactionId).json"
        $plan = Get-Content -LiteralPath $intent.FullName -Raw | ConvertFrom-Json
        $funding = Join-Path $intent.Directory.Parent.FullName "$($plan.Intent.Funding.Id).json"
        $heldFile = Join-Path $output 'withheld-funding.json'
        Move-Item -LiteralPath $funding -Destination $heldFile
        try {
            dotnet test $tests --filter 'FullyQualifiedName~BothSavedWalletRequiresReviewWithoutPairedEvidence' --logger 'console;verbosity=minimal' --logger 'trx;LogFileName=forced-stop-review.trx' --results-directory (Join-Path $output 'TestResults')
            if ($LASTEXITCODE -ne 0) { throw 'The missing-evidence recovery check failed.' }
        } finally {
            Move-Item -LiteralPath $heldFile -Destination $funding
        }
    }
    if ($StopDuringRecovery) {
        $env:SSFF_FORCED_STOP_RECOVERY_HANDOFF = Join-Path $output 'recovery-stop.txt'
        $interrupted = if ($WalletBothSaved) { 'StopAfterRecoveringBothWalletChangesBeforeJournalWrite' }
            else { 'StopAfterSavingTheWalletRollbackBeforeTheJournalWrite' }
        Invoke-ForcedStop $interrupted $env:SSFF_FORCED_STOP_RECOVERY_HANDOFF
        Copy-ForcedStopSeed $env:SSFF_FORCED_STOP_RECOVERY_HANDOFF
        if (!$WalletBothSaved) { $reader = 'FullyQualifiedName~ResumeWalletCancellationAfterTheSecondForcedStop' }
    }
    dotnet test $tests --filter $reader --logger 'console;verbosity=minimal' --logger 'trx;LogFileName=forced-stop-restart.trx' --results-directory (Join-Path $output 'TestResults')
    if ($LASTEXITCODE -ne 0) { throw 'Forced-stop recovery verification failed.' }
} finally {
    $env:SSFF_ECONOMY_BACKEND = $previousBackend
    $env:SSFF_FORCED_STOP_HANDOFF = $previousHandoff
    $env:SSFF_FORCED_STOP_RECOVERY_HANDOFF = $previousRecoveryHandoff
}
