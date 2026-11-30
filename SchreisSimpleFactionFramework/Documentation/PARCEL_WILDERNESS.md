# Wilderness acquisition

Wilderness acquisition creates a new owned parcel from land outside the register and outside native claims. It is separate from purchasing an administrator-listed unowned parcel. Selection is temporary: it creates no saved draft, reserves no land, and installs no native claim until confirmation succeeds.

## Server configuration

Settings live in `ModConfig/factionframework-wilderness.json` (schema 1). New installations receive enabled acquisition with a one-rusty-gear item requirement, no additional currency fee and an area range of 1-10,000 square blocks. Existing configurations are preserved. Administrators can set independent currency fees, item requirements and enablement through the commands below. See [configuration initialization](CONFIGURATION.md).

```text
/parcel wilderness info
/parcel wilderness fees <currencyTag> <fixedBaseUnits> <baseUnitsPerSquareBlock>
/parcel wilderness free
/parcel wilderness requirement <itemCode> <quantity> consume|keep
/parcel wilderness removerequirement <itemCode>
/parcel wilderness limits <minimumArea> <maximumArea>
/parcel wilderness enable true|false
/parcel wilderness reload
```

Inspection is public; edits/reload require `controlserver`. Invalid reloads retain valid active settings. Missing/invalid startup configuration leaves wilderness acquisition unavailable. Prices and requirements are server-level and do not use individual parcel offers. A currency referenced by these settings cannot be removed until the reference is cleared, even while acquisition is disabled.

The total currency fee is:

```text
fixed currency fee + (selected area in square blocks * currency fee per square block)
```

Both currency components use the same currency tag and are stored as nonnegative whole-number base-unit values. Either or both can be zero. Total payment must not exceed the currency system's supported maximum; checked arithmetic rejects overflow. `free` removes currency fees only and retains item requirements. Configure it explicitly for an item-only acquisition policy.

Fixed item requirements apply once to the entire acquisition, regardless of area or subplot count. A claim-token item can be required and consumed, or retained as an eligibility requirement. Requirements follow existing item-code matching and carried-inventory rules. Codes must identify available items; attribute-specific item requirements are not introduced here. A retained item that is also currency is reserved and cannot also pay the currency fee. At most 64 distinct item-code requirements are supported.

Examples (substitute actual configured currency tags and item codes):

```text
/parcel wilderness fees crowns 20 2
/parcel wilderness requirement yourmod:claim-token 1 consume
/parcel wilderness limits 1 10000
/parcel wilderness enable true
```

This requires one token plus 20 crowns plus two crowns per square block. For token-only acquisition, use `free` instead of `fees`. Consumed currency/items are server fees, not payments to a treasury or another player. Item requirements use the invoking player's hotbar/bag-provided storage; currency uses it by default or an explicitly selected authorized ledger. Bag contents are included; equipped bag items, equipment and nested containers are excluded.

## Player workflow

```text
/parcel claim new [parcelName] [faction <factionNameOrId>]
/parcel claim start
/parcel claim end
/parcel claim add
/parcel claim info
/parcel claim remove <subplotId>
/parcel claim discard
/parcel claim preview [inventory | ledger <sourceLedger>]
/parcel claim confirm
/parcel claim cancel
```

1. Begin a new temporary selection. Omitting the name proposes an available `Parcel N` name. Omit the faction option for personal ownership. Faction acquisition requires its Leader or a server administrator, matching existing parcel purchases.
2. Stand at the first corner and run `start`; stand at the opposite corner and run `end`.
3. Run `add` to include the validated rectangle in the pending selection. This does not register land. Add further rectangles by repeating start/end/add.
4. Inspect `info`, or remove added rectangles by their displayed stable IDs. `discard` clears only the current corner selection; `cancel` removes the entire pending selection.
5. Run `preview` for the full area, fixed requirements, fixed/area currency costs, total, deduction/change value, recipient and default policy.
6. Run `/parcel claim confirm` within 60 real seconds to confirm your current preview. If it expires, run `preview` again. The preview also shows the optional ID-based command for confirming that specific preview or retrieving its recorded result.

Any pending corner selection must be added or discarded before preview/confirmation. Selection edits or a new preview request invalidate the previous preview. Disconnect/restart discards selections and unconfirmed previews. Other players' selections do not reserve the same land: only the first successful confirmation can acquire it.

Coordinates are displayed relative to world spawn using the same conversion as existing parcel commands; stored boundaries remain absolute world X/Z columns. Rectangles use inclusive corners. Subplots cannot overlap, must connect by an edge, and may enclose holes. Holes do not count toward area and are not protected. Selection supports the main world only, with the existing 256-subplot cap, map bounds and native full-height volume limit. Ordinary players gain no free enlargement of existing parcels through this workflow; existing administrative subplot tools remain separate.

## Confirmation and ownership

Confirmation rechecks geometry/native conflicts, name availability, area limits, current configuration, currency catalogue, inventory, recipient authority/leadership and default policy. Changed prices/policies, insufficient items, native claims created after preview, overlapping completed acquisitions, expired tokens and conflicting names reject. No fee is charged by selection or preview.

Fixed requirements use a virtual plan over carried inventory. Currency uses carried inventory by default, or an explicitly selected authorized ledger through `/parcel claim preview ledger <sourceLedger>`. Confirmation retains that source, rechecks spending permission/funds and uses durable ledger reservation recovery. Inventory and ledger funds are never mixed or used as fallback. Currency change stays with its source. Registration then creates one owned parcel and its full-height native projection. There is no intermediate saved unowned parcel. Parcel/subplot IDs chosen during selection remain stable; the creation date uses in-game time at successful registration. History records registration and acquisition, including actor and transaction ID.

Player recipients start owner-only. Faction recipients receive an independent copy of their current default parcel policy, or owner-only fallback. Existing ownership, interaction and management precedence rules apply.

## Failure and restart recovery

Wilderness uses journal kind `wilderness` and the same durable completion markers as unowned parcel purchases. Completion evidence is stored in the same parcel-register write as ownership, policy and history. Later ownership changes do not erase it.

An ordinary native/storage failure removes the partial claim and restores inventory. Uncertain rollback or missing action evidence blocks automatic refunds and requires administrator review. A prepared journal with a saved completion marker commits its recorded inventory outcome; one without a marker rolls back. Advanced player receipts without matching world evidence, inconsistent committed records, unknown inventory images and unavailable evidence are handled conservatively, as described in [PARCEL_PURCHASES.md](PARCEL_PURCHASES.md).

Managed native projections with no matching parcel record are quarantined from ordinary interaction grants. They are reported by reconciliation and are not silently adopted or deleted. Native creative administrator bypass remains in effect. This supports review after a partial native write without granting ordinary access to unregistered land.

## Verification

Automated checks cover fixed/area cost combinations, zero components, one-time tokens, retained currency, limits/overflow, holes, disabled defaults, temporary selections, competing acquisitions, late native conflicts, faction authority/default policies, expiry, disconnect cleanup, native failure/refund, orphan protection, persisted configuration/ownership and actual restart recovery for both completed and unfinished transactions. Manual multiplayer and visual checks remain deferred to beta.

For paid expansion of an existing owned parcel and whole-subplot release, see [PARCEL_BOUNDARIES.md](PARCEL_BOUNDARIES.md). Expansion requirements are independent of wilderness acquisition settings.

## Territorial integration

Acquisition now resolves governing authority and establishment eligibility before payment. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for rules, tie choices and directly issued approvals.
