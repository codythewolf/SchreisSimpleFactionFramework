# Stress profiling results — 2026-11-21

All **14 profiling scenarios passed**, together with **eight parcel-protection regression scenarios**. Two final TRX runs contain 23 passing executions, with one regression executed in both runs. The ordinary Release solution builds with zero warnings/errors. Normal discovery contains 631 cases and excludes all profiling scenarios. The previously completed 630-case regression suite was not repeated for this profiling task.

The main finding is the cost of copying and persisting retained transaction history through unrelated reads and frequent Coffer checks. The measurements justify addressing that cost before adding more economy features. No performance optimizations were applied during this run.

## Environment and evidence

- Vintage Story 1.22.7, Atlas 0.16.1, .NET 10.0.14, SDK 10.0.403; Release builds, workstation GC.
- Intel Core i7-8700K, six cores/twelve logical processors, approximately 32 GiB installed RAM; Windows.
- Baseline commit `eb47d661af4f930ac9ac2e93c0ea5eb628515631`, plus the profiling harness and native-lookup correction described below.
- [Workload definitions, method and limitations](PERFORMANCE_PROFILING.md).
- [Saved structured measurement summary](Profiling/2026-11-21-summary.json), including per-workload median/p95/maximum, allocation and GC observations, actual fixture sizes, and register submission counters.
- Detailed raw samples, progress and captured output for this run: `C:\Users\Schrei\Documents\Codex\work\stress-profiling-2026-11-21\final`.
- Test reports: sibling test project `TestResults/profiling-matrix.trx` (10/10) and `TestResults/profiling-focus.trx` (13/13).

These are service-level wall-time/allocation measurements in an embedded server. They are not a sampled CPU trace, heap-retention study, rendered-client test or supported-player-capacity certification. Background work and the fixed 24-then-16 phase order affect comparisons. Billing results are single observations; repeated operations have only three or seven samples. The report retains those limits rather than treating the upper sample as a reliable production p95.

## Nine-case matrix

All cases have 64 known players and run both 24-online and 16-online phases. Table timings are median milliseconds from the 24-online phase. The history begins with 1,000 synthetic retained transfers; setup, warmups and measured actions add real transactions. The three currency profiles contain one, three and ten total item definitions respectively.

| Layout | Currency profile | Factions | Parcels / subplots | SoIs | Ledger payment, no viewers | Refresh 24 unchanged Coffers | Payment with 24 viewers |
|---|---:|---:|---:|---:|---:|---:|---:|
| Three residence trees + associations | 1 | 43 | 326 / 820 | 103 | 368 | 1,406 | 3,401 |
| Three residence trees + associations | 2 | 43 | 326 / 820 | 103 | 389 | 1,585 | 3,641 |
| Three residence trees + associations | 3 | 43 | 326 / 820 | 103 | 552 | 1,948 | 4,476 |
| Independent settlements + associations | 1 | 24 | 280 / 683 | 98 | 350 | 1,398 | 3,244 |
| Independent settlements + associations | 2 | 24 | 280 / 683 | 98 | 422 | 1,546 | 3,506 |
| Independent settlements + associations | 3 | 24 | 280 / 683 | 98 | 420 | 1,754 | 3,953 |
| One wide residence tree | 1 | 21 | 208 / 492 | 41 | 317 | 1,466 | 3,288 |
| One wide residence tree | 2 | 21 | 208 / 492 | 41 | 461 | 1,575 | 3,388 |
| One wide residence tree | 3 | 21 | 208 / 492 | 41 | 440 | 1,831 | 4,113 |

Refreshing eight unchanged Coffers took approximately 403–631 ms at the median. The 24-viewer refreshes allocated approximately 648–887 MiB per operation despite sending no replacement packets. The production listener is scheduled every 250 ms; these measured refresh costs exceed that interval substantially. Active payments with 24 views allocated approximately 1.4–2.0 GiB per operation.

Ordinary ledger inspection took approximately 60–99 ms. Unchanged territorial reconciliation took approximately 16–34 ms. Membership maintenance checks took approximately 27–48 ms. Membership-model construction and unchanged native-group reconciliation were comparatively small. Initial native-group projection and later membership churn were outside the timed reconciliation samples.

A separate instrumented pass observed **two world-register submissions per ledger payment**, with approximately 4–5 MiB of candidate bytes at this history size. These are logical register submissions, not physical disk write or flush measurements. Ledger inspection and unchanged authority checks submitted no register writes.

## Focused sweeps

`Focus01_HistoryGeometry` passed all geometry, conservation and storage-guard assertions.

| Retained synthetic transfers | Actual transactions after payments | Economy register bytes before samples | Economy snapshot median | Ledger inspection median | Ledger payment median | Payment allocated bytes |
|---:|---:|---:|---:|---:|---:|---:|
| 10,000 | 10,007 | 17,022,651 | 162 ms | 818 ms | 3,748 ms | 1,447,903,016 |
| 36,958 | 36,969 | 60,826,765 (~58 MiB) | 606 ms | 3,260 ms | 13,084 ms | 4,993,608,056 |

The oversized candidate was 71,320,231 bytes. The existing 64 MiB safeguard rejected it without changing the economy revision. This verifies the safeguard; it also demonstrates why a growing audit history cannot remain inexpensive in every current-state read indefinitely.

The geometry sweep validated **326 parcels, 5,216 subplots and 326 holes** in a detached model fixture. Validation took 146 ms at the median and a complete authority rebuild took 97 ms, allocating approximately 193 MiB and 168 MiB respectively. This exercises geometry/authority algorithms; it does not time 5,216 native claim-area insertions or player boundary commands.

`Focus05_MixedCurrencyPayments` assigned eight Coffers to each of three currencies. All three payment paths conserved value. Payments of 1 single-currency unit, 13 coin units and 137 dollar units took approximately 449–513 ms without viewers and 4.23–4.26 seconds with 24 mixed viewers. The six-denomination currency therefore exercises its own payment path in addition to contributing data to the main matrix.

## Monthly billing

`Focus02_BillingPaid`, `Focus03_BillingInsufficient` and `Focus04_BillingHeld` use the 21-faction layout, 64 known players and 24 online players. The real calendar in this fixture has nine days per month. Opening day 45 and due day 54 produce **84 membership bills, 74 parcel bills and 41 upkeep bills** together. Only the 74 parcels covered by the enabled governing tax policy are parcel-taxed. This is a focused billing case, not a maximum-taxability test of every matrix parcel.

| Outcome | Cutoff duration | Funded payments | Held payments before unfreeze | Inactive SoIs before unfreeze |
|---|---:|---:|---:|---:|
| Funded | 50.76 s | 199 | 0 | 0 |
| Insufficient funds | 3.28 s | 0 | 0 | 41 |
| Frozen creditor | 49.83 s | 194 | 79 | 5 |

Unfreezing the creditor delivered all held payments in 18.46 seconds. Its five unfunded upkeep charges were retained at the recorded pre-unfreeze observation. The test verifies held delivery; it does not add a claim about the exact tick when every financial suspension subsequently clears.

The funded cutoff allocated approximately 20.3 GiB on the measured thread over its execution. That is allocation volume during the operation, not retained memory. The synchronous duration makes bounded billing work an explicit follow-up even though financial assertions pass. Restart during a combined cutoff, real client responsiveness and broader human multiplayer checks remain separately deferred.

## Error found and corrected

Native claim lookup can return `null` at a wilderness coordinate. `ParcelService.CheckOwnerAccess` called `Any` on that result, generating repeated native access-hook errors during the initial Coffer pilot. Both affected checks now handle an empty result. Existing native denials remain unchanged.

`UnloadedWildernessClaimLookupsPreserveAccessWithAndWithoutLoadedParcelData` verifies the native result and exercises loaded/unloaded parcel-service states. All eight parcel-protection scenarios passed. Measurements from the error-producing pilot were discarded; the final matrix uses the correction and ordinary player privileges.

## Recommended discussion before implementation

1. **Scoped reads and one shared Coffer refresh snapshot.** `EconomyService.Ready`, link lookup and ledger resolution currently copy the complete economy register before `SendView` checks its holdings fingerprint. Provide trusted, read-only current-state queries and reuse one consistent view during a refresh. Preserve authorization, catalogue recovery checks and mutable transaction-candidate isolation.
2. **Separate operational state from retained transaction history.** Faction/authority snapshots also carry economy history, and payment commits persist the enclosing world register. Discuss an indexed authoritative journal with durable recovery receipts/checkpoints so retained history can grow without every read copying it. Preserve stable transaction IDs, cross-feature evidence and audit access.
3. **Bound billing and held-delivery work per server tick.** Keep incoming-before-outgoing order, chronological cutoff semantics and recoverable progress while processing affordable amounts of work per tick. The existing saved cutoff state is relevant, but additional collection cursors and restart assertions need design review.
4. **Profile again after each agreed change.** Reuse these fixtures and conservation/session assertions, then consider native CPU sampling, inventory/attribute-group density, worst-case taxable coverage and dedicated-server/client measurements. No live-server load limit follows from this run alone.

No gameplay commands, prices or shipped defaults changed. The new developer entry point is `Run-StressProfiling.ps1`, with `Matrix`, `History`, `Billing`, `MixedCurrencies` and `All` selectors. No Git commit was made.
