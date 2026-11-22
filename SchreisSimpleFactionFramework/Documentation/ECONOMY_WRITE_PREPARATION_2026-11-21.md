# Economy write preparation, 2026-11-21

## Implementation

This refactor implements the first two opportunities from [payment-stage profiling](PAYMENT_WRITE_STAGES_2026-11-21.md). Authoritative records remain in native world-save data. No command, schema, denomination rule, permission, validation policy or financial recovery boundary changes.

### Detached replacement candidates

[FactionWorldData.CopyWithEconomy](../Factions/FactionWorldData.cs) constructs a detached world candidate using the supplied economy. It copies that economy and the same other mutable world components as the existing `Copy` method. Ordinary `Copy` delegates to the same construction path using its existing economy.

[CommitEconomy](../Factions/FactionEconomy.cs) uses the replacement constructor directly. Previously, it cloned the entire old world, including its economy, and then discarded that copied economy in favor of another copy of the supplied value. Removing the immediately discarded copy saves one whole-economy round trip per commit, or two per normal ledger payment. Caller-owned drafts remain detached from the published state. Rollback copies remain in place.

### Scoped recovery queries

[EconomyReadState](../Economy/EconomyReadState.cs) retains private references to its published state's live transactions and archive receipts. It does not copy or index historical records. Reservation IDs continue using the existing scoped index. Recovery queries scan the private live list only when needed and return no mutable records.

[Movable](../Economy/EconomyService.cs) obtains the current published read context for reservation and unsettled-inventory checks instead of cloning the whole economy. Reservation, closed/frozen/dissolution and inventory-recovery guard order is preserved. The shared [RequireSettledInventory predicate](../Economy/Transactions/TransactionService.cs) is reused for both scoped and explicit-snapshot callers. This removes two further whole-economy snapshots from a normal payment.

Posted-transaction queries also use the scoped context. They retain the existing rule that a posted record proves completion, as does a held `tax-collected` record with tax evidence. Archived summaries are queried without assigning their transient `ArchivedDeltas` field or changing proof data. Prepared inventory receipts still require committed world evidence before acknowledgement; review receipts still block movement. These completion queries cover less common recovery paths as well as ordinary operation.

Existing publication/load invalidation supplies fresh contexts even when a reload retains the same revision. A retained older context continues to describe its own published state. New movements request the current context rather than reuse an old one.

Both pending and posted publications remain. A normal payment still advances the economy by two revisions and performs five economy validations, including archive-proof validation. This refactor does not cache proof validation, combine publications, alter territorial callbacks or change chronological billing catch-up.

## Functional verification

The dedicated new-test run passed **20/20**. The subsequent affected regression run passed **85/85**, including all twenty new cases, so these are 85 distinct passing selected tests rather than 105. The regression took 10 minutes 17 seconds on the installed Vintage Story 1.22.7/.NET 10.0.14 baseline.

New coverage consists of sixteen unit cases and four fresh-world Atlas cases:

- Replacement construction preserves serialized fields and isolates mutations to both the original world and supplied replacement.
- Published economy state cannot be changed through a retained commit draft.
- Scoped inventory eligibility preserves pending/review/posted-outcome guards and excludes unrelated ledgers and non-inventory records.
- Live and archived completion queries preserve posted/held-tax semantics without mutating receipt summaries.
- New reservations block movement, cancellation clears them, older contexts remain unchanged and reload uses fresh evidence.
- Published inventory review blocks movement; clearance and reload restore eligibility.
- An archived prepared receipt is acknowledged exactly once without changing holdings or world revision; a review receipt remains blocked.

Existing coverage includes rejected and uncertain register writes, reentrant inventory callbacks, frozen ledgers, catalogue recovery, Coffer access/updates, parcel reservations and sales, archival/audit proof, held tax delivery and integrated billing. Six ordered restart stages cover three actual server-restart workflows: economy/Coffers/prepared inventory, nonempty archives/exactly-once payment and parcel-sale recovery/offline seller proceeds. No graphical-client behavior changed in this iteration.

The entire ordinary suite was not repeated. Raw functional reports are `write-refactor-new.trx` and `write-refactor-regression.trx` under `C:\Users\Schrei\Documents\Codex\work\economy-write-refactor-2026-11-21`.

## Matched payment benchmark

Both post-refactor Atlas profiling cases passed (**2/2**, 9 minutes 5 seconds), covering live/archived history at 1,000, 10,000 and 35,690 transfers. They use the same largest-layout fixture, 64 known/24 online players, three currencies, no open Coffers, and control/capture/warmup sequence as the historical baseline. All 72 real payments retain their conservation and expected-revision assertions. Each of the eighteen captured payments records:

| Check | Before | After |
|---|---:|---:|
| Complete economy copies | 13 | 9 |
| Whole-economy snapshots | 5 | 3 |
| Economy validations | 5 | 5 |
| Economy commits | 2 | 2 |
| Native register submissions | 2 | 2 |

The four-copy reduction is checked directly by the benchmark rather than inferred from latency. The serialized economy byte count matches the baseline exactly in all six matched configurations; receipt/live-record counts also match. Timing comparisons remain observations from separate runs, not a statistical guarantee.

Each range below spans the **before/after-instrumentation control medians within that run**. It is not the range of individual payment samples or a confidence interval. Reduction percentages compare the corresponding start control with start control, and end with end.

| History | Live baseline | Live refactored | Archived baseline | Archived refactored |
|---:|---:|---:|---:|---:|
| 1,000 | 386–387 ms | 350–364 ms | 415–453 ms | 321–415 ms |
| 10,000 | 2.91–2.95 s | 2.28–2.29 s | 2.58–2.68 s | 2.020–2.022 s |
| 35,690 | 9.19–9.31 s | 7.42–7.47 s | 8.43–8.45 s | 6.30–6.56 s |

Near the limit, the corresponding live controls improve by **19.2–19.7%**, and archived controls by **22.3–25.3%**. At 10,000 transfers the reductions are approximately 21.5–22.7% live and 21.6–24.5% archived. Small-scale controls vary more, particularly before the first archived captures; their smaller gains should not be generalized to stable server latency.

Near-limit allocation falls by approximately **24.4% live** and **22.9% archived** in both corresponding uninstrumented controls. Instrumented medians independently fall from approximately 3,824 to 2,893 MiB live and 3,302 to 2,547 MiB archived. Allocation volume measures objects created during the call, not retained memory or a leak test.

Full copying remains the dominant measured work. Near-limit instrumented self-time shares for economy copy deserialization/serialization remain roughly 59%/18% live and 53%/12% archived. Archived receipt validation is roughly 19%. Large-history writes therefore still take seconds; this refactor does not resolve all synchronous register costs. Native `StoreData` timings continue to mean register submission, not physical disk persistence.

The [structured comparison](Profiling/2026-11-21-payment-write-refactor.json) records both corresponding controls, allocations, call counts, record sizes and reduction formulas. [Post-refactor captures](Profiling/2026-11-21-payment-stages-refactored.json) preserve all eighteen samples and coverage metadata. The [baseline captures](Profiling/2026-11-21-payment-stages.json) remain unchanged. Fixed ordering, small sample counts, JIT/GC effects, current-thread allocation and synthetic retained history impose the same limitations as the original profiling report.

The existing `Run-StressProfiling.ps1 -Suite PaymentStages` and `Profiling/Summarize-PaymentStages.ps1` reproduce the post-refactor workloads/export. The comparison script used for this run is saved with the raw artifacts as `Compare-PaymentStages.ps1`; each percentage is `100 * (1 - refactored control median / baseline control median)`. The `profile` subdirectory contains both completed case reports and `profiling.trx`; `profiling.log` records the passing run and normal-build restoration.

## Final state and follow-up

The normal Release build completed with zero warnings/errors. Ordinary discovery contains **679 cases** (659 previous plus twenty new), with all 37 opt-in profiling cases excluded. The 85 normal regression cases and two profiling cases all passed on their first execution in this iteration. No manual-test failure or gameplay ambiguity needed user input. No commit was made.

The next separately scoped opportunities remain detached territorial-source reads, improvements to remaining explicit deep copies, and validation reuse backed by an enforceable immutable-state boundary. Combining pending/posted publication or changing billing catch-up order requires its own recovery/design review. None of those changes is included here.
