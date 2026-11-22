# Scoped registry reads and UTF-8 publication, 2026-11-21

## Implementation

This iteration follows [write preparation](ECONOMY_WRITE_PREPARATION_2026-11-21.md) and implements the three further refinements agreed before final registry review. Financial state remains authoritative in native world-save data. No command, schema, access policy, billing rule or transaction recovery boundary changes.

### Payment replay evidence

[EconomyReadState](../Economy/EconomyReadState.cs) captures its published economy revision and supplies an immutable replay projection containing operation, actor, request, state and outcome. Its lookup scans the existing private live/archived summaries, preserving duplicate-ID rejection without copying or indexing the journal. It neither exposes mutable transaction objects nor assigns transient archive-evidence fields.

[ExecuteLedgerPayment](../Economy/Transactions/TransactionService.cs) uses this read instead of an initial whole-economy snapshot. Existing actor/request matching and posted/rejected/pending/review outcomes remain. A new transaction still passes the captured revision to `Execute`, which takes its preparation snapshot and rechecks the current revision before opening the pending record. Publication/load invalidation continues to supply fresh read contexts.

### Detached territorial source

[FactionService.TerritorySnapshot](../Factions/FactionInfluence.cs) copies only the territorial outbox. It retains the availability guard and returns detached nested events, faction affiliations and policy records. It reads the current published source on every call.

[Authority reconciliation](../Influence/ParcelAuthorityService.cs), readiness checks and store preparation use this narrower snapshot. The three parcel-tax consumers that only needed `.InfluenceSnapshot().Territory` use it too: [eligibility closure](../Taxation/ParcelTaxEligibility.cs), [cycle restructuring](../Taxation/ParcelTaxRestructuring.cs) and [billing reconciliation](../Taxation/ParcelTaxScheduler.cs). Callers that need a full mutable world candidate still use `InfluenceSnapshot`.

Source-sequence/hash checks, stale-proposal rejection, jurisdiction history, native parcel projection and tax-cycle continuity remain in place. This change does not suppress publication callbacks or reuse stale territorial state.

### Direct UTF-8 publication

[SaveAndActivate](../Factions/FactionService.cs) serializes its final validated candidate directly with `JsonSerializer.SerializeToUtf8Bytes`. It no longer creates a complete intermediate UTF-16 JSON string and then encodes it.

Existing serializer options, rollback bytes, both economy size checks and `WorldRegisterCommit.Store` are retained. No encoding result is reused across candidate mutation. Rejected and uncertain write handling remains unchanged. This is an encoding/allocation refinement, not a change to disk persistence or a claim that native `StoreData` completes a physical save.

## New coverage

The dedicated new-test run passed **8/8** on the installed Vintage Story 1.22.7/.NET 10.0.14 baseline. Five unit cases check live/archived replay fields across all transaction states, immutable result values, ambiguous-ID rejection, revision capture and byte equivalence for plain text, escaped characters, Unicode, supplementary characters and an unpaired surrogate.

Three fresh-world Atlas cases check:

- Successful and rejected payment replay, mismatched requests and unchanged balances/revision before archival, after archival and after register reload.
- Legacy-equivalent UTF-8 payloads at the actual native register-write boundary, including Unicode audit text and both payment publications.
- Detached nested territorial history, subsequent faction publication, unchanged old snapshots, reload and authority reconciliation.

Raw reports and the reproducible regression filter are under `C:\Users\Schrei\Documents\Codex\work\registry-read-encoding-2026-11-21`.

## Affected regression verification

All **123 selected cases have passing latest outcomes**, including all eight new cases. The initial 14-minute-22-second regression run passed 122 cases and failed one older authority fault fixture: the intended native save failure did not fire, so its operation succeeded. That fixture patched native `StoreData` directly, an unreliable interception point when Release code has inlined the call.

The fixture now uses the existing `RegisterWriteFault` call-site helper and explicitly asserts that the originating failure fires and, for the uncertain outcome, that restoration also fails. Its original checks for restored fees/approval/native claims and retained accepted proof remain. Only test instrumentation changed. The corrected case and three adjacent native-save/recovery checks passed **4/4** in `registry-read-encoding-faults-corrected.trx` (49 seconds). Those four overlap the main selection; they are not four additional distinct cases. No production code changed after the main regression run.

Coverage includes payment replay, denied/stale/reentrant operations, known and uncertain writes, archived evidence, Coffer permissions, parcel payments, territorial grants/source gates, parcel expansion/release/subdivision/cycle carry and integrated billing. Nine ordered stages exercise four genuine restart workflows: economy/Coffers/prepared inventory, archived audit/exactly-once payment, parcel-sale recovery and territorial-source replay across two restarts. The full ordinary suite was not repeated.

## Matched payment benchmark

Both final profiling scenarios passed (**2/2**, 7 minutes 44 seconds). They repeat the same largest layout, 64 known/24 online players, three currencies, no open Coffers and live/archived histories of 1,000, 10,000 and 35,690 transfers. Setup, excluded warmups and three-sample controls/captures retain the previous methodology. All 72 real payments conserve total value and produce the expected 24 register revisions per scale.

Every one of the eighteen captures confirms:

| Check | Previous write-preparation baseline | This iteration |
|---|---:|---:|
| Complete economy copies | 9 | 6 |
| Whole-economy snapshots | 3 | 2 |
| Economy validations | 5 | 5 |
| Economy commits/native submissions | 2 / 2 | 2 / 2 |
| World JSON string serializations | 2 | 0 |
| World UTF-8 serializations | 2 rollback | 2 rollback + 2 candidate |

Serialized economy sizes and live/receipt counts match the previous baseline exactly in all six comparisons. The benchmark asserts copy counts directly; elapsed-time changes alone are not correctness evidence.

Each range below spans the two **uninstrumented control medians** within that run. It is not the range of individual samples or a confidence interval.

| History | Previous live | Current live | Previous archived | Current archived |
|---:|---:|---:|---:|---:|
| 1,000 | 350–364 ms | 295–308 ms | 321–415 ms | 261–325 ms |
| 10,000 | 2.28–2.29 s | 1.75 s | 2.02 s | 1.36–1.66 s |
| 35,690 | 7.42–7.47 s | 5.59–5.64 s | 6.30–6.56 s | 4.90–4.93 s |

Comparing the corresponding start/end control medians, near-limit latency improves **24.1–25.2% live** and **22.1–24.9% archived** in this iteration. Near-limit allocation falls approximately **32.2% live** and **27.9% archived** in both corresponding controls. Instrumented allocation medians independently fall from about 2,893 to 1,961 MiB live and 2,547 to 1,836 MiB archived. These are allocated bytes during the call, not retained heap or evidence of leak freedom.

Relative to the original thirteen-copy stage baseline, the combined two write-path refinements reduce the observed near-limit control medians by approximately 39–40% live and 42% archived, and instrumented allocation by about 49%/44%. These are separate serial runs on the same host, with fixed ordering, synthetic retained history and small samples; they are not statistical performance guarantees. The archived 10,000-record controls in this run illustrate remaining timing variation.

The remaining copies still dominate: near-limit copy serialization/deserialization has roughly 72% of instrumented self time live and 58% archived; archived receipt validation is roughly 24%. Large-history writes still take seconds. No proof-validation reuse, explicit economy deep-copy rewrite, combined publication or billing-order change is included here.

The [structured comparison](Profiling/2026-11-21-registry-read-encoding.json) preserves corresponding controls, allocation, record sizes and call counts. [All current captures](Profiling/2026-11-21-payment-stages-scoped-encoding.json) remain separate from the [nine-copy baseline](Profiling/2026-11-21-payment-stages-refactored.json) and the [original stage baseline](Profiling/2026-11-21-payment-stages.json). Inclusive rows overlap; independent stage medians are not additive partitions. Native `StoreData` timing still measures register submission, not a physical save or fsync.

Reproduce with the sibling test project's `Run-StressProfiling.ps1 -Suite PaymentStages` and `Profiling/Summarize-PaymentStages.ps1`. The raw `profile` directory contains both completed reports, progress and `profiling.trx`; `profiling.log` records the run and normal-build restoration. The comparison script is saved with those artifacts as `Compare-PaymentStages.ps1`, using `100 * (1 - current control median / previous control median)` for each corresponding control.

## Final state

The final normal Release build has zero warnings/errors. Ordinary discovery contains **687 cases** (679 prior plus eight new), with all 37 opt-in profiling cases excluded. All 123 selected normal cases have passing latest outcomes, plus both final profiling cases. The full ordinary suite was not rerun. No new human-test blocker or gameplay decision arose. No player world, operator configuration or Git commit was changed in this iteration.
