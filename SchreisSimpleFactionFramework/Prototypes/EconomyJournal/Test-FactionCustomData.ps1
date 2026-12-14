#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$backendBefore = $env:SSFF_ECONOMY_BACKEND
$timeoutBefore = $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT
$output = Join-Path $PSScriptRoot ('bin/custom-faction-data-' + [Guid]::NewGuid().ToString('N'))
$project = Join-Path $PSScriptRoot 'EconomyJournal.Prototype.Tests.csproj'
$fixtureProject = Join-Path $PSScriptRoot 'Fixtures/CustomFactionData/CustomFactionDataFixture.csproj'
$results = Join-Path $output 'TestResults'

try {
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
    dotnet build $project -c Release --no-restore -p:PackagedJournalCheck=true -p:FactionCustomDataCheck=true -p:OutDir="$output/"
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the packaged API tests.' }
    $framework = Join-Path $output 'SchreisSimpleFactionFramework.dll'
    $modList = Join-Path $output 'atlas-mods.generated.txt'
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../modinfo.json') | ConvertFrom-Json

    foreach ($role in @('owner', 'shared', 'outsider')) {
        $id = "ssffdata$role"
        $fixture = Join-Path $output "fixture-mods/$id"
        [void][IO.Directory]::CreateDirectory($fixture)
        dotnet build $fixtureProject -c Release -p:FrameworkDll="$framework" -p:AssemblyName=$id -p:RestoreSources="$fixture" -o $fixture
        if ($LASTEXITCODE -ne 0) { throw "Could not build the $role test mod." }
        @{
            type = 'Code'
            modid = $id
            name = $id
            version = '1.0.0'
            side = 'Server'
            dependencies = @{ schreissimplefactionframework = $manifest.version }
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'modinfo.json')
        Add-Content -LiteralPath $modList -Value $fixture
    }

    $tests = Join-Path $output 'EconomyJournal.Prototype.Tests.dll'
    foreach ($backend in @('journal', 'legacy')) {
        $env:SSFF_ECONOMY_BACKEND = if ($backend -eq 'legacy') { 'legacy' } else { $null }
        dotnet test $tests --filter 'FullyQualifiedName~PackagedFactionCustomDataScenarios|FullyQualifiedName~PackagedIntegrationApiScenarios' --logger 'console;verbosity=minimal' --logger "trx;LogFileName=custom-data-$backend.trx" --results-directory $results
        if ($LASTEXITCODE -ne 0) { throw "The $backend packaged API tests failed. See $results." }
    }
    Write-Output "Test reports: $results"
} finally {
    $env:SSFF_ECONOMY_BACKEND = $backendBefore
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = $timeoutBefore
}
