# Physical parcel documents

Parcel documents are readable native parchment containing a copy of the parcel's name, stable ID, owner, dimension, area, subplot IDs/boundaries, original creation date and document issuance date. Coordinates are relative to world spawn at issue. Each issued copy has its own document ID and issuer UID. Dates use the in-game calendar. Multiple copies may coexist; issuance does not modify the parcel or its ownership history.

## Commands

```text
/parcel document issue <parcelNameOrId>
/parcel document issue @held
/parcel document inspect
/parcel info @held
/parcel history @held
/parcel changes @held
/parcel select @held
/parcel rename @held <newName>
/parcel policy @held <operation...>
/parcel rules @held <operation...>
```

Quote names containing spaces. Select the parchment in your hotbar before using `inspect` or `@held`. All existing-parcel reference arguments use the same `@held` resolver: inspection, document issuance, selection, rename, rules/policy, administrator ownership, offers, sale, buy, gift, expansion selection, release/releaseall, subdivision, every assembly parcel reference, and draft discard. Current authority and the workflow's ordinary prerequisites still apply; documents cannot make a registered parcel eligible for draft discard.

`@held` is reserved only in parcel-reference positions; use a parcel's ID to address a parcel actually named `@held`. New parcel names, new subdivision/rename names, faction/player recipients, subplot IDs, offer IDs and confirmation tokens are ordinary values. Missing, malformed, foreign-world or deleted-parcel references reject without falling back to a parcel literally named `@held`. Surviving outdated references remain usable subject to current authorization. Preview captures a stable parcel ID, so selecting a different held item before confirmation never retargets it.

Owners, the current faction Leader and server administrators can issue copies. Other faction members need an explicit `IssueDocuments` management grant on the parcel. It uses the existing exact-rank or minimum-rank conditions, requires direct full membership in the owning faction, and cannot be obtained through inherited membership, associations or individual-player interaction rules. Copied faction policies can include the grant. For example:

```text
/parcel rules "River Estate" set clerks exactrank member unset IssueDocuments
```

Existing policy-administration restrictions still control who may create that grant. Revoking the rule or losing qualifying direct membership immediately prevents further issuance. Copies already in circulation remain ordinary reference items. Anyone holding one may inspect it; possession grants no interaction, ownership, administrative or issuance authority. Every management command checks current parcel permissions after resolving the reference.

Issuance currently has no material or currency charge. One complete copy must fit in carried hotbar/bag-provided storage; otherwise issuance rejects without changing inventory. Items are never dropped as a fallback. A physical copy requires an invoking player, including for administrators. Only registered parcels with confirmed boundaries qualify; drafts are excluded. Administrators may issue records for unowned registered parcels.

## Reference status

- `current reference`: the recorded parcel name, ownership history and geometry/history still match the live record.
- `outdated reference`: the parcel survives but those facts changed. Inspection shows its current owner and area. An outdated document can identify the surviving parcel with `@held`; current permissions apply.
- `parcel no longer registered`: the stable ID is absent following release or absorption into another parcel. The document cannot resolve another record, including a new parcel using the old name.

Ownership transfer, even away and back to the same owner, makes old copies outdated. Rename, expansion, release of a subplot, subdivision and assembly also change the snapshot. Access-policy changes, listing-price changes and faction leadership changes do not invalidate a document: its reference concerns land and the owning player/faction identity, not delegated access. Faction labels printed on old parchment may retain their historical name; inspection resolves current ownership. Reprinting creates a new snapshot and does not rewrite older copies.

World identity prevents a document from another save being resolved here. Missing, malformed or unsupported reference data rejects rather than falling back to the parchment's visible text or a name search. If the live register is unavailable, inspection reports an error rather than claiming that the parcel was released.

## Storage

The native parchment stores versioned reference data in the `schreissimplefactions:parceldocument` stack attribute. Signed native writing fields make the printed copy readable through the existing parchment interface. The world register remains authoritative; no document registry, archival parcel or new parcel schema is needed. Printed text and reference metadata confer no authority and are not cryptographic proof of issuance. Copy IDs are for reference and server-log correlation, not bearer rights.

Normal native item/inventory persistence retains documents across server restarts. Issuance is logged with document ID, parcel ID, issuer UID and in-game date. Released parcel entries remain deleted; stale physical copies never recreate them.

## Verification

Verified against the installed Vintage Story 1.22.7 game/API on 2026-10-26. Production build completed with zero warnings/errors. The final Atlas/unit selection passed all 29 tests (`parcel-documents-regression.trx`): six document scenarios, two ordered document restart stages, and the affected parcel policy, ownership and native protection tests.

Document coverage includes multiple copies, quoted-name commands, public inspection, held lookup without authority, exact/minimum-rank delegation, inherited-membership rejection, immediate revocation, full-inventory rejection without changes, administrator issuance for unowned parcels, draft rejection, malformed/foreign/unsupported references, transfers away and back, release followed by name reuse, rename/geometry changes and unchanged validity after access-rule edits. The restart stages retain the actual parchment in the player's saved inventory and verify current lookup and reissuance after reconnecting.

Native parchment appearance/readability remains available for in-game visual review; automated checks verify item data and command behavior.
