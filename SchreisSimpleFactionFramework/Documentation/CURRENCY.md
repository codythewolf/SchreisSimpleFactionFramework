# Native currency system

Currency handling is implemented within FactionFramework. Coinage, Vinconomy and Commercially are not dependencies. No example currency, live server prices or existing item requirements are changed automatically.

## Systems

- `Economy/Currency/CurrencyCatalogue.cs`: server catalogue, currency tags and item IDs, typed identity/output attribute captures, positive integer denomination values, founding costs and structural validation. Enabled currencies require a one-unit denomination. Matching predicates cannot overlap, including across currencies.
- `CurrencyMath`: checked integer value calculations, bounded exact-payment search, highest-first overpayment, and highest-first change generation. Equal values retain catalogue order. Reaching the exact-search budget switches to overpayment/change rather than rejecting an otherwise affordable payment.
- `Economy/Currency/CurrencyInventory.cs`: a virtual inventory shared by item requirements, payment, change, recipient proceeds, founding charter placement, promotion requirements and parcel documents. Includes hotbar and bag-provided storage slots. Excludes bag equipment slots, other equipment and nested container contents. Validates the original inventory and slot layout, writes only changed slots, and restores only attempted writes with known before/after images. Capacity failures make no changes and do not drop items.
- `Economy/Currency/CurrencyService.cs`: configuration activation, held-item capture, stack matching/generation, fee and player-payment preparation. Resolved definitions are copies. Costs contain a currency tag and whole-number base-unit amount.
- `Economy/Currency/CurrencyJournal.cs`: per-world write-ahead transaction files, before/after inventory snapshots, unique IDs, persistent player receipts, rollback and conservative recovery. Faction founding completion IDs are stored with faction world data and retained after faction deletion.
- `Commands/ModCommandRegistration.cs` and `Commands/ModCommandHandlers.cs`: administrator configuration, player inspection, online-player payment previews, and transaction inspection.
- `Economy/Transactions/TransactionWalletPayments.cs`: authoritative debit and credit records for carried payments and checks for matching inventory receipts.
- Founding integration: ordinary and child founding can charge an additional currency cost. Existing item requirements still apply; retained requirements are reserved and cannot also be spent as currency. Fees are consumed; change and charter space are reserved in the same inventory plan. The existing deliberate founding-failure diagnostic also exercises currency rollback.

## Configuration

`ModConfig/factionframework-currencies.json` uses schema version 2. Fresh installations receive a working `gears` example using one vanilla rusty gear per base unit, with gear/gears unit names. Existing catalogues are preserved; missing catalogues with saved mod data require restoration. See [configuration initialization](CONFIGURATION.md). Schema 1 catalogues are migrated automatically after saved-world recovery evidence is loaded. Each currency has a catalogue tag, display name, enabled flag and ordered list of item definitions. Each item definition includes an automatically generated ID, an enabled flag, item code, full captured attribute snapshot, selected identity/output attributes and the last capture preset used. New captures are disabled drafts with null display name and base-unit value. Existing entries without an item-level enabled field remain enabled for compatibility. Only enabled entries participate in balances, payments and change; an enabled currency must retain an enabled one-unit entry.

Attributes are stored as base64 native typed TreeAttribute captures. This preserves types such as Coinage's long integer identifiers. Use the capture command rather than editing these binary values manually. The full captured snapshot is retained independently of the selected matching/output attributes. Identity attributes must also be present in output attributes. Other incidental attributes on payment items may differ.

The catalogue list determines equal-denomination ties. Denomination value determines the primary ordering. Multiple currencies are independent: the service does not exchange between them.

A cost remains the same number of base units when denomination values change. Such changes intentionally alter existing items' purchasing power. The value command requires the literal `confirm`. Duplicate captures with the same item code and complete typed attribute values are rejected with the existing entry ID. Overlapping matching predicates also remain rejected to prevent ambiguous valuation; use its existing entry ID with the value command to change its denomination value. A catalogue change invalidates existing payment previews. Invalid reloads preserve the active configuration. Missing/invalid startup configuration blocks founding rather than bypassing its currency costs.

## Commands

Names and values containing spaces use double quotes. Currency tags are lowercase, start with a letter, and contain at most 32 letters, digits, underscores or hyphens. New denomination catalogue IDs are positive decimal numbers such as `1`, `2`, `3`, scoped to their currency. They remain serialized as strings (`"Id": "1"`) so command, ledger and historical-reference storage keeps its existing representation. The one-based sequence is stored per currency, advances only on successful captures and is independent of catalogue positions. Moving or deleting entries never renumbers existing IDs, and deleted sequence numbers are not reused. Duplicate IDs reject capture/configuration reload even when entries are disabled. Existing readable IDs retain their numeric suffix where available; legacy named/hexadecimal entries receive unused numbers. Migration mappings are retained in `LegacyItemIds`, including for removed entries; do not edit IDs, this mapping or `NextItemIndex` to reuse old numbers. A currency tag is a unique human-chosen catalogue key, distinct from generated transaction UIDs. Existing `CurrencyId` JSON fields continue to store this tag for compatibility. Amounts are positive whole numbers up to 1,000,000,000,000 base units.

### Player commands

| Command | Function |
|---|---|
| `/currency list` | List enabled and draft currencies. |
| `/currency presets` | List loaded capture presets by domain and item-code pattern, showing exact/prefix matching and required attributes. Available to players; no arguments required. |
| `/currency info <currencyTag>` | Show a currency summary followed by spaced item records in catalogue order. Labels distinguish Catalogue ID from native Item Code. Missing founding costs show None. Captured attributes appear once; different identity/output selections remain visible. |
| `/currency balance <currencyTag>` | Count removable carried currency in base units. |
| `/currency pay <player> <currencyTag> <baseUnits>` | Preview a payment to an online player, including deduction and change. Does not charge. |
| `/currency confirm <transactionId>` | Revalidate and execute your latest preview within 60 seconds. Disconnecting cancels unconfirmed previews. Repeating a completed confirmation returns the recorded result. |

### Administrator commands (controlserver privilege)

| Command | Function |
|---|---|
| `/currency held` | Show the held item's code and stack attributes. Requires a player. |
| `/currency create <currencyTag> <displayName>` | Create a disabled draft currency. |
| `/currency capture <currencyTag>` | Capture the held item as a disabled draft, assigning an entry ID automatically. Capture all stack attributes and apply a matching preset if available. Chat and server log report the entry ID and preset outcome. Requires a player. |
| `/currency name <currencyTag> <itemId> <displayName>` | Set the entry's display name. |
| `/currency attributes <currencyTag> <itemId> <identityKeys> <outputKeys>` | Select keys from the captured snapshot using comma-separated names or `none`. Identity keys are also included in output. Disable the entry first. Older entries can select from their existing output attributes. |
| `/currency enableitem <currencyTag> <itemId> <true/false>` | Enable a configured entry, or disable it. Enabling requires a name, positive value and valid matching/output attributes. Disable the currency first if disabling its last enabled one-unit entry. |
| `/currency enable <currencyTag> <true/false>` | Enable or disable payment using this currency. Enabling requires a valid one-unit output item. |
| `/currency value <currencyTag> <itemId> <baseUnits> confirm` | Change a denomination's value, acknowledging its effect on existing items. |
| `/currency move <currencyTag> <itemId> <position>` | Move an item to a one-based catalogue position. Its numeric ID stays unchanged; position affects equal-value ties. |
| `/currency removeitem <currencyTag> <itemId>` | Remove an item definition. Cannot remove the last one-unit item of an enabled currency. |
| `/currency remove <currencyTag>` | Remove a currency not referenced by founding costs. |
| `/currency reload` | Validate and activate the currency file. |
| `/currency cost <factionType> <currencyTag> <baseUnits>` | Set an additional consumed founding fee for that type. |
| `/currency clearcost <factionType>` | Remove that currency fee; ordinary item requirements remain. |
| `/currency transactions` | Show the latest 20 carried payment and other visible currency transaction outcomes. |
| `/currency transaction <transactionId>` | Inspect the authoritative posting for a carried payment, or the journal entry for an older transaction. |

Existing `/faction requirements <type>` now previews currency affordability and change alongside item costs. Existing `/factiontype show <type>` includes its currency fee. `/faction create` and `/faction createchild` use the shared service.

## Capture presets

Add `CapturePresets` to `ModConfig/factionframework-currencies.json`, alongside `Currencies`, `FoundingCosts` and `SchemaVersion`, then run `/currency reload`. The catalogue initially has no presets; no Coinage dependency or automatic Coinage configuration is installed.

```json
"CapturePresets": {
  "coinage": {
    "coin-special": {
      "RequiredAttributes": ["coinType", "coinShape"]
    },
    "coin-*": {
      "RequiredAttributes": ["coinType", "coinShape"]
    }
  }
}
```

The domain precedes the colon in the native item code. Keys beneath it contain only the item-code path. Exact matches take priority; otherwise the longest matching prefix ending in `-*` wins. That pattern includes the trailing hyphen: `coin-*` matches `coin-copper`, but not `coin`. Other wildcard placements are rejected. Only one preset is applied, with no merging.

A preset selects the required identity and output attributes; it never discards the full captured snapshot. A missing required attribute rejects capture without adding an entry. If no preset matches, all captured stack attributes become the initial identity/output attributes. An empty required list intentionally matches by item code alone. Preset changes affect future captures only. The domain/path are treated as text, without assumptions about subtype naming.

## Example setup

Hold the desired one-unit item, then run:

```
/currency create crowns "Server Crowns"
/currency held
/currency capture crowns
/currency info crowns
```

Copy the generated entry ID reported by capture, replacing `<itemId>` below:

```
/currency name crowns <itemId> "Copper Crown"
/currency value crowns <itemId> 1 confirm
/currency enableitem crowns <itemId> true
```

If necessary, review attribute selections while the entry is disabled. For example, for a Coinage item whose captured snapshot contains these identifiers:

```
/currency attributes crowns <itemId> coinType,coinShape none
```

Repeat capture, naming, value assignment and item activation for other denominations. Then enable the currency and optionally configure a founding fee:

```
/currency enable crowns true
/currency cost town crowns 37
```

The founding fee is additional to the faction type's existing item requirements. Remove or change those separately if the intent is a currency-only founding cost. Entry IDs remain stable through later configuration edits.

## Settlement

The planner first searches for an exact combination, preferring higher values and then earlier catalogue items. For example, three ten-unit coins plus seven one-unit coins pay 37 without breaking a hundred-unit coin. If no exact combination is found within the bounded search, it clears the attempted combination and deducts highest denominations first until the value reaches or exceeds the price. This fallback can use change even when an exact combination exists beyond the search budget. Change and inventory capacity must still validate in full before anything is taken.

When paying 37 using one hundred-unit coin, the original coin is consumed, 63 is issued as change, and an online recipient receives exactly 37 in normalized denominations. For a consumed fee, the 37 is removed from circulation. Change and proceeds are generated from catalogue templates; neither needs a shop or treasury stock. Total configured value is conserved except for intentionally consumed fees.

Both payer change and recipient payment must fit. Slots freed by the deduction can be reused. A full inventory, insufficient removable funds, unavailable item, invalid definition, disconnected recipient or stale preview rejects the operation before payment.

## Persistence and recovery

Journals are stored under `FactionFrameworkCurrency/<hash-of-savegame-id>/` in the server data directory. Back up this directory with the world, player data and currency configuration. Each record stores UTC time, payer, destination, cost, state, action ID a frozen catalogue snapshot (including denomination values), and typed before/after item snapshots using stable asset codes. Successful administrator currency commands are also written to the server log.

`/currency pay` opens a pending transaction in the world register. The inventory journal stores both players' slot snapshots before changing either inventory. The world posting records one debit and one credit under the same transaction ID. On reconnect, the posted outcome guides recovery for each player independently. Persistent entity receipts prevent the changes from being applied twice. The payer can repeat a completed confirmation to retrieve its result, and either participant can inspect it through `/currency ledger <transactionId>`. Missing or contradictory receipts require administrator review.

Founding recovery consults a completion marker saved in the same faction-data object as the new faction. Known partial snapshots can be completed or rolled back on player connection.

Faction and parcel register writes use a shared store/restore contract: a failed write may already have been accepted by the backend, so the previous validated register is restored and read back before treating the operation as an ordinary rejection. An unverified restoration blocks further register mutations; affected payments require review. A founding whose commitment is uncertain keeps its deduction and native group for inspection rather than independently refunding and deleting the group. Known rejected/restored founding retains the normal refund and cleanup path.

Founding journals are checked against faction evidence, including rolled-back records with completion markers and prepared records whose advanced player receipt contradicts missing completion evidence. Unavailable faction evidence is not treated as proof that founding failed. These contradictions become `review` without automatic charge/refund. Inventory restoration also refuses unknown slot images/layouts. An uncertain document or item-promotion rollback records an `inventoryreview` entry in the same world-scoped journal and blocks the affected player's further inventory-backed operations. An ordinary validation failure before any slot write restores nothing.

The game does not offer one shared disk transaction spanning native inventories, faction data and these sidecar files. Therefore recovery is deliberately conservative: unknown inventory contents, changed inventory layouts, missing assets or contradictory faction/payment records block further payments for affected players instead of overwriting items or guessing. These cases require administrator inspection and, where necessary, restoration from a consistent backup. Forced process termination and external mods mutating inventories during crash windows are not claimed to be universally recoverable. Native group cleanup after an interrupted founding may also require administrator inspection.

## Current boundaries

- Founding, acquisition and expansion fees go to the system. Direct `/currency pay` pays an online player's inventory. Parcel sales credit the seller's player or faction ledger, including while both players are offline. See [the economy guide](ECONOMY.md) for treasuries, Coffers and sale proceeds, and [the tax guide](TAX_OBLIGATION_SPECIFICATION.md) for billing and collection.
- Currency identity/output attribute handling is generic. Tests use native items and synthetic identity attributes. Actual Coinage design/shape rendering and its external design database have not been exercised in-game; a resolvable item code does not validate every external mod-specific identifier.
- Equipped-bag storage is supported; special containers such as Coinage coinbags are not searched.
- Currency tags remain persistent catalogue references; transaction IDs are generated unique identifiers. No automatic currency conversion between distinct currency tags is performed.
- Journal retention is currently unpruned for audit and replay protection.

## Agreed amount formatting

Amounts remain integer base-unit values. Each currency can define explicit singular/plural base-unit names (for example `crown`/`crowns`), and denominations can define explicit singular/plural item names. A shared formatter will support base-unit amounts, equivalent denomination breakdowns, and a specified denomination plus a base-unit remainder. Breakdown text describes equivalent value, not a requirement to pay with those exact coins. Transaction messages will distinguish value transferred from the physical items issued. These names and formatting are now implemented for parcel costs and shared currency messages. Existing configurations retain their previous tag-based base-unit labels until names are configured.

## Currency names and amount display

`CurrencyDefinition.BaseUnitName` and `BaseUnitPluralName` optionally define singular/plural base-unit names; configure both together. Denominations can set `PluralDisplayName` alongside their existing singular `DisplayName`. These are display metadata only: prices still store a currency tag and integer base-unit value, and denomination matching/payment logic is unchanged.

```text
/currency units <currencyTag> <singularName> <pluralName>
/currency plural <currencyTag> <itemId> <pluralName>
/currency amount <currencyTag> <baseUnits>
/currency equivalent <currencyTag> <baseUnits> <itemId>
```

The first two commands require administrator privilege. Amount/equivalent inspection is public and accepts nonnegative whole-number amounts. For a currency configured as `crown`/`crowns`, `amount` can show `54 crowns (equivalent: 2 Gold Coins and 1 Silver Coin and 4 Copper Coins)`; selecting the silver denomination with `equivalent` can show `5 Silver Coins and 4 crowns`. Equivalent text describes value, not actual inventory contents or a required payment combination. The denomination catalogue order resolves equal-value ties.

Legacy currencies without unit names keep `<tag> base unit(s)`. A denomination without a plural display name uses `N x <singularName>` for quantities above one. Disabled/draft catalogues without a usable one-unit entry fall back to base-unit text for breakdowns. Formatting does not change stored costs when item values change. Changing display metadata invalidates existing previews through the existing catalogue fingerprint.

Administrator-listed unowned parcel fees use the same inventory plan and journal, with durable completion markers in parcel data. See [PARCEL_PURCHASES.md](PARCEL_PURCHASES.md). Currency removal is blocked while an offer references it. Transaction listings identify no-recipient charges as consumed server fees, covering both founding and parcel purchases.

## Wilderness fees

Server wilderness settings can combine a fixed base-unit amount and a per-square-block amount in the same currency, alongside fixed consumed/retained item requirements. They share the inventory planner and durable parcel action recovery used by unowned parcel purchases, with journal kind `wilderness`. Both kinds retain completion IDs in the parcel register. Currency removal is blocked while wilderness settings reference its tag. See [PARCEL_WILDERNESS.md](PARCEL_WILDERNESS.md).

Parcel expansion uses journal kind `expansion` and the parcel register completion markers. Releasing the newly added subplot later retains its payment evidence. Independent server expansion fees in `ModConfig/factionframework-expansion.json` also protect referenced currency tags from removal. See [PARCEL_BOUNDARIES.md](PARCEL_BOUNDARIES.md).

Whole-parcel release (`/parcel releaseall`) deletes the parcel record but retains global acquisition/expansion completion markers and currency journals. Recovery therefore preserves completed charges after release; land can subsequently be acquired under a new parcel ID.

Parcel assembly creates no new currency transaction. Global acquisition/expansion completion markers remain after absorbed records are removed; see [PARCEL_ASSEMBLY.md](PARCEL_ASSEMBLY.md).

Parcel gifts create no currency transaction, charge or refund. Existing acquisition/expansion completion evidence is retained when ownership changes. See [PARCEL_GIFTS.md](PARCEL_GIFTS.md).

Player-owned parcel sales, offline seller credits, whole-credit collection and persistent audit inspection are described in [PARCEL_SALES_LEDGER.md](PARCEL_SALES_LEDGER.md).


## Stored economy funds

[ECONOMY.md](ECONOMY.md) documents personal/faction/server ledgers, offline ledger-to-ledger payments and linked Coffer blocks. `/currency balance` continues to inspect carried inventory; `/ledger info` inspects stored funds. `/currency pay` retains its online inventory route. Catalogue changes now validate/migrate all stored ledger holdings with durable migration intents. Identity/output edits regenerate stored templates while preserving quantities; removing a denomination converts its previous value to remaining enabled denominations. Unrepresentable conversions and unresolved/frozen ledger states reject migration. Whole-currency removal is blocked by stored funds, Coffer reservations or configured Coffer fees. Do not restore catalogue files independently of world/player/journal backups.


## Numeric catalogue migration and inspection

Before upgrading schema 1, the mod retains the original configuration bytes once as `ModConfig/factionframework-currencies.v1-backup.json`. Existing pending catalogue writes are reconciled first, then the ID migration uses the same durable intent mechanism as other catalogue edits. Active stored coin groups are remapped by explicit old-to-new ID, preserving group IDs, quantities, values and full coin templates. An ID-only migration also retains freezes and valid dissolution approvals. It creates an audit entry describing changed references rather than converting coins. Historical transaction/credit snapshots keep their original identifiers. The retained mapping also lets another older saved world resolve its references against the migrated shared catalogue.

`/currency info coins` uses this structure:

```text
coins:
Display Name: 'Test Coins' | Enabled: False | Base-unit Name (sing./plur.): (legacy default)/(legacy default)
Founding Costs: None

Registered Items (catalogue order)
Catalogue ID: 1 | Display Name: (name unset) | Item Code: 'coinage:coin-copper-sm' | Value: (value unset) | Enabled: False
Attribute Preset Used: coinage:coin-* | Captured Item Attributes: {coinType=2, coinShape=-4}
```

Records are separated by a blank line. Identity/output rules appear on additional lines only where they differ from captured attributes. Numeric IDs are command references, not current list positions: after removing ID 2, IDs 1 and 3 remain, and the next successful capture receives 4. Duplicate item-code/full-attribute snapshots and overlapping matching rules remain prohibited independently of numeric-ID uniqueness.


Executed follow-up verification: 83/83 checks in `currency-numeric-final.trx`, followed by 19/19 in `currency-numeric-safety.trx` for the final saved-reference guard, migration, duplicate/reuse rejection and formatting. These reports cover 84 distinct passing cases, including actual legacy-world restart. Debug/test and Release builds are clean.
