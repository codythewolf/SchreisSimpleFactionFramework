# Feature status

The current public beta build is [v0.1.1](../CHANGELOG.md). It keeps the data formats introduced with v0.1.0. Current persisted schemas start at 1. See the [release and schema policy](CONFIGURATION.md#release-and-schema-versions) for supported data formats.

For details on the patch, see the [December review](PROJECT_REVIEW_2026-12-12.md) and [contributor guide](CONTRIBUTING.md). The [feature development log](FEATURE_DEVELOPMENT_LOG.md) records proposed work for discussion.

This index records the current scope and earlier verification. Dated sections describe the build tested at the time. Start with [server configuration](CONFIGURATION.md), the [command reference](COMMAND-REFERENCE.md), and the [manual test checklist](COMMAND-TEST-CHECKLIST.md). The earlier [project review](PROJECT_REVIEW_2026-11-21.md) and [parcel milestone](PARCEL_MILESTONE_REVIEW.md) retain their historical findings.

## Open-testing refactor

The review corrected late parcel marker replies, native chat rendering of ampersands and quotes, misleading SoI upkeep messages, and false failure replies from parcel logging after a successful save. The offline backup helper now recognizes the current journal save error message. Configuration, map preferences, audit exports and the journal catalogue marker use one temporary-file publication helper.

All 101 targeted cases have a passing latest result across the legacy, journal and packaged test runs. The packaged run included a world with 24 simulated players and a restart. The Release solution built cleanly and the packaging JSON validator passed. Backup fixtures verified rejection after a journal-save fault and successful publication after a later clean shutdown.

- **Journal startup.** A late initialization failure removes the framework's commands, aliases, and save listeners, restores the native command handlers, and leaves the server API unavailable. Atlas injects a failure after registration, saves the scratch world, and verifies that the same world starts normally with the journal on restart. [Journal startup](../SchreisSimpleFactionsJournalStartup.cs) · [Atlas scenario](../Prototypes/EconomyJournal/PackagedJournalStartupFailureScenarios.cs)
- **Map traffic.** Request throttling and the response size limit constrain packets. The server still scans the available geometry and can recompute SoI unions for each viewport. Measure simultaneous map use before deciding where to cache results. [Territory map service](../Cartography/TerritoryMapService.cs)
- **Public build.** The public beta credits `Prinz_Schrei` and targets Vintage Story 1.22.7. Diagnostic commands and fault injectors require an opt-in source build. Public packages exclude them. The real-client smoke checks cover the map settings, markers and Coffer model and lid. [Command reference](COMMAND-REFERENCE.md#factiongroupdebug) · [Test checklist](COMMAND-TEST-CHECKLIST.md) · [Manifest](../modinfo.json)

## Blank Charter

An in-game server administrator can run `/faction charter issue <type>` to receive a Blank Charter bound to an enabled faction type. The tooltip displays the stored type ID. Players can duplicate a typed charter by putting it and one parchment anywhere in the crafting grid. The recipe consumes the parchment, leaves the original in the grid, and produces one copy with the same type. Unassigned blanks from earlier builds need to be replaced by an issued charter.

Select the charter in your hotbar and right-click. Enter a faction name, select **Review** to check requirements and fees, then select **Found Faction** while the charter is still in the selected slot. The review has no countdown. Closing the dialog, changing the name, or disconnecting clears the review. The server checks the held charter, eligibility, costs, and available materials again at confirmation.

Founding applies the same eligibility rules and configured costs as `/faction create`. The blank becomes a signed charter in the same slot after success. The Blank Charter is optional and creates independent factions. Child founding uses `/faction createchild`. Client interaction and appearance checks are on the [end-of-cycle checklist](COMMAND-TEST-CHECKLIST.md#factions-and-membership).

Three packaged Atlas scenarios passed on each economy backend in Vintage Story 1.22.7. They verify administrator-only issuance, the stored type in the tooltip, shapeless copying with the original retained, independent founding, and rejection of cancelled, replayed, or stale reviews.

## Server mod integration API, 2026-11-30

Version 1 provides read-only faction, membership, registered parcel, and currency metadata through the framework's server mod system. Consumers get immutable snapshots through the same interface for journal and legacy worlds. [Integration guide](MOD_API.md)

Packaged Atlas checks passed on Vintage Story 1.22.7 with both economy backends. They covered API discovery and readiness, direct and inherited standing before and after promotion, absolute parcel coordinates, the active catalogue, and rejection of calls from a worker thread.

The independently versioned custom-data API stores bounded JSON per faction and mod. Owners can share selected keys or whole namespaces through per-faction or world-wide grants. Values and revisions persist in the world save. Owner-declared grants apply to the running world. [Custom faction data](MOD_API.md#custom-faction-data)

Packaged Atlas scenarios use three separately loaded server mods to verify registration, namespace isolation, grant scope and revocation, revision conflicts, payload limits, faction removal, and clean restart on both economy backends. [Test procedure](../Prototypes/EconomyJournal/README.md)

## Forced-stop inventory recovery, 2026-11-30

The journal can roll back unpublished deposits and withdrawals against an exact saved world and player inventory. A packaged Vintage Story 1.22.7 test terminated its test host after SQLite saved player receipts and before it wrote the new journal root. Reopening restored the saved balance and carried items. A repeat login preserved a later inventory edit, and a separate conflicting-slot case preserved the inventory and blocked that login. Both recovery cases and 11 existing startup and inventory-evidence regressions passed. Unmatched and unsupported receipts still require a matching backup. [Recovery behavior](CONFIGURATION.md#unexpected-server-stops) · [Test procedure](../Prototypes/EconomyJournal/README.md#forced-stop-inventory-recovery)

Carried payments save a paired intent before applying either inventory change. Recovery can restore the affected player's exact original slots when only the payer debit or recipient credit reached disk, then cancel the original payment after the restoration is saved. The Atlas split-save tests cover both directions with the other participant offline, replay after another restart, and preservation of the inventory when the credited slot no longer matches.

Both Atlas double-stop cases for split saves passed. The second stop left the inventory rollback receipt in SQLite and the cancellation absent from the saved journal. On the next startup, the journal cancelled the original payment while both players were offline. Both inventories retained their restored counts and replaying the confirmation moved no funds.

When both inventory changes are already durable, the journal records a completed transfer from the paired intent and two applied receipts. Atlas verified offline recovery, a further stop before the recovered journal entry reached disk, and replay after a clean restart. A separate missing-receipt restart required administrator review and preserved both inventories.

## Saved economy backend selection, 2026-11-30

Fresh worlds default to the journal. Startup selects the saved backend before registering economy services. Existing journal worlds reopen without an environment override, and existing legacy worlds stay on legacy. Conflicting overrides, journal evidence without a root, and malformed journal roots block mod startup. The journal records its ownership in subsequent native saves. [Current startup rules](CONFIGURATION.md#economy-backend-for-development-worlds)

All 13 backend-selection checks passed. The 24-player packaged Atlas rehearsal started a fresh journal world and reopened it with the backend override unset. Four legacy Atlas checks also passed, covering command registration, single-writer protection, and an actual legacy restart. The sibling Atlas fixtures explicitly select legacy when no override is supplied.

## Dedicated-server backup and restore rehearsal, 2026-11-30

The production backup script accepted a clean standalone shutdown on Vintage Story 1.22.7. A standalone server then booted and stopped cleanly from a relocated copy of the snapshot. Atlas verified 24 saved player balances, a usable Coffer, a checksum-verified archived ledger payment, and a pending three-gear tax payout. Unfreezing its creditor credited the ledger once, and the balance and single delivery event survived a further restart. The seed and both restore stages passed. [Operator procedure](CONFIGURATION.md#verify-a-restore-in-a-separate-server-directory)

## Packaged journal storage and backup trials, 2026-11-27

Six 24-player Atlas workloads and native restarts passed on the local Windows machine. Full-retention and automatic-archive cases restricted spending for 25.24–26.63 seconds. Overlapping the cutoff save barrier with a native backup raised that range to 31.00–42.87 seconds. Billing waited for the backup and committed before reopening spending. The two backup databases passed integrity checks, and all four archive-enabled restarts recovered archived history. [Results and scope](ECONOMY_BILLING_SAVE_2026-11-24.md#repeated-storage-and-native-backup-trials-november-27-2026)

## Packaged journal full-history benchmark, 2026-11-27

Three six-window workloads on Vintage Story 1.22.7 ran with 24 online Atlas players, 35,690 retained transfers, three currencies, and 355 bills. The affected account's observed spending restriction was 24.9, 25.1, and 41.4 seconds, compared with 24.6 seconds in the earlier journal-host run. Billing reached the financial-state phase in 22.1–22.3 seconds. The SQLite write took about 2.0 seconds in two runs and 18.4 seconds in the slower run. The longest measured busy server pass was about 1.15 seconds. A payment and a Coffer withdrawal and redeposit in an unrelated currency succeeded during the restriction. Opening and closing balances and final SoI states matched the earlier workload. [Benchmark procedure](../Prototypes/EconomyJournal/README.md#packaged-full-history-benchmark) · [Earlier billing measurements](ECONOMY_BILLING_SAVE_2026-11-24.md)

The final native restart verified the saved parcel sale, all 24 Coffers, unchanged balances and SoI states, and nine duplicate payment requests without additional debits. Startup recorded 17 rejected billing retries before players rejoined. Those retries moved no funds. Unfreezing the creditor delivered all 16 held payments once. The benchmark used headless clients and explicitly selected the journal.

## Packaged journal startup, 2026-11-27

This milestone enabled the packaged journal as the sole economy writer on an explicitly selected fresh development world. Startup guards protect existing world records and require restoration of missing configuration when there is saved world or retained recovery evidence. [Rehearsal procedure](../Prototypes/EconomyJournal/README.md#packaged-journal-rehearsal)

On Vintage Story 1.22.7, both packaged Atlas stages and all 36 default-economy configuration and compatibility tests passed. Release builds had zero warnings and errors. The rehearsal exercised 24 concurrently connected players, 72 ledger payments, 24 Coffers, a paid parcel sale, and one native billing cutoff with a frozen creditor. Ledger command round trips took 186 ms at the median and 188 ms at the maximum. The single-bill cutoff completed in 1.48 seconds. A native restart verified all 24 balances, saved parcel ownership, Coffer assignments, carried-payment replay, and exactly-once delivery of the held tax after unfreezing the creditor. Atlas verified server behavior and Coffer view packets. Client rendering requires a connected game client.

## Journal tax forgiveness and transaction history, 2026-11-25

The opt-in journal supports individual parcel and membership tax forgiveness. It rechecks the bill and the caller's authority at confirmation, blocks waivers during pending funding, and retains the reason and receipt for audit. `/currency ledger` shows sale payout status and other visible currency activity. `/ledger history` shows scoped postings from verified live and archived records. [Command behavior and tests](../Prototypes/EconomyJournal/README.md#tax-forgiveness-and-transaction-history)

The Release build had zero warnings or errors. On Vintage Story 1.22.7, 18 distinct opt-in cases and five normal-startup compatibility cases passed against the same production assembly. Sixteen opt-in cases passed in the combined run. Both native forgiveness stages passed on rerun after the fixture promoted its payer from Initiate to Member through the normal faction service.

## Journal faction dissolution and tax receivables, 2026-11-25

The opt-in journal uses the existing disposal and dissolution commands. A Leader or administrator can forgive unpaid parcel taxes or reassign them to the server treasury. The journal records that decision with distribution, ledger closure and Coffer invalidation. The faction remains pending until the native database confirms the posting. Retrying removal reuses the same posting. The existing checks for native membership, owned parcels and unsettled payments still apply. [Command and recovery behavior](ECONOMY_JOURNAL_DISSOLUTION_2026-11-23.md)

The Release build had zero warnings or errors. On Vintage Story 1.22.7, 21 focused journal cases and five regular-mod compatibility cases passed. The native restart fixture verified that a pending faction resumed from a checkpoint without paying out again. It also covered a rejected approval, forgiveness, treasury reassignment, and subsequent payment to the treasury.

## Journal creditor reporting and tax notebooks, 2026-11-25

The opt-in journal supplies creditor payment history to `/faction taxlog` and live tax notebooks. Full views include held funds, retry outcomes and refunds. Incoming-only views show credits posted to the creditor in delivery order. Notebook issuance still requires faction permission, and any holder can read its saved scope. [Commands and coverage](../Prototypes/EconomyJournal/README.md#creditor-logs-and-tax-notebooks)

The Release build had zero warnings or errors. On Vintage Story 1.22.7, 32 focused journal and archive checks and five regular-mod compatibility checks passed. Atlas verified a nine-payment notebook across two pages and a native restart, plus held funds, carried refunds, and treasury receipts. The connected-client book window was outside this verification.

## Live journal currency catalogue, 2026-11-25

The opt-in journal supports live `/currency` catalogue edits and reloads with the existing syntax and permissions. Accepted edits are audited and affect stored balances, payments, and founding requirements. Command changes are written back to JSON after a confirmed world save. Startup can finish an interrupted file update, and operator edits are preserved. Exact stored coins remain withdrawable after their currency is disabled. [Command behavior and test coverage](../Prototypes/EconomyJournal/README.md#live-currency-catalogue)

On Vintage Story 1.22.7, 18 opt-in Atlas cases and 17 regular-mod compatibility cases passed against the same assembly. Coverage included live founding costs, a held payment blocking revaluation, stale payment confirmations, exact withdrawal from a disabled currency, and native restart recovery without reapplying an accepted revaluation.

## Journal administrator and recovery commands, 2026-11-24

The opt-in journal supports ledger freezes, explicit coin corrections, verified live and archived audit inspection and export, evidence-based recovery, parcel payment reconciliation, economy settings reload and archive administration. Recovery attempts record the administrator and reason under a linked audit ID. They use the inventory, parcel, fee and billing adapters to resolve proven outcomes. [Command behavior and test coverage](../Prototypes/EconomyJournal/README.md#journal-administrator-commands)

The Release build had zero warnings. On Vintage Story 1.22.7, 28 journal checks and 7 normal-mod compatibility checks passed against the final assembly. Coverage included archived audit reads, pending-cutoff restrictions on balance reductions, a held tax payment delivered while its payer was offline, and a recovery audit retained across native restarts.

## Journal Coffer and parcel payment commands, 2026-11-24

The opt-in host now registers Coffer acquisition and assignment commands and the existing parcel sale, unowned offer, purchase, wilderness acquisition, and expansion commands. Coffer fees and assignment changes use the journal. Parcel commands keep their existing land selection and fee settings, disclose tax obligations before purchase, and settle through either carried currency or an authorized ledger. Repeating a recorded parcel confirmation reports the existing result. [Command coverage](../Prototypes/EconomyJournal/README.md#coffer-and-parcel-payment-commands)

The Release build had zero warnings. On Vintage Story 1.22.7, Atlas passed 30 journal cases and 20 regular-mod compatibility cases, including native restart coverage for parcel sale settlement and Coffer recovery. Atlas exercised server commands and block-entity behavior. A connected game client is required to verify Coffer window rendering.

## Journal ledger and carried-payment commands, 2026-11-24

The opt-in host now routes ledger inspection, deposits, withdrawals and ledger payments through the journal. It also runs carried-payment previews and confirmations through the native inventory adapter. These routes share the existing syntax and ledger rights. A recorded confirmation reports its outcome after restart without moving more currency. Billing and balance operations share the same `/ledger` root. Normal startup continues to use the existing economy. [Command coverage](../Prototypes/EconomyJournal/README.md#ledger-and-carried-payment-commands)

The Release build had zero warnings. Atlas passed 20 journal checks and 10 active-mod compatibility checks on Vintage Story 1.22.7, including native restarts, delegated ledger permissions and catalogue changes that invalidate carried-payment previews.

## Journal fees for founding, SoIs and Coffers, 2026-11-24

The opt-in journal handles faction and child-faction founding, SoI founding and relocation, and Coffer acquisition. Each operation keeps its carried items and optional multicurrency ledger reservation under one transaction ID. It posts to the fee recipient after confirming the saved faction or SoI action or the native Coffer grant. Known failures release the reservation and restore exact carried stacks. The legacy writer refuses a world with a saved journal root.

Five focused Atlas scenarios passed on Vintage Story 1.22.7. They cover exact item restoration after rejected founding, child founding, multicurrency SoI payment and grant handling, relocation settlement after a native restart while the payer is offline, and paid Coffer issuance with a simulated interruption. The final build passed all 17 targeted journal checks and 11 active-mod compatibility checks. The normal startup cutover and remaining command and reporting integration are separate work. [Journal scenario guide](../Prototypes/EconomyJournal/README.md#gameplay-fees)

## Native save requests after billing, 2026-11-24

With a 1,536-page ceiling and 355 bills, the opt-in journal's cutoff spent 24.6 seconds restricting affected accounts when it requested a native save, compared with 297.2 seconds on normal autosave. Both runs waited for the native metadata commit. Balances and influence states matched, and both native restarts recovered their held funds. A skipped database write kept the cutoff pending until a retry committed. [Trial and verification](ECONOMY_BILLING_SAVE_2026-11-24.md)

## Journal checkpoint timing during billing, 2026-11-24

At 355 bills and 35,690 retained transfers, completing a checkpoint before the cutoff still produced a 147.0-second restriction, compared with 140.4 seconds in the matched control. Two further Atlas trials brought the restriction to 25.9 seconds with a 1,536-page ceiling and 53.5 seconds with 512 records per checkpoint step. Each trial requested a save as soon as billing reached its publication barrier. [Checkpoint experiment](ECONOMY_CHECKPOINT_TIMING_2026-11-24.md)

## Matched economy benchmark, 2026-11-24

At 35,690 retained transfers and 24 online Atlas players, median ledger payment time fell from 1,726 ms to 13.5 ms. Both backends produced identical per-ledger balances and passed their native restart checks. The journal's monthly cutoff held affected accounts for 296.8 seconds with native autosave, versus 26.9 seconds on the current economy. Requesting a save at the journal's publication barrier reduced that restriction to 140.1 seconds, including checkpoint catch-up. All 12 follow-up stages across the three 16-player fixtures passed. [Workload and results](ECONOMY_MATCHED_BENCHMARK_2026-11-24.md)

## Journal billing commands and native save timing, 2026-11-24

The opt-in journal uses the existing command syntax for parcel and membership tax inspection and payments, SoI upkeep payments, held-payment resolution, refund claims, and billing status, pause and resume. Normal gameplay starts with the existing economy.

Native Atlas profiling settled 24 and 96 SoI bills per cutoff. An immediate save completed the cutoff 418–492 ms after the publication barrier. A deliberate 1,500 ms save delay extended that wait to 1,810–1,851 ms. All 36 sampled unrelated ledger payments succeeded during the wait. See [command coverage and profile results](ECONOMY_JOURNAL_RECURRING_CHARGES_2026-11-23.md#tax-and-billing-commands-in-the-opt-in-host).

Verification passed 17 journal billing and recovery cases, two native profiling cases and 18 active-mod compatibility cases. The Release build had zero warnings and the active-mod test package used the same production DLL as the journal tests.

## Journal-backed carried bills and held-fund resolution, 2026-11-23

The opt-in replacement records manual carried payments against their bills, resumes interrupted native debits, and queues held credits for the creditor when its ledger unfreezes. Administrator resolutions send held funds to the treasury or return them to the original funding source. Carried refunds are claimable by the actual inventory payer. Verification passed **103/103** journal regression cases, **78/78** cases in the final focused journal run, and **18/18** active-mod compatibility cases. See [settlement behavior](ECONOMY_JOURNAL_RECURRING_CHARGES_2026-11-23.md#carried-payments-and-held-fund-resolution).

## Replacement journal calendar integration, 2026-11-23

An opt-in server host now runs the existing calendar against the replacement journal and reads assessments from the actual world registers. The native save publishes the billing cursor with its journal root before SoI financial state changes can complete a cutoff. The journal regression passed **89/89** cases, including a native restart with membership dues, parcel maintenance and SoI upkeep and tests for missing, corrupt and rejected cursor publications. The active-mod compatibility suite passed **18/18** cases. Normal gameplay startup still uses the existing economy. See [calendar integration](ECONOMY_JOURNAL_RECURRING_CHARGES_2026-11-23.md#native-calendar-integration).

## Economy journal dissolution and recurring charges, 2026-11-23

The inactive dissolution adapter publishes distribution, ledger closure and Coffer invalidation before final faction removal. The recurring charge adapter records original assessments, revisions, waivers, automated and explicit ledger debits, and held deliveries. The replacement billing runner shares the existing phase order and can replay a cutoff from an older cursor. The focused journal suite passed **26/26**, including native world-save and host-reload scenarios. A later rerun of the two quote and cursor scenarios passed **2/2**. The active-mod billing compatibility run passed **17/17**. The existing mod continues to run its normal commands and billing scheduler through the live economy. See [dissolution](ECONOMY_JOURNAL_DISSOLUTION_2026-11-23.md) and [recurring charges](ECONOMY_JOURNAL_RECURRING_CHARGES_2026-11-23.md).

## Economy journal parcel acquisitions and startup catalogue changes, 2026-11-23

The inactive replacement now uses one purchase record for unowned offers, wilderness acquisition and expansion. Carried inventory and ledger funding retain separate source and owner records, with kept item checks, native item receipts, exact ledger reservation release and inventory returns. The parcel register commits the ownership or expansion receipt with the native protection projection. The startup catalogue adapter automatically journals validated offline edits, including denomination conversion and revaluation. Historical definitions allow existing native receipts to remain verifiable.

The combined journal regression passed **245/245** correctness cases. The active-mod land compatibility suite passed **39/39**. See [parcel acquisition](ECONOMY_JOURNAL_PARCEL_ACQUISITION_2026-11-23.md) and [startup catalogue changes](ECONOMY_JOURNAL_CATALOGUE_STARTUP_2026-11-23.md).

## Economy journal listed parcel-sale adapter, verified 2026-11-23

The inactive replacement now coordinates listed parcel sales through one financial record: exact ledger reservations with declared change or proven native inventory funding, durable ownership receipts, held seller proceeds and linked inventory refunds. Ownership, rights/policy reset and tax responsibility still commit through the existing parcel service. Offline settlement uses the accepted creditor identity; repeated confirmations and restart recovery do not repeat ownership, debits or payouts. Compact fingerprints bind the quote without copying the parcel's whole history into the journal.

Final verification passed **239/239** isolated journal cases, including **19 new parcel cases** and two actual parcel-sale server restarts. The expanded active-mod compatibility suite passed **60/60**, covering existing sales/restarts, unowned purchases, gifts, ownership/restarts and the earlier economy/Coffer/authorization checks. No cases were skipped. Production and both test projects build cleanly in Release and their production DLL copies match. See [the parcel-sale review](ECONOMY_JOURNAL_PARCEL_SALES_2026-11-23.md) and [verification record](Profiling/2026-11-23-journal-parcel-sales.json).

This is the first parcel/domain adapter: normal gameplay and existing commands still use the old economy. No new commands, exposed configuration, migration or Git commit are introduced. Unowned offers/item requirements, wilderness/expansion and wider domain adapters, catalogue/dissolution/billing integration, provider/domain-evidence retirement and the coordinated gameplay cutover remain. No new connected-client UI test, full active-gameplay regression or sustained multiplayer sale benchmark is claimed. Earlier milestone results below remain historical.

## Economy journal exact deposits and Coffer backend, verified 2026-11-23

The inactive replacement now supports exact selected-stack deposits and cursor/carried Coffer transfers through the central journal. Coin attributes are preserved, exact groups merge only when their templates match, and interrupted native debits recover without repeating items. Coffer assignment/reservation/location records survive checkpoints and restarts; stale packets, duplicate locations and unauthorized sessions are rejected. Views read the selected currency account, refresh after its changes, and recheck access on an independent 250 ms timer.

Final verification passed **220/220** isolated journal cases, including **11 new deposit/Coffer cases** and two actual Coffer-related server restarts. The targeted active-mod regression passed **17/17**, including actual legacy Coffer blocks, native range/claim protection and packets. Release production and test builds are clean and tested DLL copies match. These are backend/server checks, not a new connected-client visual test or the complete active gameplay suite.

The normal startup still uses the existing economy. No commands, exposed configuration keys, migration or Git commit are added. Coffer acquisition requirements, parcel/domain receipts, catalogue/dissolution/billing adapters, provider-evidence retirement and the coordinated gameplay cutover remain. See [the deposit/Coffer review](ECONOMY_JOURNAL_COFFERS_2026-11-22.md) and [verification record](Profiling/2026-11-22-journal-coffers.json). Earlier milestone results below remain historical.

## Economy journal real carried-payment and withdrawal orchestration, 2026-11-22

The inactive host now has an explicit inventory-adapter opt-in. Real caller authorization, native change handling, exact-group withdrawals, held-fund delivery and linked withdrawal refunds share the authoritative journal. Business context and typed inventory-intent/cancellation records survive checkpoints; native proofs establish side effects independently of financial settlement. Login recovery runs after the native playing-state transition, and bounded periodic retries resume funded deliveries without another debit.

The new focused suite passed 16/16, including two actual server restarts and checks against actor spoofing/invented native proofs. The complete isolated journal regression passed 209/209 with no skipped cases, and final active-mod compatibility passed 14/14 targeted cases; builds are clean. Production startup and existing commands still use the legacy economy; no new commands/config keys or migration are enabled. Deposits, Coffers, domain/billing adapters and gameplay cutover remain. See [the payment/withdrawal review](ECONOMY_JOURNAL_INVENTORY_PAYMENTS_2026-11-22.md) for verification and limitations; earlier sections describe historical milestones.

## Economy journal native inventory provider, 2026-11-22

An inactive native provider now prepares exact carried-currency slot plans against accepted journal requests, applies them once, persists player receipts and verifies inventory proofs. Observation establishes native outcomes independently of financial settlement; reconciliation only acts on confirmed journal decisions and known images. Provider files hold evidence, while the central journal retains financial authority. The ledger-only host refuses inventory-backed history until its host/recovery adapter is available, including finalized transactions with missing sidecars.

Verification passed 192/192 in the broad journal run and 23/23 in the final inventory run after strengthening restored-proof checks: 193 distinct journal cases with passing latest outcomes, including two actual inventory restarts. Final active-mod compatibility passed 14/14 targeted cases; the full active gameplay suite was not repeated. Builds are clean. Intent/settlement authorization is synthetic in these isolated provider fixtures; native inventory work and proof verification use the production provider. Production carried-payment/withdrawal orchestration, host/login integration and all gameplay cutover remain. There are no new commands/configuration keys or migration. See [the inventory-provider review](ECONOMY_JOURNAL_INVENTORY_2026-11-22.md) for scope, verification and remaining work.

## Economy journal runtime and real ledger adapter, 2026-11-22

The inactive replacement now has an explicit server-lifetime host for incremental checkpoints, archive checks and save-boundary cleanup. Its ledger-only policy binds real callers and existing direct-rank permissions, verifies native currency/change plans and records payment intent separately from funding attempts. Duplicate outcomes survive restart; a rejected attempt remains unfunded and requires an explicit new retry request. Startup refuses the legacy writer, unexplained prior data, catalogue mismatch and unsupported unresolved provider work.

Production startup, commands, billing, inventory and Coffers still use the existing economy. No new commands, configuration keys or migration are enabled. Verification passed 170/170 isolated journal cases, including 15 new runtime cases and two actual runtime restarts, plus 14 targeted active-mod economy/authorization compatibility cases. Builds are clean. This is not the full active-mod gameplay suite or a runtime load benchmark. Inventory/domain recovery, wider gameplay adapters and the coordinated cutover remain. See [the runtime/adapter review](ECONOMY_JOURNAL_RUNTIME_2026-11-22.md) for scope and verification; earlier milestone reports below describe their historical results.

## Economy journal archives and native-page retirement, 2026-11-22

The inactive replacement can export settled checkpointed event detail to flushed, immutable, read-back-verified JSON batches after the default 30 real days. Native history indexes carry exact archive locations; balances, operational summaries, request fingerprints and refund budgets remain in world-save data. Separate bounded cleanup traces both current/previous roots, verifies replacement copies and removes only unreachable private native pages at the save boundary. It preserves foreign data and supports interrupted/faulted cleanup without treating audit-file loss as authorization to charge again.

This does not activate the replacement or change existing `/ledger archive` commands/configuration. Actual authorization/provider policies, lifecycle/scheduling and gameplay adapters remain required. See [the archive/retirement implementation review](ECONOMY_JOURNAL_ARCHIVING_2026-11-22.md). Earlier coordinator/prototype reports below describe their respective historical milestones.

Verification passed 155/155 isolated journal cases, including 25 archive cases and two actual archive restarts; all builds are clean. A 1,000-transfer synthetic native profile reduced private mod-data from 4,092,716 to 1,522,302 bytes (62.8%) while retaining full detail externally and leaving operational state unchanged. Grouped proof checks remove repeated batch validation, and ordinal dictionary serialization fixes locale-sensitive commit hashes. This is not full sustained gameplay or a matched whole-world save benchmark; large-scale maintenance remains to be measured before activation.

## Economy journal state coordinator and incremental writer, 2026-11-22

The second replacement phase implements checked immutable state reduction, scoped reads, idempotent request handling, actual typed-event replay, exact reservations, linked refunds and incremental checkpoint publication. A single-owner native buffer publishes only at the standard world-save callback; uncertain publication blocks spending and preserves recovery evidence. Immutable history indexes keep old audit detail separate from operational reads. Production startup, commands, billing and Coffers still use the existing economy; no migration or gameplay cutover is enabled.

Verification passed 130/130 isolated journal cases, including 30 coordinator cases and two actual coordinator restarts. All builds are clean; the existing active-mod test project compiled but its gameplay suite was not repeated. The 35,690-record synthetic coordinator fixture measured a final payment median of 2.624 ms and maximum of 18.535 ms; an earlier combined run's 940.653 ms outlier remains recorded. This is not full gameplay or sustained-load evidence.

The mandatory caller/currency/provider policy boundary has no permissive production implementation. Archive export/compaction, safe native-page retirement, host scheduling and real gameplay/recovery adapters remain prerequisites for activation. See [the implementation review and verification](ECONOMY_JOURNAL_COORDINATOR_2026-11-22.md). The earlier record-contract/prototype measurements below remain historical phase results.

## Economy journal record model and persistence contract, 2026-11-22

The first production replacement phase adds immutable event/request/state contracts and strict world/version-bound checkpoint/journal serialization under `Economy/Journal`. It represents reservations, held delivery, linked refund budgets, catalogue definitions, expected versions, actual funding sources and zero-currency actions. Startup, commands and gameplay services still use the existing economy; the new format is not active and no data is migrated.

Verification has 100 distinct passing cases: the 97-case combined run plus the final 58-case contract run after three new safeguards/cases. The latter includes 54 fast cases, three native stages with two real restarts and one shape profile. The 42 earlier prototype cases retain passing coverage. Builds are clean; the existing test project compiles, but the 725-case production regression was not repeated. The 35,690-record checkpoint shape is 34.17 MiB; its synchronous preparation/load is not the future live writer or a payment benchmark. The coordinator, incremental publication, real provider authorization/recovery, archive/retirement and gameplay adapters remain. See [the review](ECONOMY_JOURNAL_CONTRACTS_2026-11-22.md).

## Journal/checkpoint architecture prototype, 2026-11-22

An isolated test project now exercises immutable account state, bounded journal publication, incremental checkpoints, retained replay receipts and native world-save buffering. The final run passed 42/42 cases, including two native restarts and profiling at 1,000/10,000/35,690 retained transactions. Final transfer medians were 0.250/0.420/0.514 ms for the simplified one-currency, 64-account fixture. These are not matched production comparisons or a claim about final billing/Coffer latency.

Engine inspection identified an off-thread mod-data enumeration hazard for direct multi-key publication. The prototype buffers logical writes until the normal save callback, leaving its published native image unchanged during background saving. Audit/archive indexing, safe storage retirement, large-account deltas and full transaction/domain recovery remain prerequisites for adoption. The production economy is unchanged; experimental sources are excluded from the mod project. See [the review and limitations](ECONOMY_JOURNAL_PROTOTYPE_2026-11-22.md) and [standalone project](../Prototypes/EconomyJournal/README.md).

## Scoped billing preparation reads, 2026-11-22

Charge preparation now uses immutable term projections instead of copying the whole faction/economy world. Unchanged synchronization takes no economy snapshots or publication; changed charges/cutoff markers use one candidate. Full archive files are outside this operational path. The archive performance policy prioritizes live work and consolidation/creation; slower audit inspection is acceptable maintenance work.

Verification passed 32/32 targeted cases plus baseline/refined preparation workload/restart pairs (2/2 each). Matched initial callbacks decreased from 6.713 to 6.057 seconds live and 7.756 to 6.145 seconds archived. This is an incremental improvement with single-observation limits, not staged assessment or a hard latency cap. Ordinary discovery is 725; the full suite was not repeated. No commands, config keys, save fields or live data changed. See [the review](BILLING_PREPARATION_READS_2026-11-22.md).

## Batched billing trial, 2026-11-22

The shared transaction service now commits bounded billing attempts with separate per-bill evidence and a saved continuation. Membership/parcel collection, held delivery and SoI upkeep share this path. Trial settings are 32 attempts and a 1,000 ms real interval. Temporary scoped spending and sensitive-record restrictions, administrator pause/resume and priority-checked manual payments are implemented. Their final adoption remains conditional on review of the measured delay.

The full sustained workload/restart passed 2/2. Each 355-bill cutoff used 12 batches and finished in 38.115/37.035 seconds with yields, compared with the previous 421.748/393.422-second continuous passes. Longest settlement batches were 2.235/2.381 seconds; initial callbacks remain 6.451/7.591 seconds. Published-cohort restrictions lasted 28.607/26.851 seconds. Ordinary payment medians remained 1.913/1.746 seconds. See [the review and limitations](BILLING_BATCHING_REVIEW_2026-11-22.md), [operational guide](BATCHED_BILLING.md) and [structured measurements](Profiling/2026-11-22-batched-billing.json).

Ordinary verification covers 723 distinct discovered cases with passing latest outcomes and no gaps. The initial four batches passed 721/723; a corrected restart fixture and its dependent stage passed the focused rerun, together with the strengthened after-write rollback scenario. Production DLL hashes match the broad run, rerun and restored build. Both ordinary/profiling builds are clean, and whitespace checks pass. See [the coverage record](Profiling/2026-11-22-billing-regression.json). No live data/configuration or agent-made Git commit is changed.

## Sustained economy stability, 2026-11-21

The two new opt-in sustained/restart stages passed on their first full-size run (about 26 minutes). The largest fixture processed 120 real payments across live and archived phases, 12 Coffer round trips, 12 saves and two full 355-bill monthly cutoffs, then restored funds, issuance, all 24 Coffers and exactly-once replay across three currencies after a real restart. Payment medians were 1.966 s live / 1.713 s archived, with no upward window-median drift; managed heap settled without runaway retained growth during this bounded run.

The material open finding is **monthly native server-queue pauses of about 7 minutes 2 seconds live / 6 minutes 33 seconds archived**. Correctness passed, but the user's acceptance of individual payment latency does not imply acceptance of these aggregate pauses. Billing work scheduling/publication batching needs discussion before closing this performance phase. See [the report](ECONOMY_SUSTAINED_STABILITY_2026-11-21.md) and [structured results](Profiling/2026-11-21-sustained-economy.json).

Batch-settlement semantics are now agreed: separate bill records/outcomes, full-or-unpaid amounts, preserved priority and held funds, no automatic netting, atomic publication/restoration of each batch and durable continuation before the next cutoff. These rules are design decisions only. Processing limits, pacing and interleaved-operation rules remain to be settled before implementation; see the report's decision register.

Fixture-only pilot corrections addressed a wrong block code, the server-ledger destination of upkeep and restored client capacity. The final pilot passed 2/2; the existing payment-stage pilot passed 1/1. Release builds are clean. Ordinary discovery remains 711; there are 39 opt-in cases. No production source, live data/configuration or agent-made commit changed. The earlier full 711-case regression is not repeated in this test-only iteration.

## Economy save preparation and full regression, 2026-11-21

Known register failures now restore an isolated copy of the last validated loaded or successfully published native payload. Exact loaded bytes are retained, candidates are promoted only after success, and uncertain outcomes/failed loads clear the snapshot. Both 64 MiB economy size checks remain, using counted UTF-8 serialization without full output arrays. Six detached copies, five validations and both pending/posted publications remain; save format, commands and configuration are unchanged.

All **711/711 ordinary cases passed**, including nine new cases, across four isolated batches with no missing/overlapping cases or fixture corrections. Both profiling cases passed six scales, eighteen captures and separate cold-data reconstruction checks. Near-limit controls improve about 13–16% live and 6–18% archived, with allocation reductions of 15.2%/9.8%. Retaining one additional world payload costs about 58.15 MiB live / 35.89 MiB archived in the largest fixtures. Cold in-process load/initialization medians are about 1.72/1.79 s; these are not fresh-engine or cold-disk measurements. See [the report](ECONOMY_SAVE_PREPARATION_2026-11-21.md) and [matched comparisons](Profiling/2026-11-21-save-preparation.json).

The final normal Release build has zero warnings/errors; discovery is 711 with profiling excluded. Restored production/test binary hashes match the full-suite binaries. Large-history payments still take seconds, and existing human/beta and combined billing-restart deferrals remain. No commit was made.

## Archive proof-checksum reuse, 2026-11-21

Verified archive receipts now share a private immutable witness across detached copies. Reuse compares every persisted proof field against the detached expected payload; changed or deserialized receipts take the full checksum path. Every structural/contextual validation remains. Save format, commands and transaction boundaries are unchanged.

All 140 selected regressions passed, including six new cases and four actual restart workflows. Both profiling cases passed six scales and eighteen captures, with no warmed receipt checksum recalculations and all five validation passes retained. Near-limit archived controls improve from 3.03–3.09 s to 1.82–2.21 s, with per-payment allocation falling about 26%. The separate 35,690-receipt probe observes 22.57 MiB additional retained managed memory. Smaller timing results are mixed; live history has no consistent gain. See [the report](ECONOMY_ARCHIVE_PROOF_REUSE_2026-11-21.md) and [matched comparisons](Profiling/2026-11-21-archive-proof-reuse.json).

The final normal Release build has zero warnings/errors. Ordinary discovery is 702 cases, with profiling excluded. The full ordinary suite was not repeated; no commit was made. Detached copies and world serialization remain major costs.

## Explicit full-economy copies, 2026-11-21

Whole-economy snapshots now use explicit detached copies of persisted fields rather than JSON round trips. Nested collections/records, IDs, coin templates, proof hashes, null shapes, transient reset and relevant serialization normalization/failure behavior are preserved. No format, command, validation or transaction boundary changes. A complete reflection-populated graph is compared against the legacy JSON path and checked for mutable aliases.

All 134 affected regression cases passed, including nine new cases and four actual restart workflows; both final profiling cases passed six scales and eighteen captures. Six copy calls remain with zero full-economy JSON serialization/deserialization stages. Near-limit live controls improve from 5.59–5.64 s to 2.27–2.28 s, archived from 4.90–4.93 s to 3.03–3.09 s; allocation falls around 61%/46%. Stored sizes/counts match the baseline. Receipt validation is now the largest measured archived cost; its reuse remains a separate design decision. See [the report](ECONOMY_EXPLICIT_COPIES_2026-11-21.md) and [structured comparisons](Profiling/2026-11-21-economy-deep-copies.json).

The final normal Release build has zero warnings/errors. Ordinary discovery is 696 cases, with profiling excluded. The full ordinary suite was not repeated; no commit was made.

## Scoped registry reads and UTF-8 publication, 2026-11-21

Payment replay checks now use immutable summaries/current published revision, territorial-only consumers copy only the outbox, and final world candidates serialize directly to UTF-8. Size guards, validation, rollback evidence, pending/posted publications, schema and commands are preserved. Normal payments record six economy copies and two snapshots instead of nine/three; five validations and two publications remain.

All 123 selected cases have passing latest outcomes, including eight new cases and four actual restart workflows. One old native fault fixture failed to inject its intended write failure; it now uses the existing call-site helper with explicit fault assertions, and its corrected case plus three neighboring checks passed 4/4. Both final profiling cases passed all six scales and eighteen captures. Near-limit latency improves another 24–25% live and 22–25% archived, with allocation reductions around 32%/28%. Serialized economy sizes/counts match the previous baseline; writes still take seconds at large history sizes. See [the report](ECONOMY_SCOPED_READS_ENCODING_2026-11-21.md) and [structured comparison](Profiling/2026-11-21-registry-read-encoding.json).

The final normal Release build has zero warnings/errors. Discovery is 687 ordinary cases, with profiling excluded. The full ordinary suite was not repeated; no commit was made.

## Economy write preparation, 2026-11-21

Economy candidates now copy the supplied replacement directly, avoiding an immediately discarded old-economy clone. Ledger reservation/inventory recovery and posted/held-tax completion checks use current scoped reads without whole-journal copies. Draft isolation, guard behavior, proof validation, pending/posted publications and world-save authority are preserved. No command or schema changed.

All 85 selected regressions passed, including twenty new cases and three genuine server-restart workflows. Both repeated profiling cases also passed across six history/state combinations and eighteen captures. Each payment now records nine economy copies rather than thirteen, and three snapshots rather than five; five validations and two publications remain. Near-limit control medians improve approximately 19–20% live and 22–25% archived, with allocation reductions around 24% and 23%. Writes still take seconds at large history sizes. See [the implementation/comparison report](ECONOMY_WRITE_PREPARATION_2026-11-21.md) and [structured comparisons](Profiling/2026-11-21-payment-write-refactor.json).

The final normal Release build has zero warnings/errors. Ordinary discovery is 679 cases, with profiling excluded. The entire ordinary suite was not repeated, and no commit was made.

## Payment write-stage profiling, 2026-11-21

Both final opt-in Atlas cases passed across live/archived histories at 1,000, 10,000 and 35,690 transfers, with eighteen instrumented captures and conservation/revision checks throughout. Near the limit, copy JSON serialization/deserialization accounts for about 83% of instrumented live-history payment time and 75% archived; archived receipt validation adds approximately 14–15%. Every capture records thirteen full economy copies, five validations and two publications. Native `StoreData` submission is small; it does not measure physical disk saving.

No production optimization, gameplay rule or persistent format changed. The proposed first refactor removes immediately discarded candidate economy copies and scopes ledger recovery reads while preserving existing commit/recovery boundaries. Remaining explicit-copy, territorial-read and immutable-proof validation options need review. See [the attribution report](PAYMENT_WRITE_STAGES_2026-11-21.md) and [structured captures](Profiling/2026-11-21-payment-stages.json). Normal Release discovery remains 659 cases with profiling excluded; the opt-in total is now 37, including the one-size pilot. The final normal build has zero warnings/errors.

## Registry benchmark, 2026-11-21

All twenty current registry stress cases have passing outcomes, with `Completed=true` case reports. They cover the nine agreed layout/currency combinations at 24/16 online players, live/archived/mixed history, 10,000 and near-limit history, nine isolated billing comparisons and ten retention waves. Three initial billing fixtures were replaced because restoring mod data did not rewind the native calendar. The final Release build is clean and normal discovery remains 659 cases, excluding all 34 opt-in profiling cases.

The largest matched 24-player case reduced live economy JSON from approximately 58.0 MiB to 35.7 MiB, while payment median fell from 10.12 s to 8.55 s and per-payment allocation remained approximately 3.23 GiB. Default archive passes near the limit took about 4.8–5.1 seconds. Ten thousand retained receipts alone produced a 2.58 s payment median. Scoped reads/Coffer refreshes remained fast; full-register write/validation, receipt growth and synchronous billing are the next review targets. No gameplay refactor/default change was made. See [the report](REGISTRY_BENCHMARK_2026-11-21.md) and [structured comparisons](Profiling/2026-11-21-registry.json).

## Economy history archival, 2026-11-21

Finalized transaction detail can be consolidated into immutable, world-scoped JSON batches. The server flushes, publishes and reads back each batch before replacing its full live records with compact operational receipts and a native-save checkpoint. Balances, attributed holdings and unresolved/recovery work remain authoritative in world data. Retained receipts preserve duplicate protection, fee/sale outcomes and tax settlement proof; audit commands resolve full detail on demand.

Settings default to 30 real days after finalization and batches of 256 records. Automatic sweeps drain a backlog one batch per minute, then wait 24 real hours. Administrator `/ledger archive info|preview|run` provides inspection and explicit batching. Archive files must accompany world backups for complete historical audit. Compact receipts still grow; current-state copying, synchronous saves and billing remain performance limitations. See [the operational guide](ECONOMY_HISTORY_ARCHIVE.md) and [implementation verification](ECONOMY_HISTORY_ARCHIVE_2026-11-21.md).

All 121 selected current cases have passing outcomes, including 22 new cases and an actual server restart with nonempty archive files. The normal Release build has zero warnings/errors; discovery contains 659 cases. The focused 1,000-transfer fixture reduced live JSON by 38.67%, from 1.71 MB to 1.05 MB. This targeted verification does not repeat the full suite or the previous fourteen profiling workloads.

## Source directories

| Directory | Contents |
|---|---|
| `Commands/` | API command registration, the single handler file, and argument parsing. |
| `Configuration/` | Shared first-run initialization and the seven canonical embedded JSON defaults. |
| `Documentation/` | Runtime guides, feature status and historical review records. |
| `Factions/` | Faction configuration, records, membership, ranks, hierarchy, charters and native groups. |
| `Economy/` | Ledgers and settlement, with `Currency/`, `Transactions/` and `Coffers/` subdirectories. |
| `Parcels/` | Parcel records, geometry, ownership, protection and land operations. |
| `Influence/` | SoIs, territory history and parcel governing authority. |
| `Taxation/` | Membership and parcel billing, collection, reminders and `Notebooks/`. |
| `Client/Coffers/` | Coffer dialog and layout. |
| `Shared/` | Recovery, confirmation previews, billing arithmetic and chat text. |
| `Properties/` | Assembly attributes. |

`SchreisSimpleFactionsModSystem.cs` remains at the project root as the mod entry point. The test project follows the same system groupings. Its common scenario helpers and failure injection live in `Shared/`. Source moves preserve namespaces and file contents.

Reorganization verification compared SHA-256 hashes for all 250 source files. The complete Release solution built with zero warnings and errors. All 521 existing test cases remained discoverable. `source-reorganization-smoke.trx` passed the command-registration scenario and all three currency-restart stages, 4/4.

## Scoped economy reads, 2026-11-21

The first performance refactor preserves native world-save storage and financial commit/recovery semantics. Indexed read contexts provide detached ledger records and immutable currency holdings, with cache invalidation on publication/load. Coffers share a context while rechecking live authority and rejecting stale holdings clicks. Catalogue fingerprints are cached against detached published configuration. The 250 ms safety listener and synchronous notifications remain.

All fourteen profiling cases passed again. Targeted correctness/profiling runs passed 72 executions covering 66 distinct cases, including six new regressions. The final normal Release solution builds with zero warnings/errors; ordinary discovery has 637 cases and excludes stress scenarios. See [the implementation and comparison report](SCOPED_ECONOMY_READS_2026-11-21.md). Large write candidates, synchronous billing and coordinated world-save segmentation remain follow-up work; no external economy database was introduced.

## Stress profiling, 2026-11-21

All fourteen opt-in profiling cases passed across the agreed nine workload combinations and focused history, geometry, mixed-currency and billing sweeps. Eight parcel-protection scenarios also passed. A null native-claim lookup discovered during the Coffer pilot was corrected and covered by a new regression. The final Release solution builds with zero warnings/errors; ordinary discovery contains 631 cases and excludes stress cases. The earlier full regression suite was not repeated for profiling.

The measurements identify full-register copying, frequent Coffer refreshes, retained journal growth and synchronous billing as the next performance discussion. No performance refactor or shipped default change was made. See [the profiling report](PERFORMANCE_PROFILING_2026-11-21.md) and [repeatable workload guide](PERFORMANCE_PROFILING.md). Existing human/client and combined billing-restart deferrals remain open.

## Project review and refactor, 2026-11-21

The project-wide review fixed faction/parcel names shadowing another record's stable ID, consolidated explicit configuration edits through flushed sibling-file replacement, reused one economy snapshot per currency-reference query, routed notebook issuance through shared faction authorization and extended package JSON validation to embedded defaults. Current guides now distinguish implemented features from historical proposals. Existing command names and save schemas are preserved. See [the review report](PROJECT_REVIEW_2026-11-21.md) for changes and follow-up decisions.

All **630 cases present at that review have passing outcomes**. Four non-overlapping complete-suite batches covered 143/160/168/159 cases; 628 passed initially. The two failed fixtures were corrected for asynchronous native ownership recovery and the already agreed uniform SoI fallback. `review-final-corrections.trx` passed 56/56 overlapping checks, including both corrections and all new naming/configuration cases. Coverage was checked against the complete discovered case list. Six cases were added and notebook recovery coverage was extended. The final Release solution build has zero warnings/errors, local Markdown links and whitespace checks pass, and isolated packaging validates/rejects JSON correctly while preserving older archives. The opt-in analyzer pass and remaining performance/release work are documented separately in the report.

Prior configuration work and documentation moves are preserved. No live save/configuration or Git commit was changed. The separately deferred billing restart scenario and real-client/multiplayer beta checks remain open.

## Configuration initialization and boilerplates, 2026-11-20

One shared initializer reads save/recovery evidence before generating missing settings. It runs after save data is available, ahead of feature configuration activation. Existing files are preserved; null/malformed files reject loading, and a missing file with retained mod state requires restoration. New files are staged completely and moved without replacement. Feature validators still control activation. Faction-type failed reloads retain active settings without overwriting operator edits.

Seven reviewed JSON resources under `Configuration/Defaults` are the sole source of generated values. They provide configurable settlement/region/association examples, consumed founding requirements, a working vanilla `gears` currency, enabled item-funded wilderness acquisition/expansion, existing economy choices, and conservative separation/audit settings. Optional recurring fees remain unconfigured. Runtime SoI defaults no longer special-case the name `province`; the example region explicitly configures reach 64. See [the configuration guide](CONFIGURATION.md).

The root runtime manifest was restored from `Documentation/modinfo.json` because the existing build/package pipeline requires `modinfo.json` at the project root. Other documentation remains in the user's new directory. Tests use an explicit independent profile and a shared helper that stages all configuration files for restart fixtures.

Verification covers 66 distinct targeted checks with passing latest outcomes. `configuration-final.trx` passed 26/26: all 25 new configuration cases and existing command registration. New coverage comprises 18 resource/filesystem/rule cases, four fresh-server cases and three actual restart stages. It verifies usable examples, preserved custom files, corrupt/unavailable saved state, retained external evidence, native load/reload rejection, missing catalogue protection on cold start and exact restoration of operator settings/funds followed by withdrawal. `configuration-regression-1.trx` passed 44/44, including representative currency/economy operations and their existing restart workflows. Earlier new-test compilation/fixture errors were corrected; the final reports contain passing coverage for every new case. Final Release solution build has zero warnings/errors and whitespace checks pass. The full suite was not repeated. Dedicated billing-schedule/restart work remains deferred by user request; no live user save/configuration or Git commit was changed.

## Diplomacy, 2026-11-20

Independent-faction Leaders/server administrators manage symmetric alliances, hostility and peace. Settlements inherit the topmost faction's diplomacy obligatorily across both trees; affiliations do not transmit diplomacy to Associations. Seven-real-day proposals revalidate consent and expire or cancel on relevant changes. Joining cannot erase hostility without mutual peace. Optional automatic secession and traitor-hosting hostility default off; tagged-parent departures are exempt, and hosting that creates hostility requires current receiving-root approval. All diplomatic changes share the faction save and existing audit.

Ally/enemy parcel interaction rules occupy the agreed tier between affiliation and individual references. Alliances qualify foreign establishment; enemies require scoped top-level exceptions, and old ordinary grants cannot bypass that restriction. Existing parcel ownership and player establishment policy remain unchanged. Commands, global switches, persistence rules and coverage are in [FACTION-DIPLOMACY.md](FACTION-DIPLOMACY.md).

Verification covers 54 distinct targeted checks with passing latest outcomes. `diplomacy-final-2.trx` passed 22/22: all 20 new diplomacy cases, existing command registration and the corrected affiliation leadership-change scenario. New coverage comprises nine pure rule/validation cases, seven fresh-world diplomacy/recovery scenarios, two territorial integration scenarios and two genuine server-restart stages. `diplomacy-regression-1.trx` passed the other 32 existing cases plus registration; its affiliation timing failure passed on the final rerun after waiting for native ownership recovery. Existing coverage includes admission, separation, affiliations, shared authorization, parcel relationship access and establishment grants. Initial new-fixture failures were corrected for minimum faction-name length and configured parent-type compatibility. No gameplay restriction was relaxed to satisfy a fixture. The full suite was not repeated. Final Release solution build completed with zero warnings/errors, and whitespace checks passed. Graphical-client and wider multiplayer beta checks remain deferred; no live user save/configuration or Git commit was changed.

## Admission policies, 2026-11-19

Faction records support invitation-only, open and application-based direct player admission, using one membership commit path. Only Leaders/server administrators configure policy. Faction types supply founding defaults. Separate permissions govern application viewing/approval/rejection and admission blocking/unblocking; new `manageApplications` and `manageAdmissionBlocks` aliases expand to those explicit grants. Existing bundles retain their original membership.

Applications default to seven real days, preserve submitted expiry, reserve no member slots and grant no benefits before approval. Applicants can inspect or withdraw their request. Mode changes away from application-based admission cancel pending requests; successful admission resolves a pending request. Explicit blocks preserve existing memberships and inherited access. Kicks save temporary restrictions with roster changes, defaulting to 24 real hours; zero disables new restrictions. Kickdown uses each affected faction's own setting. The faction register guards all new direct grants. Compulsory Mutiny has a scoped, recorded exception for forced ownership and required parent standing, retaining the restrictions for future ordinary admissions. See [the admission guide](FACTION-ADMISSION.md) for commands and lifecycle details.

Release verification covers 83 distinct cases with passing latest outcomes across `admission-verification-1.trx` through `admission-verification-4.trx` and `admission-final-1.trx` through `admission-final-4.trx`. The final reports pass 16/16, 2/2, 2/2 and 4/4 respectively. New coverage comprises six rule tests, eight fresh-world admission scenarios and two genuine server-restart stages. Existing coverage includes rank safety, invitations, kick/kickdown, child-leader floors, recovery, ownership, separation/Mutiny, command registration and membership-tax integration. The Mutiny case now checks both blocked ownership and required parent standing. Initial fixture failures were corrected for a pre-existing required JSON field, assertion wording, synthetic player names exceeding the game's length limit, post-kick readmission and post-transfer recovery timing. The full suite was not repeated. The final Release solution builds with zero warnings and errors.

## Shared billing calendar, 2026-11-17

`Shared/BillingSchedule.cs` supplies the monthly calendar rules used by parcel taxes/general parcel maintenance, membership dues and SoI upkeep. It calculates cutoffs and first openings, advances by the configured interval, skips past a calendar threshold while retaining cadence, and validates saved schedule cursors. Parcel schedules retain their additional anchor validation. The former `ParcelTaxSchedule` type is now named `BillingSchedule`; persisted schedule fields remain `Months` and `Day`, and feature-owned policy/cycle records retain their existing shapes.

Features still determine eligible subjects, assessed amounts, cycle closure reasons, unpaid obligations and consequences for nonpayment. Parcel and membership policy replacements supply their existing running-cycle due dates to the common opening calculation. SoI upkeep retains its faction-type schedule and per-SoI cycle rules. The existing central coordinator continues chronological cutoff processing, collection, influence suspension and durable catch-up recovery. Calendar observation and feature-specific jump/rewind handling remain with their current owners. Commands and configuration syntax are unchanged.

Verification passed 51/51 targeted checks in Release. `billing-calendar-regression-1.trx` passed 32/32 calculation, validation, serialization and clock cases. `billing-calendar-regression-2.trx` passed 15/15 Atlas scenarios for aligned schedules, snapshotted rates after reload, native calendar progression, jumps/rewinds, interrupted chronological catch-up, membership dues, parcel maintenance and SoI financial ordering. `billing-calendar-regression-3.trx` passed all four stages in the existing parcel-tax and influence restart workflows. New coverage consists of 16 unit cases and `SharedBillingCalendarAlignsAllThreeFeaturesAndPreservesRunningRatesAfterReload`. Saved JSON round-trip checks cover all three policy record types. One initial new-unit assertion used an incorrect expected zero-based month; the corrected case passes in regression-1. The complete suite was not repeated.

## Faction authorization and permission aliases, 2026-11-17

`Factions/FactionAuthorization.cs` supplies shared Leader/administrator and direct-rank permission checks, plus ordinary-write availability checks for pending removal, ownership recovery and membership recovery. Faction register commits reject changes to locked faction records. Explicit recovery completion is scoped to its target faction. Normalization preserves other locked records, so expired approval cleanup cannot block unrelated financial or faction writes. Authorized inspection and synchronization/recovery commands remain available. Parcel-specific management rules, delegated rank limits and background financial settlement keep their own checks.

`Factions/FactionPermissionAliases.cs` expands seven fixed, case-insensitive bundles when configuring ranks. `manageMembers`, `manageRankAssignments`, `manageFactionDetails`, `manageLedger`, `manageSOI`, `manageEstablishment` and `manageTaxes` save individual permissions. Disabling a bundle removes all its members, including individually granted permissions. `ReadAudit` remains separate. Bundles confer no rank-editing or structural powers and do not populate assignable-rank lists. The existing SoI resolver delegates to the shared catalogue. See [the rank guide](FACTION-RANKS.md#permission-aliases) for exact membership and command examples.

The final Release solution builds with zero warnings and errors. `faction-authorization-final-1.trx` through `faction-authorization-final-4.trx` pass 26/26, 15/15, 7/7 and 14/14 checks respectively, 62 total. Coverage includes 11 new unit cases and three new Atlas scenarios for exact bundle expansion, revocation, entry-rank safety, delegated assignment limits, inspection and ordinary-write authorization during recovery, scoped recovery completion, and unrelated writes after approval expiry. Existing coverage exercises leadership, child-leader policies, separation/Mutiny, native synchronization retries, three real restart stages, tax administration, territorial authorization, Coffer commands and treasury dissolution. Earlier `faction-authorization-regression-2.trx` passed 29/29 economy/parcel-policy checks, including their restart scenarios. These reports cover 89 distinct passing cases. `faction-authorization-expiry-final.trx` additionally passes the isolated expiry scenario after making its fixture independent of automatic synchronization. Restart and separation fixtures now wait for native ownership recovery before issuing ordinary changes. Initial failures from those older timing assumptions are covered by the successful final runs.

## Shared parcel selection, 2026-11-17

`Parcels/ParcelBoundarySelection.cs` supplies copied corner coordinates, stable temporary subplot IDs, inclusive X/Z rectangles, batch area, add/remove/discard operations and validation before adding a rectangle. Wilderness acquisition and expansion use this shared state. The administrative `/parcel addsubplot` workflow uses the same corner handling. Feature services retain ownership, permissions, fees, jurisdiction checks, preview invalidation, registration and payment.

Invalid end coordinates remain inspectable and can be corrected. A failed validation preserves both pending corners and the previously selected plots. Acquisition and expansion maintain independent selections for each player. Editing one selection invalidates its own preview.

The Release solution built with zero warnings and errors. `parcel-selection-regression-1.trx`, `parcel-selection-regression-2.trx` and `parcel-selection-regression-3.trx` passed 23/23, 21/21 and 12/12 checks respectively. These 56 checks include five new unit tests and one new Atlas scenario interleaving acquisition and expansion. They cover copied coordinates, inclusive area, stable IDs, correction after rejection, competing players, fee and permission revalidation, scoped governing-faction grants, native rollback and parcel/payment server restarts.

## Shared preview handling, 2026-11-17

`Shared/PreviewStore.cs` consolidates transient preview storage, token generation, caller matching, expiration and cleanup. Each feature retains its typed preview data, target scope, world-state validation and consumption timing. Separation keeps its five-minute confirmation after a rejected save. Completed payment confirmations continue to resolve through the transaction register. Acquisition and expansion retain their selection-bound preview state and use the shared token/expiry checks.

The Release solution built with zero warnings and errors. `preview-shared-regression-1.trx`, `preview-shared-regression-2.trx` and `preview-shared-regression-3.trx` passed 20/20, 33/33 and 14/14 checks respectively. These 67 checks include five new unit tests and 62 Atlas scenarios covering caller/token matching, exact expiry, replacement and cleanup, cross-operation isolation, separation save-failure retry, stale permissions and world state, and currency restart/replay. The broader suite's earlier full-run results are recorded below.

## Shared transaction review, 2026-11-17

All active currency movement paths post through the shared transaction register. Reviewed paths cover carried payments, ledger transfers and charges, deposits and withdrawals, Coffer movements and acquisition, administrative adjustments, denomination conversions, parcel acquisition and sales, faction and SoI founding, relocation, recurring taxes and upkeep, held-fund delivery and refunds, and faction fund disposal. The inventory journal retains slot images and recovery receipts for inventory-backed operations. Faction and SoI operations that share the faction world register save their posting with the gameplay action.

Parcel sale proceeds now have one ledger delivery route. The legacy sale switch, automatic inventory collection on login and `/currency collect` command have been removed. Saved credits require ledger delivery. Old inventory-delivery credits and payout journals require a fresh development world, following the agreed decision to omit migration during closed development.

The Release mod and test projects built successfully. The four complete-suite reports `transaction-audit-full-1.trx` through `transaction-audit-full-4.trx` cover 521 cases, with 514 passing on the first run. Seven failed fixtures were corrected for missed JIT-sensitive fault hooks, deliberately injected diagnostics, idempotent confirmation results and current parcel authority/schema data. `transaction-audit-followup.trx` passed 33/33 affected and adjacent checks. Every current case has a passing outcome across these reports. The focused sale/payment run `transaction-parcel-ledger-focused.trx` passed 31/31, including two genuine server restarts and exactly-once offline seller settlement.

## Compatibility

Supported and verified game/API baseline: **Vintage Story 1.22.7**, with the existing .NET 10 build and Atlas 0.16.1 test environment. `modinfo.json` declares game dependency `1.22.7`. That dependency is a minimum accepted by the loader, not an exact-version lock or evidence that all later releases work. Older versions are unsupported. Test each newer version before expanding the documented support statement.

## Implemented scope

| Area | Implemented behavior | Documentation and verification |
|---|---|---|
| Factions | Stable records, native group synchronization, hierarchy/affiliations, membership, admission policies/applications/blocks, configurable ranks, promotion, child-leader floors, ownership changes, separation/secession and audit. | [Ranks](FACTION-RANKS.md), [admission](FACTION-ADMISSION.md), [membership](MEMBER-MANAGEMENT.md), [inspection](FACTION-INSPECTION.md), [affiliations](FACTION-AFFILIATIONS.md), [separation](FACTION-SEPARATION.md); Atlas faction, rank, promotion, governance and restart scenarios. |
| Currency | Item catalogue and capture presets, base-unit prices/names, bounded exact selection with overpayment/change fallback, online direct payments and guarded inventory planning. | [Currency](CURRENCY.md); math/formatter/catalogue tests and Atlas currency/payment/founding scenarios and restart stages. Actual Coinage rendering remains unverified. |
| Economy | Journal by default for fresh worlds, saved legacy-backend selection, multi-currency ledgers, offline payments, recoverable linked Coffers, animated lid, catalogue edits and fund disposal. | [Economy](ECONOMY.md), [Coffer design](COFFER_DESIGN.md), [backups and recovery](CONFIGURATION.md#unexpected-server-stops). |
| Parcel records | Inclusive X/Z subplots, connectivity and holes, stable IDs, full-height native protection, saved drafts and confirmed administrator draft discard. | [Foundation](PARCELS.md); geometry, protection, draft and restart scenarios. |
| Parcel ownership/access | Personal or faction ownership; copied policies; interaction rules by rank, hierarchy, direct affiliation, diplomacy and individual; explicit direct-member management delegation; shared transfers and current Leader access. | [Policies](PARCEL_POLICIES.md), [access](PARCEL_ACCESS_RULES.md); policy, relationship, ownership and restart scenarios. |
| Land lifecycle | Administrator-listed unowned purchases, wilderness acquisition, independent expansion requirements, whole-subplot/parcel release, whole-subplot subdivision and same-owner assembly. | [Purchases](PARCEL_PURCHASES.md), [wilderness](PARCEL_WILDERNESS.md), [boundaries](PARCEL_BOUNDARIES.md), [subdivision](PARCEL_SUBDIVISION.md), [assembly](PARCEL_ASSEMBLY.md); workflow and restart scenarios. |
| Gifts and sales | Recipient-approved gifts; player/faction sales; offline seller ledger proceeds; explicit ledger-funded parcel payments; retained transaction audit. Direct `/currency pay` remains online-only. | [Gifts](PARCEL_GIFTS.md), [sales/ledger](PARCEL_SALES_LEDGER.md); gift, sale, ledger privacy/recovery and restart scenarios. |
| Reference documents | Multiple parcel parchment copies, current/outdated/deleted status, shared `@held` lookup, and typed Blank Charters for independent founding. | [Documents](PARCEL_DOCUMENTS.md), [Blank Charter](#blank-charter). |
| Territory display and markers | In-world previews, parcel boundary toggle, lockable Parcel Markers with linked tooltips, and Parcel/SoI layers with client settings on the world map and minimap. | [Parcel guide](PARCELS.md#boundary-visualization-and-markers), [manual checklist](COMMAND-TEST-CHECKLIST.md#parcels). |
| Server mod API | Immutable world views, bounded custom faction data, and mod-managed grants. | [Integration API](MOD_API.md). |
| SoI foundation | Stable faction-owned square records, owned-count scaling, membership preflight, grants, marker/support validation, preview/confirmation, explicit permissions, multi-currency payments, age migration and confirmed dissolution cleanup. | [Foundation guide](SOI_FOUNDATION.md); unit/Atlas, fault and actual restart scenarios. |
| SoI maintenance | Effective full-member capacity, continuous UTC grace, event/login notices, newest-founded forced disabling, selected reactivation, inspection, verified shortage history and schema-1 component upgrade. | [Maintenance guide](SOI_MAINTENANCE.md); unit/Atlas, known/uncertain write faults and actual restart cases. |
| SoI upkeep | Per-type fees, income before faction tax settlement, financial suspension, automatic reactivation and treasury audit. | [Fees and suspension](SOI_MAINTENANCE.md#recurring-fees-and-financial-suspension). |
| Territorial authority/establishment | Durable union coverage and spatial history, ordered authority resolution, owner tie choice, jurisdiction-safe restructuring, governing policy and grant-only scoped admission. | [Authority guide](SOI_AUTHORITY.md); 140 distinct targeted cases with passing latest outcomes across unit/Atlas, fault and actual restart selections. |
| Parcel taxation | Shared in-game billing schedules, parcel-based obligations, debt disclosures and lifecycle adjustments, payer reminders, automatic ledger collection, manual payment, held-fund recovery, creditor forgiveness and dissolution, and live tax notebooks. | [Tax guide](TAX_OBLIGATION_SPECIFICATION.md), [command reference](COMMAND-SYNTAX.md#parcel-taxation), [milestone verification](SOI_TAX_IMPLEMENTATION_REVIEW.md#parcel-taxation-verification). |
| Membership taxation | Faction dues for direct full members, exact-rank overrides, independent schedules, shared administration permissions and log scopes, and priority over parcel taxes in automatic collection. | [Membership dues](TAX_OBLIGATION_SPECIFICATION.md#membership-basis), [command reference](COMMAND-SYNTAX.md#membership-taxes). |
| Global parcel maintenance | Optional server-wide maintenance for owned parcels lacking active territorial taxation, with shared parcel debt rules and treasury receipts. | [Maintenance rules](TAX_OBLIGATION_SPECIFICATION.md#8-global-parcel-maintenance), [commands](COMMAND-SYNTAX.md#global-parcel-maintenance). |
| Failure handling | Changed-slot writes, known-image rollback, typed uncertain outcomes, verified world-register restoration, founding evidence checks, review journals and conservative blocking. | [Currency recovery](CURRENCY.md), [parcel persistence](PARCELS.md), [sales recovery](PARCEL_SALES_LEDGER.md); injected before/after-write, failed rollback and contradictory-evidence regressions. |

## Deferred work and verification limits

SoI upkeep verification: **70 distinct checks** have passing outcomes across the combined Release regression (`influence-upkeep-regression.trx`) and the targeted Debug rerun (`influence-upkeep-verified.trx`). The sole original failure was a parcel-maintenance fixture whose unpaid faction bill now correctly suspended its SoI. The funded fixture passed on rerun. New scenarios cover reciprocal tax settlement, tax suspension without upkeep enabled, founding-order fees, manual settlement, waiver on deletion, and daily delivery of previously held upkeep. A dedicated upkeep world restart and real-client notice verification remain open.

Global parcel maintenance verification: **55/55** combined maintenance, parcel-tax and membership-tax checks passed in Release (`parcel-maintenance-tax-regression.trx`). New checks cover policy transitions in both directions, governing-faction exemption, cutoff precedence, treasury collection, reminders, and parcel register reload. Full maintenance world restart and real-client checks remain on the beta checklist.

Membership taxation verification: all **51 distinct tax checks** have passing outcomes across `membership-tax-regression.trx` and `membership-tax-restart-verified.trx`. The combined run passed 49 checks, including the three new membership scenarios. Its two parcel-tax restart stages passed on rerun after the fixture path was anchored to the test assembly. The membership scenarios cover rank snapshots, Initiate exclusion, combined reminders, membership-first collection, manual payment, departure, combined log and notebook scope, and dissolution with held funds. Membership register reload is covered. The two-stage world-restart scenario exercises parcel-tax payment recovery.

The shared initializer and functional JSON boilerplates are implemented; see [CONFIGURATION.md](CONFIGURATION.md). Final gameplay balancing remains separate. Dedicated billing-schedule/restart verification remains deferred by user request.

- Coffer crafting and automation, penalties, and interest remain deferred. Verify the custom Coffer's lid, marker tooltips, and map settings with real clients using the manual checklist. Automatic tax and upkeep collection uses the liable owner's ledger and requires full payment.
- Diplomacy/ally/enemy conditions are implemented; secession fines and annexation remain future features. Existing hierarchy and direct affiliations are implemented.
- Parcel sale proceeds settle in full to stored ledgers. Manual verification of the missing-protection repair service is deferred until further parcel development, by agreement.
- Additional dimensions, polygon selection and selective-area release are deferred. Current land is in dimension 0, built from connected rectangular subplots; release uses whole subplots or the whole parcel.
- Automatic native force repair and arbitrary journal reconciliation are not implemented. Administrators inspect uncertainty and reconcile consistent backups/evidence; a restart is not a blanket instruction to clear a review.
- Real-player multiplayer, door interaction, parchment appearance, external Coinage item design rendering/database behavior and broader beta gameplay remain deferred by agreement. Atlas dummy players and server restarts validate code paths without replacing those checks.
- No claim of universal atomicity across process termination, external mod mutations or independently restored world/player/journal backups is made. Keep those backups consistent.

The coordinated review batch adds 24 checks. Combined full-suite/focused-rerun reports verify 291 distinct cases with passing outcomes; Debug/Release production and test-project Debug builds have no warnings or errors. Exact run counts, the six updated recovery-type assertions and report filenames are recorded in [the review register](PARCEL_MILESTONE_REVIEW.md).


Economy milestone verification (2026-10-27): **315 distinct checks have passing outcomes**, including **24 economy checks**. `economy-full-regression.trx` ran all 315 (308 passed, seven legacy restart-fixture failures because generated economy configuration was omitted). The fixtures now preserve that configuration; `economy-final-verification.trx` reran the affected restart classes plus all economy checks, **39/39 passed**, including the final personal-history privacy regression. No failed full-run case remains uncovered. Reports are under the test project's `TestResults/`. Debug production/test and Release production builds have no warnings or errors. Coffer client rendering and real-player interaction remain manual beta checks; server packets, authorization, relocation and actual world restarts were exercised automatically.


Numeric catalogue IDs and inspection follow-up (2026-10-27): `/currency info` now uses a currency summary and spaced item records in catalogue order, with distinct Catalogue ID/Item Code labels and differing attribute selections retained. Catalogue schema 2 assigns stable per-currency numeric IDs and migrates legacy references without converting stored coins. The original configuration is backed up once; historical audit/credit/journal snapshots keep their old IDs. `currency-numeric-final.trx` passed **83/83** currency/economy/parcel-financial checks; `currency-numeric-safety.trx` passed **19/19** final migration/reuse checks after the saved-reference consistency guard was added. Together they verify **84 distinct passing cases**. Actual restart coverage includes frozen holdings, exact templates/group IDs, Coffer links, pending journal recovery and a valid dissolution approval. Debug/test and Release builds have no warnings or errors. The earlier full-suite milestone results above are historical; the entire suite was not repeated for this follow-up.


Coffer manual feedback and presentation follow-up (2026-10-27): the user confirmed command deposits and incompatible-item rejection, unassigned block acquisition/placement/breaking and drops, assignment checks/binding, bound inventory quantities/base-unit balance, native-style stack interaction and persistence after world restart. Assigned-block relocation and real-player multiplayer remain covered by Atlas rather than this specific manual report. The user reported title/background mismatch, clipped close control, missing content padding and off-centre page text. The layout now uses one outer frame with a full-size background/title bar, inset content and explicitly centred page text; layout dimensions live in `Client/Coffers/CofferDialogLayout.cs`. The user subsequently confirmed that the revised window looks much better and that the full redirect message appears. `COFFER_DESIGN.md` explains the C# window and JSON model/texture/bounding-box structure.

The same report identified raw ledger-help placeholders being interpreted as VTML and a literal `&apos;` in Coffer errors. Plain-text escaping is now shared across ledger/Coffer messages and currency inspection; help is escaped, literal quotes are retained, and invalid ledger commands return a concise correction. `coffer-layout-chat-verified.trx` passed 19/19 checks, including four native-bounds GUI scales, repeated help/error parsing, actual Coffer rejection messages, quote escaping, existing private Coffer transfers and currency formatting cases. Debug/test and Release builds are clean. Earlier geometry-test runs needed a native empty root and nonzero GUI scale in the headless fixture; those fixture issues are corrected in the passing report.

The follow-up log identifies parcel `test` (`d35ecb9d7895430b803c4d77211c40cc`) as registered/unowned with intact geometry but missing native protection. The cause of the missing claim remains unknown. An explicit administrator `/parcel repair` preview/confirmation workflow now restores missing claims only, with overlap checks, current-access validation and a persistent audit. Existing, altered or duplicate claims and unresolved recovery faults reject. Automatic reconciliation still does not recreate previously linked missing claims. No live-world data was edited during this implementation.


Missing native protection repair verification (2026-10-27): **22 distinct cases have passing outcomes** across targeted runs. `parcel-repair-final.trx` passed all seven existing native-protection scenarios and eight repair/restart cases; its remaining restart case failed because the fixture omitted generated economy configuration and used a player name longer than the engine limit. After correcting the fixture, `parcel-repair-verified.trx` passed **15/15**, including both actual restart stages, eight repair scenarios, two audit compatibility/validation tests and three existing access/register-recovery regressions. All failed cases from the earlier run are covered by passing reruns. The complete suite was not repeated. The repaired claim and audit persist after restart; whole-parcel release removes land records/protection while preserving only audit identity. The user's live world remains for manual verification with `/parcel repair test`, its displayed confirmation, and `/parcel info test` after save/restart.


Ledger-funded parcel integration verification (2026-10-27): **60 distinct targeted checks have passing outcomes**. `parcel-payments-verification.trx` ran 54 checks (53 passed; the administrator reconciliation command was incorrectly registered as a native subcommand beneath the existing options parser). The command now uses the ledger parser's dispatch. `parcel-payments-final.trx` passed **16/16**, covering all new payment/restart/compatibility cases, the corrected actual command/payout-marker failure scenario and three existing register/access recovery regressions. The two reports cover all 60 cases; no failed case remains without a passing rerun. Debug/test and Release production builds are clean. The complete suite was not repeated. Tests cover explicit source selection without fallback, confirmation-time permissions/funds, faction funding of personal ownership, carried requirements with ledger fees, offline player/faction proceeds, exact-once delivery, actual server restarts, legacy inventory credits and injected failures. Human verification of native protection repair remains deferred until further parcel development, as agreed. No live-world data or Git commits were changed by this integration.


SoI foundation verification (2026-10-28): **130 distinct checks have passing outcomes** in the scoped combined reports. `influence-final-regression.trx` passed **124/124**, covering SoI foundation plus affected economy/currency, parcel-payment, fault/recovery, actual restart and schema-2–7 migration paths. Following final SoI configuration/evidence/audit refinements, `influence-final-foundation.trx` passed **48/48** (46 SoI cases and two existing faction-audit regressions). Their union is 130; this is not a complete-suite rerun. The final focused report includes the added required-rule-type checks, retained foundation/grant links, before/after relocation audit, faction-owned origin eligibility and private retained history. Debug/Release production and Debug test-project builds are clean. Real-client marker targeting/rendering and multiplayer beta verification remain unperformed; no live world or configuration was modified.


SoI maintenance verification (2026-10-29): **102 distinct scoped checks have passing outcomes**. `influence-maintenance-initial.trx` passed 16/16; `influence-maintenance-foundation.trx` passed 67/67, including 21 new maintenance cases/stages (10 pure capacity cases, nine lifecycle/notification/migration/fault scenarios and two actual restart stages). `influence-maintenance-regression.trx` passed **102/102**, covering all SoI cases plus affected rank, promotion, child-leader, separation, migration and treasury/restart paths. Following the shared capacity-helper refinement and stronger calendar/rank/configuration assertions, `influence-maintenance-final-events.trx` passed **4/4**, including those final checks and the saved-shortage seed stage. These are overlapping scoped reports, not a complete-suite rerun. Debug/Release production and Debug test-project builds are clean. Isolated tests advance the game calendar and inject UTC clocks without changing the computer clock or live user data. No issue required new human testing; existing real-client/multiplayer beta deferrals remain.


Authority/establishment implementation review prepared 2026-10-29: [SOI_AUTHORITY_IMPLEMENTATION_REVIEW.md](SOI_AUTHORITY_IMPLEMENTATION_REVIEW.md) consolidates the reviewed jurisdiction, tie-choice, foreign-eligibility and grant-only rules, proposed commands/settings and the required cross-register recovery work. It does not implement them. Legacy initial influence tracking and initial neutral classification remain approval points. No runtime code or tests changed during this review.
