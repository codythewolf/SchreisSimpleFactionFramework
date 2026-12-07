# Economy journal and checkpoint prototype — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

This report records the original isolated experiment. Subsequent production record/serialization contracts and their non-staged test-project reference are reviewed in [the contract phase](ECONOMY_JOURNAL_CONTRACTS_2026-11-22.md); the current project contains those additional tests. The prototype measurements below remain historical and do not measure the richer production contracts.

## Outcome and scope

An isolated prototype demonstrates smaller ledger commits, incremental checkpoint preparation and duplicate-safe replay while retaining the normal native world-save durability boundary. The final complete run passed **42/42** cases on Vintage Story **1.22.7** and **.NET 10.0.14**, including two genuine graceful server restarts and a three-size profiling scenario. Both prototype and production Release builds completed with zero compiler warnings/errors.

The production economy has not been replaced. The only production project change excludes `Prototypes/**` from source/resource/default-file items. MSBuild evaluation confirmed 164 production compile items and zero prototype sources. No gameplay command, production configuration, saved-data schema, live world, Git commit or push was changed by this iteration. The normal 725-case production suite was not repeated for this isolated experiment.

The [standalone project](../Prototypes/EconomyJournal/README.md) has no production project reference, mod system or command registration. Its Atlas servers load vanilla/Atlas only. The prototype operates on synthetic accounts and its own `ssff:journal-prototype:` namespace in scratch worlds.

## Implemented experiment

- Immutable account coin groups and a structurally shared transaction-ID receipt index.
- One coordinated writer; stale-root checks, expected account versions and before-image hashes.
- Atomic logical movements containing both debit and credit, with exact amount and coin identity/quantity conservation checks.
- Stable transaction IDs separate from journal sequences; conflicting reuse rejects and identical replay returns the original receipt.
- Bounded active journal entries/bytes, sealed immutable journal segments and hash-checked checkpoint pages.
- Checkpoints capture immutable state at sequence S, enumerate it in bounded steps and retain payments committed after S.
- Loading validates the checkpoint, replays later recorded outcomes and checks sequence continuity. Missing/corrupt required state rejects instead of recreating balances.
- Root restoration after rejected/accepted-then-throwing writes, with uncertain outcomes blocked for review.
- A private native save buffer, described below.

This experiment transfers exact stored denominations only. It does not implement production change generation, permission checks, inventory/parcel coordination, held deliveries, open-charge revisions, taxation or Coffer notifications. Opening balances are explicit fixture state. A checkpoint receipt represents one committed movement; the prototype's receipt-count/sequence equality is not suitable for the eventual multi-event charge lifecycle.

## Native save-boundary finding

Inspection of the installed engine found that `SaveGame.StoreData` updates a live `ConcurrentDictionary<string, byte[]>`. `GetSaveGameForSaving` returns the same save object. `GameDatabase.StoreSaveGame` serializes save data into a single payload for `StoreGameData`; the standard autosave path schedules off-thread work and protects against overlapping save passes. These are 1.22.7 implementation observations, not a public atomic multi-key API guarantee or filesystem fsync guarantee.

Therefore, writing an immutable page and then publishing a root is insufficient if both writes can interleave with a non-snapshot dictionary enumeration: a serializer could observe the new root after it has passed the new page's position. A controlled save-image test reproduces that allowed interleaving and confirms it rejects on load. This is not a forced corrupt native autosave or process-termination test.

The final native adapter keeps logical writes in a private buffer. The standard `GameWorldSave` callback writes staged pages before roots while normal world-save preparation is running; later payments modify the private buffer only. Our native key/value image remains unchanged during background serialization. A native callback scenario makes another payment and advances a checkpoint after the buffer has flushed, verifies the published image remains at the earlier sequence, then verifies the next save includes the later activity.

One buffer/writer owns a namespace. There is no separate background economy writer, per-payment forced world save, arbitrary concurrent multi-writer support or cross-feature atomicity claim. Integration must preserve the native callback ordering and normal lifecycle for the supported game build.

If native publication fails, the adapter attempts to restore prior existing roots and blocks further buffer use. Administrator recovery must consider both persisted state and accepted-but-unsaved private work; production diagnostics/recovery for that case are not implemented here.

## Final measured results

The fixture uses **64 synthetic accounts, one currency, one attributed coin group per account and no online players/Coffers**. It creates 1,000, 10,000 and 35,690 committed movements, checkpoints each state and measures 120 more transfers at each size. It also verifies conservation, oldest-ID replay, in-process reconstruction and a native save. There are 360 timed transfers in the final run; setup transactions are additional work.

| Retained transactions before window | Transfer median | P95 | Maximum | Median allocation |
|---|---:|---:|---:|---:|
| 1,000 | 0.250 ms | 0.559 ms | 1.158 ms | 206 KiB |
| 10,000 | 0.420 ms | 0.883 ms | 1.870 ms | 216 KiB |
| 35,690 | 0.514 ms | 0.697 ms | 4.786 ms | 241 KiB |

| Retained transactions | Checkpoint service time | Longest step | Elapsed including deliberate yields | In-process reconstruction | Whole native save |
|---|---:|---:|---:|---:|---:|
| 1,000 | 1.91 ms | 0.61 ms | 87.45 ms | 7.74 ms | 236.77 ms |
| 10,000 | 29.97 ms | 3.39 ms | 887.60 ms | 36.86 ms | 298.78 ms |
| 35,690 | 121.86 ms | 4.74 ms | 3,208.02 ms | 64.05 ms | 912.97 ms |

Checkpoint service time includes beginning/sealing and all steps, but excludes deliberate waits between steps. The final checkpoint uses 512 records per step. Individual account/record work remains indivisible; these observations are not hard latency bounds. Logical commits serialize the bounded active root; they do not perform native disk saves. Control payloads after the 120-transfer windows were 92,163, 95,583 and 104,302 bytes.

The earlier focused profiling run also passed. Its transfer medians were 0.803/0.609/0.415 ms, with a 2.200 ms overall maximum. JIT/GC, fixed test ordering and native scheduling affect these small observations; timing is reported rather than asserted. This is bounded prototype evidence, not an overnight stability result.

The production near-limit measurements around 1.7–1.9 seconds include substantially more feature, evidence, validation and persistence work. They are **not matched A/B observations** against this prototype. No production speedup multiplier or final billing latency is established. The useful result is that this smaller publication path avoids copying/validating the whole retained transaction register on every transfer.

See [the structured final measurements](Profiling/2026-11-22-journal-prototype.json).

## Verification

The final single run contains 35 fast fault/consistency checks, six native scenarios (including three ordered restart stages) and one profiling scenario: **42 passed, zero failed or skipped** in about 1 minute 52 seconds of reported test duration.

Coverage includes duplicate/conflicting requests before and after checkpointing, exact attributed-coin preservation, invalid/unfundable requests, root rejection before/after acceptance, failed restoration, checkpoint failure and retry, post-capture payments, page corruption/missing data, journal ordering, cross-world/currency rejection, forged equal-value coin replacement, stale writers, segment backpressure, byte bounds, orphan exclusion, mixed-generation rejection, save buffering and native publication failure.

The final three native restart stages preserve committed funds and receipt identity through two actual server restarts. The notebook/client interface, live billing and multiplayer gameplay are outside this prototype. Forced termination, power loss, cold-disk reconstruction, native database corruption and simultaneous external writers are not tested.

Reports, TRX, engine-save IL diagnostics and verification fingerprints are in `C:\Users\Schrei\Documents\Codex\work\economy-journal-prototype-2026-11-22`. The final result is `prototype-all-final.trx`; `native-journal-profile.json` contains its measurements. The NuGet packages came from the existing pinned local cache. Initial vulnerability-metadata lookup was unavailable on the restricted network; the offline restore disabled that metadata lookup for the experiment, without changing repository package policy.

## Remaining design work before production adoption

1. **Operational and audit retention.** No old checkpoint, sealed page or orphan is deleted. Full native saves still include all retained keys. Receipt indexes remain proportional to transaction count. A checkpoint drops old movements from its operational references, but a full historical audit index/archive is not implemented; the old pages are merely retained. Safe archive publication, audit references and retirement after a proven save boundary are required before real use.
2. **Large accounts and movements.** Defaults (128 tail entries, 256 KiB tail/pages, 512 KiB control record, 128 journal segments) are experimental safeguards. Full account after-images can be too large for existing production coin/attribute limits. Coin-group deltas or further chunking must be designed before adopting production limits.
3. **Complete transaction lifecycle.** Add prepared operations, charges and revisions, reservations, held/delivered funds, refunds and system issuance/destruction while retaining transaction identity and append-only event history.
4. **Domain coordination.** Inventory and parcel/faction effects still need their own receipts and evidence-led recovery. A ledger checkpoint cannot itself make those external effects atomic.
5. **Production verification.** Repeat the agreed three-currency/24-Coffer workload, billing chronology, recovery/failure matrix and production regression after integration. Public-release migration remains deferred under the user's closed-development policy.

The next recommendation is to settle audit/receipt retention and the complete transaction event contract before replacing any production payment path. The prototype supports the direction; it is not the finished economy rewrite.
