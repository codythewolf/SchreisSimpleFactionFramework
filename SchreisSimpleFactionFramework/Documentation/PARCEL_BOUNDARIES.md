# Parcel expansion and whole-subplot release

Expansion and release preserve parcel identity, owner, creation date, ownership history, applied rules and remaining subplot IDs. They use live ownership/rank authorization. Owners, current faction Leaders and server administrators retain authority. Delegated faction members need explicit `ExpandParcel` or `ReleaseLand` permission in an exact-rank/minimum-rank rule and full direct membership. None of these permissions grants the others or permits free administrative subplot editing.

## Independent expansion requirements

`ModConfig/factionframework-expansion.json` uses the same schema and requirement types as wilderness acquisition, with independent settings. Fresh installations receive enabled expansion with a one-rusty-gear item requirement, no additional currency fee and per-operation limits of 1–10,000 new square blocks. Existing configurations are preserved. See [configuration initialization](CONFIGURATION.md).

```text
/parcel expansion info
/parcel expansion fees <currencyTag> <fixedBaseUnits> <baseUnitsPerNewSquareBlock>
/parcel expansion free
/parcel expansion requirement <itemCode> <quantity> consume|keep
/parcel expansion removerequirement <itemCode>
/parcel expansion limits <minimumNewArea> <maximumNewArea>
/parcel expansion enable true|false
/parcel expansion reload
```

Inspection is public; configuration/reload requires `controlserver`. Invalid reloads retain active valid settings. Currency references block removal even while disabled. Limits apply to new area in one confirmed batch, not existing parcel area. The existing map, native volume, dimension and 256-subplot limits still apply to the resulting parcel.

For example, acquisition can require one claim token plus 50 coins plus two coins per square block, while expansion requires one expansion token plus zero fixed coins plus two coins per newly added square block. Configure the actual item codes/currency tag:

```text
/parcel wilderness fees crowns 50 2
/parcel wilderness requirement yourmod:claim-token 1 consume
/parcel expansion fees crowns 0 2
/parcel expansion requirement yourmod:expansion-token 1 consume
/parcel expansion enable true
```

Fixed items and the fixed currency component apply **once per confirmed batch**, irrespective of its subplot count. Only newly added area incurs the area charge. `free` removes currency costs but retains item requirements. Retained items cannot also pay currency fees. Item requirements use carried hotbar/bag storage. Currency defaults to carried inventory or uses an explicitly selected authorized ledger with `/parcel expand preview ledger <sourceLedger>`. Currency is consumed as a server fee with existing denomination/change handling; funds are not mixed across sources. Confirmation rechecks `LedgerPay` authority and funds. Ledger reservation and recovery follow [parcel payment recovery](PARCEL_SALES_LEDGER.md).

## Expand an owned parcel

```text
/parcel expand select <parcelNameOrId>
/parcel expand start
/parcel expand end
/parcel expand add
/parcel expand info
/parcel expand remove <selectedNewSubplotId>
/parcel expand discard
/parcel expand preview [inventory | ledger <sourceLedger>]
/parcel expand confirm
/parcel expand cancel
```

Quote names containing spaces. Stand at the new rectangle's first and opposite corners for `start`/`end`; `add` stages it. Repeat for further rectangles connected to the existing parcel or staged subplots. Selections reserve no land and charge nothing. `remove` removes one staged rectangle; `discard` clears pending corners; `cancel` clears the whole selection.

Subplots cannot overlap existing land or native claims and must leave an edge-connected parcel; holes are allowed. Coordinates are shown relative to world spawn. Preview shows resulting area, new bounds, fixed items, total currency amount and change. Run `/parcel expand confirm` within 60 real seconds to confirm your current preview. Geometry, current authority, configuration, currency catalogue and available inventory are revalidated. Selection edits or a new preview request invalidate the previous preview. If the preview expires or its terms change, run `preview` again. Disconnect/restart discards selections and unconfirmed previews. The preview also shows the optional ID-based command for confirming a specific preview or retrieving its recorded result.

## Release a whole subplot

```text
/parcel release <parcelNameOrId> <existingSubplotId>
/parcel release confirm <token>
```

The first command previews the exact whole subplot, its area/bounds and remaining parcel area/count. Confirmation expires after 60 seconds and rechecks record and authority. No arbitrary area subtraction is supported. Releasing the final subplot or a bridge that disconnects remaining land rejects. There is no fee or refund. Released blocks become wilderness; no archived geometry entry is retained. To remove the final subplot and the entire parcel, use the separately authorized whole-parcel release below.

## Release the entire parcel

```text
/parcel releaseall <parcelNameOrId>
/parcel releaseall confirm <token>
```

Preview identifies the owner, parcel ID, dimension, total area, and every subplot with spawn-relative bounds. It warns that confirmation deletes the entire record, applied rules and native protection. Confirmation is bound to the invoker and exact parcel snapshot, expires after 60 seconds, and is consumed even when rejected. Changed ownership, permissions, rules, name or geometry require a new preview. Disconnect/restart clears pending confirmations. A successful release also clears pending expansion/subplot-release selections for that parcel.

Personal owners, current faction Leaders and server administrators retain authority. Other full **direct** faction members need the separate `ReleaseParcel` management permission via exact/minimum rank. `ReleaseLand` and `ExpandParcel` do not grant it. Administrators may also release registered unowned parcels; ordinary players cannot. Empty administrative drafts are outside this workflow.

All subplots return to wilderness, including the final one. There is no refund, archived record or archived geometry. The old name and footprint become available for a new parcel with a new stable ID. Server logs record the operation ID, actor, former owner, in-game date, total area and subplot count. Global currency completion markers and journal entries remain intact even though the parcel's own histories are deleted.

Native removal or persistence failure restores the previous projection/register. Uncertain rollback blocks further edits and payments for administrator review and denies ordinary access through the existing parcel safety checks. A mismatch or missing native projection also rejects release for review.

## Audit and recovery

```text
/parcel changes <parcelNameOrId>
```

Boundary events record operation/actor IDs, in-game date, before/after area and affected subplot IDs. They do not retain released boundaries. Expansion additionally records its currency transaction ID and a durable completion marker in the same register write. Later release does not erase payment evidence, preventing a restart from refunding completed expansions merely because their land was subsequently released.

Both operations replace native protection with rollback on ordinary native/storage failures. Expansion uses the existing currency journal (`expansion` kind), including free/item-only batches. Uncertain inventory or world evidence requires administrative review rather than an automatic refund. Manual multiplayer and visual checks remain deferred to beta.

## Verification

Seven new Atlas scenarios cover batch fees/change, independent acquisition settings, whole-subplot release, stable identity/history, bridge/final-subplot rejection, late native conflicts, changed fees, direct delegated permissions and revocation, expiry, native replacement rollback and actual restart recovery after release. The full parcel/currency/faction-lifecycle regression run passed all 114 tests. The production build completed with zero warnings or errors.

Whole-parcel release adds eight Atlas scenarios covering personal/faction/admin authority, exact/minimum-rank delegation, inherited-membership rejection, permission revocation, final-subplot removal, quoted names, stale/expired/disconnected confirmations, ownership changes, pending purchase invalidation, native removal failures before/after mutation, persistence callback failure, uncertain rollback access blocking, and real restart recovery after deleting acquired/expanded land. The targeted release/boundary/policy/geometry/payment-recovery regression run passed all 35 tests.

For moving whole subplots into a new parcel with the same owner, see [PARCEL_SUBDIVISION.md](PARCEL_SUBDIVISION.md).

For combining parcels with identical ownership into one surviving record and rights policy, see [PARCEL_ASSEMBLY.md](PARCEL_ASSEMBLY.md).

## Territorial integration

Expansion now evaluates territorial authority and eligibility over the whole resulting parcel. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for rules, tie choices and directly issued approvals.
