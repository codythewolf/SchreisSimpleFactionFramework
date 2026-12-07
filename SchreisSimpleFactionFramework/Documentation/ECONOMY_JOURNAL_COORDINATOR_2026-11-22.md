# Economy journal coordinator and incremental writer — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

This records the coordinator milestone. The subsequent [archive and retirement review](ECONOMY_JOURNAL_ARCHIVING_2026-11-22.md) supersedes the archive/storage-retirement status below; its original verification and measurements remain historical.

## Status and scope

The second replacement phase implements checked event-to-state reduction, immutable scoped reads, logical commit publication, incremental checkpoints and a native world-save buffer. These are actual production-assembly components under `Economy/Journal`, exercised by the standalone journal test project. They are **not instantiated by mod startup, commands, billing or Coffers**. The existing economy remains the sole live financial authority. No migration or live save/configuration change is introduced.

The earlier [record-contract review](ECONOMY_JOURNAL_CONTRACTS_2026-11-22.md) and [simplified prototype report](ECONOMY_JOURNAL_PROTOTYPE_2026-11-22.md) remain historical measurements. Their statements that the production reducer/writer are unimplemented describe those earlier phases; this report supersedes that implementation status.

## Components

| Component | Responsibility |
| --- | --- |
| `JournalState` / `JournalReadView` | Immutable operational roots; indexed ledger/account/transaction/request reads; cached account value and reserved-quantity indexes. Full snapshots are explicit cold/diagnostic operations. |
| `JournalReducer` | Deterministically validates and applies one commit to a candidate root, updating only affected records/indexes. Replays accepted facts without invoking current authorization, an inventory action or an ownership command. |
| `JournalCoordinator` | Serializes requests, verifies identity/authority, checks expected transaction/account/catalogue versions, applies candidate events, publishes the writer's root and then promotes in-memory state. |
| `IJournalPolicy` | Mandatory boundary for actual server-caller authorization, feature policy, currency-planner validation and external receipt verification. No permissive production implementation is supplied. |
| `JournalWriter` | Content-addressed immutable commit pages, atomic logical root comparison/publication, incremental snapshot enumeration and linked audit-history indexes. |
| `WorldSaveJournalStore` | Single owner per native save; buffers logical activity until `GameWorldSave`, publishes pages before the root and leaves native bytes unchanged while the engine serializes the save. |

Internal ledger-registration/status events and an administrative-effect marker were added to the contract. Freezing/closing a ledger is recorded; closure cannot discard holdings/reservations or reopen a closed ledger. Zero-value configuration operations can complete once and cannot subsequently be cancelled as though they never occurred. There are no new chat commands or configuration keys.

## Request and recovery behavior

1. The policy binds the request actor to its real caller. A previously committed request with the same fingerprint returns its receipt without charging again; reuse with different input rejects.
2. The coordinator checks the transaction revision and prepares an ordered commit. The policy validates its authority, currency plan and external receipts. Per-event checks receive the candidate state immediately before that event, including a transaction opened earlier in the same commit.
3. The reducer checks actual before-images, account and ledger revisions, current catalogue hash, frozen/closed state, source/destination parties, monetary balance and reservation/refund budgets. All affected projections are validated before persistence.
4. The writer stages immutable bytes and compares the expected published root. Only a successful publication promotes the candidate root. A stale writer cannot overwrite another writer's root.
5. Cold opening validates checkpoint pages, reconstructs indexes and replays the typed journal tail through the same reducer. It does not re-run external side effects or require today's caller/provider to authorize yesterday's accepted facts. Required missing/corrupt operational data rejects loading; no empty-balance fallback exists.

Funding is full-or-unpaid across the transaction's assessed currencies. Reservations protect exact stored groups without debiting money. Conditional ledger funding requires both a matching reservation and established completed domain evidence. Prepared/uncertain domain outcomes cannot be cancelled by an elapsed timeout. Inventory funding requires a completed adapter receipt; the core records this evidence but does not deduct physical inventory.

Held delivery cannot debit the payer again. Linked refund requests reserve a source-specific refund budget and return value to the actual funding party. Gross original collection/delivery remain unchanged; refund totals are separate. Refunds wait for established original outcomes. Administrative postings cannot consume held funds outside delivery/refund accounting. Ordinary movement rejects frozen ledgers; explicit administrative correction requires a frozen ledger, preserving existing behavior.

Every retained proof must refer to a committed request in the same transaction, including the current commit. An established completed/not-completed receipt cannot be rewritten into a different outcome. Uncertain/prepared evidence may be resolved by a verified provider receipt. Changed history remains in immutable journal events.

An invalid candidate throws before publication and changes neither balances nor the request receipt index. Normal unsuccessful funding attempts can explicitly commit `AttemptRejected`, leaving the charge open. Domain adapters will be responsible for translating expected business failures into those audited attempts; the low-level coordinator does not automatically invent failure events for malformed/unauthorized input.

## Checkpoints, history and save failures

Beginning a checkpoint captures an immutable root without copying history. Each step enumerates at most 128 records by default, targeting a 256 KiB page. Account headers and individual coin rows are separate, so one whole ledger is not a checkpoint work unit. A single large record is still indivisible: these are work/size bounds, **not a hard wall-clock deadline**. The existing 64 MiB checkpoint/block safeguards remain. The default active tail is limited to 1,024 commit pages and the manifest to 1 MiB; exhaustion rejects new commits until checkpointing catches up. These internal trial limits are not new server configuration.

Payments may continue between steps. Final publication installs the captured checkpoint and retains all newer tail commits. A failed step abandons its advanced iterator; the old published checkpoint/tail remain authoritative and a fresh job can retry. Unreferenced staging pages do not become balances.

Checkpointed commit references move into immutable linked history-index pages. Current balance reads/recovery do not enumerate old audit detail. A missing historical page leaves operational reads available and produces an explicit audit-read failure. This is not evidence that an archive export or retirement process has completed.

At a normal native save callback, the store verifies its previous native root, writes staged immutable pages and then the new root. Logical writes after that callback remain private until the next save. Successful logical publication is not an acknowledged durable disk write; normal world-save durability is unchanged, with no per-payment forced save.

Before/after-acceptance logical publication faults attempt verified restoration. If the outcome/restoration cannot be established, further commits are blocked. Native save failures retain the complete private root/page evidence for administrator recovery and block spending, even if the previous native root is restored. A foreign native root is preserved rather than overwritten. No automatic decision discards accepted-but-unsaved activity after such a failure.

## Verification and measurements

Raw TRX, logs, profiling and source/binary fingerprints are in `C:\Users\Schrei\Documents\Codex\work\economy-coordinator-2026-11-22`.

The final combined run passed **130/130 cases** with no failures/skips: 100 earlier prototype/contract cases and 30 coordinator cases, including the coordinator profile. Production, standalone-test and existing mod-test builds have zero warnings/errors; the normal production DLL matches the tested copy. The existing active-mod gameplay suite was compiled but not rerun. `journal-final.trx` and `verification.json` identify the final run and source/binary hashes.

The correctness fixture covers both accounts, held delivery, linked held/recipient refunds and cancellation of unfunded refund claims, exact reservations, domain outcomes, rejected plans/authority/providers, revisions, ledger status, explicit issuance/disposal and catalogue changes. Publication checks include before/after-write faults, uncertain restoration, a stale second writer, interrupted checkpoints and corrupt-but-checksummed replay evidence.

The three ordered native coordinator stages use the installed Vintage Story 1.22.7 server and perform two actual graceful restarts. They restore balances from real reducer replay, resume held delivery/refunds during a checkpoint, preserve gross amounts and replay old request IDs safely. Separate native cases exercise save-image freezing, after-write failure and foreign-root preservation. The active mod is deliberately not loaded in these scratch worlds.

The coordinator profile uses two synthetic accounts, one unit-valued denomination, 120 alternating actual reducer/writer payments per scale, and cold checkpoints with 1,000/10,000/35,690 completed transaction/request summaries. Its historical prefix deliberately has no audit-detail body; this measures retained operational shape, not archival completeness. Correctness audit coverage uses separate complete histories. Reported allocation is cumulative managed allocation, not retained heap. Checkpoint service time excludes host scheduling/yields. Cold reload includes full validation/index reconstruction. Timings have no pass threshold.

Final combined-run measurements:

| Retained transactions | Payment median / p95 / maximum | Checkpoint steps | Checkpoint service / longest step | Cold reload |
| ---: | ---: | ---: | ---: | ---: |
| 1,000 | 0.657 / 1.992 / 3.062 ms | 22 | 51.1 / 5.6 ms | 94.1 ms |
| 10,000 | 1.021 / 2.011 / 3.712 ms | 164 | 431.6 / 7.0 ms | 809.5 ms |
| 35,690 | 2.624 / 4.708 / 18.535 ms | 564 | 1,818.7 / 31.7 ms | 3,053.0 ms |

The largest checkpoint has 37,282,827 bytes of pages plus a 161,124-byte manifest. Its checkpoint allocation is about 981 MiB cumulatively across all steps; median payment allocation is about 1.78 MiB. These costs are still material. Manifest serialization scales with its page-reference count, and full retained summaries still determine checkpoint/reload work. Payments here precede the new incremental checkpoint: the seed checkpoint uses the older helper's 256-record packing, whereas the writer emits at most 128 records per step. The profile does not measure subsequent steady-state payments after repeated checkpoints.

An earlier combined run observed a **940.653 ms maximum payment** at 35,690 records despite a 2.023 ms median; the final repeat's maximum was 18.535 ms. The outlier is retained in the structured report, not excluded as a correctness failure or attributed to a proven cause. This short experiment does not establish a latency ceiling or sustained-load stability. See [both recorded profiles](Profiling/2026-11-22-journal-coordinator.json).

These results do not replace the 64-player/multiple-currency/24-Coffer gameplay benchmark, the full active-mod regression, forced termination/power-loss testing or graphical client verification. They do not establish a production speedup ratio against earlier end-to-end payments.

## Remaining work before activation

- Implement verified archive export/compaction and safe native-page retirement, including interruption and save-acknowledgement handling. Current code deletes no native page and still retains all transaction/request summaries, so native storage grows.
- Supply real caller/permission, currency/change-planner and provider-recovery adapters. Synthetic test policies/templates do not establish real item/parcel semantics.
- Integrate every movement path through the single authority: inventory, ledgers, Coffers, parcel transfers, billing/held collection, catalogue changes, administrative corrections and faction disposal. Preserve their feature-specific eligibility and collection order.
- Add host scheduling/backpressure and bounded notifications/refresh behavior; checkpoint APIs currently require an explicit caller to begin/step work.
- Re-run matched end-to-end workload, multi-currency/restart/recovery and production regression before selecting a fresh-world cutover. Legacy-data detection belongs to that adapter; closed-development migration remains out of scope.

No code was committed or pushed by the agent.
