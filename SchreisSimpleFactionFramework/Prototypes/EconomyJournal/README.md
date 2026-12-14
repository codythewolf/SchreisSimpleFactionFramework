# Economy journal development and integration tests

This test project contains the original journal prototype and tests for the production journal, which is the default backend for fresh worlds. Atlas hosts isolated scratch worlds on Vintage Story 1.22.7. The isolated mode references the production assembly and installs only the components under test. The packaged mode stages the production mod and runs its ordinary startup. The project itself is excluded from the production source and resource items. [Operator guide](../../Documentation/CONFIGURATION.md#economy-backend-for-development-worlds)

The original `JournalEngine` remains the simplified prototype. `ProductionContract*` cases exercise the actual production record/serialization classes, including a separate native restart class and a synchronous checkpoint shape profile. `Coordinator*` cases additionally execute the real production reducer, writer and native save buffer used by the production journal. See the [contract review](../../Documentation/ECONOMY_JOURNAL_CONTRACTS_2026-11-22.md) and [coordinator review](../../Documentation/ECONOMY_JOURNAL_COORDINATOR_2026-11-22.md).

Run `pwsh -File Prototypes/EconomyJournal/Test-FactionCustomData.ps1` from the project root after restoring the test project to check the packaged mod integration APIs on both backends. The script builds three server mod fixtures and runs the namespace, grant and restart cases in Atlas scratch worlds.

## Original prototype scope

This section describes `JournalEngine`, the original test-only experiment.

- One currency per engine instance; immutable account/coin holdings and receipt indexes.
- Exact stored-coin transfers with a stable transaction ID, ordered committed movements, two-account validation, account versions, value/identity conservation and duplicate-request checks.
- A bounded active journal, sealed immutable segments, hash-checked checkpoint pages and one published control record.
- Incremental checkpoint enumeration from an immutable snapshot while later payments continue.
- Save buffering: logical publication stays private until the normal `GameWorldSave` callback. Native page/root bytes remain unchanged during the subsequent background save.
- Before/after-write fault injection, restoration verification, blocked uncertain outcomes, saved-image reconstruction, actual native callbacks and two graceful native restarts.

The experiment uses test-fixture grants and a simple one-currency model. The production tests cover the actual permission, currency, inventory, parcel, billing, Coffer, and recovery adapters.

`Account.Id` identifies a ledger/currency account in the prototype. Production ownership and currency catalogue identities are intentionally not redesigned here. Stored attributes are opaque exact strings. The test planner greedily transfers exact denominations; a request requiring change rejects. Production's existing change algorithm is not replaced by this experiment.

## Publication and recovery

`JournalEngine` serializes logical commits through one writer. A movement records both resulting accounts and their expected versions/hashes; replay validates and applies those recorded results. It does not invoke a payment command or touch a player inventory. The receipt index survives checkpointing, so repeating an old ID cannot charge twice.

`SaveBufferedStore` is the native adapter used by the restart and profiling scenarios. Writes update its private buffer. At the standard save callback, it writes staged pages before control records and then clears the buffer. Subsequent logical writes remain private until the next callback, leaving the native image frozen while the engine serializes mod data off-thread. One buffer/writer must own each prototype namespace. This is not a general multi-process or multi-writer store.

The raw `NativeStore` is also used to inject native write failures and illustrate why direct multi-key publication is insufficient. `SaveBufferTests.DirectMultiKeyPublicationCanExposeNewRootAfterEnumeratingAnOlderPageSet` constructs an allowed non-snapshot enumeration interleaving; it is a controlled save-image model, not a claim that a corrupted real autosave was reproduced. The native callback scenario separately verifies that later payments do not alter the image already published for saving.

Required missing/corrupt pages, wrong world/currency/schema, journal ordering errors and inconsistent replay evidence reject loading. There is no fallback that silently empties balances. A failed native save publication attempts restoration of existing control records and blocks the buffer for review. Reopening uses the saved evidence; it does not blindly repeat the request. Retained private, unsaved activity must be considered during administrator recovery after a real save failure.

No page or segment is deleted, including old checkpoints and unreferenced staging pages. This avoids making an unproven save-acknowledgement/retirement claim, but storage grows and all native entries still participate in full world saves. Historical audit indexing and safe retirement are required before production adoption.

## Prototype bounds

Defaults are 128 active entries, 256 KiB active bytes, 256 KiB checkpoint pages, 512 KiB control bytes and 128 sealed segments between checkpoints. These are experimental safeguards, not new production configuration or accepted gameplay limits. An individual account/movement is still indivisible; unusually large coin groups require a different chunk/delta representation before integration. Segment exhaustion rejects further rollover until checkpointing catches up.

## Running

Set `VINTAGE_STORY` to the game installation and use .NET 10. Cached dependencies match the existing sibling test project's pinned versions. The local runner needs its usual loopback test-host connection.

Keep restart stages together and use a separate test output directory for each simultaneous run. Atlas can point `AppContext.BaseDirectory` at the game install once it starts. The [restart fixture](JournalRestartSeed.cs) stores its files relative to the test assembly so that replay uses the same path as `AtlasDataFiles`. Run the 24-player startup rehearsal on its own when investigating a failed reconnect.

```powershell
dotnet restore Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj --configfile ../SchreisSimpleFactionFramework.Tests/NuGet.Config
dotnet build Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj -c Release --no-restore
$env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
dotnet test Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj -c Release --no-build --no-restore --filter 'Category!=PrototypeProfiling&Category!=ContractProfiling&Category!=CoordinatorProfiling&Category!=ArchiveProfiling&Category!=BillingPublicationProfiling&Category!=MatchedEconomyBenchmark'
```

Run each complete `NativeJournalRestartScenarios`, `ProductionContractRestartScenarios`, `CoordinatorRestartScenarios` or `JournalArchiveRestartScenarios` class together: each class's three ordered stages share one world and perform two actual restarts. Do not select a later stage alone. For prototype profiling, use `--filter 'Category=PrototypeProfiling'`; optionally set `SSFF_JOURNAL_PROFILE_OUTPUT` to a report directory. For contract shape profiling use `Category=ContractProfiling` and optional `SSFF_CONTRACT_OUTPUT`. The real reducer/writer profile uses `Category=CoordinatorProfiling` and optional `SSFF_COORDINATOR_OUTPUT`. Native archive creation/cleanup uses `Category=ArchiveProfiling` and optional `SSFF_ARCHIVE_OUTPUT`. Billing publication uses `Category=BillingPublicationProfiling` and optional `SSFF_BILLING_PUBLICATION_OUTPUT`. Without a filter, the project runs correctness and all profiling fixtures together.

The deliberate faction creation and removal fault tests use `-p:EnableDeveloperDiagnostics=true` in isolated mode. Run `JournalGameplayFeeScenarios` and `JournalDissolutionReceivableScenarios` with that option to include the injected-failure paths. Packaged scenarios require diagnostics to be disabled.

### Packaged journal rehearsal

The rehearsal boots a fresh world and reopens the same native save with `SSFF_ECONOMY_BACKEND` unset. It verifies automatic journal selection on both boots. Existing development data opens under its saved backend, and explicit overrides that conflict with saved evidence are rejected.

```powershell
$env:SSFF_ECONOMY_BACKEND = $null
$env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
dotnet test Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj -c Release --no-restore -p:PackagedJournalCheck=true --filter 'Category=PackagedJournalStartup'
```

Run each complete scenario class together so its restart stage reopens the intended save. The rehearsal uses 24 concurrent Atlas players, one currency, 24 Coffers, 72 ledger commands, a parcel sale, and one membership tax bill. Set `SSFF_PACKAGED_JOURNAL_REPORT` to an absolute file path to capture payment round-trip timings. This workload measures packaged startup, command wiring and restart behavior. The matched benchmark further below uses its own retained history, layout and billing load.

`PackagedJournalStartupFailureScenarios` injects a failure after the packaged mod registers its commands, save listeners and native command guards. It checks that framework roots and aliases disappear, unrelated commands remain available, the original native command handlers are restored, and saving creates no framework records on the rejected fresh world. The next stage restarts that same world after removing the fault and verifies journal startup and publication.

### Backup and restore rehearsal

Run `./Prototypes/EconomyJournal/Test-BackupRestore.ps1` from the mod project with PowerShell 7.2 or later. The runner seeds an archive and a held payout, cleanly stops a standalone server on local loopback, and invokes the production backup script with the exited server PID. It rebases and boots a copy of the snapshot in a separate data directory. Atlas then checks the copied state, unfreezes the held payout, and checks the delivery count after a restart.

The run keeps the snapshot, standalone logs, and `backup-seed.trx` and `backup-restore.trx` under its isolated `bin/backup-restore-*` output. [Operator procedure](../../Documentation/CONFIGURATION.md#verify-a-restore-in-a-separate-server-directory)

### Forced-stop inventory recovery

Run `./Prototypes/EconomyJournal/Test-ForcedStopRecovery.ps1` from the mod project after restoring test dependencies. It builds a separate packaged fixture and exits its first disposable test host on purpose. The runner expects that termination, copies the saved world and receipt files, and starts a second host to verify the carried inventory, saved ledger balance, and a repeat login. Run it separately from other test cases.

Pass `-WalletPayment` to test `/currency pay` with only the payer's newer player row saved. The writer verifies that the paired intent is already on disk before either inventory write. It verifies the recipient's old row byte for byte and stops before the SQLite world-metadata write.

The reader starts from a saved 3-gear debit, with 7 gears in the payer inventory and 2 in the recipient inventory. It checks that recovery restores the payer to 10 gears before the recipient joins, leaves the recipient at 2, and cancels the original transaction without changing either of its original receipt files. A second restart checks that a later inventory change survives and that repeating confirmation has no financial effect.

Pass `-WalletRecipientOnly` to save the recipient's credit while keeping the payer's previous row and journal root. The reader checks that the recipient returns from 5 gears to 2 while the payer is offline and that the payer still has 10. It checks cancellation under the original payment ID and verifies that a later inventory change survives a second restart and a confirmation replay. A separate test moves one credited coin to another slot before recovery and verifies that both stacks are preserved and the payment stays unresolved for administrator review.

Add `-StopDuringRecovery` to either split-save run to force a second stop. The intermediate host verifies that SQLite has the rollback receipt and the other player's unchanged row, then stops before the journal write. A third host checks that the saved journal still predates the cancellation and that recovery cancels the original payment while both players are offline. It then verifies the two inventories, confirmation replay, and publication of the cancellation.

Pass `-WalletBothSaved` to let the engine save both players normally and stop before the journal write. The writer verifies both applied receipts in SQLite. Recovery records the original payment while both players are offline. Add `-StopDuringRecovery` to force another stop after recovery has built the journal entry and before SQLite writes it. The final test verifies one completed payment, the saved inventories, and confirmation replay after a clean restart. The runner also withholds one receipt in a separate restart to verify administrator review.

### Packaged full-history benchmark

Build into a new test output directory for each run. The seed scenario creates a native save with 35,690 retained transfers, 64 known players, three currencies, 43 factions, 326 parcels, and 103 active SoIs. The benchmark then opens that save through the packaged mod and runs six windows with 24 players online. It exercises 355 bills, probes the spending restriction on an affected account, and attempts a payment and Coffer interaction in an unrelated currency during billing. The ordered restart stage verifies the balances, parcel receipt, Coffers, SoIs, payment replays, and delivery of held funds.

```powershell
dotnet build Prototypes/EconomyJournal/EconomyJournal.Prototype.Tests.csproj -c Release --no-restore -p:PackagedJournalCheck=true -o $testOut
$env:SSFF_ECONOMY_BACKEND = 'journal'
$env:VSTEST_TESTHOST_SHUTDOWN_TIMEOUT = '30000'
$env:SSFF_MATCHED_OUTPUT = $reportOut
dotnet test "$testOut/EconomyJournal.Prototype.Tests.dll" --filter 'Category=PackagedEconomySeed'
dotnet test "$testOut/EconomyJournal.Prototype.Tests.dll" --filter 'Category=PackagedEconomyBenchmark'
```

Use absolute paths for `$testOut` and `$reportOut`. The second invocation runs both ordered benchmark stages. Seed time is outside the measured workload. Headless Atlas players exercise the server-side Coffer interaction and view packets. Client rendering and external network latency require a connected game client.

For SQLite phase diagnostics, set `SSFF_PACKAGED_SAVE_TIMINGS` to an absolute JSON file path in an existing directory before the second invocation. On Vintage Story 1.22.7 with a v2 world database, the probe records the serialized payload size, native lock time, transaction start, SQL write, commit, and total time for each save during the workload stage. Match the cutoff save to the sample whose `TotalMs` agrees with `Cutoff.DatabaseWriteMs` in the workload report. The probe is available only in the test assembly.

For the storage comparison, use a clean copy of the same generated seed for each cutoff. The seed disables archiving for the full-retention control. For the archive cases, set `HistoryArchiveEnabled` to `true` in the copied `PackagedBenchmarkSeeds/serverdata/ModConfig/factionframework-economy.json` and set `SSFF_PACKAGED_STORAGE_CASE` to `archive` or `backup` before starting both benchmark stages. These cases keep the default retention and batch limits, require automatic archival to have started, and reopen a verified archived transaction after restart. The `backup` case calls the native `genbackup` command at the cutoff's first waiting save, then checks publication order and the generated SQLite backup. It reports a `native-backup.json` file alongside the timing report in `SSFF_MATCHED_OUTPUT`.

The profiling fixture uses 64 synthetic accounts, one currency and one coin group per account. It retains 1,000, 10,000 and 35,690 committed transaction receipts and measures 120 transfers after each checkpoint. It checks balances, oldest-ID replay, reload and native saves. Timings are reported, not used as pass thresholds. This is not the production stress fixture with online players, three currencies, tax assessments and 24 Coffers. Fixed history order, JIT/GC and engine scheduling affect timings; no production speedup ratio should be inferred.

See the [implementation review](../../Documentation/ECONOMY_JOURNAL_PROTOTYPE_2026-11-22.md) for verified results and the remaining design work.

## Production coordinator coverage

`CoordinatorTests` / `CoordinatorWorkflowTests` exercise actual checked balance/reservation/refund updates, ledger metadata, explicit catalogue/adjustment/distribution operations, idempotency, provider-policy rejection, replay and checkpoint publication. `CoordinatorRestartScenarios` restores real balances and resumes held delivery/refunds across two native restarts. `CoordinatorNativeFailureScenarios` checks normal save buffering, single ownership, frozen save images and retained evidence after failed or foreign publication.

The coordinator fixtures use a synthetic `IJournalPolicy`; their templates, inventory receipts and currency plans are test fixtures. Production now additionally has a restrictive ledger-only policy, exercised by the separate runtime cases below. No native inventory item or parcel ownership is changed by these coordinator cases. The coordinator profile uses two accounts and retained cold operational summaries, deliberately omitting older full audit detail. It is not the full production load fixture.

`JournalArchiveTests` and `JournalRetirementNativeScenarios` cover verified immutable JSON publication, retention/bounds/provider checks, failures and namespace-scoped cleanup. `JournalArchiveRestartScenarios` removes native audit copies, then performs duplicate/refund work across two real restarts. `JournalArchiveProfilingScenarios` measures 1,000 actual synthetic transfers through archive creation, native cleanup and saves. Both archive files and native scratch worlds are isolated from normal saves; archive files are never automatically removed. See the [archive/retirement review](../../Documentation/ECONOMY_JOURNAL_ARCHIVING_2026-11-22.md).

## Production runtime and ledger adapter coverage

`JournalRuntimeScenarios` exercises the explicit production host, real native stack planning and actual caller/direct-rank authorization in scratch worlds. It covers maintenance scheduling, safe startup refusal, request/plan validation, explicit retries and page-capacity admission. `JournalRuntimeRestartScenarios` has three ordered stages and two actual restarts; run the whole class together. These cases do not start the legacy production mod. A separate case in the sibling active-mod suite confirms that the replacement refuses to run alongside its legacy writer.

Run the focused cases with `--filter 'FullyQualifiedName~JournalRuntime'`. The [journal startup path](../../SchreisSimpleFactionsJournalStartup.cs) enables inventory, Coffer, parcel, catalogue and billing integrations together. The isolated fixtures below select only the adapters they need. The dated reviews record the earlier development stages. See the [runtime/adapter review](../../Documentation/ECONOMY_JOURNAL_RUNTIME_2026-11-22.md).

## Native inventory provider coverage

`JournalInventoryProviderScenarios` and `JournalInventoryCodecTests` cover the production native provider, exact request/slot fingerprints, persistent receipts, currency-value checks, known-image recovery, journal/provider disagreement and file-publication faults. The fixture's intent/settlement authorization is explicitly synthetic; provider proof validation and the underlying coordinator are production code. The ledger-only test policy refuses inventory actions. Separate integration cases enable inventory operations.

`JournalInventoryRestartScenarios` runs three ordered stages across two real restarts. It deliberately saves an older known player inventory image alongside a settled world transaction, verifies reconciliation, then verifies that the saved receipt preserves later legitimate inventory use. The fixture carries provider files into Atlas's replacement scratch directory; a normal server keeps that directory. Run the whole class, not a later stage alone.

Use `--filter 'FullyQualifiedName~JournalInventory'` for the focused cases. See [the inventory-provider review](../../Documentation/ECONOMY_JOURNAL_INVENTORY_2026-11-22.md). The next group exercises payment orchestration and login recovery.

## Real inventory payment and withdrawal coverage

`JournalInventoryPaymentScenarios` uses the real caller policy, host, native inventory provider and currency planner for carried payments, exact withdrawals, held delivery/refunds and faults. `JournalInventoryIntentTests` checks retained intent/checkpoint integrity. `JournalInventoryPaymentRestartScenarios` has three ordered stages across two actual restarts, exercising automatic login settlement of an already applied credit and preservation of later native inventory use. Run that complete class together.

Use `--filter 'FullyQualifiedName~JournalInventoryPayment|FullyQualifiedName~JournalInventoryIntentTests'` for these 16 cases. This opts into `JournalRuntimeOptions.InventoryAdapters` in the scratch hosts to match the inventory setting used in production. See [the orchestration review](../../Documentation/ECONOMY_JOURNAL_INVENTORY_PAYMENTS_2026-11-22.md).

## Exact deposits and Coffer backend coverage

`JournalCofferScenarios` covers exact selected-stack deposits, native cursor transfers, packet replay/stale-view rejection, independent direct-rank permissions, local-access revocation by the native refresh timer, scoped account refresh, virtual long-quantity pagination, reservation/relocation/invalidation, incremental checkpoints and held-deposit recovery. It uses real native inventories and the actual replacement policy/provider; block assignment/local-access decisions and outgoing views use an explicit `IJournalCofferWorld` oracle because the scratch host does not stage production assets.

`JournalCofferRestartScenarios` runs three ordered stages across two actual restarts. An applied cursor debit is settled on login without a live Coffer session, its exact attributes and detached reservation survive, and later inventory use is preserved. Run the whole class together. Build preparation creates restart seed directories before Atlas resolves them; fixture-owned JSON evidence is explicitly copied between scratch directories. After an interrupted test process, clear only these test-owned seed files before restarting the run.

Use `--filter 'FullyQualifiedName~JournalCoffer'` for these 11 cases. `JournalRuntimeOptions.CofferAdapters` requires inventory adapters. Normal journal startup enables both. Existing active-mod Coffer scenarios separately verify the physical block, native range/claim protections and legacy fallback. See [the deposit/Coffer review](../../Documentation/ECONOMY_JOURNAL_COFFERS_2026-11-22.md) for final verification and limitations.

Final verification: 220/220 in the complete isolated journal regression, including all 11 new Coffer cases and two native restarts; 17/17 in targeted active-mod compatibility. No cases were skipped. Release builds are clean and all tested production DLL copies match.

## Listed parcel-sale adapter coverage

`JournalParcelScenarios` has twelve native scenarios using the real parcel register, native land claims, player inventories, caller policy, currency planner and provider. They cover offline proceeds, whole-coin reservations/change, spending unreserved funds, stale/foreign confirmations, permission loss, frozen sellers, failed ownership, full refunds, applied refund/debit recovery, missing receipts and committed ownership before financial settlement.

`JournalParcelReservationTests` adds four checks for gross coin reservations versus net charges, retained change, checkpoint/release integrity and tampered change. `JournalParcelRestartScenarios` has three ordered stages across two actual server restarts: ownership commits before journal observation, both players remain offline during seller settlement, and a later ownership change does not invalidate or repeat the original sale. Run the whole class together.

Use `--filter 'FullyQualifiedName~JournalParcel'` for the parcel cases, including the later acquisitions below. `JournalRuntimeOptions.ParcelAdapters` requires inventory recovery and a loaded parcel service. Journal startup enables these before registering the parcel payment commands. See [the parcel-sale review](../../Documentation/ECONOMY_JOURNAL_PARCEL_SALES_2026-11-23.md) for verification of the first 19 cases.

Historical verification of the initial parcel adapter recorded 239/239 in the complete journal regression, 19/19 focused parcel cases with two actual restarts, and 60/60 in expanded active-mod parcel/economy compatibility. No cases were skipped; Release builds are clean and tested production DLL copies match.

## Parcel acquisitions and startup catalogue changes

`JournalParcelAcquisitionScenarios` tests unowned parcels with item and mixed funding sources, wilderness acquisition, expansion, and purchase recovery after a host reload. `JournalCatalogueScenarios` tests offline edits on load, references that prevent removal, conversion, revaluation, retained native receipts, and automatic retry after financial recovery. Both use the isolated journal host and the native 1.22.7 server.

## Gameplay fees

`JournalGameplayFeeScenarios` exercises faction creation through the native group and charter workflow, SoI founding and relocation through the existing confirmation service, and Coffer acquisition with a test content asset. Run the whole class in order with `--filter 'FullyQualifiedName~JournalGameplayFeeScenarios'` for the native relocation restart. The fee adapter is enabled by passing the loaded faction service to the test host. Normal mod startup has its own economy wiring.

One transaction records carried requirements, the optional currency bundle reserved in one ledger, and the action outcome. Founding and SoI changes use saved faction records as proof. Coffer acquisition uses the native inventory receipt for both its costs and the issued block. Known failures release ledger reservations and reverse the exact carried slot images. If those slots changed during an interruption, recovery preserves the evidence for review.

## Ledger and carried-payment commands

The test host can register `/ledger info`, `deposit`, `withdraw` and `pay` alongside its billing routes, plus `/currency pay` and `confirm`. The host keeps the existing quoted arguments and checks the caller's right for each ledger operation. A recipient ledger can be created when a sender has authority over the source. Access to the recipient's ledger still requires its own permissions. Ledger statements list the stored coin-group IDs used by withdrawal and show reserved quantities where applicable.

Carried payments preview without touching either inventory. A confirmation lasts 60 seconds and belongs to the player who requested it and the accepted catalogue at preview time. Repeating a recorded confirmation reports its journal outcome. Normal mod startup still uses the existing economy.

`JournalEconomyCommandScenarios` exercises these routes through native Atlas chat. `JournalInventoryPaymentRestartScenarios` checks a saved ledger statement and a repeated confirmation after native restarts. `JournalCatalogueScenarios` checks a preview invalidated by a catalogue change, and `JournalBillingCalendarScenarios` checks the shared ledger root.

## Coffer and parcel payment commands

The test host can also register the existing `/coffer create`, `bind`, `info`, `unbind`, `invalidate` and `confirm` routes. Acquisition uses the configured economy fee. The journal owns each assignment, and the native block entity keeps its reference. Unbinding and remote invalidation require a fresh confirmation and preserve the ledger balance.

The parcel payment routes under test are `/parcel sale`, `offer`, `buy`, `claim`, `wilderness`, `expand` and `expansion`. They use the existing names, quoted references, corner selection, offer controls and fee configuration files. Purchase previews disclose outstanding tax obligations. Buyers can use carried currency or an authorized journal ledger, and fixed item requirements still come from the player's inventory. Sales credit the seller, including while offline. Consumed acquisition and expansion fees go to the system. A parcel confirmation applies only to the operation that issued it. Repeating a recorded confirmation reports the prior outcome.

Run `JournalParcelCommandScenarios`, `JournalParcelRestartScenarios` and `S06_CofferChatChargesFeeAndBindsInspectsAndInvalidatesTheNativeAssignment` for native command coverage. Atlas checks server chat, live inventory and the Coffer block entity. A connected game client is required to verify Coffer window rendering.

## Journal administrator commands

The journal `/ledger` root accepts `freeze`, `adjust`, `transaction`, `export`, `recover`, `reconcilepayments`, `reload` and `archive` with their existing argument syntax. Corrections require a frozen, open ledger and a reason. Removal uses the exact stored coin group. Active reservations and pending inventory transactions block corrections.

`transaction` reads the current summary and verified commits for one ID. `export` writes the same record as JSON under `FactionFrameworkEconomyAudit/<world-hash>/<transaction-id>.json`. Archive preview reports the next eligible batch from checkpointed history. Archive run can start an incremental checkpoint first. Once that finishes, run it again to publish the archive batch.

`recover` accepts a transaction ID or an inventory receipt ID. It records the administrator's attempt and reason, then reconciles the available evidence for inventory, parcel, gameplay-fee, or billing transactions. Ambiguous evidence stays pending. `reconcilepayments` retries a batch of up to ten pending parcel payments. `reload` applies the validated archive, Coffer acquisition and billing pacing settings from the economy configuration file.

Run `JournalAdministrationCommandScenarios` for permissions, exact adjustments, audit and unresolved inventory evidence. `JournalParcelRestartScenarios` checks audited recovery of an offline sale after a native restart. `JournalBillingSettlementScenarios` covers held payment delivery while the original payer is offline.

## Live currency catalogue

The journal exposes the existing `/currency` commands and restrictions for inspecting currencies, capturing items, changing denominations and founding costs, and reloading the currency JSON. `/ledger reconcilecatalogue` also reloads that file. An accepted edit records its administrator and reason in the journal and takes effect for balances, payments, and founding requirements. The existing payment and reference checks can block changes while funds are pending or a currency is still in use.

The host queues a command edit for native save and updates the JSON when the save confirms the journal entry. If the server restarts after the save but before the file update, startup can finish the update. If an operator edits the JSON in the meantime, their changes are preserved for reload. Validated offline edits continue to apply automatically on startup. Owners can withdraw the exact coins already stored in a disabled currency.

Run `JournalLiveCatalogueScenarios` for the native command, publication, and pending-payment checks. `JournalLiveCatalogueRestartScenarios` covers ordered edits and recovery when the saved catalogue is newer than the JSON. `JournalGameplayFeeScenarios` checks that child founding uses the live cost.

## Creditor logs and tax notebooks

The billing test host supports `/faction taxlog <faction> [parcel|membership|both] [full|incoming] [page]`. The existing tax registers provide billing periods and assessments. The journal supplies payment postings, held funds, grouped retry outcomes and refund history. The incoming view includes amounts credited to the creditor and orders them by real delivery time. Server treasury reporting includes parcel maintenance and SoI upkeep.

The inventory-enabled host also supports `/faction taxnotebook <faction> [parcel|membership|both] <full|incoming>` and `/parcel taxnotebook [page]`. The authority to issue a notebook and its saved scope follow the existing rules. Its holder may read the current entries for that scope after a handover or restart. The server uses the same log for chat pages and notebook requests.

Run both stages of `JournalTaxNotebookScenarios` together for notebook issuance, handover, held-payment visibility, page ordering and an actual server restart. `JournalBillingCalendarScenarios` checks refund reporting and treasury receipts. Atlas exercises the server and chat path. The book window still requires a connected game client to inspect visually.

## Tax forgiveness and transaction history

`/faction taxforgive <billId> <reason>` previews forgiveness for an unpaid parcel, parcel maintenance or membership bill. Confirm with `/faction taxforgive confirm <token>`. The command checks the creditor's permission again and compares the payer and amount with the preview. A bill with funded or unresolved carried payment cannot be forgiven. The journal records the waiver, actor and reason. The debt disappears from payable balances and remains in the full creditor log. Repeating a recorded confirmation returns its receipt.

`/currency ledger [transactionId]` displays recent currency activity, including the status of parcel sale proceeds, for the parties with access to the transaction. Sellers can see a credit after an offline sale settles. `/ledger history <ledger> [page]` shows that ledger's posted changes and signed amounts from verified live and archived receipts. Other ledgers' postings and administrator recovery details stay out of the player's ledger view.

`JournalTaxForgivenessScenarios` covers permissions, a changed payer, funded charges and idempotent confirmation across native restart. `JournalParcelRestartScenarios`, `JournalEconomyCommandScenarios` and `JournalAdministrationCommandScenarios` cover the seller's payout and scoped ledger history, including archived receipts.

## Faction dissolution and recurring charge postings

`JournalDissolutionScenarios` exercises all three distributions, empty ledger closure, the native publication gate, and retry after reloading the replacement host. `JournalRecurringChargeScenarios` covers unpaid charge revisions, waiver, insufficient funds, manual funding authorization, and held credit delivery after a frozen ledger is reopened. `JournalBillingBatchScenarios` exercises the shared cutoff order and replay from an older billing cursor. These fixtures supply recurring bills directly to the host.

Run both `JournalDissolutionReceivableScenarios` stages together to verify the real faction-removal path, native group cleanup, forgiveness and reassignment, and resumption after a native restart. The existing ledger dissolution syntax applies. [Command and recovery behavior](../../Documentation/ECONOMY_JOURNAL_DISSOLUTION_2026-11-23.md)

For active-mod compatibility tests, keep the test and mod build outputs separate. Atlas reads absolute mod paths from `atlas-mods.generated.txt`. If relocating a test build, update that manifest to point to the relocated mod package.

`JournalBillingCalendarScenarios` runs the real calendar and faction, parcel and SoI services under the isolated journal host. It saves a cutoff before publishing the influence consequences, restarts the native server and verifies the restored cursor and later settlement.

`JournalBillingSettlementScenarios` covers carried authorization and stale slot images, recovery after a native debit, and both administrator dispositions for a held payment. The calendar scenarios also exercise an unfreeze on the day of payment and during preparation of a cutoff.

`S04_ChatRoutesPaymentsUpkeepAndAdministrativeResolutionToTheJournal` sends real chat commands to the isolated server. `JournalBillingPublicationProfiling` times the native calendar and save barrier with 24 or 96 upkeep bills, checks spending restrictions for affected factions, and executes unrelated ledger payments while publication is pending.

## Matched economy benchmark

Run all four `EconomyBenchmarkScenarios` stages together with `--filter 'Category=MatchedEconomyBenchmark'`. Each backend owns a fresh scratch world and then reloads that world in its restart stage. Both runs use the same layout seed, 64 known players, matching coin quantities and alternating one-unit history transfers. The matched workload opens one Coffer per online player, makes ledger payments across the selected currencies, sells a parcel, and runs a monthly cutoff with a frozen creditor. Restart checks include exact replay, saved ownership, reopening the Coffers and delivery of the held payment.

| Variable | Default | Options |
| --- | --- | --- |
| `SSFF_MATCHED_LAYOUT` | `1` | `1` three settlement trees, `2` independent settlements and associations, `3` one wide tree |
| `SSFF_MATCHED_CURRENCIES` | `3` | `1` one item, `2` three denominations, `3` three currencies |
| `SSFF_MATCHED_ONLINE` | `24` | 16–24 |
| `SSFF_MATCHED_HISTORY` | `1000` | Even counts through 35,690 |
| `SSFF_MATCHED_WINDOWS` / `SSFF_MATCHED_PAYMENTS` | `3` / `10` | Number of measured windows and ledger payments per window |
| `SSFF_MATCHED_AUTOSAVE` | `1` | `1` observes native autosave, `0` explicitly saves when journal collection reaches its publication barrier |
| `SSFF_MATCHED_BILLING_PUBLICATION` | `image` | `image` uses the existing callback barrier, `native` waits for the native autosave database commit, `request` requests a native save when a cutoff is ready and waits for its database commit |
| `SSFF_MATCHED_OUTPUT` | Temporary directory | Path for the two workload reports and two restart reports |

Headless clients exercise native player inventories and server Coffer behavior. The benchmark places production Coffer block entities on fixture blocks and captures view packets on the server. Measuring rendering or real network latency requires connected game clients. History setup is outside the timed workloads, and archived-history measurements are a separate suite.

For the checkpoint experiment, run the journal workload and restart stages with `SSFF_MATCHED_AUTOSAVE=0`. Set `SSFF_MATCHED_BILLING_CHECKPOINT=control` or `early` for the paired runs. Both observe 145 seconds starting one game day before the cutoff and make seven ordinary ledger payments during that period. The early arm also asks the journal to start its normal incremental checkpoint. The report includes checkpoint steps, capacity rejections, billing invocation timings, the earliest observed financial-state phase and the save callback.

Set `SSFF_MATCHED_BILLING_CHECKPOINT=measure` to collect the same timing details with the original workload and no added lead window. `SSFF_MATCHED_MAX_JOURNAL_PAGES` sets the benchmark writer ceiling and defaults to 1,024. `SSFF_MATCHED_CHECKPOINT_RECORDS_PER_STEP` sets the benchmark record budget per step and defaults to 128. These settings apply to benchmark hosts.

To compare native autosave with cutoff-triggered saves, run stages S03 and S04 with `SSFF_MATCHED_AUTOSAVE=1`, `SSFF_MATCHED_MAX_JOURNAL_PAGES=1536`, and separate output directories for `native` and `request`. Keep the layout, currencies, history, player count and workload windows identical. The cutoff report includes the database commit timestamp relative to the cutoff trigger, metadata write duration and the number and duration of billing save requests. `S05_NativeBillingSaveRetriesWithoutPublishingASkippedDatabaseWrite` checks the retry against a skipped native world metadata write.
