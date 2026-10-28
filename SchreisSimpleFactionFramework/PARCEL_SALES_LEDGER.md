# Parcel sales and seller proceeds

Player and faction parcels can be listed for currency. New sales credit the owning player's or faction's stored ledger, even while its players are offline. Previously saved inventory credits keep their original delivery route.

## Commands

```text
/parcel sale <parcelNameOrId> <currencyTag> <positiveBaseUnits>
/parcel sale <parcelNameOrId> info|cancel
/parcel sale list
/parcel buy <parcelNameOrId> [faction <recipientFaction>] [inventory | ledger <sourceLedger>]
/parcel buy confirm <token>
/currency ledger [transactionId]
/currency collect [legacyCreditId]
/ledger history <ledger>
/ledger reconcilepayments
```

Quote references containing spaces. For example, `/parcel buy "River Estate" ledger "faction:River Town"` buys personally with authorized faction funding; `/parcel buy "River Estate" faction "River Town" ledger "faction:River Town"` also assigns the parcel to the faction. Omitting the source uses carried inventory. No automatic fallback or mixing occurs. Omit ledger selection for free/item-only operations with no currency charge. The seller receives the sale's full base-unit price, not the payer's overpayment; change stays with the selected payer source. Administrator-listed unowned-parcel fees are still consumed as server fees.

## Authority and confirmations

Only a player owner or a faction's current Leader may list its parcel. Owners/Leaders and server administrators may cancel listings. Faction purchases require its Leader; selecting a funding ledger independently requires its `LedgerPay` permission (or owner/server administrator authority). That permission can fund a personal acquisition without granting ownership of the paying faction's ledger. A player cannot buy their own personal listing.

The preview identifies recipient ownership, payment source, price, parcel geometry, currency and access reset. Confirm within 60 real seconds. Authorization, available funds, listing identity/ownership, currency, native protection, recipient leadership/default policy and parcel state are checked again. Disconnect/restart clears previews. Competing, expired or replayed confirmations do not charge twice. Ownership/geometry/listing changes invalidate previews; geometry operations clear sale listings.

## New ledger proceeds

Ownership and a durable credit commit together in the parcel register. The credit records the seller's owner kind and stable identity, sale/listing/parcel IDs, fixed base-unit amount and historical currency definition. It survives later parcel release or assembly. Delivery creates current enabled denominations in the seller's ledger; inventory capacity and seller login are irrelevant. Frozen, unavailable or unresolved ledgers/currencies leave the credit pending for retry. Faction dissolution is blocked while it has pending sale proceeds.

The economy audit uses a deterministic payout ID. If ledger credit succeeds but marking the parcel credit paid fails, retry recognizes the existing payout rather than crediting funds again. Reconciliation runs after purchase and periodically (15 seconds), and administrators can invoke `/ledger reconcilepayments`. `/currency ledger` reports the credit and payment source; `/ledger history` records ledger movements. Ledger access permissions still govern holdings/history inspection.

## Existing inventory credits

Credits saved without a delivery field default to `inventory`. They remain collectable on login or using `/currency collect [creditId]`, using their original `creditpayout` journal and player receipts. Each credit fits entirely in hotbar/bag storage or remains pending; no items are dropped and no partial credit is paid. Changing denominations preserves the fixed base-unit debt. These credits are not silently migrated or paid into both destinations. New ledger proceeds cannot be collected again as inventory.

## Payment recovery

A ledger-funded payment durably reserves/debits its exact value before the parcel action runs. Its inventory journal covers any carried item requirements and identifies the selected ledger. Saved parcel completion evidence determines whether to finalize the debit or restore the original stored coin groups. The source ledger rejects further fund movement, corrections and dissolution until an unresolved reservation is settled; catalogue changes are also blocked during reservations. Confirmed failure restores reserved funds. Unknown journal/inventory/world outcomes remain reserved for review.

Inventory-funded purchases retain their existing inventory journal and compensation behavior. Ledger reservations, parcel ownership/credits and payout status reside in separate durable records; their reconciliation protocol does not claim atomicity across independently restored backups or process termination. Preserve matching world, player and currency-journal evidence. `/ledger reconcilepayments` resolves known outcomes; it does not force ambiguous evidence into a refund or payment.

## Current integration verification

Ledger-funded parcel integration verification (2026-10-27): **60 distinct targeted checks have passing outcomes**. `parcel-payments-verification.trx` ran 54 checks (53 passed; the administrator reconciliation command was incorrectly registered as a native subcommand beneath the existing options parser). The command now uses the ledger parser's dispatch. `parcel-payments-final.trx` passed **16/16**, covering all new payment/restart/compatibility cases, the corrected actual command/payout-marker failure scenario and three existing register/access recovery regressions. The two reports cover all 60 cases; no failed case remains without a passing rerun. Debug/test and Release production builds are clean. The complete suite was not repeated. Tests cover explicit source selection without fallback, confirmation-time permissions/funds, faction funding of personal ownership, carried requirements with ledger fees, offline player/faction proceeds, exact-once delivery, actual server restarts, legacy inventory credits and injected failures. Human verification of native protection repair remains deferred until further parcel development, as agreed. No live-world data or Git commits were changed by this integration.

## Historical inventory-credit verification

Verified against the installed Vintage Story 1.22.7 game/API on 2026-10-26:

- Production build: zero warnings and errors.
- Broader currency/parcel/faction regression selection: 95 tests passed (`currency-ledger-sales-regression.trx`).
- Final sale/ledger selection: 17 tests passed (`ledger-sale-final.trx`), comprising 12 Atlas sale scenarios, three ordered server-restart stages and two record-validation tests.

Coverage includes online/offline sellers, all-or-nothing inventory-space rejection, manual retry, current denominations and disabled currencies, stale/competing/disconnected previews, faction recipient authority/default policies, inspection privacy, native rollback, mismatched or unavailable financial evidence and the uncertain-register write guard. Restart stages verify funding completion before the buyer reconnects, one-time payout replay, unfinished-sale rollback and retained credits after parcel deletion.

Manual multiplayer and visual checks remain deferred to beta.
