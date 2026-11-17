# Parcel sales and seller proceeds

Player and faction parcels can be listed for currency. Sales credit the owning player's or faction's stored ledger, even while its players are offline.

## Commands

```text
/parcel sale <parcelNameOrId> <currencyTag> <positiveBaseUnits>
/parcel sale <parcelNameOrId> info|cancel
/parcel sale list
/parcel buy <parcelNameOrId> [faction <recipientFaction>] [inventory | ledger <sourceLedger>]
/parcel buy confirm <token>
/currency ledger [transactionId]
/ledger history <ledger>
/ledger transaction <transactionId>
/ledger reconcilepayments
```

Quote references containing spaces. For example, `/parcel buy "River Estate" ledger "faction:River Town"` buys personally with authorized faction funding; `/parcel buy "River Estate" faction "River Town" ledger "faction:River Town"` also assigns the parcel to the faction. Omitting the source uses carried inventory. No automatic fallback or mixing occurs. Omit ledger selection for free/item-only operations with no currency charge. The seller receives the sale's full base-unit price, not the payer's overpayment; change stays with the selected payer source. Administrator-listed unowned-parcel fees are still consumed as server fees.

## Authority and confirmations

Only a player owner or a faction's current Leader may list its parcel. Owners/Leaders and server administrators may cancel listings. Faction purchases require its Leader; selecting a funding ledger independently requires its `LedgerPay` permission (or owner/server administrator authority). That permission can fund a personal acquisition without granting ownership of the paying faction's ledger. A player cannot buy their own personal listing.

The preview identifies recipient ownership, payment source, price, parcel geometry, currency and access reset. Confirm within 60 real seconds. Authorization, available funds, listing identity/ownership, currency, native protection, recipient leadership/default policy and parcel state are checked again. Disconnect/restart clears previews. Competing, expired or replayed confirmations do not charge twice. Ownership/geometry/listing changes invalidate previews; geometry operations clear sale listings.

## New ledger proceeds

One shared transaction tracks each new sale under its confirmation ID. The parcel register commits the ownership transfer and its receipt together. The receipt binds the buyer, seller, parcel, listing and agreed price and survives later parcel release or assembly. The inventory journal keeps the slot and recovery evidence under the same ID.

Once the ownership receipt is verified, the transaction marks the funds held for the seller. Delivery credits the seller ledger and completes that same transaction in one world save. If the parcel receipt cannot be updated afterward, a retry repairs the receipt without crediting the seller again. Frozen, unavailable or unresolved destinations keep the proceeds held. Delivery works while the seller is offline and uses the current enabled denominations. Faction dissolution waits while sale proceeds are pending.

Reconciliation runs after purchase and every 15 seconds. Administrators can invoke `/ledger reconcilepayments` and inspect the full sale with `/ledger transaction <confirmationId>`. The buyer can replay the same confirmation to retrieve its recorded outcome. `/currency ledger` reports seller proceeds, and authorized users can inspect ledger movements with `/ledger history`.

## Development saves

This build requires parcel sale credits to use ledger delivery. Use a fresh development world if a save contains old inventory-delivery credits or payout journals. The loader preserves those records for review.

## Payment recovery

A ledger-funded payment durably reserves/debits its exact value before the parcel action runs. Its inventory journal covers any carried item requirements and identifies the selected ledger. Saved parcel completion evidence determines whether to finalize the debit or restore the original stored coin groups. The source ledger rejects further fund movement, corrections and dissolution until an unresolved reservation is settled; catalogue changes are also blocked during reservations. Confirmed failure restores reserved funds. Unknown journal/inventory/world outcomes remain reserved for review.

Retain matching world, player and inventory-journal evidence when restoring backups. `/ledger reconcilepayments` resumes known outcomes and leaves ambiguous evidence for review.

## Current integration verification

The 2026-11-17 cleanup removed inventory payout compatibility. `transaction-parcel-ledger-focused.trx` passed 31/31 sale, payment, command and restart checks. The updated scenarios verify offline ledger delivery, full seller inventories, frozen or disabled destinations, failed ownership transfer rollback, replay and settlement from a saved pending transaction through two server restarts. The complete-suite results are recorded in [FEATURE_STATUS.md](FEATURE_STATUS.md).

### Earlier verification

Ledger-funded parcel integration verification (2026-10-27): **60 distinct targeted checks have passing outcomes**. `parcel-payments-verification.trx` ran 54 checks (53 passed; the administrator reconciliation command was incorrectly registered as a native subcommand beneath the existing options parser). The command now uses the ledger parser's dispatch. `parcel-payments-final.trx` passed **16/16**, covering all new payment/restart/compatibility cases, the corrected actual command/payout-marker failure scenario and three existing register/access recovery regressions. The two reports cover all 60 cases; no failed case remains without a passing rerun. Debug/test and Release production builds are clean. The complete suite was not repeated. Tests cover explicit source selection without fallback, confirmation-time permissions/funds, faction funding of personal ownership, carried requirements with ledger fees, offline player/faction proceeds, exact-once delivery, actual server restarts, legacy inventory credits and injected failures. Human verification of native protection repair remains deferred until further parcel development, as agreed. No live-world data or Git commits were changed by this integration.

## Historical inventory-credit verification

Verified against the installed Vintage Story 1.22.7 game/API on 2026-10-26:

- Production build: zero warnings and errors.
- Broader currency/parcel/faction regression selection: 95 tests passed (`currency-ledger-sales-regression.trx`).
- Final sale/ledger selection: 17 tests passed (`ledger-sale-final.trx`), comprising 12 Atlas sale scenarios, three ordered server-restart stages and two record-validation tests.

Coverage includes online/offline sellers, all-or-nothing inventory-space rejection, manual retry, current denominations and disabled currencies, stale/competing/disconnected previews, faction recipient authority/default policies, inspection privacy, native rollback, mismatched or unavailable financial evidence and the uncertain-register write guard. Restart stages verify funding completion before the buyer reconnects, one-time payout replay, unfinished-sale rollback and retained credits after parcel deletion.

Manual multiplayer and visual checks remain deferred to beta.
