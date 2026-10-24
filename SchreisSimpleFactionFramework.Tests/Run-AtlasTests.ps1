param([string]$Filter = '')

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:VINTAGE_STORY) -or !(Test-Path -LiteralPath (Join-Path $env:VINTAGE_STORY 'VintagestoryLib.dll'))) {
    throw 'Set VINTAGE_STORY to your game installation directory before running Atlas.'
}

$previousCliHome = $env:DOTNET_CLI_HOME
$previousShutdownTimeout = $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT
try {
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.local/dotnet'
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
    $project = Join-Path $PSScriptRoot 'SchreisSimpleFactionFramework.Tests.csproj'
    & dotnet restore $project --configfile (Join-Path $PSScriptRoot 'NuGet.Config')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $testArgs = @('test', $project, '--no-restore', '--logger', 'console;verbosity=minimal',
        '--logger', 'trx;LogFileName=atlas.trx', '--results-directory', (Join-Path $PSScriptRoot 'TestResults'))
    if ($Filter) { $testArgs += @('--filter', $Filter) }
    & dotnet @testArgs
    $result = $LASTEXITCODE
} finally {
    $env:DOTNET_CLI_HOME = $previousCliHome
    $env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = $previousShutdownTimeout
}
exit $result
