# Registry and archive benchmark

The benchmark reuses the agreed 64 known players, 24/16 online phases, three faction layouts, one-to-six SoIs per faction, player/faction parcel distributions and three currency profiles. It runs on the installed Vintage Story 1.22.7 engine, Atlas 0.16.1 and .NET 10.0.14 in Release. Raw reports record the processor/runtime and individual samples. Gameplay services, live settings and player worlds were not changed.

The [repeatable profiling guide](PERFORMANCE_PROFILING.md#registry-and-archive-comparison) describes fixture construction, controls and sampling limits. [Structured comparisons](Profiling/2026-11-21-registry.json) retain results by layout, currency, player count, history state and record count.

## Scope and controls

- Nine matrix cases compare 1,000 synthetic finalized transfers in live, archived and mixed states, at both online counts. Live and archived restore the same starting ledger contents and historical record IDs. Mixed retains half the history as recent detail and adds actual held/unpaid membership-tax work plus synthetic recovery markers; it is an additional operational stress condition.
- The largest layout has 43 factions, 326 parcels, 820 subplots and 103 SoIs. Its history sweep compares 1,000, 10,000 and 35,690 transfers, the latter targeting approximately 58 MiB of live economy JSON. Each size and history state is measured at both online counts. The oversized candidate is rejected without changing revision or holdings.
- Nine independent fresh-world cases compare funded, insufficient-funds and frozen-creditor billing in the three history states. Fresh worlds preserve equivalent starting calendar cutoffs.
- Ten simulated retention waves add and archive 1,000 transfers each, retaining previous receipts. Payments are measured after waves one, five and ten. This is not a simulation of 300 days of actual player activity.

Synthetic history is setup data with alternating balanced transfer snapshots; measured payments and archival use the actual services. Every archive pass checks unchanged holdings and retained unresolved IDs. Coffer checks retain session counts, update packets and conservation assertions. Billing checks retain assessment, collection, suspension and held-delivery assertions.

## Verification and artifacts

All **20 current registry scenarios have passing outcomes**, and all twenty current case reports have `Completed=true`. The initial 14-case run passed eleven non-billing cases; its three billing comparisons restored a prior mod register without rewinding the native calendar, leading to extra catch-up cycles in later conditions. Those fixture comparisons were replaced by nine independent fresh-world cases, all passing. The earlier one-case pilot also passed. There is no unresolved production or benchmark failure.

The normal test assembly was restored after profiling. Its ordinary discovery remains 659 cases, excluding all 34 opt-in profiling cases (fourteen original plus twenty registry cases). The final normal Release build has zero warnings/errors. No whole ordinary-suite rerun was needed for these test/documentation-only changes.

Raw artifacts are in `C:\Users\Schrei\Documents\Codex\work\registry-benchmark-2026-11-21`: the `full` directory contains the case JSON, `progress.jsonl`, `profiling.trx` and `registry-billing-corrected.trx`. `full-run.log` records the superseded calendar-fixture failures; `billing-corrected.log` records the nine passing replacements. The summarizer excludes the three obsolete billing reports and checks all twenty current reports.

Rerun with the sibling test project's `Run-StressProfiling.ps1 -Suite Registry`, then `Profiling/Summarize-RegistryProfiling.ps1 -InputPath <results>`. The latter exports the structured comparisons, source reports, native save observations and register-submission counters. The results guide and existing uncommitted work remain separate from a Git commit; none was made.

## Matrix results

Across the nine combinations at 24 online players:

| Measure | Observed result |
|---|---:|
| Live payment median | 275–394 ms |
| Archived payment median | 229–366 ms |
| Payment reduction within each matched pair | 7.1–26.4% |
| Live economy-size reduction | 26.5–36.4% |
| Archived balance inspection median | 10.7–56.9 microseconds |
| Refresh 24 unchanged archived-state Coffer views | 0.209–0.529 ms |

Scoped reads remain effective. A normal payment at even this small history remains a substantial synchronous operation; the improvement does not establish an acceptable gameplay frame budget.

## Large-history comparison

These are medians for the largest layout and three configured currencies at 24 online players. The transfer shown is one base unit of the first currency; the harness also samples the other two currencies separately.

| Historical transfers | Live economy | Archived economy | Live payment | Archived payment | Mixed payment |
|---:|---:|---:|---:|---:|---:|
| 1,000 | 2.47 MB | 1.81 MB | 401 ms | 354 ms | 393 ms |
| 10,000 | 17.60 MB | 11.07 MB | 2.97 s | 2.61 s | 2.79 s |
| 35,690 | 60.81 MB | 37.48 MB | 10.12 s | 8.55 s | 9.41 s |

The near-limit row is approximately 58.0 MiB live versus 35.7 MiB archived: 38.4% less live JSON, with a 15.5% payment-time reduction. At 16 online players, the corresponding near-limit payment medians were 9.81 s, 8.49 s and 9.48 s. The similar values support register processing as the dominant concern here; they do not establish statistical equivalence between player counts.

Near-limit payment allocation fell from approximately 3,825 MiB to 3,303 MiB per operation. Allocation measures objects created during the call, not retained heap or a memory leak. It is large enough to make copying, serialization and GC pressure central to the next investigation.

Separate instrumentation observed two `WorldRegisterCommit.Store` submissions per sampled payment. Their combined candidate payloads were 122,015,156 bytes live and 75,335,762 bytes archived in the near-limit 24-player state. These are submitted in-memory register payloads, not physical disk bytes. Pure ledger payments currently persist a pending state and then a posted state.

## Archive and history access

At the near-limit 24-player state, the first default 256-record archive pass took 4.76 s. The following 35 passes at 1,024 records had a 4.67 s median and 4.92 s maximum. The 16-player first default pass took 5.08 s. Passes operate on a shrinking register, so these are observed batch costs rather than an isolated comparison of batch limits.

Record/byte bounds do not provide a frame-time bound. Archival itself can pause the server for seconds when the current register is large. Reducing batch size alone may leave most fixed preparation/validation cost intact; that is an inference to test with stage instrumentation.

The archived 20-record history-page median grew from approximately 19 ms at 1,000 transfers to 129 ms at 10,000 and 444 ms near the limit in the 24-player sweep. Those queries include the current economy snapshot, lookup construction and archive resolution. First/repeated lookups are recorded separately, with no forced cold filesystem cache.

## Save and reload

Native `World.SaveNow()` completion is measured separately from register submissions. It includes other native world/player/chunk work and does not prove filesystem `fsync` latency. Three observations follow one excluded save.

| Transfers | Live native save | Archived native save | Mixed native save |
|---:|---:|---:|---:|
| 1,000 | 466 ms | 511 ms | 529 ms |
| 10,000 | 1.96 s | 1.28 s | 2.20 s |
| 35,690 | 5.44 s | 4.09 s | 6.91 s |

The small-sample saves are not uniformly faster in every condition. Mixed includes more operational state, fixed ordering can affect caches/GC, and native save work extends beyond the mod. The result still demonstrates why native-save cost must be reported separately from financial method timings.

In-process service reload medians in the same live/archived sweep were 133/110 ms, 1.39/0.83 s and 3.72/3.27 s. This is component validation/reinitialization, not cold host startup. Actual archive/server restart correctness was established in the preceding archive implementation tests.

## Monthly billing

The independent billing cases use the wide hierarchy, one currency, 84 membership cycles, 74 parcel cycles and 41 SoI upkeep cycles. Times are one-shot native cutoff observations, including the short calendar advancement used to trigger the scheduler.

| Billing condition | Live history | Archived history | Mixed history |
|---|---:|---:|---:|
| Funded cutoff | 51.76 s | 43.47 s | 47.50 s |
| Insufficient-funds cutoff | 3.52 s | 2.77 s | 2.98 s |
| Frozen-creditor cutoff | 50.65 s | 42.83 s | 46.37 s |
| Delivery following creditor unfreeze | 18.01 s | 15.88 s | 17.47 s |

The funded cases post 199 payments with no held balance and no inactive SoIs. Insufficient-funds cases post none and suspend all 41 SoIs. The frozen-creditor snapshots contain 194 funded payments, 79 held payments and five inactive SoIs before unfreezing; the delivery assertions verify that no held payments remain afterward. Counts agree across history states in each mode.

Archival improves these cutoffs, but tens of seconds of synchronous collection remain a major performance issue. A future bounded scheduler must preserve chronological cutoffs, incoming-before-outgoing settlement and exactly-once financial outcomes; simply moving work to an uncontrolled background thread is not a sufficient design.

## Retention-cycle growth

| Retained receipts | Live economy | Payment median | Balance read median |
|---:|---:|---:|---:|
| 1,000 | 1.79 MB | 401 ms | 48.4 microseconds |
| 5,000 | 5.92 MB | 1.51 s | 47.1 microseconds |
| 10,000 | 11.07 MB | 2.58 s | 70.1 microseconds |

Consolidation limits detailed live history but does not make the register steady in size or write cost. Compact receipts remain a material growing component. Current holdings stay constant apart from the deliberately measured transfers, whose total value is conserved.

## Next review

The next discussion should focus on the transaction write path while retaining native world-save continuity:

1. Instrument preparation/copying, domain validation, receipt-proof validation, serialization and publication separately. Allocation and submitted-byte measurements identify the scale of the work but do not establish each stage's share of latency.
2. Evaluate narrower mutation candidates and sharing immutable committed history, avoiding repeated serialization round trips solely to obtain detached candidates. Preserve stale-state checks, domain validation and rollback/recovery behavior.
3. Review the two publications for pure ledger transfers. Any change needs an explicit agreement about pending/rejected attempt auditing, idempotency and failure recovery; external inventory/gameplay operations still require their own evidence handling.
4. Evaluate compact receipt representation and checkpoint/index structure without discarding stable-ID protection or settlement proof. Validate immutable evidence on suitable boundaries rather than assuming every receipt must be reconstructed for every unrelated payment.
5. Revisit the automatic archive maintenance budget after those costs are understood. The current bounded batch size is not a guarantee of a short pause.

No performance refactor or gameplay-default change was made from these findings. Additional features should wait for this review. The full ordinary regression suite was not repeated for benchmark-only changes.
