# Parcel sales and seller proceeds

Player and faction parcels can be listed for currency. Sales credit the owning player's or faction's stored ledger, even while its players are offline.

## Commands

```text
/parcel sale <parcelNameOrId> <currencyTag> <positiveBaseUnits>
/parcel sale <parcelNameOrId> info|cancel
/parcel sale list
/parcel buy <parcelNameOrId> [faction <recipientFaction>] [inventory | ledger <sourceLedger>]
/parcel buy confirm "<parcelName>" <buy-code>
/parcel buy confirm <token>
/currency ledger [transactionAliasOrId]
/ledger history <ledger> [page]
/ledger transaction <transactionAliasOrId>
/ledger reconcilepayments
```

Quote references containing spaces. For example, `/parcel buy "River Estate" ledger "faction:River Town"` buys personally with authorized faction funding; `/parcel buy "River Estate" faction "River Town" ledger "faction:River Town"` also assigns the parcel to the faction. Omitting the source uses carried inventory. No automatic fallback or mixing occurs. Omit ledger selection for free/item-only operations with no currency charge. The seller receives the sale's full base-unit price, not the payer's overpayment; change stays with the selected payer source. Administrator-listed unowned-parcel fees are still consumed as server fees.

## Authority and confirmations

Only a player owner or a faction's current Leader may list its parcel. Owners/Leaders and server administrators may cancel listings. Faction purchases require its Leader; selecting a funding ledger independently requires its `LedgerPay` permission (or owner/server administrator authority). That permission can fund a personal acquisition without granting ownership of the paying faction's ledger. A player cannot buy their own personal listing.

The preview identifies the parcel, recipient, price, funding source, and changes to access. For a ledger payment it also shows the ledger owner. Use the printed parcel name and short `buy-` code or its full token within 60 real seconds. Previewing another listed sale or unowned offer replaces your current purchase preview. Confirmation rechecks the listing, price, currency, funding, outstanding obligations, authorization, and native protection. Changing the parcel boundaries clears its sale listing. Changed inventory deduction or change requires a new preview. Disconnecting or restarting clears active previews. The full token remains usable to retrieve a recorded result without charging again.

## Ledger proceeds

The parcel register commits ownership and the transfer receipt together. The receipt binds the buyer, seller, parcel, listing and agreed price, and survives later parcel release or assembly. The economy records funding and delivery under one transaction ID. In the default journal, the recorded parcel receipt and provider evidence allow a prepared transaction to be resumed. Legacy uses its saved reservation, inventory journal and seller credit record.

Once the ownership outcome is proven, the seller receives a ledger credit. Frozen or unavailable destinations leave the proceeds held for retry, including when the seller is offline. A recorded credit is reused during recovery so a retry cannot pay the seller twice. Faction dissolution waits while proceeds remain pending.

Administrators can run `/ledger reconcilepayments` and inspect the sale with `/ledger transaction <transactionAliasOrId>`. Buyers can retry the full confirmation token for their recorded outcome. The ledger history command shows movements for an authorized ledger.

## Development saves

Seller proceeds use ledger delivery. The older inventory payout service is retired. The loader preserves incompatible legacy payout records for operator review. Existing economy backends remain bound to their saved worlds. [Backend selection](CONFIGURATION.md#economy-backend-for-development-worlds)

## Payment recovery

The selected backend reserves or debits the quoted funds before completing the parcel action. Inventory-backed portions retain provider evidence for the carried items that changed. Saved parcel completion evidence determines whether to finish the payment or return funds to their original source. Unresolved reservations can restrict further spending and incompatible ledger changes until recovery is complete.

Retain matching world, player and journal evidence when restoring backups. `/ledger reconcilepayments` resumes recognized outcomes and preserves ambiguous ones for review. [Backup and recovery](CONFIGURATION.md#unexpected-server-stops)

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
