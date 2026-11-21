# Administrator-listed unowned parcel purchases

This acquisition case purchases an existing, registered unowned parcel. It does not create parcels from wilderness (use the separate [wilderness workflow](PARCEL_WILDERNESS.md)) and does not implement sales by existing owners. Administrators create the parcel and its boundaries, configure its own offer, then explicitly enable that offer.

Currency and consumed items are server acquisition fees: they are removed rather than credited to a player, faction or treasury. Retained requirements are kept. Buyers pay from their own hotbar and bag-provided storage, including when buying for a faction. Equipped bags/equipment and nested container contents are excluded, matching existing currency/founding rules.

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
/parcel buy confirm <token>
```

Omitting the faction option purchases for the invoking player. Faction purchases require its Leader or a server administrator; members with parcel management permissions cannot purchase on its behalf. Currency is paid from carried inventory unless `ledger <sourceLedger>` is explicitly selected. The selected ledger requires owner/server administrator authority or direct `LedgerPay` permission, rechecked at confirmation. A faction ledger may fund a personal acquisition. Item requirements always use the invoker's carried inventory. There is no fallback between sources. Factions pending dissolution or leadership recovery cannot receive purchases. To give an already-owned parcel to another player or faction, use the implemented [gift workflow](PARCEL_GIFTS.md). Ledger funding uses durable reservations and evidence-based reconciliation as described in [sale/payment recovery](PARCEL_SALES_LEDGER.md). Existing player-owned listings use the separate [sale/credit workflow](PARCEL_SALES_LEDGER.md) through the same `/parcel buy` command.

Preview checks availability, protection, retained/consumed items, affordability and space for change without changing inventory or ownership. It identifies the recipient, named currency cost, equivalent denomination breakdown, actual value to deduct, change value, item requirements and the recipient's default policy. Equivalent coin text describes the value, not a requirement to pay with those exact coins.

Confirm within 60 real seconds using the same player. Only the latest preview for that buyer is retained; disconnect/restart clears previews. Confirmation rechecks offer/parcel data, currency catalogue, faction authority/leadership, default policy, inventory and protection. Changed terms, lost authority, expired/replayed tokens, insufficient inventory or a competing purchase reject. Inventory may change between preview and confirmation provided the newly prepared plan can still satisfy the current quoted terms.

Parcel arguments accept `@held` for a valid held parcel document. Confirmation retains the selected stable parcel ID even if a different document is selected afterward. Unrelated recalculation of the per-player access projection does not change the quoted terms; authoritative changes, current authorization and native protection still validate.

On success, the shared transfer service preserves parcel/subplot IDs, geometry, area and creation date; clears the offer and old access rules; assigns ownership; and applies the faction's copied default or owner-only fallback. Ownership history records the acting buyer, in-game date and transaction ID. The receipt reports the fee and transaction ID. Later ownership changes do not refund or replay a completed purchase.

## Payment and recovery

One virtual inventory plan handles consumed items, retained reservations, currency deduction and change. Retained coins cannot also pay the currency fee. No items are silently dropped when capacity is insufficient. Highest-denomination payment/change behavior and equal-value catalogue ordering remain unchanged.

Purchases use the existing currency journal with kind `parcelpurchase`. Their completion IDs are stored in the same parcel-register write as ownership/history and retained independently of later ownership changes. Native protection failure or an ordinary failed transfer restores the original claim/register and inventory. Failed or uncertain rollback blocks further purchases until reviewed.

On restart, a prepared journal with a saved completion marker commits its recorded inventory result; without a marker it rolls back. Inventory recovery still requires exact known before/after images and persistent receipts, preventing double application. A committed journal whose completion evidence is absent is flagged for review. A prepared purchase with an advanced player receipt but no saved action evidence also requires review rather than silently skipping its refund. If parcel evidence is unavailable/uncertain, the system does not refund independently of a possibly completed ownership transfer. Review transactions block the affected payer; diagnostics remain available through `/currency transactions` and `/currency transaction <id>`.

This is conservative recovery, not a guarantee of universal atomicity across arbitrary world/player backups or process termination. Restore inconsistent backups together and inspect transactions rather than editing completion IDs or receipts independently. The current command set inspects review records; it does not automatically resolve ambiguous transactions.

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
