# Explicit economy copies, 2026-11-21

## Implementation

This iteration replaces the full-economy JSON round-trip copy identified by [scoped-read profiling](ECONOMY_SCOPED_READS_ENCODING_2026-11-21.md). [EconomyWorldData.Copy](../Economy/EconomyRecords.cs) delegates to the explicit persisted-field constructors in [EconomyCopies](../Economy/EconomyCopies.cs). Other serialization, archive formats, generic small-record copy helpers, size guards and proof validation remain unchanged.

The copier creates detached ledger/coin groups, reservations and their before-images, transactions and nested fee/sale/charge payloads, archive batches and receipts, held tax payments/resolutions, dissolution allocations, receivable bill arrays, retry history and cutoff progress. IDs, timestamps, catalogue references, values, item templates and proof hashes are preserved. Encoded item templates remain strings; copying does not reconstruct or convert coins.

Every mutable container and record receives a new object. Immutable strings can be shared. The transient `EconomyTransaction.ArchivedDeltas` field remains unset in the result, matching its exclusion from the previous JSON round trip. Source aliases are not propagated: two occurrences of the same mutable input object receive independent copies.

The explicit path also retains relevant JSON-copy behavior for null collections/elements, default dictionary comparison, last-wins keys after text normalization, malformed UTF-16 replacement, checked currency-value overflow and non-finite date/cutoff rejection. Ordinary valid strings use a fast surrogate check and remain unchanged. The helper does not add financial validation or skip the existing validators.

World-save authority, serialized fields/schema, both pending/posted publications, rollback snapshots and financial recovery boundaries remain in place. The six full-economy copies still occur; they no longer serialize and deserialize the entire register. This is separate from any later immutable-receipt validation reuse or publication redesign.

## New verification

The dedicated run passed **9/9** on Vintage Story 1.22.7/.NET 10.0.14: eight unit cases and one fresh-world Atlas case.

The unit fixture populates the complete public writable model graph through reflection, independently of the runtime copier. It compares the copied graph's serialized output against the old JSON round trip, checks that every non-string reference is detached, and mutates nested fee costs, sale payloads, dissolution allocations, bill arrays and archive changes without changing the source. The fixture will populate newly added writable fields/properties, exposing omissions in future explicit constructors.

Additional cases cover null shapes, duplicated input references, transient evidence reset, valid/malformed Unicode, normalized dictionary keys/comparers, checked currency values and all three non-finite floating-point cases. The Atlas scenario compares real live/archived snapshots with the old path, validates them, checks isolation, resolves complete audit detail and retains exactly-once payment replay through archive/reload.

Raw reports and the reproducible regression filter are under `C:\Users\Schrei\Documents\Codex\work\economy-deep-copy-2026-11-21`.

## Affected regressions

The affected regression run passed **134/134** in about 15 minutes, including all nine new cases. The dedicated new run overlaps that selection; it is not nine additional distinct cases. No case failed or required a production correction in this iteration.

Coverage includes live/archived audit and replay, null/transient/copy isolation, rejected/uncertain native writes, reentrant inventory operations, catalogue conversion, held tax delivery/refunds, creditor dissolution, fee/approval rollback, parcel restructuring, Coffer privacy/manipulation and shared billing. Nine ordered stages cover four actual restart workflows: economy/Coffers/prepared inventory, nonempty archives, parcel-sale recovery and territorial-source replay across two restarts.

The entire ordinary suite was not repeated. Production code remained unchanged after the new model-graph tests passed; the regression and subsequent benchmark use that implementation.

## Matched payment benchmark

Both final Atlas profiling cases passed (**2/2**, 4 minutes 26 seconds), covering the same largest layout, 64 known/24 online players, three currencies and no open Coffers at 1,000, 10,000 and 35,690 live/archived transfers. All 72 real payments retain currency-conservation and expected-revision assertions. Synthetic historical setup, fixed control/capture order and small sample sizes impose the same limitations as the earlier reports.

Each of the eighteen captures records six complete economy copy calls, two snapshots, five economy validations and two commits/native submissions. It records **zero full-economy JSON string serialization/deserialization stages**. The four economy UTF-8 size serializations and four world UTF-8 payload serializations (two candidate/two rollback) remain. Six copies still detach the data graph; the copy algorithm changed.

Serialized economy sizes and live/receipt counts match the preceding baseline exactly in all six configurations. The existing native save payload and recovery checks remain covered by functional regressions.

Each range below spans the two **uninstrumented control medians** within that run. It is not the range of individual payment samples or a confidence interval.

| History | Previous live | Explicit-copy live | Previous archived | Explicit-copy archived |
|---:|---:|---:|---:|---:|
| 1,000 | 295–308 ms | 142 ms | 261–325 ms | 198–242 ms |
| 10,000 | 1.75 s | 637–640 ms | 1.36–1.66 s | 827–833 ms |
| 35,690 | 5.59–5.64 s | 2.27–2.28 s | 4.90–4.93 s | 3.03–3.09 s |

Comparing corresponding start/end controls, this iteration reduces near-limit latency approximately **59.3–59.5% live** and **37.2–38.1% archived**. Near-limit allocation falls approximately **61.2% live** and **46.2% archived** in both corresponding controls. Instrumented allocation independently falls from about 1,961 to 762 MiB live and 1,836 to 987 MiB archived. Allocation volume measures created objects, not retained heap or leak freedom.

The six near-limit explicit copies together take about 457 ms live and 590 ms archived in the instrumented medians, allocating about 197/285 MiB. They no longer dominate the operation. Live self-time attribution is now roughly 53% required world/economy UTF-8 serialization, 22% copying and 16% other economy validation. Archived receipt validation is roughly 46% of archived instrumented self time, with about 24% required serialization and 19% copying. Inclusive timings overlap; independently calculated medians and percentage medians are not additive partitions.

The archived path now takes longer than the matched live path at each scale. Eliminating the JSON-copy cost exposes its receipt-proof validation work. Archival still reduces the live register footprint and retains complete audit detail; a safe validation-reuse design requires an enforceable immutable-state boundary. This iteration does not skip or cache those checks.

The [structured comparison](Profiling/2026-11-21-economy-deep-copies.json) preserves both corresponding controls, allocations, counts and byte sizes. [All explicit-copy captures](Profiling/2026-11-21-payment-stages-deep-copies.json) remain separate from the [previous scoped-read/encoding baseline](Profiling/2026-11-21-payment-stages-scoped-encoding.json). No statistical performance guarantee, rendered-client result or physical disk/fsync claim follows from these embedded-server measurements. Large-history writes still take seconds.

Reproduce with the sibling test project's `Run-StressProfiling.ps1 -Suite PaymentStages` and `Profiling/Summarize-PaymentStages.ps1`. The raw `profile` folder contains both completed reports, progress and `profiling.trx`; `profiling.log` records the passing run and restoration of the ordinary assembly. `Compare-PaymentStages.ps1` is retained beside the raw results and computes `100 * (1 - current control median / previous control median)` for each corresponding control.

## Final state

The normal Release build has zero warnings/errors. Ordinary discovery is **696 cases** (687 previous plus nine new), with all 37 opt-in profiling cases excluded. All 134 selected normal cases and both profiling cases passed on their first execution in this iteration. The full ordinary suite was not rerun. No new human-test requirement or gameplay ambiguity arose; no player world, operator configuration or Git commit was changed.
