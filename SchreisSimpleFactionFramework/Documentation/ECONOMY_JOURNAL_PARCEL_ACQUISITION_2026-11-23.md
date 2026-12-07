# Parcel acquisition in the replacement economy

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

Unowned parcel purchases, wilderness acquisition and expansion use one journal transaction per confirmed operation. A transaction can declare a debit from carried inventory and a debit from a ledger. Each records its source, owner and amount in each applicable currency. An unowned purchase or land change can also be free or require items only.

The native inventory planner consumes required items and reserves kept items before it selects coins for any carried currency fee. A kept coin cannot also pay the fee. A consumed item matching an enabled denomination contributes its base-unit value to the inventory debit under that currency. Other consumed items are recorded in the native inventory receipt. The journal delivers the combined fee to the system after the parcel register confirms ownership or expansion.

The ledger debit initially reserves the selected coins and binds any change. Ownership or expansion must commit before the ledger is charged. On failure, the reservation is released intact. A posted inventory debit is returned through the original purchase transaction. Monetary balances return as equivalent currency and other consumed items return with their saved attributes. The return can wait for an available player inventory with room for the items.

The existing parcel register writes the completion receipt with ownership history or the expansion boundary event. It also applies existing native protection and establishment authorization rules. Recovery reads this receipt to decide whether to collect or return funds. A known failed operation is fenced against a later ownership change. Ledger reservations, partial collection and native receipts are retained together for replay.

The unowned offer uses its configured requirements. Wilderness and expansion use their separate live policy snapshots and price the selected new area. Confirmation revalidates the selection, policy, permissions and jurisdiction. Expansion preserves ownership and uses the existing delegated permission. Paid operations remain available through the internal replacement host with `ParcelAdapters` enabled. The normal command handlers continue to use the current economy during development.

The internal `Preview` method accepts a parcel reference and proposed recipient for a sale or unowned offer. `PreviewLand` accepts the land operation, selection, name, optional source ledger and preview time. Both use the existing `Confirm` and `Resume` methods.

The focused Atlas scenarios cover mixed player and faction funding, kept coins, items with and without currency value, failed ownership, replay, save and host reload after committed ownership, and separate wilderness and expansion policies. The existing parcel gameplay tests also exercise the boundary and purchase paths with their normal command handlers.
