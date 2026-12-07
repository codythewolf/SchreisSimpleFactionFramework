# Administrator-listed unowned parcel purchases

This acquisition case purchases an existing, registered unowned parcel. It does not create parcels from wilderness (use the separate [wilderness workflow](PARCEL_WILDERNESS.md)) and does not implement sales by existing owners. Administrators create the parcel and its boundaries, configure its own offer, then explicitly enable that offer.

Currency and consumed items are server acquisition fees: they are removed rather than credited to a player, faction or treasury. Retained requirements are kept. Carried payments use the buyer's hotbar and bag-provided storage. Equipped bag slots, equipment slots, and nested container contents are excluded. Buyers can explicitly choose a ledger for the currency portion.

## Administrator configuration

```text
/parcel offer <parcel> info
/parcel offer <parcel> price <currencyTag> <baseUnits>
/parcel offer <parcel> free
/parcel offer <parcel> requirement <itemCode> <quantity> consume|keep
/parcel offer <parcel> removerequirement <itemCode>
/parcel offer <parcel> enable true|false
/parcel offer <parcel> clear
```

Anyone with chat access may inspect an offer. Configuration requires `controlserver`. Offers require confirmed boundaries, unowned status and healthy native protection. Price is a flat positive whole-number base-unit amount; it does not depend on the area. Additional item requirements follow faction-founding item-code matching, with one requirement per item code and a limit of 64.

Persisted offer fields and item quantity/consumption fields are required: missing saved price/requirement data rejects the register rather than becoming a free or cheaper offer. New offers are disabled. An administrator must explicitly choose `price` or `free` before enabling one. There is no automatic free acquisition of unowned parcels. `free` removes only the currency fee: item requirements remain, and their consumed/kept modes still apply. `clear` removes the entire offer. Price/requirement edits on an enabled offer take effect immediately for new previews and invalidate existing previews.

Disabled offers retain their configured terms. Currency deletion is blocked while any parcel offer still references that currency, including a disabled offer; clear its price/offer first. Currency removal or invalid reconfiguration must never turn a paid offer into a free one. Missing/disabled currencies or missing item assets block purchasing.

## Buyer commands

```text
/parcel buy <parcel> [inventory | ledger <sourceLedger>]
/parcel buy <parcel> faction <factionNameOrId> [inventory | ledger <sourceLedger>]
/parcel buy confirm "<parcelName>" <buy-code>
/parcel buy confirm <token>
```

Omitting the faction option purchases for the invoking player. Faction purchases require its Leader or a server administrator; members with parcel management permissions cannot purchase on its behalf. Currency is paid from carried inventory unless `ledger <sourceLedger>` is explicitly selected. The selected ledger requires owner/server administrator authority or direct `LedgerPay` permission, rechecked at confirmation. A faction ledger may fund a personal acquisition. Item requirements always use the invoker's carried inventory. There is no fallback between sources. Factions pending dissolution or leadership recovery cannot receive purchases. To give an already-owned parcel to another player or faction, use the implemented [gift workflow](PARCEL_GIFTS.md). Ledger funding uses durable reservations and evidence-based reconciliation as described in [sale/payment recovery](PARCEL_SALES_LEDGER.md). Existing player-owned listings use the separate [sale/credit workflow](PARCEL_SALES_LEDGER.md) through the same `/parcel buy` command.

Preview checks availability, protection, retained/consumed items, affordability and space for change without changing inventory or ownership. It identifies the recipient, named currency cost, equivalent denomination breakdown, actual value to deduct, change value, item requirements and the recipient's default policy. Equivalent coin text describes the value, not a requirement to pay with those exact coins.

Confirm within 60 real seconds with the printed parcel name and short `buy-` code, or the full token. One active purchase preview is retained per buyer across unowned offers and listed sales. Disconnecting or restarting clears previews. Confirmation rechecks the parcel, price, currency, quoted payment source, carried item requirements, disclosed obligations, faction authority, default policy and native protection. If the available inventory would change the displayed deduction or change, request a new preview. A full token for a recorded purchase can retrieve its result without charging again.

Parcel arguments accept `@held` for a valid held parcel document. Confirmation retains the selected stable parcel ID even if a different document is selected afterward. Unrelated recalculation of the per-player access projection does not change the quoted terms; authoritative changes, current authorization and native protection still validate.

On success, the shared transfer service preserves parcel/subplot IDs, geometry, area and creation date; clears the offer and old access rules; assigns ownership; and applies the faction's copied default or owner-only fallback. Ownership history records the acting buyer, in-game date and transaction ID. The receipt reports the fee and transaction ID. Later ownership changes do not refund or replay a completed purchase.

## Payment and recovery

One virtual inventory plan handles consumed items, retained reservations, currency deduction and change. Retained coins cannot also pay the currency fee. No items are silently dropped when capacity is insufficient. Highest-denomination payment/change behavior and equal-value catalogue ordering remain unchanged.

The parcel register writes the completion marker with ownership and history, and retains it through later ownership changes. The default journal checks the marker against its prepared transaction and provider evidence before completing or reversing funding. The legacy backend uses its `parcelpurchase` inventory journal and the corresponding parcel marker. Both require recognized inventory snapshots to recover carried funds. When the evidence cannot establish whether ownership committed, recovery preserves the funds and records for review.

Inspect a recorded purchase with `/currency transaction <transactionAliasOrId>` or `/ledger transaction <transactionAliasOrId>` where authorized. An administrator can run `/ledger reconcilepayments` to resume recognized parcel outcomes. Restore matching world, player and journal evidence together. [Payment recovery](PARCEL_SALES_LEDGER.md#payment-recovery)

## Example

```text
/currency units crowns crown crowns
/parcel offer "Town Square" price crowns 54
/parcel offer "Town Square" requirement game:gear-rusty 1 keep
/parcel offer "Town Square" enable true
/parcel offer "Town Square" info
/parcel buy "Town Square" faction "Test Town"
```

Use the exact `/parcel buy confirm ...` line returned by preview. Inspect the result with `/parcel info`, `/parcel history` and `/parcel policy ... info`.

## Verification

Atlas scenarios cover named prices/change, explicit free offers, retained and consumed requirements, price changes, competing buyers, authority, expiry, removed inventory, faction defaults, native failure/refund, missing outcome evidence, durable markers and actual world restart. Restart scenarios simulate both prepared-but-completed and prepared-but-unfinished actions and verify that subsequent ownership changes preserve replay protection. Formatter tests cover singular/plural names, catalogue ties, denomination remainders and large nonnegative amounts. Manual multiplayer and visual checks remain deferred to beta.
