# Scoped billing preparation reads — 2026-11-22

## Scope

This follows the [batched billing trial](BILLING_BATCHING_REVIEW_2026-11-22.md). The performance priority is responsive live economy work and controlled consolidation/archive creation. Full archive inspection is maintenance/audit work; it does not need the same response target. Compact evidence needed by the running economy remains live. No archive files or historical receipts are deleted or reformatted.

Charge synchronization previously copied the complete faction/economy world to read membership/upkeep terms, copied the economy before determining whether charges changed, and copied it again for a revision-only check. Cutoff-marker writes also used redundant economy before-images even though they changed no funds.

`TransactionTaxCharges.cs` now reads detached dictionaries of immutable first/current charge terms and materialized immutable faction bill terms. It reads retained archive summaries directly, without opening archive files. Unchanged synchronization creates no economy or whole-world snapshots and performs no publication. Changed charges and cutoff markers use one detached economy candidate and a revision check through the existing read context.

The private metadata publication path can only be reached by the charge/marker operations in this file. These operations change no balances, coin groups or funding legs. Full register validation, the 64 MiB guard, native publication/restoration, revisions, audit history and separate charge/funding commits remain. Duplicate requests in one call preserve their ordered term history; original-term conflicts reject without publishing.

## Verification

**32/32 targeted checks passed** on Vintage Story 1.22.7/.NET 10. Two new Atlas scenarios verify:

- One economy snapshot for changed charges, zero economy/whole-world snapshots for unchanged terms, no revision/native-byte change on no-op or conflict, retained term-history ordering and unchanged balances.
- Failure after native storage accepts a charge or cutoff-marker update, followed by exact restoration of the old bytes, revision, marker and funds.

Existing archived-payment coverage now forbids full archive resolution while synchronizing charges and asserts zero economy/whole-world snapshots. The run also includes prior copy, batch, chronology, membership, upkeep, manual-payment and real restart cases. Both matched profiling pairs passed **2/2**, including native restart and exactly-once checks. The final ordinary/profiling builds are clean. Ordinary discovery contains 725 cases, with profiling excluded; the entire 725-case suite was not repeated. The earlier 723-case full regression remains historical evidence for the preceding build.

Raw verification and profiling output is under `C:\Users\Schrei\Documents\Codex\work\billing-preparation-2026-11-22`.

## Matched preparation profiling

Both builds use 64 known players, 24 online/open Coffers, 43 factions, 326 parcels, 103 SoIs, three currencies and 35,690 synthetic retained-history records. Each history state has two one-payment windows, two Coffer round trips/saves and one complete 355-bill cutoff, followed by a native restart. This is four ordinary payments overall, not the 120-payment stability test. The automatic batch settings remain 32 attempts/1,000 ms.

| Observation | Live history, before → after | Archived history, before → after |
|---|---:|---:|
| Initial cutoff callback | 6.713 → 6.057 s | 7.756 → 6.145 s |
| Initial callback reduction | 9.8% | 20.8% |
| Whole cutoff elapsed time | 37.315 → 36.097 s | 40.293 → 34.787 s |

The initial callback includes assessment, metadata/charge publication and the first settlement batch. These are single observations per state/build on separate native worlds in fixed order, not statistical bounds. They do not isolate every individual phase or establish client/network responsiveness, overnight stability or filesystem fsync. The archived phase follows live history and contains additional legitimate activity; comparisons match each state across builds.

See [structured comparison](Profiling/2026-11-22-billing-preparation.json). The preparation-focused files carry `PreparationOnly=true` and use their own filename prefix, preventing them from being mistaken for the full stability workload.

## Remaining work

This is a reduction in redundant reads/copies. The initial callback still takes approximately six seconds here; assessment and publication remain synchronous. Splitting assessment across callbacks or changing persistence/data ownership would require a separate design step, including retaining correct spending restrictions before every target charge has been issued. Full audit lookup speed is secondary to that work and to safe archive creation.

No new commands, configuration keys or saved fields are added. No live player world/configuration, Git commit or push is changed.
