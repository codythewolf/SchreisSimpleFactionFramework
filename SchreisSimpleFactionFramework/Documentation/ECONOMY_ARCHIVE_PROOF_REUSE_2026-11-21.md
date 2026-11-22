# Archive proof-checksum reuse, 2026-11-21

## Scope and trust boundary

This iteration addresses the repeated receipt hashing identified after [explicit economy copies](ECONOMY_EXPLICIT_COPIES_2026-11-21.md). It reuses verified proof checksums; it does not cache or skip full archive/domain validation. Receipt DTOs retain their mutable public format and existing save schema.

[EconomyArchiveProof](../Economy/Transactions/EconomyArchiveProof.cs) keeps a private witness created only after the receipt's current checksum matches its stored proof. The witness exclusively owns a detached copy of the expected payload. It exposes no mutable payload reference and never changes after construction. A reuse compares the current batch ID, record hash, proof hash, every persisted summary field and every ledger delta, including collection contents/order, nested sale/fee/charge payloads and optional fields. Matching an ID or proof string alone is insufficient.

A changed payload clears that receipt's witness and takes the original full checksum path. A newly accepted proof gets a new detached witness; witnesses held by other copies remain unchanged. Noncanonical text may conservatively miss the cache and rehash. The transient `ArchivedDeltas` field remains outside the hashed payload, as before.

[EconomyCopies](../Economy/EconomyCopies.cs) transfers the private immutable witness between detached receipt copies. Copying the witness's expected payload uses a field-only helper without transferring another witness, avoiding ownership chains. Public persisted records and containers remain detached. The witness itself is shared solely as private immutable validation evidence.

No witness is serialized. Deserialization/restart begins with no trusted witness and performs full checksum verification. Archive files retain their existing independent header/file/record validation. Every call to [ValidateArchives](../Economy/Transactions/EconomyArchiveRecords.cs) still checks batch structure, unique transaction IDs, referenced batches/ledgers, final states, timestamps, compact-summary shape, delta structure and batch counts. Other economy, tax, ownership, size and recovery checks remain unchanged.

## New verification

The dedicated new run passed **6/6** on Vintage Story 1.22.7/.NET 10.0.14: five unit cases and one fresh-world Atlas case.

The unit tests populate the complete receipt graph independently, warm its witness, transfer it through a detached copy and apply more than one hundred generated field/container mutations. Every stale proof must be rejected, with the source's witness remaining valid. Public writable field/property additions participate in this mutation traversal, detecting omitted comparisons in future changes.

Other cases cover witness reuse/transfer and absence from JSON, cold-corruption rejection, witness replacement after a changed valid proof, ignored transient fields, and continued context/structure rejection despite a verified checksum. The Atlas case checks warm tamper rejection without native-byte/revision changes, rejection/preservation of corrupt cold world data, restoration/reload and exactly-once payment replay with complete audit resolution.

## Cost and lifetime

One detached expected payload is retained for each verified receipt. All detached copies can share that immutable witness; there is no process-global dictionary or separate persisted cache. Removing receipts allows their witnesses to be collected once no retained snapshots refer to them. This trades additional retained heap for fewer repeated JSON/hash allocations. Current-thread benchmark allocation measures per-call object creation, not the additional retained witness heap. A separate post-timing probe observes the managed-heap difference around full GC while warming detached cold receipts; its process-wide result includes possible background noise and excludes native memory. Neither measure is a memory-leak or long-running-memory test.

Raw reports and the reproducible regression filter are under `C:\Users\Schrei\Documents\Codex\work\archive-proof-reuse-2026-11-21`.

## Affected regressions

The affected run passed **140/140** in about 16 minutes, including all six new cases. The dedicated six-case run overlaps that selection. Every case passed on its first execution in this iteration; no production correction was needed after the initial new tests.

Coverage includes copy isolation, live/archived proof tampering, cold corrupt-load preservation, interrupted archives, missing/corrupt files, reentrant/denied/stale operations, known and uncertain native writes, sale/fee reservations and refunds, creditor dissolution, held payment resolution, parcel restructuring, Coffer access and shared billing. Nine ordered stages cover four actual restart workflows: economy/Coffers/prepared inventory, nonempty archives/exactly-once payment, parcel-sale recovery and territorial replay across two restarts. The full ordinary suite was not repeated.

## Matched profiling

Both opt-in payment-stage cases passed in about four minutes, covering six scales and eighteen instrumented captures. The fixture retains 64 known players, 24 online, 43 factions, 326 parcels, 103 SoIs and three currencies, with no open Coffer sessions. The baseline is the preceding explicit-copy build on the same host. Each control is a three-payment median with an excluded warmup. The two numbers in each timing cell are the controls before and after instrumentation, not a confidence interval.

| History | Records | Baseline controls, ms | Current controls, ms | Instrumented allocation before → after, MiB |
|---|---:|---:|---:|---:|
| Live | 1,000 | 141.81 / 142.42 | 149.64 / 154.32 | 95.85 → 95.85 |
| Live | 10,000 | 639.55 / 637.41 | 669.15 / 671.17 | 270.96 → 270.96 |
| Live | 35,690 | 2,272.99 / 2,283.27 | 2,226.03 / 2,306.60 | 761.49 → 761.49 |
| Archived | 1,000 | 241.77 / 197.61 | 222.54 / 192.38 | 136.07 → 128.75 |
| Archived | 10,000 | 832.92 / 826.90 | 632.72 / 866.31 | 332.86 → 259.69 |
| Archived | 35,690 | 3,032.66 / 3,092.08 | 1,819.79 / 2,208.61 | 987.27 → 726.14 |

The largest archived controls improve by about **29–40%**, while per-payment allocation falls about **26%**. Its receipt-validation self time falls from 1,249.84 to 355.22 ms, with five validation calls retained. No receipt checksum recalculations occur in any warmed capture. Each capture still has six economy copies, two snapshots, five validations, two commits/native submissions and four UTF-8 world encodings. All six serialized economy sizes and live/receipt counts match the baseline exactly.

The 10,000-receipt end control regresses by about 4.8%, and live controls show no consistent improvement. Separate serial runs, small samples, fixed order, GC, JIT and process activity prevent a stable-tail or statistical-confidence claim. Instrumentation adds overhead, so control timings are the latency evidence. Native submission is not a measurement of world-save completion or disk fsync. Cold startup still performs full hashing and now also creates witnesses; cold-start latency was not benchmarked in this iteration.

The separate heap probe warmed 35,690 detached cold receipts after all archived latency samples. Managed memory after full GC rose by **23,666,472 bytes (22.57 MiB)**. This is an observed process-wide delta, not an exact per-object allocation accounting, memory cap or leak test. It demonstrates the retained-memory cost separately from reduced per-payment allocations.

See [complete captures and heap probe](Profiling/2026-11-21-payment-stages-proof-reuse.json), [matched comparisons](Profiling/2026-11-21-archive-proof-reuse.json) and [profiling instructions](PERFORMANCE_PROFILING.md).

## Completion

The restored normal Release build has **zero warnings and zero errors**. Normal discovery contains **702 ordinary cases**, excluding profiling. Verification for this iteration is 140 selected regressions (including the six new cases), plus two opt-in profiling cases; it is not a full 702-case run. Documentation records the unchanged save format, trust boundary and memory tradeoff. No commit was made.

The remaining large-history costs are detached copies and world preparation/serialization. They still make near-limit payments take seconds. This refinement does not resolve those remaining costs or chronological billing catch-up.
