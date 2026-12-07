# Territorial authority and parcel establishment

Implemented 2026-10-29 for Vintage Story 1.22.7. This extends [foundation](SOI_FOUNDATION.md) and [membership maintenance](SOI_MAINTENANCE.md). Billing and collection are covered in the [parcel taxation guide](TAX_OBLIGATION_SPECIFICATION.md). See [diplomacy](FACTION-DIPLOMACY.md) for alliance eligibility and hostile establishment exceptions.

## Governing authority

A faction is a candidate only where its active SoI union intersects a parcel in the same dimension. Even one intersecting block makes it a candidate for the parcel as a whole. Coverage counts actual subplot land, excludes holes and counts overlapping squares once.

Filter candidates in order: earliest continuous overlap; configured `Residence` category before `Association`; ancestors before remaining descendants; greatest unique coverage; then the owner's choice among genuine final ties. Categories are configured by server operators. There are no hard-coded town/province identities, automatic parent coverage or inferred alliances.

Continuity survives loss of one square while another still overlaps. Complete loss ends it; a return gets new priority. A monotonic order records event sequence even if game time is adjusted backward. Existing saves begin at a persisted first-tracking baseline, explicitly labelled `tracked`; marker ages are not guessed into historical overlap dates.

Spatial history is retained separately. West overlap from day 10 and east overlap from day 20 can leave an unsplit parcel continuous from day 10 after the west overlap ends. A subsequent east-only subdivision inherits day 20. Both resulting records follow their own land history, including the record retaining the original parcel ID.

A valid owner choice survives while the final tied set stays identical, including ownership transfer and subdivision where the same tie remains. A changed final set needs another choice; an automatic single winner clears the old choice. An unresolved tie is awaiting choice, never ungoverned.

## Inspection and owner choice

```text
/parcel authority <parcel>
/parcel authority <parcel> history
/parcel authority <parcel> choose <faction>
/parcel authority confirm <parcel> <governor>
/parcel authority sync
/parcel claim authority [<faction>]
/parcel expand authority [<faction>]
```

Quote names containing spaces. Normal inspection explains continuity, coverage and filtering without exposing ledger balances or private rules. History shows the last 20 parcel-specific events to those permitted to choose authority. `sync` is administrator-only; it retries reconciliation and cannot fabricate missing evidence.

For an existing parcel, its owner, owning faction's Leader or administrator may choose. Faction rank delegation uses the new parcel-management permission `ChooseAuthority` with existing direct-member exact-rank/minimum-rank rules. This permission does not confer expansion or other management rights. For acquisition, the prospective owner/Leader or administrator selects the temporary tie choice. Only final tied candidates may be selected.

Choice, governing policy, authorization issuance and revocation return caller-bound confirmation commands valid for 60 seconds. Each preview also prints a full-token confirmation. Confirmation rechecks current rights and state. Existing claim/expand payment confirmations remain in use.

## Establishment policy

```text
/faction establishment <governor> info
/faction establishment <governor> neutral <true|false>
/faction establishment <governor> player <unrestricted|fullmember>
/faction establishment <governor> confirm <quoteCodeOrToken>
```

`AllowForeignNeutralFactions` defaults false. A faction acquiring or expanding within another governor's jurisdiction must qualify through ancestry/descendancy, direct affiliation of the acquiring Association to that governor, an alliance, an explicitly open neutral policy, or a matching authorization. Hostility blocks automatic eligibility, including affiliation and the neutral policy; a scoped enemy exception requires the governing root's Leader or an administrator. Self-owned jurisdiction and ungoverned land use ordinary server requirements. Otherwise unrelated factions are neutral.

The separate player policy defaults `Unrestricted`. `FullMember` uses existing full effective-benefit membership, including qualifying descendant sources and excluding Initiate-only membership. A scoped authorization may also satisfy this eligibility restriction.

The proposed owner is evaluated independently of the invoker and payment ledger. Failure cannot select a weaker governor. Checks apply to wilderness acquisition and the whole result of expansion. Existing-parcel gifts, purchases and administrator ownership transfers remain ownership transfers. Passing eligibility does not waive fees, geometry, protection, current actor permissions or server limits.

Governing faction rights are individually delegable through direct ranks: `ConfigureEstablishmentPolicy`, `IssueEstablishmentAuthorization`, `RevokeEstablishmentAuthorization`. Existing ranks/aliases receive no new implicit grants. Leader and administrator authority remains.

## Direct single-use authorizations

```text
/faction establishment <governor> grant <player|faction> <owner> acquire <selectionRef> [expiry]
/faction establishment <governor> grant <player|faction> <owner> expand <parcel> <selectionRef> [expiry]
/faction establishment <governor> grants
/faction establishment <governor> revoke <authorizationAliasOrId>
/faction establishment <governor> confirm <quoteCodeOrToken>
```

Prepare geometry with the claim or expansion tools. Share the `sel-` code shown by `info` with the governor. The full `selection:<id>` reference also works, and governors may use `@selection` for their own selection. The shared reference expires when the selection is cancelled, replaced, committed, or lost on disconnect or restart. Sharing gives the governor a reference for issuing a grant.

The governing issuer previews the owner, operation and exact result, then confirms. Issuance takes no payment and cannot choose a governor on another owner's behalf. Resolve a genuine tie first through the rightful owner's tools. `grants` is private to authorized governing ranks/Leader and administrators. It shows each grant's `eg-` alias and full ID. `revoke` accepts either for an unused, unexpired grant. Confirmation rechecks expiration.

Approval binds stable owner identity, governor, operation and canonical geometry, not names, subplot IDs or temporary selection IDs. Expansion also binds the target parcel ID and its base geometry. A saved approval survives disconnect/restart: rebuilding the identical scope may use it. Optional expiry uses a positive real-time duration such as `2h`; omission means no expiry.

The acquisition/expansion payment preview identifies the selected approval. Commit rechecks that exact approval; revocation/expiry never silently selects another. Policy changes require a fresh payment preview but retain unused approval. Leadership changes preserve approval; successors can revoke and current execution permissions remain mandatory. Successful establishment stores approval consumption with the parcel outcome. Failed known operations preserve approval and restore their payment. Unknown storage/rollback outcomes retain evidence and block unsafe retries/refunds.

## Restructuring

Assembly requires identical ownership plus the same resolved governor, or all sources ungoverned; the combined result must retain that jurisdiction. Different governors, governed/ungoverned mixing and pending choices reject before native changes and are checked again at commit. Absorbed history remains in retained authority audit evidence.

Subdivision clips each result's history to its own land and resolves authority independently. Release removes live history for released land while preserving audit/completion evidence. Transfer alone keeps valid history and choice. A later origin-parcel gift/sale/subdivision leaves the independently owned SoI in place. Dissolution removes candidacy and revokes affected unused authorizations.

## Persistence and recovery

The public faction register and its retained territory outbox both use schema 1. Relevant faction/SoI/policy changes append ordered, checksummed source deltas in the same faction snapshot. The public parcel register and its authority component also use schema 1 with spatial continuity, choices, grants, audit evidence and a checked source cursor. These records are independent of rotating audit files.

Parcel changes and approval consumption share one verified parcel snapshot. Independent faction and parcel keys are not claimed to be one atomic write. Reconciliation replays retained source events in order, including intermediate changes that invalidate a choice, and is idempotent. Missing, altered, reversed or mismatched history blocks authority-sensitive operations instead of treating land as ungoverned. Native projection guards reject reentrant territorial/faction changes. Existing currency reservations and typed recovery remain in use.

Closed-development registers are rejected and their bytes are preserved. Keep matching world, player and journal backups. Administrator synchronization retries valid replay and flags contradictory evidence for review.

Geometry uses rectangle sweeps rather than per-block enumeration. Current safeguards are 100,000 geometry rectangles, 10 million sweep work steps and 64 MiB per retained territory/authority component. Exceeding a safeguard rejects the mutation and requires review; history is never silently discarded. Additional dimensions remain deferred.

## Verification

Completed 2026-10-29: **140 distinct targeted test cases have passing latest results**, with no unresolved failing case in these selections. This is not a complete-suite run.

| Report | Result | Follow-up |
|---|---|---|
| `authority-core.trx` | 12/12 | Initial geometry/history and establishment checks. |
| `authority-and-influence.trx` | 43/43 | Territorial unit/server/restart and influence regressions. |
| `authority-faults-and-parcels.trx` | 72/74 initially | Corrected ordinary guard-rejection logging and wired the new dependency into a standalone native-failure fixture. Both cases passed in the next batch. |
| `authority-final.trx` | 56/57 initially | All corrected failure paths, history seals and selected actual restarts passed; one new association fixture incorrectly declared a residence-parent edge. |
| `authority-followup.trx` | 2/2 | Corrected association fixture plus ledger-funded establishment. No runtime gameplay rule changed for the fixture correction. |

Counts overlap across reports; the distinct latest-outcome total above avoids double counting. Reports are in the sibling test project's `TestResults` directory. Debug/test compilation and Release build completed with **0 warnings and 0 errors**; `git diff --check` passed.

Coverage includes the approved day-20 land-specific subdivision behavior, unique geometry/holes, current category/hierarchy filtering, valid/invalid choices, native quoted/delegated commands, grant-only admission, exact geometry scope, revocation/expiry, inventory/ledger payment, known/uncertain storage outcomes, unsupported-data rejection and corruption blocking. Actual server restarts verify retained source replay and grant outcomes, plus existing parcel ownership, gifts, subdivision, assembly and membership-maintenance deadlines.

No live user world or configuration was modified, and no commit/push was made. Real-client/multiplayer beta checks remain deferred under the existing testing agreement. Tax billing is documented in the [tax guide](TAX_OBLIGATION_SPECIFICATION.md). [Configuration initialization](CONFIGURATION.md) supplies functional first-run examples. [Diplomacy](FACTION-DIPLOMACY.md) documents alliance and hostility integration.
