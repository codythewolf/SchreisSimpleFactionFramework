# Player parcel sales and pending currency credits

Player-owned parcels can be listed for currency and purchased while the seller is offline. Every successful sale first creates a durable seller credit, including when the seller is online. One collection service handles immediate payout, login payout and manual collection.

## Commands

```text
/parcel sale <parcelNameOrId> <currencyTag> <positiveBaseUnits>
/parcel sale <parcelNameOrId> info
/parcel sale <parcelNameOrId> cancel
/parcel sale list
/parcel buy <parcelNameOrId> [faction <factionNameOrId>]
/parcel buy confirm <token>
/currency collect [creditId]
/currency ledger [transactionId]
```

Quote names containing spaces. For example:

```text
/parcel sale "River Estate" crowns 250
/parcel buy "River Estate"
```

The buyer previews the current listing, price, parcel area/subplots, recipient, currency deduction/change and ownership-access reset. Confirm within 60 real seconds. Creating a listing immediately permits purchases at its stated price; preview alone reserves nothing and changes neither ownership nor inventory.

## Ownership and listing rules

Only the player owner can create/change a listing. The owner or server administrator can cancel it. Sellers must own a registered personal parcel; faction sellers await treasury design. A buyer can purchase personally, or their current faction Leader can buy for the faction using their own carried currency. Players cannot buy their own listings.

Listings persist with the parcel while the seller is offline and across server restart. A changed price generates a new listing ID. Cancellation, ownership transfer/gifts and geometric changes invalidate old purchase previews. Expansion, subplot release, subdivision and assembly clear affected sale listings so an old price cannot silently apply to changed land. Complete release removes the listing with its parcel. Name/rule changes invalidate existing previews; any later preview shows current record terms.

Confirmation checks all listing/owner/recipient facts again, along with the exact parcel snapshot, currency catalogue, recipient default policy, inventory, native protection and expiry. Another player's confirmation cannot consume a buyer's token. Competing buyers cannot both purchase; expired, disconnected and replayed confirmations do not charge.

Purchase uses the shared transfer executor. Parcel/subplot IDs, boundaries and creation date remain stable. Old interaction/management rules are cleared. Personal recipients start owner-only; faction recipients receive an independent copy of their current default parcel policy, or owner-only fallback. Payment is a seller credit, rather than an unowned-parcel server acquisition fee. Existing administrator-listed unowned purchases retain their existing fee behavior through `/parcel buy`.

## Whole-credit payouts

A credit records the seller's stable player UID, currency tag and positive integer base-unit amount. It is not tied to the seller still owning the parcel or to the parcel still existing. Release or assembly after purchase does not erase the seller's money.

An online seller is offered automatic collection after purchase. An offline seller is offered collection on joining. `/currency collect` retries pending entries in order; `/currency collect <creditId>` selects one of your entries.

Each entry is paid in full or left pending. If the whole output cannot fit into hotbar/bag-provided storage, virtual planning writes nothing to physical slots and no part of the entry is marked paid. Make room and request collection again. Earlier entries successfully collected in the same batch remain paid; later entries can be retried separately. Currency is never silently dropped into the world. Partial-entry payouts are deferred for later taxation work.

Payout resolves the fixed base-unit amount using the currently enabled currency catalogue and its highest-denomination-first ordering (catalogue order breaks equal-value ties). Denomination changes do not change the base-unit debt. Disabled or unavailable currencies leave credits pending with a diagnostic. Active listings and outstanding/unresolved credits prevent currency-tag removal. Completed entries retain historical currency details for audit and do not permanently pin a tag after settlement is resolved.

Carried `/currency balance` remains physical inventory value; uncollected credits are inspected separately in the ledger and become spendable items after collection.

## Audit states

The audit view combines world credits and the existing retained currency journals, including payments, founding, acquisition/expansion, sales and payouts. Users see their own transactions and sale credits; administrators can inspect all. Listing price is public, but unrelated players cannot inspect another person's private credit/payment record.

Financial phases are distinct:

- `prepared`: a write-ahead transaction is being processed or recovered.
- `committed`: the transaction decision has completed, backed by world evidence where required.
- `rolledback`: the transaction was cancelled and its known earlier state restored.
- `review`: inventory/world/journal evidence is ambiguous or contradictory and requires administrator reconciliation.
- Payout `pending`: the recipient is still owed the entire credit.
- Payout `delivering`: delivery has a prepared inventory journal and is awaiting completion/recovery.
- Payout `paid`: the whole credit has a completed settlement decision; the paid record remains available.

A sale can be committed while its seller payout is pending. Inventory-space/configuration failures retain pending credit and its last diagnostic; they do not undo a completed sale. Contradictory or missing evidence is reported as needing review. Journal inspection remains available when the world credit register is unavailable. Review cases require reconciling the world, inventory receipts and journal evidence before affected payments resume.

Use `/currency ledger <saleId>` for a sale's credit/payout details, or inspect payout IDs and other transaction IDs. The latest 30 available records are listed by default. Existing administrator `/currency transactions` and `/currency transaction <id>` inventory-journal diagnostics remain available. Completed credits/journals are retained, not deleted. Their historical names/catalogue data avoid relabelling old amounts when the live catalogue changes.

## Durable storage and recovery

The canonical credit list is stored in the same per-world register snapshot as parcel ownership and completion markers. A sale installs native protection for the buyer, stores ownership plus the seller credit together, and then finalizes the buyer's inventory journal (`parcelsale`). The offline seller is not an inventory participant in that charge. The prepared journal also retains the intended credit/counterparty details for audit if the world save is unavailable or out of step.

Collection uses a separate `creditpayout` write-ahead inventory journal linked to the sale credit. Its world write marks the entry paid and records a durable payout completion marker together. Player receipts prevent applying the recorded item output twice. Exact before/after slot images are checked on recovery; unknown inventory images are not overwritten.

A prepared funding journal with committed sale/credit evidence can be finalized before the buyer reconnects, allowing the seller to collect offline-sale proceeds. The buyer's recorded inventory outcome is reconciled before further currency use. A prepared payout with paid world evidence completes its recorded delivery once on reconnect. An unfinished sale/payout without completion evidence rolls back; advanced receipts or conflicting backups require review. Released parcels do not invalidate retained credit/payout evidence.

Ordinary native/persistence failures restore ownership and buyer funds without creating a credit. An uncertain world-register rollback blocks further register writes and payments for review, preventing later changes from overwriting unresolved financial evidence. Backups should keep the world save, native player data and `FactionFrameworkCurrency` world-scoped journals consistent.

## Verification

Verified against the installed Vintage Story 1.22.7 game/API on 2026-10-26:

- Production build: zero warnings and errors.
- Broader currency/parcel/faction regression selection: 95 tests passed (`currency-ledger-sales-regression.trx`).
- Final sale/ledger selection: 17 tests passed (`ledger-sale-final.trx`), comprising 12 Atlas sale scenarios, three ordered server-restart stages and two record-validation tests.

Coverage includes online/offline sellers, all-or-nothing inventory-space rejection, manual retry, current denominations and disabled currencies, stale/competing/disconnected previews, faction recipient authority/default policies, inspection privacy, native rollback, mismatched or unavailable financial evidence and the uncertain-register write guard. Restart stages verify funding completion before the buyer reconnects, one-time payout replay, unfinished-sale rollback and retained credits after parcel deletion.

Manual multiplayer and visual checks remain deferred to beta.
