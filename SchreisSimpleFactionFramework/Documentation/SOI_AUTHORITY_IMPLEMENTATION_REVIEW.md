# Territorial authority and establishment: implementation review

Prepared 2026-10-29. **Review approved; implementation and targeted verification complete.** Foundation and membership maintenance are implemented. This document consolidates the approved behavior in [SOI_SPECIFICATION.md](SOI_SPECIFICATION.md), identifies the current integration points and proposes the next code batch.

## 1. Scope of the next batch

Implement territorial coverage/history, governing-faction resolution, owner tie selection, parcel restructuring safeguards, establishment eligibility, governing policy and directly issued authorizations. Integrate these into existing wilderness acquisition and expansion, keeping current fee/payment and native-protection services.

Do not add tax bills, collection, diplomacy/alliance management, annexation, faction-type conversion, application/request queues, final boilerplate initialization or new marker artwork. Alliance eligibility remains unavailable until a supported diplomatic relationship exists; it is not inferred from affiliation or player membership.

All behavior uses configured faction identities, categories and relationships. `town` and `province` are testing examples, not fixed user-facing faction types.

## 2. Approved authority rules

1. Consider factions whose active SoI union overlaps the parcel in its dimension. Any intersection qualifies; count coverage once per faction, including overlapping squares and parcel holes correctly.
2. Filter by earliest continuous influence over the parcel. Newly established parcels encountering several existing SoIs start those factions tied at this criterion.
3. Prefer every `Residence` category type over `Association` among remaining candidates.
4. Remove descendants whose ancestor remains a candidate.
5. Prefer greatest unique overlap area.
6. If still tied, use a valid owner choice among the final candidates.

Use successive filtering, not pairwise sorting. A timestamp/sequence pair must preserve actual event order without creating artificial priority between candidates first observed in the same event. Game-calendar rollback must not rewrite already recorded precedence.

Keep a choice only while the final tied set remains the same. A changed final set needs a fresh choice; a single automatic winner clears it. Ownership transfers and leadership changes alone preserve a valid choice. An unresolved tie is **awaiting choice**, not ungoverned. It must not bypass establishment restrictions or assembly checks. Existing ownership/protection remains, with the already agreed no-retroactive-bills rule reserved for later billing integration.

Joining/leaving a parent preserves faction-owned SoIs and actual continuity. Parents inherit no coverage. Recompute using current valid relationships. Origin-parcel sale/gift/subdivision does not remove or transfer the SoI. Existing in-use faction-type recategorization remains blocked.

## 3. Parcel lifecycle

| Operation | Required behavior |
|---|---|
| Acquisition | Establish history for the new footprint; resolve authority/choice and eligibility before charging or committing. |
| Expansion | Evaluate the whole resulting parcel; preserve existing history and distinguish newly added land. New authority/choice and eligibility must be valid. |
| Subdivision | Recalculate each result. Preserve a faction's history only where qualifying overlap remains; a result outside all active SoIs is ungoverned. |
| Assembly | Require the same owner and same resolved governor, or all sources ungoverned. Reject governed/ungoverned mixing and different governors. The result must retain that jurisdiction. Pending choice is not a shared ungoverned state. |
| Subplot/whole release | Remove released land from live authority records without spreading or resetting surviving history. Retain necessary outcome/audit evidence. |
| Gift/sale/administrator transfer | Preserve history and valid governor choice; recheck future actor permissions. These remain ownership transfers, not new wilderness establishment. |
| SoI relocate/resize/disable/delete/reactivate | Reconcile actual coverage. Losing the last qualifying overlap ends continuity; a return starts new continuity. Remaining overlap from another active SoI preserves the parcel-level continuity. |
| Faction dissolution | Remove its live candidacy, invalidate affected choices and unused authorizations, retain history/outcomes and existing financial evidence. |

The implementation must preserve both parcel-level overlap continuity and spatial provenance. An old overlap in one portion must not give an unrelated subdivision that old date. Approved clarification: west-side influence from day 10 and east-side influence from day 20 may keep an unsplit parcel continuous from day 10 after west coverage ends, but a later east-only subdivision inherits day 20. Apply land-specific history to both subdivision results, not the surviving record ID. Store enough evidence for boundary transformations; do not reduce this to a single timestamp copied to every child. Use rectangle/interval geometry rather than iterating individual blocks across potentially large regions.

## 4. Eligibility and permissions

Resolve the governor first. Ineligibility cannot make a weaker candidate become governor. For a faction-owned parcel in another faction's jurisdiction, require any one of:

- Ancestor/descendant relationship, or an association directly affiliated with the governor.
- A supported alliance.
- Governing policy explicitly allowing foreign neutral factions.
- A matching, unused explicit establishment authorization.

Foreign-neutral admission defaults closed. Self-owned jurisdiction and ungoverned land do not require this foreign gate. It changes neither the separate player-owned policy default nor existing ownership. Passing this gate does not waive other configured restrictions, geometry, native protections, fees, server limits or current execution permissions.

Proposed first policy fields on each faction record:

| Field | Proposed value/meaning |
|---|---|
| `AllowForeignNeutralFactions` | `false` by default; explicitly opens that eligibility route. |
| `PlayerEligibility` | `Unrestricted` by default; optional `FullMember` uses existing effective full-benefit semantics, including qualifying descendants and excluding Initiate-only sources. |
| Authorization support | A scoped authorization may satisfy the relevant ordinary eligibility restriction, never unrelated requirements. |

For the initial version without diplomacy, propose treating otherwise unrelated factions as neutral while alliance qualification remains unavailable. Do not infer enemies from traitor tags or other unrelated flags. This initial classification is approved; it does not implement diplomacy.

Append permissions without renumbering existing values:

- Parcel management: `ChooseAuthority`, delegated only through existing direct-member exact-rank/minimum-rank rules. Leader/server administrator authority remains. Preparing/executing acquisition or expansion still requires the existing independent rights.
- Faction rank: separate `ConfigureEstablishmentPolicy`, `IssueEstablishmentAuthorization` and `RevokeEstablishmentAuthorization` rights for the governing faction. Do not grant them implicitly to existing ranks or aliases.

Governor roles do not confer recipient-faction membership, parcel management, ledger access or permission to select authority on the recipient's behalf. Grant inspection exposes only the necessary scoped proposal information, with appropriate owner/governor access checks.

## 5. Grant-only authorization workflow

No applicant authorization-request commands, submitted applications or approval queues.

1. Land geometry is prepared through existing temporary selection tools. A governor may use their own prepared geometry, or a live selection reference shared outside this workflow.
2. An authorized governing issuer previews the recipient owner, acquisition/expansion, resolved governor and exact resulting boundaries, then confirms issuance. A genuine tie must first be resolved by the correct owner/authorized delegate; issuance does not choose a governor for them.
3. The saved authorization captures its scope independently of temporary selection identity. Issuing approval takes no payment.
4. The applicant later obtains a fresh acquisition/expansion preview, meets current terms and commits. Only successful completion consumes the selected authorization.

Existing wilderness selections have IDs but clear on disconnect. Expansion selections currently lack an independently exposed selection ID. Proposed change: expose a temporary read-only reference in existing `info` output, without creating an authorization request. A cancelled/disconnected selection cannot be looked up afterward, but an already issued authorization survives. Reconstructing the identical approved owner/operation/geometry may match it again; subplot IDs and temporary session IDs are not ownership or permission.

For expansion, bind the existing parcel's stable ID and approved base/result geometry as well as the proposed owner. Scope changes require new approval. Names and individual officeholder identities are not scope identifiers.

Default no expiry; optional positive real-time duration. Revocation by the governing Leader/explicit revoker, with existing server-administrator authority. Policy changes invalidate previews but retain unused approval; the next attempt meets current terms. Leadership changes preserve approval, with successor revocation and current execution checks. Show the exact selected approval in a payment preview and recheck it without silently substituting another after revocation/expiry.

## 6. Proposed command surface

Names below are proposals for this code batch. Quote values with spaces. Existing claim/expand selection and payment commands remain.

```text
/parcel authority <parcel>
/parcel authority <parcel> choose <faction>
/parcel authority confirm <token>
/parcel claim authority [<faction>]
/parcel expand authority [<faction>]

/faction establishment <governor> info
/faction establishment <governor> neutral <true|false>
/faction establishment <governor> player <unrestricted|fullmember>
/faction establishment <governor> grant <player|faction> <owner> acquire <selectionRef> [expiry]
/faction establishment <governor> grant <player|faction> <owner> expand <parcel> <selectionRef> [expiry]
/faction establishment <governor> grants
/faction establishment <governor> revoke <authorizationId>
/faction establishment <governor> confirm <token>
```

`selectionRef` may be the issuer's `@selection` or a live `selection:<id>` reference. Geometry references do not reserve land. Inspection can explain coverage, continuity provenance, each filtering step, the final candidates, current choice and eligibility. Do not disclose inventories, treasury balances or private access rules.

Grant/policy/choice mutations use caller-bound single-use previews and current authorization checks. Acquisition/expansion retain their existing 60-second payment confirmation; an authorization's lifetime is separate from that quote. Grant inspection is not a public directory of other players' temporary selections.

## 7. Persistence and failure handling

Current code has separate faction/SoI and parcel registers. The existing `Changed` callbacks are useful notifications, but insufficient durable history: a crash can occur after saving a SoI/hierarchy change and before saving its authority effects. Current assembly also removes absorbed local parcel histories, so authoritative lineage cannot live only on a donor record.

Proposed storage plan:

- Extend the faction register with a versioned, retained territory-change outbox and monotonic sequence, written with relevant SoI/hierarchy/policy outcomes. Capture sufficient before/after data to replay after deletion. Do not rely on rotating audit files or reconstruct lost events from the final snapshot.
- Add a versioned authority component to the parcel register: coverage/lineage histories, resolved/pending authority, tie choices, scoped authorizations, consumption/completion evidence and a validated source-event cursor.
- Store parcel changes, authority/lineage and authorization consumption in the same parcel snapshot. Keep completion evidence after release/assembly/deletion.
- Reconcile retained source events before operations needing authority. Validate the source frontier again at commit; use guarded mutation sequencing to reject reentrant/stale writes. A synchronization gap is unavailable state, not fresh influence or ungoverned land.
- Reuse currency inventory planning, ledger reservations, native-protection compensation and typed known/unknown recovery. Do not claim an atomic transaction across independent register keys. Unknown outcomes block unsafe retries or independent refunds.
- Advance schemas with original-byte backups, strict required fields, validated copies and explicit migration. Preserve maintenance deadlines, SoI IDs, grants, parcel ownership, native claim links, ledger funds and historical completion proofs. Do not rewrite live JSON configuration into boilerplate.

Exact schema numbers and record names are implementation details to finalize against these requirements. Audit authority changes, choices, policies, issuance/revocation/consumption and migration provenance.

## 8. Initial history: approved initialization

Existing saves contain SoI and parcel history, but not a complete, consistently ordered authority history across every earlier boundary and hierarchy operation. An old SoI's founding date is not proof of uninterrupted overlap with a parcel's current footprint.

**Approved:** initialize existing parcel overlaps at one persisted first-tracking event per parcel. Every faction already overlapping that parcel begins tied at the continuity criterion, with explicit `tracked` provenance. Then apply category, hierarchy, area and owner choice normally. Preserve that tracking point across restart. Do not backdate from marker/faction/SoI age or selectively advantage factions with more recoverable logs. New events thereafter retain actual continuity.

This does not transfer ownership, charge bills or claim historical certainty. It can leave a genuine pending choice; that is distinct from ungoverned land. A verified-history import/correction tool would be separate work if desired.

## 9. Implementation order and verification

1. Pure geometry, union coverage, filtering, continuity/provenance and choice validation.
2. Versioned source evidence, authority storage, migration and idempotent reconciliation.
3. Inspection/choice and restructuring guards across expansion, release, subdivision, assembly and transfers.
4. Governing policy, direct grants and acquisition/expansion integration with existing payments.
5. Fault/restart regressions, scope/documentation reconciliation and review before the user's commit.

Required checks include:

- Square/subplot intersections, holes, multiple overlapping SoIs counted once and large-coordinate safeguards.
- All precedence stages, arbitrary configured types, three-or-more candidate sets, genuine initial ties and no iteration-order preference.
- Continuous overlap through one-SoI loss, complete loss/return, relocation/resizing, manual/forced disabling and original maintenance deadlines remaining intact.
- Spatial history through expansion/subdivision, same-jurisdiction assembly, rejection across governors or governed/ungoverned boundaries, and retained lineage after donor deletion.
- Same/changed final tied sets, automatic winners, owner/leader transfers, offline unresolved choices and direct-rank delegation boundaries.
- Every foreign eligibility route and rejection; no unsupported alliance, personal-membership or paying-ledger shortcut; independent player policy.
- Direct issuance only, private proposal inspection, exact owner/result geometry, expiry/revocation, policy/leadership changes and reconstruction after disconnect without a request queue.
- Failed native projections, before/after-write faults, uncertain restoration, source-event gaps, reentrant changes, fee rollback and exactly-once approval consumption.
- Actual restarts between source save/reconciliation, approval/payment/parcel completion, restructuring and migration. Missing/corrupt evidence remains preserved and blocked.
- Existing faction, maintenance, parcel lifecycle, protection, payment, numeric catalogue and recovery regressions appropriate to the final change set.

No tests were run for this documentation review. Human multiplayer/client checks remain explicitly separate from Atlas server verification.


## Completion record — 2026-10-29

Implemented the reviewed authority/history, restructuring safeguards, governing policy, direct scoped grants and existing payment integration. The approved east-only subdivision inherits day 20. Faction schema 9 and parcel schema 2 retain source and authority evidence with original-byte migrations. Actual commands, defaults, safeguards, 140 distinct passing latest test outcomes and remaining beta/deferred work are documented in [SOI_AUTHORITY.md](SOI_AUTHORITY.md). Earlier proposed wording above preserves the review record; the runtime guide is the current command reference. No tax billing, diplomacy, applicant request queue, live-world changes or repository commit/push was added.
