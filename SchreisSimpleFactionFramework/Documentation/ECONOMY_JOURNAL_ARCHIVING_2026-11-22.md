# Economy journal archives and native-page retirement — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

## Status

This extends the inactive [journal coordinator/writer](ECONOMY_JOURNAL_COORDINATOR_2026-11-22.md). The production assembly now supports verified JSON export of finalized event detail and bounded cleanup of obsolete native pages. Current balances, operational transaction summaries, request fingerprints, reservations, held funds and refund budgets remain in world-save data. Archiving neither replays transactions nor rebuilds balances.

The replacement remains disconnected from live startup, commands, billing, inventory and Coffers. The existing economy and its `/ledger archive` commands are unchanged. There are no new commands or configuration keys in this phase, and no migration. Future startup/maintenance adapters must explicitly supply the archive store, actual authorization/provider policy and scheduling.

| Component | Added responsibility |
| --- | --- |
| `JournalArchives` / `JournalArchiveFiles` | Immutable file publication, strict world/content checks and bounded audit-batch caching. |
| `JournalWriter.Compact` | Eligibility selection and verified archive-reference publication without changing financial state. |
| `JournalRetirement` | Trace protected roots, bound candidate selection and verify replacement copies. |
| `WorldSaveJournalStore` | Cancel stale cleanup, remove unreachable pages at the save boundary and isolate cleanup-only faults. |
| `JournalCoordinator` / `IJournalPolicy` | Authorized explicit maintenance and feature/provider eligibility checks. |
| `JournalDictionaryConverter` | Locale-independent exact commit serialization; assessment validation compares exact key membership. |

## Export and compaction

`JournalArchiveLimits` defaults to the existing policy: **30 elapsed real days since finalization**, 256 transactions per batch, approximately 8 MiB of commit detail and a 16 MiB complete JSON file. An additional internal bound caps a batch at 1,024 commit pages. Oversized transactions are skipped without preventing later ordinary records from qualifying. A transaction's pending/review/domain/provider state must be settled too: `IJournalPolicy.CanArchive` is mandatory, and has no permissive production implementation.

Only checkpointed historical commit pages qualify. A typed recovery tail always stays native; no cold balance reconstruction needs an archive file. The archive contains the original typed commits, including full event terms, coin before/after images, reasons, actor/request identity and evidence. It carries a schema, world ID, batch ID, maintenance actor, source sequence and UTC creation/cutoff dates. Each commit's original content hash, range, transaction ID and event count are verified.

Selection orders eligible records by finalization, then committed event sequence and stable ID. This groups equal-age history naturally; it does not change financial collection priority. Page-level archive locations own detail lookup, while operational transaction summaries remain unchanged.

The publication sequence is:

1. Capture current immutable operational state and select eligible native history.
2. Validate and serialize one bounded batch.
3. Write a unique temporary file, flush it, and rename it without overwriting an existing file.
4. Read the published file back and validate its checksum, world/header, rows and exact commit content.
5. Revalidate the captured writer root, rebuild native history-index references with archive locations, and publish one new logical root.

No balance, transaction summary, request receipt or financial event sequence changes during compaction. Operational receipts continue to support duplicate protection and refunds. Later financial activity can append new native detail to a previously archived transaction; its old archive prefix remains immutable.

Failure before root publication leaves the old native history authoritative. A published but unreferenced archive file is retained and ignored, not imported or replayed. Before/after-acceptance root failures retain or restore the prior root under the coordinator's publication rules. If state changes during file preparation, the stale compaction rejects and its unreferenced file remains available for inspection.

`StoredPage` now carries optional transaction identity and archive-location metadata. Operational checkpoint/recovery-tail pages are forbidden from using external locations. This is an internal development-format change; earlier experimental saves are not a migration target.

Review also found a codec defect: default immutable sorted-dictionary deserialization uses the server's culture-sensitive string comparer. Tags such as `a-b` and `a_b` can change order after a decode/re-encode, breaking an otherwise valid commit's exact page hash. `JournalDictionaryConverter` enforces ordinal string ordering on both read and write for these maps. Regression cases cover `en-US` and `tr-TR`, multiple currencies and input dictionaries using a different comparer. This changes no amounts or financial permissions.

## Audit reads and missing files

Audit enumeration follows native history indexes and loads only the referenced archive batches. One audit/maintenance reader retains at most two decoded batches. Wrong-world, missing, modified, duplicate or inconsistent detail produces an explicit audit error. Current reads, new payments, duplicate-request replay and operational refunds remain independent of full archive detail. No missing file authorizes another debit.

The native indexes and compact operational summaries still grow. This phase moves full event detail; it does not expire stable transaction/request IDs, remove operational summaries or make storage unlimited. Full history-reference scans/index rebuilding remain maintenance work, rather than a hot payment path. Callers must serialize archive/retirement maintenance with long audit enumerations; enumerables are not permanent leases on superseded native pages.

## Safe native-page retirement

Retirement is a separate, explicit maintenance operation. By default it prepares at most **128 pages / 8 MiB** per pass. It traces both the current logical root and the previously published native root, validates their required pages, and excludes every native page reachable from either. It considers only content-addressed keys under `schreissimplefactions:economy-journal-v1:page:`. It does not delete the root, another mod's data, an archive file or a physical world/database file.

Native copies of archived commits can be removed only after their replacement file and exact commit content have been verified. Those proofs are read again immediately before removal. The previous root normally keeps the native copy through the archive-publication save; a later maintenance/save pass can reclaim it. Unreferenced staging/checkpoint/history-index pages may also be reclaimed. Temporary staging or any new logical write cancels a prepared cleanup, avoiding deletion of pages a new checkpoint might reuse.

Proof reads are grouped by batch within each pass. Each selected row is checked, but its containing file is decoded/verified once per pass rather than reopened repeatedly in content-hash order. The decoded-file cache remains bounded to two batches.

Cleanup runs only at the normal `GameWorldSave` callback, after financial publication succeeds. Native arrays then remain unchanged while the engine writes the image. Page counts/bytes are work bounds, not a millisecond deadline; planning traces retained indexes and validates protected data. Large individual pages above a pass's byte bound remain for a larger explicitly configured maintenance pass.

A failed financial publication skips cleanup and retains the coordinator's blocked/recovery state. A cleanup-only failure stops reclamation, records `LastRetirementError`, and leaves financial operations available: every page already removed was unreachable from both protected roots. A missing replacement archive discovered before removal keeps its native copy. Plans are transient and may be rebuilt after restart; no persisted deletion queue is required for correctness.

### Verified engine boundary

The installed **Vintage Story 1.22.7** implementation was inspected locally:

- `CoreServerEventManager.TriggerGameWorldBeingSaved` runs mod save handlers before the engine's save handlers.
- `ServerSystemAutoSaveGame.doAutoSave` rejects an overlapping off-thread save before triggering handlers.
- `GameDatabase.StoreSaveGame` serializes the savegame, including its `ModData` dictionary, into one byte payload.
- `SQLiteDbConnectionv2.StoreGameData` writes that payload inside one SQLite transaction and commits it.

Thus retirement edits one complete frozen save image, rather than separately deleting on-disk page files. An unsuccessful database save retains its old complete image; a successful save contains the new root and all pages it needs. No per-payment forced save or invented public save-completion callback is used. The additional old-root protection also preserves in-memory root-restoration safety during publication.

`ISaveGame` exposes no removal method. The optional `IJournalNativeRetirement` adapter uses the verified concrete `SaveGame.ModData` dictionary; unsupported implementations reject cleanup rather than guessing. This is a version-specific implementation dependency to recheck when changing the supported game version. Local inspection artifacts are in `C:\Users\Schrei\Documents\Codex\work\journal-archive-inspection` and `economy-persistence-api`.

This does not claim protection against power loss, arbitrary concurrent file modification, mismatched backups or another mod mutating this backend's private namespace. No forced-termination/power-loss test was performed.

## Files and backups

The future runtime adapter's archive factory uses:

```text
FactionFrameworkJournalArchives/<SHA-256 of serialized savegame identifier>/<batch-id>.json
```

Include that directory with the matching world backup. A world alone retains balances and operational evidence, but may lack full archived audit detail. Keep older archive files when restoring an older world. Neither published orphan files nor historical archive batches are automatically deleted. The existing active-backend archive directory remains separate.

## Verification and measurement

The final combined run passed **155/155 cases**, with no failures or skips: 130 earlier journal cases plus 25 archive cases (16 fast cases, eight native stages/cases including two actual archive restarts, and one native archive profile). Production, standalone-test and existing mod-test builds have zero warnings/errors; the normal production DLL matches the tested copy. The existing active-mod gameplay suite was compiled but not rerun.

Raw TRX, logs, profiles and source/binary fingerprints are under `C:\Users\Schrei\Documents\Codex\work\economy-archive-2026-11-22`. `archive-complete.trx` and `verification.json` identify the final source/build and coverage. Earlier runs and the pre-refinement profile remain available separately.

Coverage includes retention, provider permission, unsettled/review/held/unpaid exclusion, oversized-record skipping, native tail preservation, file/read-back/root faults, stale compaction, corrupt/wrong-world/duplicate archive rows, immutable publication and path validation. Native checks exercise prior-root protection, persisted removal, later refunds, duplicate replay, bounded cleanup, foreign-key preservation, stale-plan cancellation, missing files and before/after removal faults. A further native boundary check ensures failed financial publication cannot run queued cleanup.

The profile creates 1,000 actual alternating transfers between two synthetic ledgers in one currency, exports four verified file batches and drains bounded cleanup through actual native saves. It measures archive creation/verification/index-publication and native cleanup, and asserts unchanged operational state and readable complete history. It is not the 64-player/three-currency/24-Coffer workload or a matched production payment comparison. Cumulative allocation is not retained heap; save elapsed time includes native scheduling. Archive access responsiveness is a maintenance metric, not an ordinary payment latency target.

Final profile measurements:

| Metric | Result |
| --- | ---: |
| Archived transfers / file batches | 1,000 / 4 |
| Private native content-addressed pages, before → after | 1,025 → 30 |
| Private native mod-data bytes, including root, before → after | 4,092,716 → 1,522,302 (**62.8% less**) |
| External archive bytes | 2,847,426 |
| Archive creation + verification + index publication per batch | 257.8–287.9 ms |
| Cleanup passes / default page bound | 8 / 128 |
| Cleanup preparation per pass | 401.4–440.8 ms |
| Native save + cleanup per pass | 571.1–1,404.4 ms |

The first measurement exposed repeated archive decoding: content-hash-ordered candidates interleaved files and thrashed the bounded cache. Grouped proof validation now reads each containing batch once per pass while checking every row, and chronological tie-breaking improves history locality. Before refinement, full-pass preparation took roughly 7.2–9.6 seconds and save/cleanup roughly 7.5–9.1 seconds. The before/refined profiles are retained in [structured measurements](Profiling/2026-11-22-journal-archiving.json). Chronological grouping also reuses more index pages, so the refined fixture creates fewer intermediate pages and takes eight passes rather than nine; the workload is not an identical count of physical deletions.

These are short-run observations, not latency guarantees. Archive allocation remains material: roughly 139–149 MiB cumulatively per batch in this fixture, rather than that amount of retained heap. Planning validates protected pages and scans indexes, and is not fully incremental. Large-scale sustained maintenance still needs profiling before scheduling it in live gameplay. The native byte reduction describes this backend's mod-data image, **not total world-file size**. Full audit information is retained externally, so combined native-plus-archive bytes are higher than native bytes alone before archival. Initial/publish save timings are not a matched world-save speed comparison because dirty world state and runtime scheduling differ.

## Remaining integration work

- Add host lifecycle/scheduling and real caller/provider policies; coordinate long audits and reclamation, coalesce maintenance and retry cancelled cleanup.
- Connect all gameplay fund movements to the single authority without weakening feature-specific eligibility, prioritization or external recovery.
- Run sustained workloads across repeated checkpoints/archives, full native saves and large retained histories. The current creation/cleanup profile is bounded and smaller than the earlier stress fixture.
- Re-run the full active-mod gameplay regression and client checks before a fresh-world cutover. Closed-development migration remains deferred.

No agent-made Git commit or push was performed.
