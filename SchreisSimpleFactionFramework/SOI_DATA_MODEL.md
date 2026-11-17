> Implemented authority storage: faction schema 9 / territory outbox 1 and parcel schema 3 / authority component 1. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for the actual fields, migration, history and recovery behavior. Earlier conceptual names below are design context. See the [tax guide](TAX_OBLIGATION_SPECIFICATION.md) for parcel billing and membership dues and the [maintenance guide](SOI_MAINTENANCE.md#recurring-fees-and-financial-suspension) for SoI fees.

# SoI data model: reviewed structure

The influence data model uses faction world schema 9 and influence component schema 2. The responsibilities below map to `InfluenceWorldData`, `InfluenceRecord`, `InfluenceGrant`, `InfluenceOperation`, `FactionAge` and faction-type `InfluenceSettings`. Field names, commands, defaults and recovery behavior are documented in [SoI foundation](SOI_FOUNDATION.md). Parcel tax records use the parcel and economy registers, as described in the [tax guide](TAX_OBLIGATION_SPECIFICATION.md).

## 1. World records and ownership

Use an influence section in the existing faction world-data snapshot, alongside faction and economy data. It holds world-level SoI records referenced by owning faction ID, grants, retained operation-completion evidence and audit history. This allows a faction removal to retire its territorial records with the same verified world outcome while retaining evidence outside the removed faction record.

Do not put authoritative territorial state in signs, plaques, their block entities or item attributes. Those are temporary registration targets, not ownership documents or containers for the territory.

| Record | Proposed contents |
|---|---|
| SoI | Stable ID, owning faction ID, readable name, dimension, supporting-block anchor X/Y/Z, stored reach, original in-game founding time, stable founding sequence, active/disabled status and state-change reason. |
| Faction age | Actual founding date when known, otherwise first feature-load tracking date; provenance distinguishing known founding, migrated tracking and audited correction. |
| Founding grant | Stable ID, target faction, issuer, issued UTC, optional expiry UTC, unused/consumed/revoked state and linked operation/audit. |
| Completed operation | Stable operation ID and operation kind, faction/SoI reference and verified outcome; retained after SoI/faction deletion to prevent replay or an independent refund. |
| Audit | Actor, real/in-game time as relevant, action, affected stable IDs and sufficient change/financial references to explain the outcome. Retain records after deletion. |

Owned and active counts are derived from records, not independently writable totals. Active count excludes disabled records; owned count includes them. A world's stored founding sequence supplies stable newest-first ordering even if two foundations share a calendar timestamp. Y locates the supporting block but is not part of the same-faction horizontal-origin uniqueness key.

Shortage entries preserve a stable episode ID, faction, original start/deadline/grace, reason and starting full-member/required/active counts. Their current presence and dates must match retained episode history. See [territorial authority](SOI_AUTHORITY.md) for influence history and owner choices and [parcel taxation](TAX_OBLIGATION_SPECIFICATION.md) for the obligation records.

## 2. Faction-type configuration structure

Use a dedicated SoI settings section for each faction type, with:

- Default reach for new SoIs.
- Explicit maximum owned count.
- Founding condition/cost rules.
- Separate relocation condition/cost settings.
- Effective-membership maintenance rules and real-time grace duration.
- Marker-family eligibility at an explicitly documented configuration scope, without per-material/per-orientation duplication.

Numeric rule representation must retain the agreed four responsibilities: a typed condition/cost reference, base value, optional fixed/percentage increment, and applicability bounds. Type/reference data must identify an item or currency without overloading a numeric value as an identifier.

Founding rules use owned count before creation; lower/upper bounds are inclusive, with whole-rule applicability and increments starting at the lower bound. Maintenance rules use resulting active count, permit only a floor, and initially support effective full-member thresholds only. Zero active always means no maintenance. Configuration inspection must make these two count contexts unambiguous.

Authorization requirements remain explicit bounded gates without numeric increments. Ownership cap is an explicit limit, not an accumulating currency/item-like rule. Final object/property spelling should be reviewed with the executable schema; this document does not define a new deployable JSON format.

Temporary development reaches are Town 32 and Province 64. Other numeric settings will be selected and documented as functional provisional values rather than claimed final balance. Final housekeeping will provide validated minimal boilerplate examples for the agreed use cases. Configuration creation must retain the missing-file/no-associated-saved-state guard in the implementation review.

## 3. Confirmations and payment outcomes

Previews are ephemeral, caller-bound records: operation/faction/SoI ID, relevant state fingerprint, selected marker/support for founding/relocation, evaluated conditions and item/currency bundle, explicit source, selected grant and 60-second expiry. No preview survives disconnect, restart or replacement.

On confirmation, reevaluate applicable rules against current owned/resulting active counts and recheck permissions, support/marker/location, current configuration and selected grant. A valid old preview cannot authorize changed terms.

Use a single durable completion decision linking:

- SoI creation/relocation and the world-level completion evidence;
- Required grant consumption;
- All charged currency components and any carried item changes;
- Audit references and rollback/recovery status.

Ledger funds and faction/SoI state may share a verified faction-world commit where practical. Physical inventory remains separately persisted and needs write-ahead planning/receipts. Multiple currency costs require extending the existing single-currency journal/ledger planning interfaces; do not represent a new SoI action as a parcel purchase or charge currencies through independent unlinked transactions.

Known failures restore the prior grant/coins/records through verified compensation. Unknown outcomes retain evidence and block unsafe retry/refund. Retained completion evidence must distinguish committed work even after later SoI/faction deletion.

## 4. Read views and permissions

Build separate public and management views rather than returning a complete saved record and hoping the caller hides fields.

- Public: faction, SoI name/ID, origin, reach, boundaries, active/disabled status.
- Authorized management: maintenance warnings and permitted administrative details.
- Server administrators: grant listing/issuance/revocation and audited administrative corrections.
- Ledger inspection/spending: checked independently through existing ledger rights. Management inspection does not expose balances or stored coin templates implicitly.

Append the five individual territorial permissions without changing existing persisted enum values. `manageSOI` expands into explicit grants; future permissions do not silently enter old rank assignments. Exact identifier spelling and schema migration are implementation details, not runtime changes in this review.

## 5. Migration and implementation gate

- Existing worlds start with no SoI/grant records; do not infer territory from every sign/plaque already placed.
- Preserve faction, parcel, ledger, audit and completion identities. Add/copy/validate new fields in every world/configuration transformation.
- Assign legacy faction age-tracking provenance once and persist it; restart is not a new migration event.
- Validate unknown/corrupt configuration and world data without overwriting it with new boilerplate.
- Verify installed marker attachment/target behavior and calendar date storage against the supported game/API before enabling registration.
- Test the complete payment bundle, grant and record outcome across before/after-write failures, lost confirmations, restarts and deletion/dissolution.

The [implementation review](SOI_TAX_IMPLEMENTATION_REVIEW.md) records the reviewed requirements and verification for maintenance, territorial authority, establishment restrictions and taxation.
