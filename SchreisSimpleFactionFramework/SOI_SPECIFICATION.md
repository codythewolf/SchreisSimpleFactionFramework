# Spheres of influence: agreed design

Status: **foundation, membership maintenance and territorial authority/establishment implemented; taxation remains design**. Consolidated on 2026-10-28. See [the implemented commands, configuration and persistence guide](SOI_FOUNDATION.md) for the available subset. [Membership maintenance](SOI_MAINTENANCE.md) is enabled. Continuous influence/authority and parcel-establishment restrictions are implemented in [SOI_AUTHORITY.md](SOI_AUTHORITY.md); billing remains deferred. Unresolved later cases remain in [the implementation review](SOI_TAX_IMPLEMENTATION_REVIEW.md); billing/debt design is in [the obligation specification](TAX_OBLIGATION_SPECIFICATION.md).

## 1. Terms and counts

- An SoI is a persistent territorial record belonging to a faction. It is distinct from a parcel, a native land claim and the physical marker used to register its origin.
- A faction may own multiple overlapping or disconnected SoIs. They do not follow parcel subplot connectivity requirements.
- **Owned count O** includes every existing SoI of the faction, active or disabled. Deletion reduces O; disabling does not. Founding conditions, costs, their application bounds and the ownership limit use O immediately before creation.
- **Active count A** includes enabled SoIs only. Maintenance uses A. Founding or reactivation must satisfy maintenance for the resulting active count, A + 1.
- Disabling an SoI cannot make another foundation cheaper. Deletion can, but refunds no previous costs.
- Several active SoIs of one faction form a union for influence and policies. Overlap counts once; a parcel does not receive several copies of that faction's obligation because several of its SoIs overlap it.

## 2. Geometry and lifetime

- Squares align with the world's X/Z axes. Y does not change influenced land area.
- Reach R produces a **2R by 2R** footprint including the origin block. For integer origin (X, Z), included bounds are X-R through X+R-1 and Z-R through Z+R-1.
- Example: origin (100, 100), reach 10 covers X 90..109 and Z 90..109, inclusive: 400 blocks. This is centred on the origin's grid coordinate, not the centre of the origin block.
- Reach comes from faction-type configuration and is stored when the SoI is founded. A later type configuration change affects new foundations; changing existing reaches requires an explicit administrative update.
- Provisional development values: Town reach 32 (64 x 64 blocks), Province reach 64 (128 x 128 blocks). The user authorized functional temporary defaults rather than balancing these now. Final configuration values and representative boilerplate structures will be reviewed during housekeeping; these are not final gameplay balance decisions or already-written runtime configuration.
- Each SoI has a stable ID, readable name, faction ID, dimension, origin, stored reach, original founding date/order and active/disabled state. Exact storage schema is still to be designed.
- Disabling retains the record and original founding order. Reactivation does not make an old SoI newly founded for maintenance-disable ordering.
- Broader territorial policies are deferred. The initial policies are taxation and parcel-establishment conditions. Influence alone grants no parcel ownership, interaction or administrative access.

## 3. Marker registration and locations

The agreed workflow supersedes the earlier proposal to arm the next block placement:

1. Place an ordinary permitted sign or plaque.
2. Target it and invoke the future founding command.
3. Review the faction, origin, square boundaries, owned/active counts, conditions, costs, authorization use and payment source.
4. Confirm; revalidate and register only on success.

The registered SoI is independent of the block afterward. Breaking, replacing or moving a recovered marker item does not delete, relocate, disable, recreate or reset the SoI. Removing its support also leaves the saved territory unchanged. The original block need not exist for explicit SoI administration.

Reviewed origin anchor: use the block physically supporting the selected sign/plaque, not the marker's own occupied block. For a ground sign this is its supporting block below; for a wall-mounted marker this is the actual attachment/support block. Use the support block's horizontal X/Z coordinates for the square, so a 1 x 1 plinth can mark the origin regardless of height. Y may be retained for locating/inspecting the anchor but does not change horizontal coverage. Resolve actual attachment direction through verified game behavior rather than guessing from rendered orientation. This replaces the proposed marker-position convention.

Origin eligibility for founding and relocation is evaluated at that supporting-block anchor, which may be on:

- A parcel owned by the faction establishing the SoI; or
- Wilderness, meaning land with no registered parcel.

Origins may not be on another owner's parcel or a registered unowned parcel. Influence may extend beyond the origin parcel and overlap foreign parcels or SoIs. Owning the origin land is a placement-time condition, not a continuing maintenance condition. Reconfirmed: later sale, gift or subdivision of the origin parcel leaves the registered SoI, its owner and coverage intact. Ordinary membership maintenance and explicit relocation/disabling/deletion still apply. Existing native protection and ordinary block placement/use permissions must still be respected.

Reviewed marker eligibility: permit the native sign and plaque families, including their supported material/orientation variants, through a configurable family list rather than enumerating every individual variant. Recheck the target position and permitted variant at confirmation, and ensure its supporting-block anchor still matches the preview. Marker text and normal block behavior remain unchanged. Installed asset definitions have been inspected; attachment/targeting behavior still requires API verification and tests. Final schema/command identifiers remain to be designed.

Reviewed location edge cases:

- Reject founding/relocation when any part of the intended square lies outside valid world boundaries; do not clip it into a smaller territory.
- A faction may own only one SoI per dimension and X/Z origin, counting active and disabled records. Changing support height does not create a different horizontal origin. Relocation must respect the same uniqueness rule, excluding the record being moved.
- Another faction may use that origin where normal origin eligibility and placement permissions allow. Separate origins can still produce overlapping squares; no general separation-distance rule is imposed.

## 4. Founding conditions and costs

Faction types configure rules rather than manually enumerating tiers. All applicable conditions must pass. A rule has:

| Field | Agreed meaning |
|---|---|
| Condition/cost type | Required. Identifies the tested condition or item/currency charged. |
| Base value B | Defaults to zero. The first applicable value. |
| Increment | Optional fixed amount or percentage growth per applicable step. |
| Application bounds | Optional inclusive minimum/maximum **owned count before foundation**. The entire rule is inactive outside its bounds. |

Numeric rule calculation, with omitted lower bound L = 0:

```text
N = owned SoI count before founding
If N is outside [L, U]: rule is not applied
Otherwise K = N - L
No increment: requirement = B
Fixed increment I: requirement = B + K * I
Percentage increment P: requirement = B * (1 + P)^K
```

The increment starts at the lower bound, not at the faction's first SoI. Calculate from unchanged configuration and current count; do not mutate B after transactions or reverse previously rounded amounts. Round whole-item quantities, currency base units and member thresholds upward only after the final calculation. Percentage growth from zero remains zero.

Example: B = 10, I = 5, bounds `[2:4]`:

| Owned before creation | SoI being founded | Rule value |
|---:|---:|---:|
| 0 | First | Not applied |
| 1 | Second | Not applied |
| 2 | Third | 10 |
| 3 | Fourth | 15 |
| 4 | Fifth | 20 |
| 5 | Sixth | Not applied |

`[:4]`, `[2:]` and `[2:4]` denote open lower, open upper and closed inclusive bounds respectively. Final serialized field names and parsing syntax remain a configuration-design task.

Supported founding concepts:

- Minimum unique effective full membership, including qualifying inherited membership and the Leader; Initiates do not qualify.
- Faction age in in-game calendar time.
- A faction-specific, single-use administrator authorization to found one additional SoI. It satisfies that condition only; it does not waive other requirements. Consume it only after successful foundation, retaining it on failure/cancellation.
- Minimum faction-ledger balance for a specified currency, checked **before** payment. It is not a cost or continuing maintenance condition; balance may fall below the threshold after successful payment.
- A configured maximum owned SoI count, including disabled records.
- Item costs, currency costs, or both. Explicit payment defaults to carried inventory; selecting an authorized ledger requires its spending right. SoI management authority does not grant ledger spending authority. Item handling should follow the existing carried-inventory requirement model.

Maximum ownership is a separate hard cap; final serialized configuration names remain to be designed. Numeric increment semantics do not apply to authorization flags, ownership-cap settings or item/currency identifiers.

Reviewed rule combination and payment:

- Every applicable condition must pass.
- Calculate and round each applicable numeric rule independently before combining costs.
- Add quantities for identical item references; require different item costs together.
- Add amounts within each currency. Require different currencies independently, with no automatic exchange between them.
- Validate the complete item/currency bundle before charging. Successful foundation consumes the required payments and any required single-use authorization with one durable completion decision. Known failure restores them; uncertain outcomes preserve recovery evidence instead of assuming success or refund.
- Authorization flags and the ownership cap are explicit non-incremented settings. Extending the current single-currency-per-action payment/recovery framework is required before multi-currency SoI costs can be implemented safely.

Reviewed faction-age migration: new factions record their actual in-game founding date. Existing factions without that evidence start tracked age on the first load of this feature, labelled **age tracked since**, not presented as a historical founding date. An audited administrator operation may supply a verified earlier founding date. Persist the date and its provenance so restarts never reset tracking. Minimum-age conditions use this tracked age unless an administrator corrects it; do not infer faction age from member join timestamps or silently grandfather existing factions past the condition.

Reviewed administrator founding grants:

- Each grant has a stable ID, target faction, issuer, issue date and retained audit history; each can authorize one successful foundation.
- Multiple grants may be outstanding for a faction. Grants persist across restart, with no expiry by default and optional real-time expiry.
- Administrators may inspect grants and revoke unused ones. Consumed grants remain historical and cannot be reused.
- When the authorization condition applies, the founding preview identifies the grant it will consume and confirmation rechecks validity, target, revocation, expiry and unused state.
- Failed/cancelled attempts retain the grant. Successful foundation consumes the selected grant once with the operation's durable payment/record outcome.
- Reviewed expiry grammar: omit the expiry argument for a non-expiring unused grant, or supply a positive real-time duration such as `30m`, `2h` or `7d`, measured from issuance. Persist its computed UTC deadline across restart.
- Automatically select the valid unused grant expiring soonest, placing non-expiring grants last. Break equal-expiry ties by oldest issuance, then stable grant ID. Show the selected ID and expiry in the founding preview.
- If the selected grant expires or is revoked before confirmation, reject without charging and require a fresh preview; do not silently substitute a different grant during confirmation.

## 5. Maintenance and grace

Effective full membership is the only initial maintenance condition. Age, balances, authorizations and item/currency payments are founding-only. Recurring upkeep belongs to the future obligation system.

Maintenance conditions have **a floor only, never an application ceiling**. With active count A and floor L, a rule starts at B when A = L and increments from there. It remains applicable above L. All applicable maintenance conditions must pass.

Reviewed exception: **A = 0 always requires no maintenance**, even if a rule has a floor of zero and a positive base. Do not start or retain a shortage warning/deadline when no SoIs are active. Founding/reactivating the first active SoI must still satisfy the normal resulting-count requirement for A = 1.

Count conventions are deliberately different:

- Founding rules evaluate owned count before the new record exists.
- Maintenance checks the resulting active count before founding/reactivation.
- Example maintenance rule: floor 1, base 5 members, increment 5 requires 5/10/15 qualifying members for 1/2/3 active SoIs. This is an illustration, not a chosen default membership threshold. A floor of zero would shift that arithmetic; configuration must state the floor explicitly.

The default shortage grace period is **seven real-time days**, configurable at faction-type level. Store a fixed UTC deadline, counting offline time and server downtime. This clock is independent of in-game billing time.

On an established faction becoming unable to maintain its active count:

1. Notify its Leader and members with relevant delegated SoI management rights.
2. Start one deadline for the continuous shortage. Further membership loss does not reset it.
3. Recovery before expiry cancels the shortage. A later independent shortage starts a new deadline.
4. At expiry, recheck membership and disable the most recently founded active SoI first, continuing until the remaining active count is sustainable.
5. On server resume after an expired deadline, perform the check rather than granting a new grace period.

An attempted new foundation/reactivation must already satisfy resulting maintenance; grace is not a way to create unsupported additional active influence. Restored membership does not automatically reactivate disabled records. An authorized member may choose which eligible records to reactivate, up to sustainable active capacity, without founding payments or administrator grants.

## 6. Relocation, disabling and deletion

Relocation:

- Uses explicit preview/confirmation, a permitted destination marker and the same origin-location checks.
- Retains ID, stored reach, original founding date and active/disabled state. It changes neither owned nor active count.
- Has separately configurable faction-type requirements/costs.
- Discloses affected parcels and potential authority changes; confirmation rechecks authority, location and payment terms.

Manual disabling/reactivation:

- Uses separately delegable rights. A disabled record contributes no influence, taxation authority or establishment policy.
- Owned count is unchanged. Reactivation checks maintenance capacity only and does not restore former influence priority automatically.
- Issued obligations survive. Other active SoIs may preserve influence, and another faction may become governing authority; disabling is not a guarantee that an area becomes untaxed or unrestricted.

Deletion:

- Is permitted for active or disabled records through explicit authority plus preview/confirmation.
- Previews affected parcels/authority, permanently removes the record and retains an audit event.
- Does not require its marker block, erase issued debts or refund payments.
- Reduces owned count and therefore can lower future founding requirements; active deletion also reduces active count.

## 7. Permissions and aliases

Individual rights: found, relocate, delete, disable and reactivate. Leader/server administrators have all five; delegation uses direct faction ranks, with existing rank/entry safeguards. Implemented rights: `FoundSoI`, `RelocateSoI`, `DeleteSoI`, `DisableSoI`, `ReactivateSoI`; see the runtime guides.

The agreed `manageSOI` alias expands to these five explicit grants. Store individual grants rather than a live reference to all present/future permissions, so adding a new right later cannot silently elevate existing ranks. Alias assignment must satisfy the same checks as assigning its constituent permissions. `LedgerPay` remains independent.

### Reviewed confirmations and notices

- Founding, relocation, deletion, disabling and reactivation use preview followed by confirmation.
- Tokens are caller-bound, single-use and valid for 60 real-time seconds. Disconnect, restart or a replacement preview clears the caller's old token.
- Confirmation rechecks operation authority, relevant records/configuration, conditions, payment bundle, location/target where applicable and any grant to be consumed. A previously valid preview never guarantees success after relevant changes.
- Shortage notices go to the Leader and direct members with at least one SoI-management permission.
- Notify on shortage start, recovery and automatic disabling. Returning authorized players receive the current outstanding warning without repeated chat spam. The implemented stage uses event/login notices without periodic chat reminders; resolved historical events remain inspectable rather than becoming a login mailbox.

### Reviewed command layout (not implemented)

```text
/faction soi <faction> list
/faction soi <faction> info <soi>
/faction soi <faction> found [name] [inventory | ledger <ledger>]
/faction soi <faction> relocate <soi> [inventory | ledger <ledger>]
/faction soi <faction> delete <soi>
/faction soi <faction> disable <soi>
/faction soi <faction> activate <soi>
/faction soi <faction> confirm <token>
/faction soi <faction> cancel
/faction soi <faction> grants
/faction soi <faction> grant [expiry]
/faction soi <faction> revokegrant <grantId>
```

Names containing spaces are quoted; existing SoIs accept names or stable IDs within the selected faction. Found/relocate target a permitted marker. The five mutations create previews; shared confirmation executes the exact caller-bound operation/faction. Cancel clears a pending preview rather than undoing committed work. Grant listing/issuance/revocation require server administrator authority. Expiry grammar and eligible-grant selection are reviewed above.

### Reviewed naming and inspection

- Names use the existing parcel convention: 1-80 characters without control characters. They are unique within their owning faction, case-insensitively; separate factions may reuse a name.
- An omitted founding name generates an unused readable name. The stable ID remains the authoritative identity, independent of generated/display names.
- Ordinary chat access permits basic territorial inspection: owning faction, SoI name/ID, origin, reach, boundaries and active/disabled state.
- Maintenance warnings and administrative details require relevant faction-management authority or server administrator access. Grant administration remains server-admin-only.
- Territorial inspection never implicitly grants access to ledger balances or stored coins; existing ledger permissions remain independent.

Review the existing faction permission catalogue and suitable related aliases during the **next refactor**; this design does not authorize an immediate broad permission refactor or automatic grants.

### Reviewed configuration-update behavior

- Changes to founding conditions/costs invalidate pending previews and apply to subsequent foundations, without retroactively charging existing records.
- Existing SoIs retain stored reach unless an administrator explicitly updates them.
- Lowering the owned-SoI cap retains existing records. Further founding requires the faction to be below the cap; reactivation does not increase owned count and remains governed by maintenance capacity.
- Changed membership-maintenance rules re-evaluate existing factions. A newly created shortage starts the normal grace period; an already continuing shortage retains its original fixed deadline.
- Eased rules cancel the shortage if the faction now meets maintenance conditions.
- Grace-duration changes affect future shortages, without extending or shortening an existing deadline.
- Configuration reload never silently deletes territory. Confirmed faction dissolution follows the separate cleanup rule below.

### Reviewed hierarchy changes

Joining, leaving or otherwise changing a parent relationship preserves each faction's own SoIs and legitimate continuous-influence history. Parents gain no automatic territorial coverage through their descendants. Recalculate governing authority using current valid relationships and actual overlapping candidates. Ancestor priority applies only at its existing comparison step among the remaining tied candidates; it does not bypass earlier criteria or create coverage. Apply the reviewed tie-choice renewal rules if the final tied set changes. This authority integration is implemented; see SOI_AUTHORITY.md.

### Reviewed faction dissolution

- Integrate removal of every owned SoI, active or disabled, into the confirmed faction-dissolution workflow rather than requiring separate manual deletions.
- Preview the owned records and territorial consequences. Successful dissolution removes their records, retains audit history and recalculates affected parcels' governing authority.
- Do not break/remove signs, plaques or support blocks; those remain ordinary physical blocks.
- Preserve issued parcel obligations. Outstanding receivables of the dissolving faction must first be explicitly forgiven or transferred to the server under the agreed creditor-resolution rules.
- Existing parcel-transfer, treasury-disposal, relationship and recovery prerequisites remain in force. Cleanup must share the verified dissolution outcome rather than delete territory early if dissolution later fails.

## 8. Governing authority and influence history

Any intersection with a parcel makes a faction a candidate for its full applicable obligation. Calculate each faction's coverage as the union of its active squares intersected with actual parcel subplots, without double-counting overlaps or including holes.

Narrow candidates successively, in this order:

1. Earliest continuous influence over the parcel. A parcel founded into several pre-existing SoIs starts those factions tied; do not use the older marker/faction founding date to break that founding tie.
2. All settlement/residence types before association-type factions. This uses the configured `FactionCategory.Residence`, rather than any specific type ID or name. `town` and `province` are testing examples; server operators define and configure the faction types appropriate to their server.
3. Ancestors before descendants among remaining candidates: remove a descendant if its ancestor remains in the tied candidate set.
4. Greater unique coverage of the parcel.
5. Parcel-owner selection among the remaining tied candidates.

Use successive candidate filtering, not an arbitrary pairwise comparison, to keep multi-faction resolution deterministic. The reviewed category mapping is `Residence` = settlement/governing-body types and `Association` = association types such as companies, clubs and churches. This is the category-comparison step; it does not reorder the earlier continuous-influence criterion.

A faction retains its priority while any of its active SoIs maintains overlap with that parcel. Losing all overlap ends continuity. Relocation, disabling or deletion may cause that loss; returning influence starts a new influence date. Reactivating an old record does not restore its original date. Maintain applicable history through parcel restructuring rather than resetting priority just because records were split/assembled.

Reviewed assembly restriction for the future authority integration: reject assembly when source parcels have different governing factions, even when they have the same owner. Parcel ownership does not confer authority to alter jurisdiction. This supersedes allowing cross-jurisdiction assembly followed by selecting a new governor for the combined parcel. Same ownership remains a prerequisite. Also reject governed/ungoverned combinations. Sources governed by the same faction may assemble only if the resulting parcel retains that governing faction. Two ungoverned parcels may assemble only if the result remains ungoverned. Existing same-owner and geometry requirements still apply. Reviewed subdivision behavior: recalculate authority separately for each resulting parcel. Preserve an existing influence date only where that faction continues to overlap the resulting parcel; do not copy that history to a portion with no qualifying overlap. A resulting parcel outside every active SoI becomes ungoverned. These authority/history checks are implemented; see SOI_AUTHORITY.md.

Reviewed spatial-history example: if a faction first overlaps a parcel's west side on day 10, adds east-side overlap on day 20 and later loses the west overlap, the unsplit parcel retains day-10 continuity while east overlap continues. A later subdivision containing only the east side inherits day 20, its own land's overlap history, rather than the parent's day-10 timestamp. Both subdivision results derive their own spatial history, irrespective of which stable parcel ID survives.

Owner selection persists while the same final tied candidate set remains after every automatic comparison. Require a fresh choice if that set changes; clear the stored choice when automatic precedence produces a single winner. Changes to other overlapping factions that do not affect the final tied set do not invalidate it. Ownership transfer alone does not reset a valid choice. Prospective owners can select a tied governing faction during acquisition/expansion preview, then must satisfy that faction's establishment conditions. An unresolved choice waits without accumulating retroactive tax bills. For faction-owned parcels, the Leader and server administrators may choose, with delegation through a dedicated parcel-management permission using the existing exact-rank/minimum-rank conditions for direct members of the owning faction. This choice permission does not bypass establishment eligibility. Remaining historical restructuring and approval details still need review.

## 9. Parcel-establishment policy

The same resolved faction governs taxation and establishment conditions. Policies evaluate the **proposed owner**, independently from the invoker or funding ledger. Resolve governing authority before checking eligibility; failed eligibility must not cause a lower-priority faction to become governor. A choice among genuinely tied final candidates remains subject to the reviewed choice rules.

Faction-owned parcels established in another faction's jurisdiction require **at least one** of these alternatives:

- The establishing faction is an ancestor or descendant of the governing faction, or is an association directly affiliated with it. Association membership here refers to a faction-to-faction link, not an individual player's membership.
- The establishing faction is allied with the governing faction.
- The governing faction explicitly permits foreign neutral factions to establish parcels through its policy.
- The establishing faction holds valid explicit single-use authorization for the proposed establishment.

If no alternative qualifies, reject establishment. Passing this gate only permits the remaining policy, cost, protection, ownership, geometry and other applicable checks to proceed. It is not automatic approval. The foreign-neutral permission is closed unless explicitly enabled. This additional gate concerns faction ownership in **another** faction's jurisdiction; it does not impose that foreign test on the governing faction itself or on land with no governing faction. Player-owned parcel policy is not changed by this decision.

Alliance-based eligibility depends on future diplomacy support and cannot be inferred from personal membership or an unsupported relationship. Detailed relationship classification and approval lifetime/fingerprint handling remain review items. Explicit authorization is consumed only with successful establishment, not during a preview or a failed attempt.

Player-owned policy may require qualifying full membership or a scoped authorization, as configured under the existing reviewed establishment design.

Apply checks to wilderness acquisition and expansion. Resolve expansion against the **entire resulting parcel**, so the preview can disclose a changed authority and its conditions. The earliest-continuous-influence rule still outranks new coverage. Existing parcels are not invalidated merely because a new SoI appears over them.

An establishment authorization binds one acquisition/expansion, proposed player/faction owner, governing faction and boundaries. Only successful completion consumes it. No expiry is the default; the issuer may set an optional real-time expiry. The governing faction's Leader or an explicitly authorized member may revoke it, with existing server-administrator authority preserved. Changing the approved owner, boundaries or governing faction requires a new approval; revocation/expiry also invalidates the pending preview. Policy changes invalidate the preview but retain the scoped approval: obtain a fresh preview and meet current requirements, with that approval satisfying only its specific eligibility gate. It cannot waive fees, native conflicts, geometry rules or server limits. Approval requires a separate delegable faction right. Leadership changes in either faction preserve approval because its scope binds stable faction identities rather than individual officeholders. Successors may revoke it, and completion still rechecks the actor's current permissions. The reviewed workflow is grant-only: the governing faction's Leader or a member with the explicit issuance permission gives authorization directly. There are no applicant-side authorization-request commands or approval-request queues. Applicants may prepare the land proposal and coordinate outside this authorization workflow; the governing issuer binds the grant to its exact owner, operation and boundaries. A subsequent establishment attempt checks the matching authorization alongside all other requirements. Exact grant-command grammar remains an implementation-review detail.

Purchases/gifts of existing parcels remain ownership transfers rather than new wilderness establishment. Subdivision/assembly do not repeat establishment checks because they acquire no wilderness. Issued debts travel with the parcel as specified in [the obligation design](TAX_OBLIGATION_SPECIFICATION.md).

## 10. Deliberately deferred

Broader influence policies; diplomacy/ally/enemy rules; annexation; recurring maintenance charges; tax penalties, interest and enforcement; broad existing-permission aliases; final marker artwork/asset selection; additional world dimensions unless explicitly agreed. This document is a design record, not implementation or test evidence.
