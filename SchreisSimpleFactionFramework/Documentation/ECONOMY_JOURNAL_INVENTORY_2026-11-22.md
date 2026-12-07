# Economy journal native inventory provider — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

Subsequent work adds [real payment/withdrawal orchestration and opt-in host recovery](ECONOMY_JOURNAL_INVENTORY_PAYMENTS_2026-11-22.md). The scope and test counts below describe the original provider-only milestone.

## Result and scope

This phase adds an inactive, reusable native-currency inventory provider with durable slot evidence, persistent player receipts, proof verification and conservative reconciliation. It follows [the runtime/ledger phase](ECONOMY_JOURNAL_RUNTIME_2026-11-22.md).

The provider does **not** create charges, debit/credit ledgers, schedule retries or decide that a transaction succeeded. The central transaction journal remains authoritative. Production startup, commands, billing, inventory services and Coffers still use the existing economy. `JournalRuntime` remains a ledger-only host; it deliberately refuses provider files or retained inventory-backed transaction evidence until the corresponding host/recovery adapter is implemented. No new commands, configuration keys, migration or gameplay activation are added.

The new files are `Economy/Journal/JournalInventoryRecords.cs` and `JournalInventoryProvider.cs`. The runtime gains refusal checks, and `JournalReadView` exposes its immutable world identity to prevent a cross-world callback binding.

## Intended adapter sequence

1. Prepare a virtual `CurrencyInventoryPlan` without changing native slots. Compute its exact slot-plan checksum.
2. Obtain an accepted `inventory.prepare` request from the transaction coordinator. Its business input identifies the player, currency, amount, funding/delivery direction and slot checksum. The retained request fingerprint therefore anchors the provider snapshots in the authoritative journal.
3. Call the provider's `Prepare`. It validates the actual player caller, accepted request/terms, world, catalogue, slot pre-images and net currency value, then flushes and verifies its prepared evidence file.
4. Call `Apply`. It applies the existing inventory plan once, verifies the resulting slot images, records a persistent receipt on the player entity and flushes the applied provider evidence. A failed application attempts the existing plan's exact-image restoration. Uncertain results block further provider work.
5. The future payment/withdrawal adapter must submit the returned proof through its `IJournalPolicy` and record the appropriate funding or held-delivery event. A native completion proof alone does not make a charge paid.

Steps 2 and 5 require the forthcoming production inventory payment policy/orchestrator. The existing `JournalLedgerPolicy` still rejects inventory actions and external proofs. Tests use an explicit synthetic coordinator policy to create intents and settlement events, while the inventory provider and its proof validation are real production code. This phase must not be described as a completed production carried-payment adapter.

## Native scope and validation

- One actual player per operation; hotbar and backpack contents are supported, including slots provided by equipped bags. Equipment/bag slots, mouse cursors and unrelated containers are excluded.
- The actual player must match the actor on the accepted request. Administrative authority permits evidence-based observation/reconciliation; it does not bypass the need for a recorded journal outcome.
- Funding supports an unfunded player-side transfer/deposit intent. Delivery requires held funds for that player; the provider cannot generate an unbacked withdrawal.
- Each changed stack must resolve to exactly one enabled denomination in the accepted currency. The complete before/after value difference must equal the recorded amount. Non-currency mutations and ambiguous identities are rejected.
- Stable asset codes and complete stack attributes use the existing `CurrencyInventoryPlan` codec. Native stack and slot capacity rules are checked. The provider does not invent denomination selection rules; the eventual adapter must prepare the virtual plan with the existing currency/change planner.
- Single-provider ownership, owning-server-thread checks and reentrancy protection apply. Provider evidence cannot be consumed during an unfinished native mutation.

Current technical bounds are 512 changed slots, 8 MiB per evidence document and 4,096 retained operation receipts per player. These are safety limits for this inactive phase, not an unlimited-history implementation or a new server configuration. Receipt retirement and provider performance profiling remain future work.

## Evidence and persistence

Provider files live under `FactionFrameworkJournalInventory/<world hash>/<request ID>.json`. They record the immutable operation, its checksum, a provider stage and an optional diagnostic reason. Stages are prepared, applied, restored or review. The stages describe native inventory work; they are not a second financial transaction log.

Publication checks the prior file image, writes a separate temporary file, flushes it to disk, replaces the intended file and verifies the resulting bytes. Unexpected existing files, altered evidence, malformed/unknown fields, invalid sizes or interrupted temporary files are retained or rejected for review. They never trigger an empty reset. A failed or uncertain publication blocks that provider instance. There is no automatic file deletion or archive retirement in this phase.

The persistent player marker binds the operation checksum and native applied/restored outcome. It is stored in the player's normal saved entity attributes. Provider-file flushing does not make native inventory and world saving atomic; they still have separate save timing. The exact request fingerprint and journal outcome are required during recovery, including when a provider file claims completion.

## Recovery behavior

| Evidence | Result |
| --- | --- |
| Journal confirms the completed inventory movement; matching player receipt exists | Preserve current slots, including legitimate later inventory use. |
| Journal confirms completion; receipt is absent; every changed slot matches its known before/after image | Resolve every target first, apply the recorded after images, verify and write the receipt. |
| Journal confirms cancellation/non-completion; receipt is absent; all images are known | Restore the recorded before images and write the restoration receipt. |
| Player receipt contradicts the journal, a slot image/layout is unknown, or the journal has no settled outcome | Mark provider work for review; do not guess a financial outcome or overwrite unknown slots. |
| A matching persistent native receipt exists but financial settlement is unfinished | `Observe` can establish the native proof without modifying slots; the future coordinator adapter must separately settle or review the transaction. |

The observation method avoids a circular recovery dependency: recording financial completion may require proof of native completion, but native proof can be established from a real saved player receipt before the financial record has been settled. Reconciliation itself does not declare an unresolved charge paid.

All target stacks and known images are checked before a recovery write begins. Setter failures or changes during writing require review. There is no promise of atomicity across multiple native slot setters; retained exact snapshots and receipts support a later evidence-based retry.

## Internal API

| Method | Purpose |
| --- | --- |
| `Prepare(caller, acceptedRequest, player, virtualPlan)` | Persist and verify an accepted intent's exact native plan without applying it. |
| `Apply(caller, requestId, player)` | Apply the in-memory prepared plan once and return native outcome evidence. |
| `Observe(caller, requestId, player)` | Establish a native outcome from a matching persistent receipt, without deciding financial settlement. |
| `Reconcile(caller, requestId, player)` | Reconcile known player images only against the transaction journal's settled outcome. |
| `VerifyEvidence(proof)` | Verify provider identity, accepted intent, value, checksum and native/central completion evidence. |
| `Dispose()` | Release provider ownership and in-memory plans on the owning thread. |

These are internal service methods, not commands or a public API commitment.

## Verification and limitations

Atlas targets the installed Vintage Story 1.22.7 engine / 1.22.0 API on .NET 10 in isolated scratch worlds. The broad journal run passed **192/192**. After the final restored-proof guard was added, the complete focused inventory run passed **23/23**, including two actual server restarts. Together these cover **193 distinct journal cases with passing latest outcomes**. Only the provider proof check and its test file changed after the broad run; the source and binary differences are recorded in [the verification record](Profiling/2026-11-22-journal-inventory.json). Production and both test projects build with zero warnings/errors.

The final active-mod compatibility run passed **14/14**: the legacy-writer refusal case, eleven faction authorization cases and two existing native economy scenarios. The final production DLL matches the copies used by both test projects. This does not constitute a repeat of the full active-mod gameplay suite.

Coverage includes accepted-intent and caller checks, exact plan fingerprints, currency-value/non-currency rejection, duplicate application, carried debit, held delivery, stale/unknown images, cancellation, contradictory receipts, observations independent of financial completion, before/after-publication faults, malformed evidence and safe host refusal. Three ordered restart stages exercise native world and player saving over two actual server restarts. Their old-player/new-world mismatch is deliberately constructed; it is not a forced-termination or power-loss test. Atlas replaces its scratch data directory during restart, so the fixture explicitly carries the real provider files between those directories.

No connected-client UI verification or sustained inventory workload benchmark is claimed. The full active-mod gameplay suite is separate from these isolated replacement tests. Normal gameplay is not switched to the provider, and no Git commit is made.

Next: implement the production carried-payment and withdrawal orchestration/policy, connect proof validation and login recovery to the host, and verify interrupted funding/delivery before any gameplay cutover. Domain/parcel recovery, billing, Coffers and wider activation remain later steps.
