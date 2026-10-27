# Native currency system

Currency handling is implemented within FactionFramework. Coinage, Vinconomy and Commercially are not dependencies. No example currency, live server prices or existing item requirements are changed automatically.

## Systems

- `CurrencyCatalogue.cs`: server catalogue, currency tags and item IDs, typed identity/output attribute captures, positive integer denomination values, founding costs and structural validation. Enabled currencies require a one-unit denomination. Matching predicates cannot overlap, including across currencies.
- `CurrencyMath`: checked integer value calculations, bounded exact-payment search, highest-first overpayment, and highest-first change generation. Equal values retain catalogue order. Excessively complex exact searches reject safely rather than blocking the server indefinitely.
- `CurrencyInventory.cs`: a virtual inventory shared by item requirements, payment, change, recipient proceeds and founding charter placement. Includes hotbar and bag-provided storage slots. Excludes bag equipment slots, other equipment and nested container contents. Validates the original inventory before applying changes; capacity failures make no changes and do not drop items.
- `CurrencyService.cs`: configuration activation, held-item capture, stack matching/generation, fee and player-payment preparation. Resolved definitions are copies. Costs contain a currency tag and whole-number base-unit amount.
- `CurrencyJournal.cs`: per-world write-ahead transaction files, before/after inventory snapshots, unique IDs, persistent player receipts, rollback and conservative recovery. Faction founding completion IDs are stored with faction world data and retained after faction deletion.
- `CurrencyCommands.cs`: administrator configuration, player inspection, online-player payments with expiring previews, and transaction inspection.
- Founding integration: ordinary and child founding can charge an additional currency cost. Existing item requirements still apply; retained requirements are reserved and cannot also be spent as currency. Fees are consumed; change and charter space are reserved in the same inventory plan. The existing deliberate founding-failure diagnostic also exercises currency rollback.

## Configuration

`ModConfig/factionframework-currencies.json` uses schema version 1 and is initially empty. Each currency has a catalogue tag, display name, enabled flag and ordered list of item definitions. Each item definition includes an automatically generated ID, an enabled flag, item code, full captured attribute snapshot, selected identity/output attributes and the last capture preset used. New captures are disabled drafts with null display name and base-unit value. Existing entries without an item-level enabled field remain enabled for compatibility. Only enabled entries participate in balances, payments and change; an enabled currency must retain an enabled one-unit entry.

Attributes are stored as base64 native typed TreeAttribute captures. This preserves types such as Coinage's long integer identifiers. Use the capture command rather than editing these binary values manually. The full captured snapshot is retained independently of the selected matching/output attributes. Identity attributes must also be present in output attributes. Other incidental attributes on payment items may differ.

The catalogue list determines equal-denomination ties. Denomination value determines the primary ordering. Multiple currencies are independent: the service does not exchange between them.

A cost remains the same number of base units when denomination values change. Such changes intentionally alter existing items' purchasing power. The value command requires the literal `confirm`. Duplicate captures with the same item code and complete typed attribute values are rejected with the existing entry ID. Overlapping matching predicates also remain rejected to prevent ambiguous valuation; use its existing entry ID with the value command to change its denomination value. A catalogue change invalidates existing payment previews. Invalid reloads preserve the active configuration. Missing/invalid startup configuration blocks founding rather than bypassing its currency costs.

## Commands

Names and values containing spaces use double quotes. Currency tags are lowercase, start with a letter, and contain at most 32 letters, digits, underscores or hyphens. New denomination entry IDs use `<fullItemCode>_<entryIndex>`, for example `coinage:coin-copper-lg_1`. The one-based sequence is stored per currency, advances only on successful captures and is independent of catalogue positions. Moving or deleting entries never renumbers existing IDs, and deleted sequence numbers are not reused. Existing hexadecimal and manually assigned entry IDs remain valid. A currency tag is a unique human-chosen catalogue key, distinct from generated transaction UIDs. Existing `CurrencyId` JSON fields continue to store this tag for compatibility. Amounts are positive whole numbers up to 1,000,000,000,000 base units.

### Player commands

| Command | Function |
|---|---|
| `/currency list` | List enabled and draft currencies. |
| `/currency presets` | List loaded capture presets by domain and item-code pattern, showing exact/prefix matching and required attributes. Available to players; no arguments required. |
| `/currency info <currencyTag>` | Show enabled/draft status, unset fields, capture preset, denomination priority, attributes and associated founding costs. Identical captured/identity/output attribute lists are displayed once with combined labels; differing lists remain visible. |
| `/currency balance <currencyTag>` | Count removable carried currency in base units. |
| `/currency pay <player> <currencyTag> <baseUnits>` | Preview a payment to an online player, including deduction and change. Does not charge. |
| `/currency confirm <transactionId>` | Revalidate and execute your preview within 60 seconds. Repeated confirmations cannot charge again. |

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
| `/currency move <currencyTag> <itemId> <position>` | Move an item to a one-based catalogue position. This affects equal-value ties. |
| `/currency removeitem <currencyTag> <itemId>` | Remove an item definition. Cannot remove the last one-unit item of an enabled currency. |
| `/currency remove <currencyTag>` | Remove a currency not referenced by founding costs. |
| `/currency reload` | Validate and activate the currency file. |
| `/currency cost <factionType> <currencyTag> <baseUnits>` | Set an additional consumed founding fee for that type. |
| `/currency clearcost <factionType>` | Remove that currency fee; ordinary item requirements remain. |
| `/currency transactions` | Show the latest 20 payment/founding transaction outcomes. |
| `/currency transaction <transactionId>` | Inspect a full journal record, including before/after item snapshots. |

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

The planner first searches for an exact combination, preferring higher values and then earlier catalogue items. For example, three ten-unit coins plus seven one-unit coins pay 37 without breaking a hundred-unit coin. If no exact combination exists, it deducts highest denominations first until the value reaches or exceeds the price.

When paying 37 using one hundred-unit coin, the original coin is consumed, 63 is issued as change, and an online recipient receives exactly 37 in normalized denominations. For a consumed fee, the 37 is removed from circulation. Change and proceeds are generated from catalogue templates; neither needs a shop or treasury stock. Total configured value is conserved except for intentionally consumed fees.

Both payer change and recipient payment must fit. Slots freed by the deduction can be reused. A full inventory, insufficient removable funds, unavailable item, invalid definition, disconnected recipient or stale preview rejects the operation before payment.

## Persistence and recovery

Journals are stored under `FactionFrameworkCurrency/<hash-of-savegame-id>/` in the server data directory. Back up this directory with the world, player data and currency configuration. Each record stores UTC time, payer, destination, cost, state, action ID a frozen catalogue snapshot (including denomination values), and typed before/after item snapshots using stable asset codes. Successful administrator currency commands are also written to the server log.

Payment commit decisions are journaled before native inventory mutation. Persistent entity receipts prevent replay of already-applied transactions. Founding recovery consults a completion marker saved in the same faction-data object as the new faction. Known partial snapshots can be completed or rolled back on player connection.

The game does not offer one shared disk transaction spanning native inventories, faction data and these sidecar files. Therefore recovery is deliberately conservative: unknown inventory contents, changed inventory layouts, missing assets or contradictory faction/payment records block further payments for affected players instead of overwriting items or guessing. These cases require administrator inspection and, where necessary, restoration from a consistent backup. Forced process termination and external mods mutating inventories during crash windows are not claimed to be universally recoverable. Native group cleanup after an interrupted founding may also require administrator inspection.

## Current boundaries

- Implemented destinations: consumed founding fees and online-player payments. Offline delivery, parcel sales, treasuries and taxation remain future integrations.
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
