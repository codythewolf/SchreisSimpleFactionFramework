# Payment write-stage profiling, 2026-11-21

## Finding

Repeated full-economy JSON copying dominates the measured ledger-payment path. Near the register limit, serialization/deserialization for copies accounts for a median **83.1% of instrumented time with live history** and **75.4% with archived history**. Archived receipt validation adds about **14.4%** in the latter case. Native register submission itself is a small part of these synchronous calls.

These results support reducing redundant copying before changing persistence architecture. They do not require moving authoritative balances, unresolved work or recovery evidence out of world-save data. This iteration changes test instrumentation, its runner and documentation only; it implements no production optimization or persistent-format change.

Structured controls, captures and coverage metadata are in [2026-11-21-payment-stages.json](Profiling/2026-11-21-payment-stages.json). The previous [registry benchmark](REGISTRY_BENCHMARK_2026-11-21.md) covers the broader layout/currency matrix, native saves, Coffer refreshes, billing and retention waves.

## Scope and method

Two fresh-world Atlas scenarios use the largest existing layout: 64 known players, 24 online, 43 factions, 326 parcels, 103 SoIs and three configured currencies. No Coffers are open. Each scenario restores its starting register before seeding 1,000, 10,000 and 35,690 historical transfers. One retains full detail; the other runs the actual archival service and retains its receipts and archive-operation records. History is synthetic setup input; measured payments use the real authoritative transaction service.

Each scale performs an excluded uninstrumented warmup and three control payments, an excluded instrumented warmup and three captured payments, then another excluded warmup and three controls after removing instrumentation. All twelve payments must conserve currency value and advance the economy by exactly 24 revisions. Each captured payment must have two economy commits and two native register submissions; exclusive time reconciles to the root and all recorded exclusive time/allocation is nonnegative.

The Release-only, opt-in `PaymentStageProbe` rewrites call sites reachable from `EconomyService.Pay`, preserving the original target and call opcode. This covers short methods that method-entry profiling can miss through Release inlining. Installation and removal are outside samples. Nested rows report inclusive and exclusive (`self`) time and current-thread allocation. **Inclusive rows overlap and must not be summed.** Per-sample exclusive rows partition their root; independently calculated stage medians and percentage medians need not sum exactly.

Publication callbacks remain inside total payment time. Work without a classified child call is retained in its parent's self row; the report does not individually attribute every callback or generic serializer. A small publication residual therefore remains. Reported copy counts refer to the instrumented economy-copy call sites; the separate world-copy counter does not claim all delegate-entered world copies.

The host was Windows build 26200, .NET 10.0.14, Vintage Story 1.22.7, Release, twelve reported logical processors, workstation GC. Measurements ran serially. Before/instrumented/after order permits JIT, cache and GC bias. Instrumented time provides attribution, not an unbiased production-latency estimate. Three observations per stage do not establish stable tail latency.

## Observed payment latency

Each range below spans the two **uninstrumented control medians**, before and after instrumentation. It is not a minimum/maximum over individual payments or a confidence interval.

| Synthetic history | Live control medians | Archived control medians |
|---:|---:|---:|
| 1,000 | 386–387 ms | 415–453 ms |
| 10,000 | 2.91–2.95 s | 2.58–2.68 s |
| 35,690 | 9.19–9.31 s | 8.43–8.45 s |

Archival is not uniformly faster at the small scale in this run. Do not infer an optimization regression from differences between independently timed runs. The large-scale result remains consistent with the earlier benchmark: replacing detail with receipts helps size and latency but leaves expensive full-register work.

The near-limit live economy contains 35,693 live records and occupies 60,793,445 bytes. The archived state contains 35,690 receipts plus 39 live records, including archival operations, and occupies 37,453,737 bytes. Archival is not an empty-history control.

## Near-limit attribution

Values below are medians from the three instrumented captures. Rows are exclusive except the explicitly identified copy aggregate.

| Stage | Live | Archived |
|---|---:|---:|
| Whole payment | 9,949 ms | 8,718 ms |
| Economy JSON deserialization for copies | 6,373 ms | 5,416 ms |
| Economy JSON serialization for copies | 1,946 ms | 1,167 ms |
| Archive-receipt validation | 30 ms | 1,274 ms |
| Economy validation excluding measured child stages | 363 ms | 59 ms |
| Economy UTF-8 size-check serialization | 536 ms | 328 ms |
| Candidate world serialization | 308 ms | 179 ms |
| Rollback world serialization | 263 ms | 161 ms |
| Native register submission, two calls combined | 0.0043 ms | 0.0044 ms |

The median per-sample share of the two copy JSON stages combined is 83.1% live and 75.4% archived. Receipt validation's archived median self share is 14.4%. The inclusive economy-copy aggregate is approximately 8,267 ms live and 6,588 ms archived; this includes its serializer children and is **not** additional time to add to them.

Whole-payment current-thread allocation is approximately **3,824 MiB live** and **3,302 MiB archived**. Copy JSON serialization/deserialization accounts for about 3,026 MiB and 2,456 MiB respectively. Archived proof validation allocates another approximately 344 MiB. These are allocation volumes, not retained memory or a leak diagnosis. Profiler bookkeeping adds small allocations and parent residuals include unclassified work.

The near-limit live instrumented median is about 7–8% above its uninstrumented controls; the archived median is about 3% above its controls. Small-scale controls also vary. Use the control table for latency and the captures for dominant-stage attribution, rather than treating instrumented totals as exact overhead-free costs.

`WorldRegisterCommit.Store` normally calls native `SaveGame.StoreData`; the microsecond result measures that in-memory register submission. It does **not** measure physical save completion, disk throughput or fsync. The earlier benchmark separately observed native `SaveNow` completion.

## Repeated work confirmed

Every captured payment at all six scales records:

- 13 complete economy copies, each with JSON serialization and deserialization.
- Five economy snapshots and five economy validations, including five archive-validation passes.
- Two economy commits: persist pending, then persist posted debit/credit state.
- Four economy size-check serializations, two rollback-world serializations, two candidate-world serializations and two native register submissions.

The source explains several specific opportunities:

1. [CommitEconomy](../Factions/FactionEconomy.cs) calls `factionData.Copy()` and then replaces the economy with `value.Copy()`. The first copy already copied the old economy, so two old-economy copies per payment are immediately discarded. A dedicated candidate constructor could avoid those discarded copies while retaining detached candidate and rollback state.
2. [Movable](../Economy/EconomyService.cs) takes a whole economy snapshot for each ledger's reservation/recovery checks. The existing scoped read design can be extended with the required evidence checks, while preserving live-state revalidation, frozen/closed guards and journal reconciliation. It must not replace those checks with a stale authorization decision.
3. Territorial authority reacts to faction publication. [InfluenceSnapshot](../Factions/FactionInfluence.cs) copies the whole faction world even where [authority reconciliation](../Influence/ParcelAuthorityService.cs) only consumes territorial source data. A detached territorial-source read is a separate scope-reduction candidate. Callback cost is included in the captures even where its entry is not separately classified.
4. [EconomyWorldData.Copy](../Economy/EconomyRecords.cs) itself is a JSON round trip. After removing redundant calls, explicit deep-copy construction could reduce remaining cost, but needs independent copy-isolation and serialization-equivalence coverage across the complete record graph.
5. [ValidateArchives](../Economy/Transactions/EconomyArchiveRecords.cs) hashes and validates retained receipts on every economy validation. Validation reuse requires an enforceable immutable-state boundary and invalidation rules. Simply skipping hash checks on mutable receipts would weaken the existing safeguards.

## Proposed implementation order for discussion

Start with the first two opportunities: remove the discarded candidate economy copy and scope ledger recovery reads. Preserve both pending/posted publications, validation order, transaction IDs, recovery outcomes and world-save authority. Add tests for detached candidates, changed reservations, unresolved inventory work, rejected/uncertain writes and reentrancy, then repeat these same controls to measure the result. No speedup is assumed in advance.

Next consider scoped territorial reads and explicit copying. Treat receipt-validation reuse and a possible single-publication path for pure ledger payments as separate design decisions. The latter changes transaction recovery boundaries; it must not be generalized to inventory payments, parcel ownership changes or held delivery without reviewing their receipts and failure cases.

This does not settle the separately deferred chronological billing catch-up behavior. Current results measure ordinary ledger payments, not a redesigned billing scheduler.

## Verification and reproduction

Both final full scenarios passed (**2/2**), covering six scales and eighteen captured payments. The run took 10 minutes 31 seconds. Across controls, captures and excluded warmups, 72 real payments retained their conservation and revision assertions. The earlier one-size pilot also passed. Two exploratory instrumentation installations failed when broader traversal reached methods that the installed Harmony/MonoMod could not rewrite; narrowing to the payment call graph resolved those test-instrumentation failures. No production failure remains from this work.

The normal Release solution build has zero warnings/errors. Ordinary discovery remains **659 cases**, with no profiling entries. The three new opt-in cases bring profiling discovery to 37 when explicitly enabled. The ordinary suite was not repeated for these test/documentation-only changes. No player world, operator configuration, production service or Git commit was changed in this iteration.

Run the sibling test project's `Run-StressProfiling.ps1 -Suite PaymentStages`, then `Profiling/Summarize-PaymentStages.ps1 -InputPath <results>`. The runner restores the ordinary assembly afterward. A direct `Stage00_Pilot` filter is available for instrument verification; it is excluded from the two-case suite.

Raw artifacts are under `C:\Users\Schrei\Documents\Codex\work\payment-stages-2026-11-21`. The `full` directory contains both completed case JSON files, `payment-stages.trx` and progress records; `full.log` records the final passing result. `pilot/stage-pilot-v2.trx` records the passing pilot. Earlier installation failures remain in their separate pilot logs. The structured repository summary preserves the final captures, controls and actual call-site metadata.
