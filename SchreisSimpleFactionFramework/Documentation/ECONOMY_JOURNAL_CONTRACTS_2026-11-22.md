# Economy replacement: record model and persistence contract — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

This records phase-one verification. The subsequent [coordinator/writer review](ECONOMY_JOURNAL_COORDINATOR_2026-11-22.md) supersedes the implementation status below; the measurements here remain historical.

## Scope and result

The first production implementation phase adds immutable financial contracts and validated serialization under `Economy/Journal`. The existing economy remains the only active financial authority. There are no startup, command, Coffer, billing or configuration hooks into the replacement yet. No production save is initialized or migrated. The internal storage schema identifier is not a public mod release version.

Verification has passing outcomes for **100 distinct cases**: 42 existing prototype cases plus 58 production-contract cases. The 97-case combined run passed; after three additional safeguards/cases, the final focused run passed all 58 contract cases. The latest focused run includes 54 fast cases, three native restart stages and one contract scale case. The earlier prototype cases include their own two native restarts and native profiling case. Thus the evidence includes two native restarts for each format, not four restarts of a new active production economy.

Production, standalone-test and existing-test-project Release builds completed without warnings/errors. The normal 725-case production regression was not repeated: live service paths are unchanged. No human test or gameplay/configuration decision blocked this phase. No Git commit/push or normal player save/configuration was changed.

## New components

| Source | Responsibility |
|---|---|
| `JournalRecords.cs` | Immutable parties/endpoints, coin state, ledger/account headers, transaction terms/summaries, reservations, adapter evidence, request receipts and typed journal events. |
| `JournalRequests.cs` | Stable fingerprints of business input and matching retries to their original request receipt. |
| `JournalValidation.cs` | Event/commit structure, balanced currency postings, matching coin deltas, version stamps, lifecycle totals, finalization and explicit system-source rules. |
| `JournalCheckpointValidation.cs` | Whole-checkpoint references, request-range coverage, reservation ownership of stored groups, refund budgets and graph checks. |
| `JournalPersistence.cs` | Version/world-bound envelopes, canonical hashes, strict decoding, owned prepared bytes, chunk references, opening-state guard and checkpoint/journal loading contracts. |

The standalone test project now references the production assembly for these internal contracts, without `AtlasMod=true`. It does not stage or start the production mod; the new native scenario explicitly asserts that its ModSystem is absent. Production still excludes all prototype/test sources. The test assembly receives internal access, matching the existing project's test-access pattern.

## Financial record decisions represented

- **Independent identities.** A transaction may contain many requests and journal events. Requests have stable IDs/fingerprints; global event sequences establish ordering. Checkpoint receipt ranges cover sequences without assuming one receipt/event per transaction. Input object-property order/whitespace does not change a fingerprint; duplicate JSON fields reject. Actor, action and financial business input remain bound to a request ID.
- **Separate totals.** Assessed, collected, delivered, reserved, refunded and pending-refund amounts are distinct per currency. Ordinary funding is full-or-unpaid, including multi-currency funding. Partial refunds can be separate positive-valued child transactions; this does not enable partial automatic tax collection.
- **Actual source versus liability.** Terms retain the liable payer. Summaries separately retain the ledger/inventory that funded the payment. A linked refund targets the actual funding owner, which may differ when an authorized faction ledger pays a player's bill.
- **Reservations.** Reservations identify exact stored groups, template hashes, quantities, values and account versions. Combined reservations cannot exceed current group quantities. Frozen/closed ownership metadata and account versions are retained for the future coordinator to revalidate.
- **Refunds.** Linked refunds preserve gross original collection/delivery. Held and recipient-funded refunds have separate budgets. Pending claims reserve refundable value; cancellation releases a claim in the expected projection. Cross-record validation checks those totals against actual child records and rejects missing/cyclic/excess links. Consumed fee/destruction endpoints cannot silently fund an ordinary refund.
- **External evidence.** Inventory/domain/configuration evidence remains identifiable through checkpoints. Evidence may originate from an earlier request in the same transaction. Its provider must still verify it during coordination; a stored hash is not proof that an external action occurred.
- **Conditional actions.** Delivered funds require completed domain evidence. Reserved ledger funding cannot be consumed before domain completion. Uncertain or already completed domain actions cannot be cancelled as ordinary unfunded requests. A zero-currency action can be represented without inventing a positive charge, but finalization still needs an established domain outcome.
- **Explicit administrative operations.** Adjustment, catalogue and distribution events are distinguished from ordinary funding. Adjustments/catalogue changes require reasons. Currency revaluation has an explicit system endpoint. Zero-value identity edits and catalogue changes with no holdings remain recordable without being misreported as collected payments.
- **Catalogue recovery.** Checkpoints retain the accepted catalogue JSON and fingerprint. Catalogue commit events retain both definitions and hashes. Monetary movement data carries the expected catalogue hash and ledger/account revisions. These are the inputs the next coordinator will check against live state.

Unchanged ordinary terms are stored once. Only a revised charge stores its original terms separately. Archive references identify a verified historical prefix through a sequence; a later refund can keep that prefix while retaining its new unresolved state operationally. No historical record is overwritten by this phase.

## Persistence contract

The future namespace is `schreissimplefactions:economy-journal-v1:`. No current startup path writes it. Checkpoint pages separately represent the catalogue, ledger definitions, account headers, individual coin rows, transaction summaries, request receipts and archive references. This avoids making one entire account an indivisible checkpoint page. Prepared pages and manifest bytes are owned privately; returned arrays are copies.

Page references bind keys to SHA-256 content, length, kind, count and sequence. Envelopes bind schema, world, kind, sequence range and payload to a canonical checksum. Required constructor fields, known string enums and the supported event union are enforced; unknown fields/schema/world, duplicate JSON properties, missing/corrupt referenced pages and sequence gaps reject. This detects inconsistency, not malicious rewriting by someone able to replace both data and checksums.

The opening-state API rejects an incompatible-legacy-data flag and rejects introducing unrecorded funds/history into genesis. A missing manifest is a load error, not an invitation to recreate balances. Actual detection of legacy data and runtime cutover belong to the later startup adapter; the existing live world loader is unchanged.

`Load` returns a validated checkpoint **and the subsequent commits to apply**. It does not yet apply those commits to balances. The full event-to-state reducer, optimistic version comparisons against live state, caller authorization, provider receipt verification and domain-specific policy validation remain unimplemented. These types are not a financial execution API and cannot be used as evidence that a new live payment path has passed.

The preparation helper is synchronous and currently materializes a prepared checkpoint. Its 256-record page default and 64 MiB total/block safeguards are format bounds, not a server-thread time budget. Incremental capture, publication, save buffering and scheduling from the prototype have not yet been promoted into this production backend. No native page, archive or old checkpoint is deleted.

## Verification and shape measurements

New coverage includes multiple events per request, canonical input fingerprints, held/delivered refunds, third-party funding, pending refund claims, archived-prefix retention, exact-group over-reservation, multi-currency atomicity, domain cancellation/finalization, retained inventory receipts, explicit administrative sources, zero-value catalogue edits, zero-currency actions, expected versions, strict corruption/schema handling, missing-state guards and copy isolation.

The three native contract stages use the real 1.22.7 save API and the prototype's controlled save buffer in an isolated namespace. They save a checkpoint and a typed journal tail, leave later checkpoint pages unreferenced, restart, explicitly provide the fixture's expected projected state, save again and restart. Request identity, accepted catalogue, coin templates and unresolved review survive. This verifies format persistence, **not an implemented reducer or real new-backend payment execution**. There is no forced termination, power-loss, cold-disk or graphical-client verification here.

The contract shape fixture uses two accounts, one currency and completed transfer summaries. It records aggregate allocation, elapsed synchronous preparation/load and stored size at 1,000/10,000/35,690 records. No timing threshold determines pass/fail. It is not a payment benchmark, native world-save benchmark, final incremental-writer measurement or comparison with the earlier 24-Coffer fixture. See [structured measurements](Profiling/2026-11-22-journal-contracts.json).

The latest 35,690-record checkpoint occupied **35,829,054 bytes (34.17 MiB)** across 284 pages, including the manifest, within the existing 64 MiB safeguard. The helper's allocation and synchronous work remain material; the next writer must schedule work incrementally instead of placing this helper in a live callback. Repeated single-run timings vary with JIT/GC and process state; no production speedup or latency bound is claimed.

Raw TRX, logs, profiling and fingerprints are under `C:\Users\Schrei\Documents\Codex\work\economy-contract-2026-11-22`. `contract-final.trx` is the 97-case combined pass; `contract-verified.trx` is the final 58-case focused pass. `verification.json` records the union and final source/binary hashes. The existing prototype report remains historical evidence for its simpler record format.

## Next phase

Implement the state coordinator and incremental persistence writer using these contracts. That work must connect typed events to checked current account/transaction projections, verify external evidence, preserve one financial authority, control publication at the native save boundary and establish safe audit/receipt retention and storage retirement. Inventory, Coffer, parcel, billing and faction-disposal adapters remain subsequent work. Migration stays deferred under the closed-development decision; production activation waits for all financial paths and their regression/recovery coverage.
