# Economy journal carried payments and withdrawals — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

## Result and activation boundary

The inactive replacement now orchestrates carried wallet payments and exact-group ledger withdrawals with the real caller policy, native currency planner and [inventory provider](ECONOMY_JOURNAL_INVENTORY_2026-11-22.md). The central journal authorizes and records every debit, held balance, delivery and withdrawal refund. Provider files remain native inventory evidence.

`JournalRuntimeOptions.InventoryAdapters` is an explicit internal opt-in, defaulting to false. `FactionFrameworkModSystem` still does not construct the replacement host. Existing commands, billing, deposits, Coffers and parcel operations continue using the existing economy. No new chat commands, exposed configuration keys, migration or Git commit are added.

This is a production-code adapter exercised in scratch worlds, not a gameplay cutover. The earlier provider-only fixtures still use synthetic intent authorization; the new payment scenarios use the real policy and orchestration.

## Implemented flows

| Operation | Funding | Delivery |
| --- | --- | --- |
| Carried payment | Prepare the payer's carried coins using existing highest-denomination selection/change rules; record native debit into this transaction's held funds. | Prepare and credit catalogue-generated equivalent coins to the named recipient's carried inventory. |
| Exact withdrawal | Check direct ledger withdrawal rights and unreserved coin quantities; atomically move the selected exact group quantity from the ledger into held funds. | Insert the exact stored template and quantity into the withdrawing player's carried inventory. |
| Withdrawal refund | Cancel and reconcile uncompleted native delivery attempts. | Return existing held funds to their original ledger/group through a linked refund transaction. No replacement money is issued. |

Both participants must initially be online for a carried payment. Initial full-inventory or insufficient-funds preflight failures record a cancelled intent before deducting anything. Withdrawals likewise preflight receiving capacity before debiting their ledger. A full withdrawal removes the source group; a duplicate still resolves its original business record without looking up that now-absent group.

If inventory availability changes after funding, funds remain held for the original recipient. Retrying does not charge the payer again. A known unsuccessful withdrawal delivery can be retried or explicitly refunded. A frozen/closed original ledger or changed group identity prevents refund delivery; the funds remain held. Refund accounting uses the existing original-transaction budget and records gross history.

## Authoritative business context and native intents

Inventory roots retain their typed business input in `TransactionTerms.ContextJson`: wallet/withdrawal kind, original player, target, currency, amount and, for withdrawals, the exact coin group/template/quantity. This avoids an audit-history scan to resume a payment after restart. The root ID doubles as its initial request ID; subsequent stages use separate request IDs. Duplicates compare the original caller and business arguments and return the existing result.

Transaction summaries retain an `InventoryPlans` map. The new typed events `InventoryIntentRecorded` and `InventoryIntentCancelled` distinguish permission to attempt a particular slot plan from evidence that native items actually changed. Each plan records its actor, direction, player, currency, amount and exact slot checksum. Checkpoint validation matches that plan to its committed request fingerprint. Unresolved plans pin their transaction and prevent finalization.

These context/map properties are omitted when null, preserving the byte representation of unrelated existing journal records. This remains a closed-development contract extension; no migration or compatibility promise for older development worlds is added.

## Authorization and provider boundaries

`JournalLedgerPolicy` binds the actual synchronous caller, then delegates only recognized inventory actions to `JournalInventoryPaymentPolicy`. The policy verifies opening terms, exact stage shapes, participants, held balances, original native intents, ledger rights and complete money movements. Native proofs are verified by their owning provider. Unknown feature/provider actions remain denied.

- Opening a payment or withdrawal requires its actual player caller.
- Withdrawal rights reuse the existing direct faction-rank authorization service. View/deposit rights do not imply withdrawal rights.
- Only the recorded payer or a server administrator can establish payer-side funding or cancel its native attempt.
- The recipient, payer or administrator may resume a recorded delivery. Delivery can credit only the transaction's named payee and available held funds.
- Receiving an authorized gift does not require the recipient to invoke a command: the provider accepts the journal-authorized delivery actor while still checking the named player, value and held entitlement.
- Revoking ledger withdrawal permission prevents new withdrawals. It does not erase an already authorized payout held for that player. Refunds return that payout to the original ledger.

Wallet openings reserve capacity for five journal commits, and withdrawal openings reserve three. A native stage checks capacity for both its intent and settlement before applying slots. Capacity exhaustion starts/yields to checkpoint work and rejects the unchanged request before that stage touches inventory. I/O uncertainty is not classified as an ordinary unsuccessful payment.

## Recovery and retries

Recovery observes native receipts first. A verified applied debit/credit is settled in the journal without applying it again. If no completion receipt exists, a native intent may be cancelled only while its financial movement is unsettled and its player images are known. The journal records cancellation before the provider restores known images; restoration evidence is then recorded separately. Unknown images or contradictory receipts remain for review.

The opted-in host validates business roots, retained intents, provider files and completed proofs before accepting work. Missing required evidence, orphan files or unsupported roots reject startup without resetting world data. Native publication faults retain their evidence and block that provider instance until recovery/reload establishes a safe state.

Login recovery runs through a one-shot callback on the following server tick. Testing on 1.22.7 showed that the playing notification can precede the final connection-state transition; running immediately could leave a valid held payment waiting for the periodic retry. Existing already-playing participants are reconciled when the explicit host loads.

Pending roots are indexed by participant. Periodic maintenance processes at most one queued root per host pulse, with one real minute between retry rounds. Offline/full recipients remain pending; no new payer debit is generated. Completed roots leave the retry queue. This is an internal trial schedule, not a new taxation interval or exposed configuration policy.

## Internal methods

| Method | Arguments and function |
| --- | --- |
| `Pay` | `caller, id, recipientUid, currencyTag, baseUnitAmount, utc`: record and execute a carried-to-carried payment. |
| `Withdraw` | `caller, id, ledgerId, currencyTag, groupId, quantity, utc`: withdraw exact stored coins with ledger withdrawal authorization. |
| `RetryDelivery` | `caller, rootId, utc`: reconcile existing receipts, then retry only the outstanding entitlement. |
| `RefundWithdrawal` | `caller, rootId, utc`: cancel safe unfinished attempts and return existing held funds to their original ledger. |
| `RecoverPlayer` | `serverPlayer, utc`: resume/reconcile that participant's indexed roots under the bound server caller. |
| `Pulse` | `utc`: process bounded pending delivery work. |

Results distinguish completed, held, cancelled and review states, with diagnostic detail when available. These methods are not registered player commands or a public API commitment.

## Verification

The focused new suite passed **16/16** on Vintage Story 1.22.7 / API 1.22.0 with .NET 10. It covers real wallet/change flows, duplicate and changed-input requests, full receiving inventories, direct faction withdrawal rights, preserved binary attributes, emptied-group duplicates, held delivery, before/after provider-publication failures, exact held-fund refunds, page backpressure, actor spoofing, invented native proofs and intent/checkpoint integrity.

Three ordered stages exercise the real policy and host across two actual server restarts: save after native credit but before journal delivery, recover automatically on login, then verify that a later restart and duplicate request preserve subsequent legitimate inventory use. Atlas's replacement scratch directory receives the real provider files explicitly. This is a controlled interrupted-operation fixture, not a forced-termination or power-loss test.

The initial run found a real login-timing defect and a test fixture using the wrong attribute encoding. Both were corrected before the passing focused run. The complete isolated journal regression, including all four existing profiling fixtures, passed **209/209** with no failures or skipped cases. Production and both test projects build with zero warnings/errors. Source/binary fingerprints and final compatibility evidence are recorded in [the verification record](Profiling/2026-11-22-journal-inventory-payments.json).

Final active-mod compatibility passed **14/14**: legacy-writer refusal, eleven authorization cases and two existing native economy scenarios. The production DLL matches both test-project copies. This is targeted compatibility coverage; the full active-mod gameplay suite was not repeated.

No connected-client UI or sustained native-payment workload benchmark is claimed. Inventory roots/provider files are not archived or retired by this phase; provider retention safeguards remain. Deposits, Coffer/cursor integration, domain/parcel receipts, billing/catalogue/dissolution adapters and the coordinated single-writer gameplay cutover still remain. No normal world or live configuration is changed.
