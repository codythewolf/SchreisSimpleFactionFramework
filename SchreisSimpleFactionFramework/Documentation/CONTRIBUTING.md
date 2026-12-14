# Building and checking Faction Framework

Start with the [feature index](FEATURE_STATUS.md), [server configuration](CONFIGURATION.md) and [command reference](COMMAND-REFERENCE.md). The [server API](MOD_API.md) describes contracts that other mods can call. Dated review and profiling reports describe the source at the time of each run.

## Build

The mod targets Vintage Story 1.22.7 and .NET 10. Set `VINTAGE_STORY` to the installation directory containing `VintagestoryAPI.dll`. Restart Visual Studio if it was open when you set the variable. Run these PowerShell commands from the repository root, alongside the solution files.

```powershell
$mod = 'SchreisSimpleFactionFramework'
$tests = "$mod.Tests"
$journal = "$mod/Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj"
dotnet restore "$mod.slnx"
dotnet restore $journal --configfile "$tests/NuGet.Config"
dotnet build "$mod.slnx" -c Release --no-restore
dotnet build $journal -c Release --no-restore
```

## Choose the right tests

The [main suite](../../SchreisSimpleFactionFramework.Tests/README.md) includes the shared gameplay scenarios and selects the legacy economy in its test host. The [journal suite](../Prototypes/EconomyJournal/README.md) is a separate project. A fresh server selects the journal by default. Exercise both suites when changing shared behavior.

Use a fresh PowerShell session for the following commands. Keep a restart class together so each stage can use its predecessor's world. Run the packaged checks sequentially. Separate simultaneous test processes need separate output directories and Atlas mod manifests.

```powershell
$env:SSFF_ECONOMY_BACKEND = $null
$env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
dotnet test "$tests/$tests.csproj" -c Release --no-build
$correctness = 'Category!=PrototypeProfiling&Category!=ContractProfiling&Category!=CoordinatorProfiling&Category!=ArchiveProfiling&Category!=BillingPublicationProfiling&Category!=MatchedEconomyBenchmark'
dotnet test $journal -c Release --no-build --filter $correctness
dotnet test $journal -c Release --no-restore -p:PackagedJournalCheck=true --filter 'Category=PackagedJournalStartup'
```

The last command loads the staged mod, checks 24 simultaneous players, reopens a saved world and exercises cleanup after a startup failure. The [journal test guide](../Prototypes/EconomyJournal/README.md) also covers the separate forced-stop, backup and restore, and custom-data integration runners. For an intentional failure in an isolated fixture, follow the [diagnostics instructions](CONFIGURATION.md#developer-diagnostics). Keep the diagnostic build separate from packaged checks.

## Review a change

- Keep stable IDs, existing public format markers, enum values and JSON fields compatible with supported worlds. For a format change, agree on the migration and recovery procedure before releasing it.
- For changes to a payment, check the debit, credit, final receipt and behavior after a restart. Use the forced-stop runner for interrupted inventory writes. Inspect both the balance and individual coin quantities.
- For command changes, update the [reference](COMMAND-REFERENCE.md) and [manual checklist](COMMAND-TEST-CHECKLIST.md). Test the permitted and denied paths. Use a real client to judge map overlays, chat layout, block animation and inventory windows.
- For API changes, compare public signatures with the last published assembly. Check that authorized integrations can read their saved values and unrelated integrations cannot.

## Check a release candidate

Run `./build.ps1 --target=Package` from an isolated copy of the repository if the current version is already published. The task replaces a same-version ZIP in `Releases` after a successful build. It validates JSON, publishes without developer diagnostics, rejects a diagnostic assembly, and checks the pending ZIP for the DLL, manifest, license and game assets.

Inspect the ZIP for unexpected assemblies, symbols, test data and configuration. Compare the mod ID, version, attribution and dependencies with [the manifest](../modinfo.json). Verify the candidate in a disposable data directory. Keep published ZIPs and real player worlds separate from test output.
