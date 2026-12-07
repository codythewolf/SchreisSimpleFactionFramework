# Parcel assembly

Assembly incorporates registered parcels into one surviving parcel record. The survivor's identity, ownership and applied rights govern all incorporated land. Absorbed records are removed; there is no ongoing parent/child parcel relationship.

## Commands

```text
/parcel assemble <survivorNameOrId> <absorbedNameOrId> [additionalParcels...]
/parcel assemble confirm [token]
```

Quote each name containing spaces. Each additional parcel is a separate argument:

```text
/parcel assemble "Old Estate" "River Field" "North Field"
```

The first command previews every parcel's ID, area, subplot aliases and IDs, and spawn-relative bounds. It shows the survivor's rules that will apply across the entire result and each absorbed parcel's rules that will be replaced. Run `/parcel assemble confirm` within 60 seconds to confirm your latest assembly preview. You can include the displayed token to confirm that specific preview. If it expires, preview the assembly again. Incoming subplots retain their full IDs and receive new aliases in the survivor. The survivor's existing aliases are preserved. Preview changes nothing and reserves no land.

Confirmation is bound to the invoker and exact snapshots of **all** participating records. It rechecks live ownership, permissions, native state and the combined geometry. A changed name, policy, rank permission, ownership, footprint, release or competing assembly rejects and requires a new preview. Previews are single-use even after rejection. Disconnecting or restarting clears them. Successful assembly clears pending boundary selections/confirmations for every participating parcel. The first argument `confirm` is reserved for confirmation; use an ID to select a parcel with that name.

## Permanent eligibility rules

- Every parcel must have identical ownership: the same player UID, the same faction ID, or all registered unowned parcels. Unowned and owned parcels cannot be mixed. A common faction Leader does not make two different factions the same owner. Administrators must transfer ownership separately before assembling differently owned land.
- Each parcel must be registered, nonempty, and in the same dimension. Administrative drafts cannot participate.
- The complete result must connect by an edge. Corner contact is insufficient. Additional parcels may connect through other selected parcels, so argument order does not change eligibility. Holes are allowed and remain unprotected.
- No parcel may be selected twice, including by a name/ID alias. The survivor cannot absorb itself.
- Existing world bounds, the combined 256-subplot limit and native full-height integer-volume limit apply. Assembly acquires no new land.

## Authority on every parcel

Personal owners, current faction Leaders and server administrators retain authority. Other full **direct** faction members need explicit `AssembleParcel` management permission on **each** participating parcel through exact-rank or minimum-rank rules. Inherited membership, Officer status, permissions on only the survivor, or other management permissions do not suffice. Initiates cannot receive delegated management. Only administrators can assemble registered unowned parcels.

For example, an owner can grant:

```text
/parcel rules "Old Estate" set assemblers exactrank officer unset AssembleParcel
/parcel rules "River Field" set assemblers exactrank officer unset AssembleParcel
```

Faction policy templates can include this permission through the existing template commands. Authorizing assembly permits adopting the survivor's rights across the selected land, so owners should grant it deliberately.

## The surviving record

The survivor retains its ID, name, creation date, ownership history, existing local history, applied interaction and management rules, and last-applied policy ID. All incorporated subplots retain their existing IDs and exact boundaries. Their rights become the survivor's rights; absorbed grants are neither combined nor kept as subplot overrides. The default faction policy is not reapplied.

Absorbed records, local histories and policy provenance are removed. The survivor receives an assembly event identifying the operation, actor, in-game date, absorbed parcel IDs, their areas/subplot IDs and resulting total area. Events do not archive geometry. Inspect them with:

```text
/parcel changes <survivor>
```

Server logs also record the operation. Later deletion of an absorbed counterpart does not invalidate the survivor's existing subdivision provenance. Absorbed names become available for new records, but their footprint remains protected by the survivor.

All affected sale offers are cleared. Any price/requirements described different land and must be configured again explicitly. Existing purchase previews reject without charging. There is no assembly fee, refund, ownership transfer or new currency transaction. Global acquisition/expansion completion markers and currency journals remain intact after absorbed records disappear, preventing erroneous restart refunds.

## Protection and failure handling

Assembly removes the absorbed native projections, replaces the survivor's projection with the full combined footprint under its rights, and stores the complete register only after those native changes succeed. Failures restore native claims in reverse order and restore the register. Verification checks every original claim after rollback, including failures reported without exceptions. Uncertain rollback blocks all participating IDs and further payments for administrator review, using existing access checks to deny ordinary grants while recovery is unresolved.

Manual multiplayer and visual checks remain deferred to beta.

## Verification

Eleven new Atlas scenarios cover multi-parcel assembly, quoted names, stable identities and subplot IDs, interaction and management rights replacement, retained policy provenance, ownership mismatches even for administrators/common Leaders, permissions on every parcel, inherited-membership rejection, revocation, stale/expired/disconnected confirmations, holes and unowned offers, pending purchases, subplot/native-volume limits, failures before/after every native phase, persistence compensation, thrown/silent cleanup failures, and actual restart recovery after the payment-bearing parcel is absorbed. The related 55-test regression run passed without failures. The production build completed with zero warnings or errors.

## Territorial integration

Assembly now also requires a shared resolved jurisdiction (or all ungoverned) which the result retains. Different governors, pending ties and governed/ungoverned mixing reject. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for rules, tie choices and directly issued approvals.
