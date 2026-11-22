# Scoped economy reads — 2026-11-21

This is the first performance refactor following the [initial profiling](PERFORMANCE_PROFILING_2026-11-21.md). The economy remains in its existing native world-save format. Ledger ownership, currency/coin-group hierarchy, financial transaction authority, recovery receipts, command syntax and storage safeguards are preserved.

## Implementation

- `EconomyReadState` provides direct indexes for ledger ID, owner identity, Coffer ID and faction references. It indexes pending parcel reservation IDs and builds immutable currency projections on demand. The read context does not copy or index transaction history.
- Ordinary ledger inspection returns a detached copy of the requested ledger. Coffer views use immutable coin-group projections, preserving separate full item templates even when groups share a catalogue entry ID.
- Availability/catalogue checks use the scoped status and a cached catalogue comparison. Catalogue fingerprints are cached against detached published configuration; a caller retaining an edit draft cannot alter the active catalogue afterward.
- Read contexts are invalidated when state is published or loaded, including a load with an unchanged economy revision. Previous contexts are discarded from the service cache so they do not retain an earlier full world state between operations.
- One Coffer refresh pass shares its read context. Each session still checks its connection, native interaction range, local claim access, assignment, ledger closure and current direct permissions before retaining an unchanged view. A reentrancy guard prevents nested refresh loops.
- A click checks the current holdings basis as well as its session revision. If a normal refresh notification was missed, the old click refreshes the view without moving funds.

The 250 ms safety listener and synchronous change notifications remain. Per-record notification queues, segmented world-save records, smaller transaction-write candidates and historical storage redesign are separate follow-up work. Low-level reads never create records; existing commands retain transaction-backed ledger creation on first use.

## Profiling comparison

All fourteen profiling scenarios passed again with the same deterministic fixtures and installed game/runtime baseline. [Structured comparisons](Profiling/2026-11-21-scoped-reads.json) retain each workload's before/after median and allocation values, the new upper sample and actual fixture sizes. Raw samples and output are under `C:\Users\Schrei\Documents\Codex\work\economy-read-refactor-2026-11-21`.

These are ranges of medians across the nine matrix combinations at 24 online players:

| Operation | Before | After |
|---|---:|---:|
| Ledger inspection | 59.95–99.11 ms | 0.010–0.095 ms |
| Refresh 24 unchanged Coffer views | 1,398–1,948 ms | 0.212–0.664 ms |
| Payment without open views | 317–552 ms | 263–445 ms |
| Payment with 24 views | 3,244–4,476 ms | 261–388 ms |

Unchanged 24-viewer refresh allocation fell from approximately 648–887 MiB to approximately 98–272 KiB per operation. Typical ledger inspection now allocates approximately 8–41 KiB in these fixtures. Allocation volume measures created objects, not retained memory.

The focused retained-history sweep shows the distinction between read and commit costs:

| History | Inspection before | Inspection after | Payment before | Payment after |
|---|---:|---:|---:|---:|
| 10,000 retained transfers | 818 ms | ~0.08 ms | 3.75 s | 2.92 s |
| 36,958 retained transfers (~58 MiB) | 3,260 ms | ~0.08 ms | 13.08 s | 9.93 s |

The 64 MiB safeguard still rejected the oversized candidate without changing the register revision. Explicit whole-economy snapshots remain expensive, as expected for the preserved persistence path.

Funded monthly billing took 47.75 seconds versus 50.76 seconds previously. Frozen-creditor billing took 47.01 seconds versus 49.83 seconds, and unfreeze delivery took 17.76 seconds versus 18.46 seconds. The financial outcome assertions passed. These one-shot measurements continue to identify transaction preparation/validation and bounded billing work as follow-up priorities.

The existing method limits apply: small sample counts, excluded warmups, fixed phase order, native embedded server, single-page Coffers and one initial coin group per denomination. This is evidence of a substantial read-path improvement, not a live-player capacity or rendering claim.

## Correctness coverage

Six new cases cover:

1. Detached ledger/faction/Coffer records and immutable, distinct attributed coin groups.
2. Independent values in old and newly prepared read contexts.
3. Side-effect-free reads, detached command results and invalidation after same-revision reload.
4. Live faction permission revocation while preserving unchanged view revisions.
5. Rejection of stale holdings clicks after deliberately suppressing a change notification.
6. Protection of published currency configuration from a retained edit draft.

The initial targeted run passed 29 cases across economy/Coffer/recovery scenarios, faction authorization and the new tests. Final verification passed 43 cases, repeating the six new cases alongside all fourteen profiling scenarios and additional currency, transaction and parcel-payment scenarios. The two TRX reports contain 72 passing executions covering 66 distinct cases. All fourteen profiling reports have `Completed=true`.

The final normal Release solution build has zero warnings/errors. Ordinary discovery contains 637 cases and excludes profiling scenarios. This targeted verification does not repeat the complete 637-case regression suite. Reports are in the sibling test project's `TestResults/economy-scoped-reads.trx` and `TestResults/economy-scoped-profiling.trx`.

## Next review

Scoped reads address the frequent Coffer/inspection costs without changing world-save storage. Large payment commits and synchronous billing still warrant redesign. The next persistence discussion should evaluate coordinated current-state records and immutable completed-history segments within world-save data, including savepoint consistency, actual autosave cost, restore behaviour and the shared data-size limit. No external economy database has been introduced.
