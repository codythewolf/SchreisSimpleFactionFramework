# Economy history archive implementation review

This iteration implements the agreed real-time retention and JSON archival design following [scoped economy reads](SCOPED_ECONOMY_READS_2026-11-21.md). Native world-save storage continues to own current money and operational financial state. No external database, historical balance replay or migration to a new storage engine was introduced.

## Changes

- `EconomyArchiveReceipt`, `EconomyArchiveBatch` and `EconomyArchiveFile` distinguish compact world-save evidence from full external detail. Receipts retain final state, request identity, financial legs, domain terms and aggregate ledger deltas, with integrity hashes.
- `TransactionArchiveStore` binds files to the savegame identifier, writes/flushes immutable batches and verifies them before checkpointing. The checkpoint records source revision and holdings hash without changing holdings. Interrupted publication leaves original live records authoritative and ignores unreferenced files.
- `EconomyHistoryArchive` selects eligible history, enforces retention/record/byte limits and supplies administrator commands plus bounded automatic maintenance. Retention starts at a committed final outcome, clears during review and restarts on resolution. Pending/held work and unsettled inventory evidence remain live.
- Transaction duplicate guards, tax and SoI validators, creditor logs, parcel settlement and carried-payment outcome checks now recognize compact evidence. Reopening an archived inventory operation for review restores its verified full record first.
- Ledger and currency history inspection resolve archived detail on demand. Missing/corrupt files fail affected audit queries without treating old IDs as new requests. No archive files are read by ordinary balance/Coffer refresh paths.
- Default economy configuration contains retention controls. Retained archive JSON participates in the conservative first-run configuration guard. Operator files and real-world data were not modified.

The [operational guide](ECONOMY_HISTORY_ARCHIVE.md) lists settings, commands, eligibility, backup requirements and failure behavior.

## Correctness coverage

New tests cover finalization age and review reset; compact net amounts and edited proof; invalid retention/batch bounds; duplicate live/archive IDs and malformed evidence; balances, full audit and exactly-once payment after reload; missing/corrupt files; checkpoint-write failure and orphan retry; pending/review pinning; inventory-review rehydration; carried-payment outcomes without archive detail; maintenance toggles, backlog pacing and daily idle checks; completed SoI fee and parcel sale proof; and held/delivered tax evidence and creditor logs. Configuration validation also checks retained archive evidence.

The scale scenario inserts synthetic finalized transfer history with alternating quantities around actual starting balances. It is a storage/commit measurement; it does not claim to have executed a thousand player payments. Real service payments around the archive pass exercise the ordinary debit/credit path.

## Executed verification

All **121 distinct current cases selected for this iteration have passing outcomes**, including **22 new cases**. The final normal Release solution build has zero warnings and errors. Discovery contains **659 cases** and excludes opt-in stress scenarios; this was targeted verification, not a complete 659-case rerun.

| TRX report | Outcome |
|---|---|
| `history-archive-regression.trx` | 75/75, covering economy/Coffers, currency, transactions, parcel payments, tax funding/delivery/refunds and SoI upkeep. |
| `history-archive-final.trx` | 61/64 initially; the three fixture/selection failures below were subsequently corrected. Includes configuration, native restart and archival follow-up checks. |
| `history-archive-corrections.trx` | 5/5: corrected payout-marker fixture and both complete boundary/wilderness restart classes. |
| `history-archive-native-restart.trx` | 2/2: a nonempty archive and native checkpoint survive a full server restart; full audit, attributed holdings and duplicate-payment protection remain valid. |

The new restore fixture initially left a payout completion ID behind while restoring its visible marker; it now restores the complete prior parcel-register state. The broad `Configuration` filter also selected only stage two of two existing restart classes; both were rerun with their setup stages. An earlier pilot used an overlong synthetic player name, corrected to the engine's 16-character limit. These were test setup issues; no unresolved failures remain.

The native archive restart scenario stages matching configuration, player data, inventory receipts and archive JSON alongside the saved world. It checks the stable world identifier, byte-equivalent full transaction detail and an exact payment retry without another debit or credit. Service reload, missing/corrupt-file, checkpoint failure and inventory-review scenarios test their separate recovery paths.

Raw logs and the coverage summary are under `C:\Users\Schrei\Documents\Codex\work\economy-history-archive-2026-11-21`; TRX reports are in the sibling test project's `TestResults` directory. The report union was compared with final discovery rather than counting obsolete renamed methods as additional current cases.

## Focused measurement

[Recorded samples](Profiling/2026-11-21-history-archive.json) use two simulated players, one currency and 1,000 synthetic finalized transfers, plus setup/measurement operations. They retain every current holding and resolve the full archived transaction set.

| Measure | Result |
|---|---:|
| Live economy JSON before consolidation | 1,707,715 bytes |
| Live economy JSON after consolidation | 1,047,412 bytes |
| Live size reduction | 38.67% |
| Explicit archive passes | 4 |
| Combined archive-loop duration | 652.80 ms |
| Median payment before consolidation | 262.93 ms |
| Median payment after consolidation | 209.28 ms |
| External archive JSON | 1,719,558 bytes |
| Retained compact receipts | 1,017 |

Each timing sample averages a real outward/return payment pair; three samples were recorded on each side, with no timing pass threshold or excluded warmup. Checkpoint audits and measurement transactions are included in the resulting register. These small-sample timings are indicative, not a server-capacity claim. Archival trades additional external audit storage for a smaller live register; it does not reduce total on-disk history to the size of the checkpoint.

## Limitations and follow-up

Compact receipts and checkpoint indexes continue growing with transaction count. Short transactions may provide little or no size benefit after retaining their necessary metadata and integrity proof. Unresolved obligations, cycle records and external inventory recovery journals are not compacted. The 64 MiB economy safeguard remains in force.

Whole-register copying/validation, source-state hashing and synchronous native persistence still cost time. Per-batch limits do not guarantee a server frame-time ceiling. The previous nine workload combinations and near-capacity stress sweep are not automatically repeated by this focused scale measurement.

Archive backup/restore needs the matching world and recovery files. There is no automatic orphan cleanup, archive pruning or CSV export. Native `StoreData` does not independently force a disk save. No guarantee is made across arbitrary external edits, missing evidence or mismatched backups. Existing human/client and combined billing-restart deferrals remain open.
