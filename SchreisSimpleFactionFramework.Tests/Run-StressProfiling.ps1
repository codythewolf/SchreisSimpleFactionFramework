[CmdletBinding()]
param(
    [ValidateSet('Matrix','History','Billing','MixedCurrencies','Registry','PaymentStages','Stability','All')][string]$Suite = 'All',
    [string]$OutputPath = (Join-Path $PSScriptRoot ('TestResults\Profiling\' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'SchreisSimpleFactionFramework.Tests.csproj'
$outputDirectory = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$priorOutput = $env:SSFF_PROFILE_OUTPUT
$priorShutdown = $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT
$env:SSFF_PROFILE_OUTPUT = $outputDirectory
$env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
$filter = switch ($Suite) {
    'Matrix' { 'FullyQualifiedName~StressProfilingScenarios.Matrix' }
    'History' { 'FullyQualifiedName~StressProfilingScenarios.Focus01' }
    'Billing' { 'FullyQualifiedName~StressProfilingScenarios.Focus02|FullyQualifiedName~StressProfilingScenarios.Focus03|FullyQualifiedName~StressProfilingScenarios.Focus04' }
    'MixedCurrencies' { 'FullyQualifiedName~StressProfilingScenarios.Focus05' }
    'Registry' { 'FullyQualifiedName~StressProfilingScenarios.Registry' }
    'PaymentStages' { 'FullyQualifiedName~StressProfilingScenarios.Stage01|FullyQualifiedName~StressProfilingScenarios.Stage02' }
    'Stability' { 'FullyQualifiedName~StressProfilingScenarios.Sustained' }
    'All' { 'Category=Profiling' }
}
try {
    dotnet build $project --no-restore -c Release -p:RunStressProfiling=true
    if ($LASTEXITCODE -ne 0) { throw 'Profiling build failed. Run dotnet restore first if packages are missing.' }
    dotnet test $project --no-build --no-restore -c Release --filter $filter --results-directory $outputDirectory --logger 'trx;LogFileName=profiling.trx' --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE -ne 0) { throw "Profiling tests failed; see $outputDirectory." }
    Write-Host "Profiling reports: $outputDirectory"
}
finally {
    $env:SSFF_PROFILE_OUTPUT = $priorOutput
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = $priorShutdown
    # Restore the ordinary test assembly so Test Explorer / a plain dotnet test cannot run stress cases accidentally.
    dotnet build $project --no-restore -c Release -p:RunStressProfiling=false
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Restore the normal test assembly with dotnet build -c Release -p:RunStressProfiling=false.' }
}
