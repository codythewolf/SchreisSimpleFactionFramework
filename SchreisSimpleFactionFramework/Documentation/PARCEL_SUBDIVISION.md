# Parcel subdivision

Subdivision moves whole existing subplots from one registered parcel into a new parcel. It acquires no new land and does not cut rectangles. Both resulting parcels must be nonempty and edge-connected; holes are allowed. Total protected area stays unchanged.

## Commands

```text
/parcel subdivide <parcelNameOrId> <newParcelName> <subplotAliasOrId[,subplotAliasOrId...]>
/parcel subdivide confirm [token]
```

Use `/parcel info <parcel>` to find subplot aliases and full IDs. Quote names containing spaces.

```text
/parcel subdivide "Old Estate" "River Field" s3,s4
```

The first command previews the source/created IDs, owner, dimension, moved subplot bounds, and resulting areas/counts. Run `/parcel subdivide confirm` within 60 seconds to confirm your latest subdivision preview. You can include the displayed token to confirm that specific preview. If it expires, preview the subdivision again. Preview reserves no land or name and changes nothing. Confirmation rechecks live permissions, source/native state, geometry and name availability. Previews are single-use even after rejection. Disconnecting or restarting clears them.

Selecting no subplots, unknown/duplicate IDs, all subplots, or a selection that disconnects either result rejects. The new name must meet existing parcel naming rules and be available at confirmation. Source record edits, transfers, release or competing subdivision invalidate outstanding previews. Whole-parcel release clears pending subdivision previews for that source.

## Authority

Personal owners, current owning faction Leaders and server administrators retain authority. Other full **direct** faction members require explicit `SubdivideParcel` permission through an exact-rank or minimum-rank rule. Inherited membership, Officer status and other parcel permissions alone do not grant it. Initiates cannot receive delegated management. Administrators can subdivide registered unowned parcels; ordinary players cannot. Empty administrative drafts cannot be subdivided.

An example owner-approved grant is:

```text
/parcel rules "Estate" set surveyors exactrank officer unset SubdivideParcel
```

Templates can also include the new permission through the existing faction parcel-policy commands. Granting subdivision does not grant policy editing, ownership transfer, expansion or release.

## Records and access

The source keeps its stable ID, name, creation date, ownership history, and existing boundary/subdivision history. Moved subplots retain their full IDs and exact boundaries and receive new aliases in the destination. Their aliases are retired in the source. The aliases and IDs of remaining subplots stay the same. The new parcel receives its own stable ID, in-game creation date and initial ownership history. Both parcels have the same owner. No ownership transfer, fee or refund occurs.

The new parcel receives independent copies of all applied interaction/management rules, effective native access and the last-applied policy ID. The owner's default policy is not reapplied. Later edits to either parcel do not affect the other or the template. Explicit policy refresh retains its existing meaning.

Any existing sale offer is cleared from the source; no offer is copied to the new parcel. Prices and requirements described the original parcel and must be explicitly configured again after its area changes. Old purchase previews reject without payment. Unowned output parcels retain normal unowned traversal-only protection.

## Audit and payment evidence

`/parcel changes <parcel>` shows subdivision events on both affected records. Each event records an operation ID, source/created IDs, actor, in-game date, original/resulting areas and moved subplot IDs. It does not archive geometry. The new parcel starts with the event that created it; it does not copy unrelated historical events. Later deletion of either record does not invalidate the surviving record's provenance.

Original acquisition/expansion completion markers remain in the global parcel register and existing currency journals remain intact. Subdivision neither creates a payment nor duplicates an earlier charge. Later release of the original parcel does not remove payment evidence.

## Native protection and failures

Both native projections are installed before the complete two-parcel register is stored. Failure removes the partial new projection and restores the original native footprint/register. Uncertain rollback blocks both affected IDs and further payments for administrator review; existing access checks quarantine stale/orphan native grants. Native geometry/access discrepancies require review before subdivision.

Manual multiplayer and visual checks remain deferred to beta.

## Verification

Nine Atlas scenarios cover stable parcel/subplot identities, independent interaction and management copies, policy provenance, linked audit history, both disconnected-result cases, invalid selections, holes, unowned sale offers, explicit direct-member delegation, live permission revocation, stale/expired/disconnected previews, late name conflicts, failure of either native installation, final persistence failure, thrown and silent rollback-cleanup failures, and actual restart with both projections and payment recovery. The 44-test related regression suite passed. All nine subdivision scenarios passed again after the final rollback verification change. The production build completed with zero warnings or errors.

For combining parcels with identical ownership into one surviving record and rights policy, see [PARCEL_ASSEMBLY.md](PARCEL_ASSEMBLY.md).

## Territorial integration

Each result now derives its own spatial influence history and governing authority, including the record retaining the original ID. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for rules, tie choices and directly issued approvals.
