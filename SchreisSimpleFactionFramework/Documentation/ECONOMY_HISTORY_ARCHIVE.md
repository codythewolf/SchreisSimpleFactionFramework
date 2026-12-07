# Economy history archival

Both economy backends can archive finalized transaction detail. The live save retains balances, open obligations, recovery evidence and the references needed to find and verify archived detail. Current settings are shared. Use the storage instructions for the backend recorded by the world. [Backend selection](CONFIGURATION.md#economy-backend-for-development-worlds)

## Shared archive settings

The economy configuration, `ModConfig/factionframework-economy.json`, accepts:

| Setting | Default | Meaning |
|---|---:|---|
| `HistoryArchiveEnabled` | `true` | Enables automatic maintenance; explicit administrator runs remain available when false. |
| `HistoryRetentionDays` | `30` | Real elapsed days since finalization, range 1–36500. |
| `HistoryArchiveBatchSize` | `256` | Maximum records per batch, range 1–1024. |

Use `/ledger reload` after editing. Existing configuration files are not overwritten; omitted properties receive these defaults. Normal configuration initialization includes the new settings in generated files.

## Default journal

The journal archives eligible finalized transaction commits after they are checkpointed. It publishes a verified JSON batch and updates the native history index. Retirement of the old native pages is separate and verifies the archive before removing those pages. Live balances and transaction identity remain available. Audit lookups verify the archive by world, identity, length and checksum.

`/ledger archive info` and `preview` show the next batch from checkpointed history. `run` archives one batch or starts an incremental checkpoint. If it starts a checkpoint, run the command again when the checkpoint finishes. The server starts checking shortly after startup, can process further batches on minute checks, and waits a real day after an empty pass. Disabling automatic archives leaves these commands available.

Journal batches are stored in `FactionFrameworkJournalArchives/<world-hash>/<batch-id>.json` beneath the server data directory. `/ledger transaction` and `/ledger export` accept a `tx-` alias or the full transaction ID. Back up the archives with the native world, player data, configuration and journal recovery files. [Backup and restore procedure](CONFIGURATION.md#optional-backup-during-a-dedicated-server-restart)

## Legacy economy

The following implementation details apply to worlds using the older faction-register economy. Its live faction register retains the compact transaction receipts and batch checkpoints.

### Commands

All three archive commands require `controlserver`.

| Command | Function |
|---|---|
| `/ledger archive info` | Shows retention, automatic status, eligible count, next batch size, approximate bytes, checkpoint/receipt counts and directory. |
| `/ledger archive preview` | Same inspection without removing history or changing balances. |
| `/ledger archive run` | Publishes and verifies one eligible batch, then checkpoints its receipts in the native register. Repeat to drain a backlog. |

The server checks maintenance once a minute. A successful batch with remaining eligible history schedules another batch at the next minute check, draining a backlog gradually. When caught up, empty or unsuccessful, the next automatic attempt is 24 real hours later during that server run. Restarting the server allows a new check. Maintenance runs on the server thread and may still pause it while copying, validating and saving a large register. This is a record/byte bound, not a millisecond budget. Explicit runs do not advance the automatic timer.

### Eligibility

Retention starts when a known final outcome is committed. A pending transaction's old request date cannot make it immediately eligible on completion. Review clears finalization; resolving review starts a new retention interval. Existing records without a finalization timestamp acquire one on their next successful publication, rather than inferring completion from creation time.

Successful ledger/inventory payments, administrative adjustments, catalogue changes, final fee outcomes, delivered parcel sales and fully delivered/resolved tax transactions may qualify. Unknown successful-outcome text is conservatively kept live. Rejected records may qualify once linked inventory receipts are rolled back. Pending, held and review records never qualify. Neither do running transactions, open catalogue intents, pending parcel reservations, unsettled parcel payout markers, unresolved held-fund links or operations with missing/unsettled inventory evidence. `tax-charge` records remain live because obligation reconciliation may still revise or waive them; archived collected-payment records retain their charge history.

Per batch, selected transaction detail is capped at approximately 8 MiB and the complete JSON file at 16 MiB. An individual detail record larger than 8 MiB remains live. Oversized records do not prevent selecting later ordinary records. No automatic deletion of archive files or inventory recovery journals is introduced.

### Checkpoint and failure handling

1. Select finalized records from one current economy snapshot.
2. Serialize a batch containing world identity, source revision, timestamps, a current-holdings hash and full transactions.
3. Write a unique temporary file, flush it to disk, and publish a new batch file without overwriting an existing one.
4. Read it back and verify its byte length, SHA-256 checksum, header and transaction count.
5. In one native register publication, retain the batch checkpoint and compact receipts, remove the selected full records and append the `history-archived` audit operation.

Receipts preserve transaction IDs, request/actor identities, final outcomes, financial legs, domain terms and net ledger deltas. Full before/after coin templates, detailed changes and free-text reasons remain in the archive. Receipt and full-record hashes detect inconsistency. Retained IDs continue to reject repeated or mismatched requests, including when an archive is unavailable. Tax validators, creditor logs, native inventory outcome checks and parcel settlement use retained proof rather than depending on archive reads.

The holdings hash describes the source checkpoint; it is not compared with future balances, which legitimately change. Hashes detect accidental inconsistency and are not an authentication mechanism against someone who can rewrite both world data and archives.

A failure before checkpoint publication retains the old live records. If the archive file was already published, it may remain unreferenced. Such files are ignored rather than imported or replayed. Restoring an older world snapshot likewise uses its own recorded checkpoints. Unreferenced-file cleanup is deliberately deferred.

Native `StoreData` updates the savegame's in-memory mod-data collection; it does not force an immediate database disk commit. Ordinary world saving persists the coherent faction/economy structure. The archive is verified before this checkpoint can be published. This preserves the existing native-save continuity model, without claiming a distributed transaction with arbitrary inventory/mod files or protection from inconsistent backups.

If an archived inventory operation later needs review, the verified full record is restored to the live transaction list before changing its recovery state. If its detail is unavailable, recovery is deferred rather than guessing. Ordinary current holdings and compact duplicate protection do not require the archive file.

### History and backups

`/ledger history <ledger> [page]`, `/ledger transaction <id>`, `/ledger export <id>`, `/currency ledger <id>` and carried-payment inspection include archive-aware detail. Existing view/administrator restrictions remain. Queries load only the referenced batches; no full archive import occurs at startup. Ledger pages sort by descending request timestamp and then stable ID.

Tax logs/notebooks use retained settlement metadata. Missing, modified or wrong-world archives produce an explicit recovery/audit error when their detail is requested; they do not authorize another debit. Current balance inspection remains available.

Archive files are under the server's data directory:

```text
FactionFrameworkEconomyArchives/<SHA-256 of serialized savegame identifier>/<batch-id>.json
```

Back up this directory with the matching world and existing `FactionFrameworkCurrency` inventory journal/player data. `/ledger archive info` prints the actual archive directory. A world backup alone retains balances and operational receipts but cannot provide archived full audit detail. Retained archive JSON also prevents missing configuration files from being silently regenerated as a fresh setup. Do not open an archived world with an older build that lacks receipt support. CSV export, automatic orphan cleanup and external database storage are not part of this implementation.

### Performance limits

Performance priorities distinguish operational records from full audit detail. Normal balances, payments, billing and saves should not open full archive files. Their compact retained evidence remains operational data and still contributes to the live-register footprint. Archive inspection and exceptional recovery may take longer; they are maintenance/audit work, rather than ordinary interactive payment paths.

For archival itself, prioritize consolidation/creation throughput, peak allocation, server pauses and reliable publication/recovery. Audit lookup timing is secondary. A slow maintenance lookup should still avoid unnecessarily blocking unrelated server work. Slower archive inspection is not a reason to discard recovery evidence or audit history automatically; no new deletion policy is introduced here.

Full records are smaller after consolidation, but compact receipts and batch indexes still grow with completed transaction count. Unresolved obligations, cycle histories and external inventory recovery journals are not compacted. The 64 MiB economy safeguard remains. Writes still copy/validate the current register, and automatic archival is synchronous. This change reduces historical detail in that path; it does not make storage unlimited or eliminate large-write/billing costs.

Verification and measured results are recorded in [the archival implementation report](ECONOMY_HISTORY_ARCHIVE_2026-11-21.md).
