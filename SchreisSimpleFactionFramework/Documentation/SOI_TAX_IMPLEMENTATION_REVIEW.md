> Current status: authority, establishment, parcel/membership taxation, maintenance/upkeep and configuration initialization are implemented. See [configuration initialization](CONFIGURATION.md) and [FEATURE_STATUS.md](FEATURE_STATUS.md) for the current scope. See [territorial authority](SOI_AUTHORITY.md), [parcel taxation](TAX_OBLIGATION_SPECIFICATION.md) and the [verification record](#parcel-taxation-verification). Earlier status entries preserve the sequence of design and implementation.

# SoI and taxation implementation review

Originally prepared 2026-10-28. Available commands, configuration and migration details are in the linked guides.

The consolidated [authority/establishment implementation review](SOI_AUTHORITY_IMPLEMENTATION_REVIEW.md) now proposes command grammar, policy fields, persistent grant scope, replayable cross-register integration and tests. The review and initial defaults are approved: existing overlaps begin at a persisted first-tracking baseline, and otherwise unrelated factions are neutral before diplomacy exists. That implementation has since completed; the proposal text below records the earlier review stage. Current runtime scope and verification are recorded in the linked guides.

The agreed gameplay rules are consolidated in [SOI_SPECIFICATION.md](SOI_SPECIFICATION.md) and [TAX_OBLIGATION_SPECIFICATION.md](TAX_OBLIGATION_SPECIFICATION.md). This register distinguishes those agreements from unresolved decisions, proposed defaults and code-integration findings. It does not reopen agreed behavior or authorize speculative runtime changes.

## 1. Decision baseline and superseded proposals

| Subject | Current agreed rule | Superseded proposal |
|---|---|---|
| Shape | Axis-aligned square, side 2 x reach, origin included; integer extent origin-reach through origin+reach-1. | Circle; 2R+1 square. |
| Marker | Place ordinary sign/plaque, target it, preview and confirm registration. Registered territory survives marker loss. | Next-placement arming; marker destruction removing influence. |
| Placement | Origin on owning faction's parcel or wilderness; not registered unowned or foreign-owned land. | Faction-owned parcel required everywhere. |
| Founding count | All existing owned SoIs, including disabled ones, before creation. | Active count or lifetime foundations. |
| Rule bounds | Whole rule applies inside inclusive bounds; increment starts at the lower bound. | Incrementing through inapplicable lower-count steps; bounds restricting only increments. |
| Scaling | Recalculate unchanged base from count; fixed addition or compounded percentage; round final whole-number requirement upward. | Mutating base, then reversing rounded results on deletion. |
| Maintenance | Effective full membership only; active count; floor without ceiling. | All founding conditions maintained; upper maintenance bounds; cumulative expired-rule scheme. |
| Shortage grace | Seven real-time days by default, persisted UTC deadline, no restart on continuing shortage. | In-game grace period. |
| Disable/reactivate | Separate rights, retained owned records, newest-founded-first forced disabling; maintenance-only manual reactivation. | Administrator-only state changes; automatic reactivation; resetting founding order. |
| Permission alias | `manageSOI` expands to five explicit territorial grants; broad existing-alias review next refactor. | A live alias automatically including new future permissions. |
| Policy scope | Taxation and parcel-establishment conditions; no implied parcel access or ownership. | Broader influence policies in the first implementation. |
| Tax clock | Shared in-game calendar cycles, default one month/first day, full-cycle eligibility. | Real-time billing; individual join anniversaries; partial-cycle first charges. |
| Liability | Membership debts relinquished on leaving; parcel debts stay with parcel/current owner and survive transfer. | All debts cancelled on faction departure; outgoing owner must clear parcel debt before transfer. |
| Area basis | Entire parcel, area and billing terms snapshotted at cycle start. | Intersection-only amount; adjusting already-issued bills after edits. |
| Collection | Bills become due after a full cycle. Automatic collection uses the owner's ledger and retries daily per currency, oldest issued first. A failed collection leaves the full balance outstanding. | Inventory fallback or newer bills bypassing an older bill that cannot be collected. |

All other accepted details remain in the two specifications. Numeric examples are explanatory, not selected server defaults. No executable JSON schema, permission enum values or final command grammar has been approved by these documents.

## 2. Open decisions, ordered by implementation gate

S-01 through S-08 now have the milestone-one implementation described in [the foundation guide](SOI_FOUNDATION.md). Their authority/obligation portions remain later work; maintenance and event/login notices are implemented in [SOI_MAINTENANCE.md](SOI_MAINTENANCE.md). Proposed later resolutions are explicitly labelled. Resolve the relevant milestone's blockers before coding its behavior; later-milestone questions do not require answering everything at once.

### Milestone 1: foundation and administration

| ID | Missing decision or default | Recommendation for discussion |
|---|---|---|
| S-01 | Functional development defaults versus final boilerplate/balance values. | Reviewed: use provisional functional values now; Town reach 32 and Province reach 64 retain the proposed test footprints. Select and document other minimum-valid temporary settings during implementation. Final per-type values and representative use-case structures belong to housekeeping, not a numeric-balancing gate now. Required settings must remain explicit; malformed configuration must not silently become free/unlimited behavior. |
| S-02 | Reviewed: count arithmetic and zero-active maintenance semantics. | A = 0 always requires no maintenance and has no shortage warning/deadline, regardless of a positive base at floor zero. Founding/reactivating still checks resulting A + 1. Show evaluated requirements for owned O = 0/1/2 and active A = 1/2/3 in config inspection. A floor of 1 makes a maintenance base apply to the first active SoI; numeric balancing remains deferred under S-01. |
| S-03 | Reviewed: existing-faction age migration. Calendar configuration-change semantics still join the later calendar review. | Record actual in-game founding dates for new factions. For existing factions, persist first feature-load tracking time with explicit "age tracked since" provenance; age requirements use that tracked age. Allow audited administrator correction to a verified earlier founding date. Restart must not reset dates. No inferred member-date/UTC age or automatic grandfathering. |
| S-04 | Reviewed: rule combination and multi-currency payment. Exact schema and numeric validation remain implementation-review work. | All applicable conditions pass. Calculate/round each numeric rule before adding identical item/currency costs; different items/currencies are required together, without currency exchange. Validate the complete bundle, then commit founding/payments/required authorization through one durable outcome with known-failure restoration and uncertain-outcome recovery. Authorization and ownership cap are explicit non-incremented settings. Extend current single-currency recovery support before enabling multi-currency costs. |
| S-05 | Reviewed: marker eligibility/anchor, confirmation checks, duplicate origins and world edges. Installed-API targeting verified through native sign/plaque placement and support/range checks. | Configurable native sign/plaque families and supported variants; actual supporting-block X/Z origin, ordinary text/block behavior, target/variant/support rechecked at confirmation. Reject out-of-world squares without clipping. One owned SoI per faction/dimension/X/Z including disabled records, regardless of height; different factions may share where eligibility/permissions allow. Relocation excludes itself from duplicate checks. Marker/support loss after registration has no territory effect. |
| S-06 | Reviewed: administrator grants, duration grammar and deterministic selection. Persisted schema is implemented in the foundation register. | Stable grant ID, target faction, issuer/date and audit; multiple grants and restart persistence. Omit expiry for no expiry, or use positive real-time durations such as `30m`/`2h`/`7d`. Select valid unused grant by earliest expiry (permanent last), then oldest issuance, then ID. Show ID/expiry in preview. Expiry/revocation rejects confirmation without charging or silent substitution. Administrators inspect/revoke unused grants; successful founding alone consumes the selected grant once, with retained history. |
| S-07 | Reviewed: configuration changes and confirmed faction-dissolution cleanup. | Founding-term changes invalidate previews; stored reach and existing records survive cap changes. Reactivation checks maintenance. New shortages get normal grace; continuing deadlines are unchanged and recovery cancels them; new grace durations affect future shortages only. Preview dissolution's owned active/disabled SoIs and territorial effects, then remove their records/audit/recompute authority with the confirmed outcome. Physical blocks and issued debts remain. Resolve creditor receivables and preserve existing parcel/fund/relationship/recovery prerequisites. |
| S-08 | Reviewed: confirmations, notices, commands, naming and inspection scope. Exact persisted permission identifiers and any extra reminder cadence are implementation details still to be finalized; grant duration/selection is reviewed under S-06. | Caller-bound single-use 60-real-second mutation previews, cleared on disconnect/restart/replacement; revalidate relevant state. Event/return shortage notices go to Leader and direct SoI managers without chat spam. Names follow parcel limits and are case-insensitively unique per faction, with unused generated defaults and stable IDs. Chat users see basic territory; management/grants/ledger details retain their separate authorization. Foundation commands and event/login shortage notices are implemented; no periodic reminder cadence is configured. |

### Milestone 2: maintenance, authority and establishment

| ID | Missing decision or default | Recommendation for discussion |
|---|---|---|
| I-01 | Resolved: all settlement/residence types have category priority over associations. | Every `Residence` type, including towns, provinces and future settlement types, receives settlement priority at the category-comparison step. Companies, clubs, churches and other `Association` types do not receive that priority. Use category, never a hard-coded type ID. `town` and `province` are test examples, not mandatory or fixed user-facing faction types: server operators define their own types and configure their categories/relationships. Earlier continuous influence remains the preceding criterion in the agreed ordering. |
| I-02 | Equal founding timestamps in forced-disable order; equal influence timestamps; partial continuity through parcel split/merge. | Persist monotonic event/order evidence alongside calendar time; never use dictionary/list iteration as a hidden tie breaker. Keep owner choice for genuine authority ties. Reviewed: reject assembly across different governing factions; common ownership does not authorize jurisdiction changes. Reviewed: also reject governed/ungoverned combinations; allow a shared governor only when the result preserves that governor, or two ungoverned sources when the result stays ungoverned. Existing same-owner/geometry checks remain. Reviewed subdivision: independently recalculate each result, retain history only for its continuously overlapping factions, and make a result outside every active SoI ungoverned. Tie-choice renewal is resolved under I-03; detailed continuity provenance and legacy first-tracking initialization are addressed in the consolidated review, with initialization approved as a persisted first-tracking baseline. These authority/history rules are not implemented yet. |
| I-03 | Resolved: choice persists for the same final tied candidate set, changes require a fresh choice, and a single automatic winner clears it. Faction-owned choice rights are also resolved: Leader/server administrators, plus a dedicated parcel-management permission delegated through existing direct-member exact/minimum-rank rules. An absent/offline owner leaves a genuinely unresolved choice pending, as already agreed; it does not become ungoverned or accumulate retroactive bills. | Compare only the final candidates after all automatic criteria. Preserve a valid choice through ownership transfer, as previously agreed. Choosing authority does not bypass establishment eligibility; no silent arbitrary office selection. |
| I-04 | Resolved: faction-owned foreign establishment requires one or more eligible routes. Detailed relationship classification and player-policy selectors remain to review. | OR gate: ancestor/descendant relationship or a directly affiliated association; alliance; governing policy permitting neutral foreign factions; or a scoped single-use approval. Otherwise reject. All other applicable checks still pass; consume approval only on successful commit. Resolve governor first, without selecting a weaker governor to evade restrictions. Neutral foreign admission is closed unless enabled. This gate is specific to faction-owned parcels in another faction's jurisdiction; self/ungoverned land and player policy are not newly restricted by it. Alliance eligibility needs future diplomacy support. Initial neutral-by-absence classification is approved; alliance eligibility remains unavailable until diplomacy exists. |
| I-05 | Resolved: establishment approval scope, expiry, revocation and policy-change handling. Leadership continuity and the grant-only workflow are also resolved; grant-command grammar is proposed in the consolidated review and is not implemented. | One acquisition/expansion bound to proposed owner, governing faction and exact boundaries; only successful commit consumes it. Default no expiry, optional real-time expiry. Governing Leader/delegated members may revoke, with existing administrator authority. Owner/geometry/governor changes require new approval. Policy changes invalidate preview, retain approval and require reevaluation under current terms; approval satisfies its specific eligibility gate only. Leadership changes preserve approval for stable faction identities; successors may revoke and actors must still hold current execution permissions. Governing Leader/delegated issuers grant directly against the exact proposal; no applicant authorization-request commands or request queues. |
| I-06 | Resolved: manual versus shortage reasons, persisted deadline/recovery evidence and notification behavior. See [maintenance](SOI_MAINTENANCE.md). | Preserve original founding order and one continuous-shortage deadline; new duration applies to future shortages only, with unchanged deadlines for continuing shortages and cancellation on recovery. Make reason/deadline inspectable and verify restart/reload behavior. |
| I-07 | Resolved: origin-parcel transfers and hierarchy-driven governance transitions preserve faction-owned SoIs and legitimate continuity. | Origin ownership is a placement-only check. Hierarchy changes recompute authority from current valid relationships and actual overlap; parents inherit no coverage, and ancestor priority applies only among remaining tied candidates at its existing comparison step. Apply reviewed tie-choice renewal rules. Existing code blocks removal/recategorization of in-use types; no conversion workflow is authorized. Confirmed dissolution removes SoIs with retained history and does not erase issued debts. Authority integration is not implemented yet. |

### Milestone 3: obligations, calendar and collection

| ID | Missing decision or default | Recommendation for discussion |
|---|---|---|
| T-01 | Monthly billing runs at in-game midnight on the first day (default), last day or a numbered day. If the numbered day exceeds the month's length, use its last day and retain the configured number. Billing runs before ownership or eligibility changes with the same timestamp. Deliberate forward clock jumps skip crossed boundaries. A rewind ends the unfinished cycle and resumes accrual at the first cutoff strictly after the pre-rewind date. Persist that threshold across saves and successive rewinds. Issued bills stay payable. Faction schedule changes preserve the running cycle cutoff. The next cycle starts at the first cutoff on the new schedule at or after that date. World calendar edits preserve saved cutoffs and issued due times in elapsed in-game time. Subsequent cycles use the new calendar. Catch-up processes missed cutoffs in order and bills each verified complete cycle once using its original due date. Audit skips when history is incomplete and resume accrual at the next scheduled cutoff. Billing intervals are configurable in positive whole in-game months. Persist a shared faction anchor at the first eligible cutoff after the policy takes effect and count the configured number of months between cutoffs. Optional time-of-day settings remain open. | Close the completed cycle and snapshot the next cycle before applying a same-time change. A forward jump across a cutoff ends the interrupted cycle and resumes at the first scheduled boundary after the jump. Keep issued bills and their due dates. Ordinary processing delays may bill completed cycles with verified continuous eligibility. Verify installed calendar semantics and persist period identities and snapshots so each qualifying cycle can be processed once. |
| T-02 | Resolved 2026-11-09: ordinary sale/gift preserves a qualifying unfinished cycle while governor and tax eligibility remain valid. | Keep the cycle's original area/terms/date; the owner at issuance receives the bill. Transfer previews disclose the expected cycle amount/date separately from issued debts and purchase price, and confirmations bind to both. Self-owned exemption cancels unfinished accrual without forgiving issued debt; leaving the exemption starts at the next full shared cycle. Administrator-forced transfer and restructuring remain separate gates. |
| T-03 | Subdivision/assembly require debt-free participants (2026-11-09). Release rules resolved 2026-11-10: whole release waives associated unpaid parcel taxes; partial release retains fixed components and recalculates area charges using original rates and each assessment's remaining recorded taxable footprint. Nearest-whole-unit final rounding with exact halfway totals rounded upward is agreed. Administrator-forced transfer resolved 2026-11-10: recipient acceptance may be bypassed with disclosed, confirmed, audited liability transfer and recipient notification. | Recheck subdivision/assembly good standing at preview and commitment. Release is an explicit audited waiver/reassessment exception, superseding the earlier proposed release block and no-waiver recommendation. Releasing later-expanded land does not reduce an older bill; releasing its recorded taxable land does. Expansion cannot increase or restore an older assessment's released area. Do not apply current policy rates or proportionally shrink fixed charges. Completed payments/past-paid obligations remain unchanged, with no refund. Preserve original assessments, lineage, adjustments and completion evidence after live parcel deletion. Preview and confirm against current debt/geometry. Administrator-forced transfers carry disclosed unpaid taxes and qualifying cycles under ordinary transfer rules; bind confirmation to those liabilities, audit administrator/recipient/liabilities, and notify the recipient on next login if offline. When an administrator marks a parcel unowned, preview and clear all attached unpaid obligations with the confirmed ownership change and retain an audit of the cleared amounts. End unfinished cycles when a parcel becomes unowned. Once it gains an owner, it enters the next complete eligible cycle. Ordinary sales and gifts require recipient acceptance. Future non-tax obligation handling remains separate; unissued cycles remain T-04. |
| T-04 | Resolved for subdivision/assembly 2026-11-09: preserve qualifying running cycles and original deadlines; allocate whole base units with the remainder on the original parcel. Release treatment resolved 2026-11-10: partial release reduces the pending area charge against recorded taxable land without resetting the cycle; whole release cancels it without a final bill. | Subdivision apportions each original cycle total (including its fixed charge) by original cycle-start taxable land received. Round the new parcel's share down; the original retains the balance, preserving the exact total. Later-expanded land receives no share of that earlier cycle. Assembly retains each source cycle's amount/date/terms separately. Partial release retains each running cycle's existing fixed component, original rates and billing date while reducing its area charge only for its own released taxable land. Carry only while the original governor and tax eligibility remain valid; otherwise apply the agreed unfinished-cycle cancellation rule. Whole-parcel release cancels unfinished parcel-tax cycles. Retain footprint/lineage evidence and disclose carried charges on transfers. Completed payments remain unaffected; final bill totals round to the nearest whole unit with exact halfway totals rounded upward, as recorded in T-05. |
| T-05 | Resolved 2026-11-10: 0.01-base-unit per-block precision; nearest-whole-unit final rounding, exact halfway upward; taxes disabled by default; explicit valid currency required to enable; nonnegative charges; no new payable zero bills. | Reject finer rate precision and use exact bounded decimal/scaled-integer arithmetic. Sum fixed and area components before rounding; do not round per block/component or accumulate separately rounded release deductions. The upward-only proposal is superseded. Subdivision retains its independent floor/new-parcel and remainder/original-parcel allocation rule. A new zero bill retains period-processing evidence only. An existing unpaid bill reassessed to zero retains its record and an audited debt-clearing adjustment, with no payment/refund. Unavailable currency/ledger does not forgive nonzero debt. |
| T-06 | At the start of each in-game day, retry payable bills per liable owner and currency across all creditors. Use issuance order, oldest issued first. A frozen creditor ledger delays delivery of collected funds. Retry delivery daily and immediately after the destination ledger is successfully unfrozen. Use dedicated logs and live notebooks for creditor-side activity, including incoming payments. A permission-checked command issues a notebook anyone with possession of or access to it can read. Notify payers directly of upcoming obligations and apply the forced-transfer recipient notice in T-03. Configure payer advance notice globally in whole in-game days, defaulting to three. Notify the incoming owner at transfer if an upcoming bill is already within the configured notice window. At issuance choose either a live full creditor log or a live incoming-payments-only view. Keep funds held for administrator review if the destination cannot be restored. Require an explicit audited resolution of the pending payment. Send payer notices for faction-owned parcels to the faction Leader by default. | If the payer cannot fund the oldest payable bill, stop that owner's automatic retry in that currency and leave the full bill outstanding. If they can pay and the creditor ledger is frozen, durably record the full debit and hold funds for that creditor in a pending payment. A funded bill clears its place in the collection queue. Both delivery triggers share the same pending record and credit exactly once from the held funds. Other currencies can proceed independently. Manual payment may select a specific bill. |
| T-07 | Personal parcel owners may view and pay their bills. Faction Leaders may delegate viewing and paying separately through direct ranks. Creditor receivable viewing and forgiveness are separate rights. | An authorized payer may select a bill and pay it in full from inventory or an authorized ledger. Spending from a faction ledger additionally requires `LedgerPay`. Forgiveness requires a reason and an audit entry. Review persisted permission names and command syntax with the implementation design. |
| T-08 | Deliver held tax payments before finalizing the creditor faction's dissolution preview. Pause dissolution while delivery is blocked. The preview requires an explicit choice to forgive unpaid bills or reassign them to the server treasury. | Include delivered payments in the treasury balance subject to existing dissolution rules. Bind confirmation to the disclosed bills and selected resolution. Apply and audit the resolution on completed dissolution. Reassigned bills keep their amount, currency, due date and original issuance order. Future payments credit the server treasury. |

## 3. Local code review findings

These are integration findings from reading the current checkout, not new gameplay decisions. No runtime edits were made for this review.

| ID | Current behavior/evidence | Implementation concern and intended direction |
|---|---|---|
| C-01 | `Factions/FactionWorldData.cs`: `FactionRecord` has real-time member timestamps but no persisted in-game faction founding date. | Faction-age conditions need new provenance plus an agreed existing-world migration (S-03). Member timestamps cannot supply faction age. |
| C-02 | `FactionMembershipModel.Effective()` includes recorded Initiates; `Beneficiaries()` filters sources with `FactionRanks.Full()` and deduplicates players. | Use qualifying full-member results for agreed membership thresholds, not raw direct count or `Effective().Count`. Verify hierarchy/association semantics with tests. |
| C-03 | `Factions/FactionConfig.cs`, `Factions/FactionWorldData.cs` and related records use explicit `Copy()` methods. | New SoI config, age, policy and shortage fields must survive every copy, validation, save and migration path. A field added only to a class would otherwise vanish on unrelated edits. |
| C-04 | `FactionPermission` has explicitly persisted numeric values and no SoI/tax rights. | Append values without renumbering, validate direct delegation and entry-rank safety, and implement alias expansion without granting new rights to existing roles. |
| C-05 | `CurrencyJournal` recognizes explicit world-outcome kinds; `EconomyParcelPayments` and its validation recognize parcel-specific transaction types. | Reuse their recovery principles, not an unregistered SoI action pretending to be a parcel purchase. Add explicit completion evidence/validators for new operation types or a reviewed generalization first. |
| C-06 | `CurrencyJournal`/parcel fee services and ledger reservations presently carry a single currency cost per action. | A list of scalable rules must not promise atomic multi-currency costs without extending planning/journal/recovery support (S-04). Never sequentially charge costs without a complete rollback/commit decision. |
| C-07 | Parcel ownership, boundary operations, gifts, sale quotes and completion evidence are already shared across workflows. | Authority/debt fingerprints must integrate all relevant paths, including administrator transfer, release, subdivision and assembly. Do not implement taxes only in `/parcel buy`. |
| C-08 | Tax scheduling/calendar-month behavior has no implementation here; existing parcel code uses in-game total days for dates, while other expiries use real time. | Isolate calendar scheduling from real-time shortage deadlines. Verify calendar APIs/configuration and persist anchors, period IDs and eligibility history; do not turn a month into a constant day count. |
| C-09 | Parcels use inclusive rectangles and stable IDs; native protection is a separate projection. | SoI rectangles should use a consistent interval conversion and exact rectangle-union area, avoiding per-block scans at large reach. Influence does not become a native ownership/access shortcut. |
| C-10 | Faction stored-fund dissolution already commits disposal and retained audit; parcels block dissolution while ownership/proceeds remain unresolved. | Add territory/receivable prerequisites without weakening existing financial guards. Pending taxes are not the same thing as already-owned treasury funds. |
| C-11 | Installed game assets: `assets/survival/blocktypes/wood/sign.json` uses `BlockSign`/`Sign` with ground/wall and orientation variants; `blocktypes/metal/plaque.json` uses the same classes with material loaded from `block/toolmetal`, wall attachment and orientation variants. `wood/signpost.json` is a separate `BlockSignPost`/`SignPost` family. | Known sign/plaque families can be reviewed as variant-aware marker candidates rather than hand-enumerating material/orientation IDs. This verifies asset definitions only, not targeting/registration behavior; selection coordinates, allowed-family configuration and confirmation checks still need implementation/testing. |

### Authority integration findings from the code review

- Wilderness/expansion selections are session-local and clear on disconnect. Existing acquisition selection IDs can identify a live proposal, but saved authorization must retain independent canonical owner/operation/geometry scope; expansion needs an exposed selection reference. This adds no applicant request command or queue.
- Faction/SoI and parcel records have separate verified stores. Notification callbacks alone cannot retain influence history across a crash between saves. Plan a durable source outbox/frontier and idempotent authority reconciliation, with stale/gapped state blocked and parcel geometry plus approval consumption committed together. Do not promise a multi-key atomic transaction.
- Assembly removes donor records/local history. Authority lineage and consumed-approval evidence must survive independently of a removed donor. Existing payment markers already demonstrate this retained-outcome pattern.

## 4. Staged implementation plan

### Milestone 1: foundation and administration

Entry gate: review the milestone-1 defaults/schema, S-01 through S-08, and exact command/security surface before code implementation.

Work:

1. Add persistent SoI records, faction age provenance, owned/active derivation, configuration and validated copy/migration paths.
2. Implement pure square/count/rule evaluation with checked arithmetic and clear explanations of inactive bounds and applied increments. Use qualifying full membership to preflight resulting A + 1 capacity for founding/reactivation; the automatic shortage scheduler follows in milestone 2.
3. Verify ordinary marker targeting/material variants; add preview/confirm founding, separate relocation requirements, explicit deletion and state controls.
4. Append direct permissions and implement `manageSOI` expansion. Keep spending authority separate.
5. Integrate payment/grant consumption with durable SoI completion evidence and known/unknown outcome recovery.
6. Provide inspection/audit and documentation of the actual implemented command grammar.

Acceptance scenarios:

- Reach 10 is exactly 20 x 20; negative relative display coordinates do not change absolute geometry; large values fail safely.
- O includes disabled records; deletion alone lowers founding requirements; maximum owned cap is enforced.
- B=10/I=5/[2:4] evaluates inactive/inactive/10/15/20/inactive at O=0..5. Fixed and percentage increments round once and do not accumulate drift through deletion/recreation.
- All applicable conditions pass; pre-payment minimum balance may be below its threshold after successful payment. Authorization is consumed once only on success.
- Marker loss/replacement does not change territory; destination checks distinguish wilderness from registered unowned/foreign parcels and recheck at confirmation.
- Lost permissions, changed counts/config/ledger funds/marker/location, competing confirmations and duplicate/replayed commands cannot create territory or spend funds unexpectedly.
- Failed writes/charges retain or restore grant/funds/records consistently; uncertain evidence blocks retry; actual restart preserves IDs, reach, dates, state and completion evidence.

Exit gate: focused unit/Atlas/fault/restart checks pass, docs match implemented scope, results reviewed and milestone ready for the user's commit. This is a foundation milestone, not a complete territorial release: automatic shortage enforcement still follows in milestone 2. Do not activate unfinished influence/taxation/establishment enforcement just because SoI records exist.

### Milestone 2: maintenance, authority and establishment

Maintenance (items 1–2 below) is implemented and tested. Before authority/establishment (items 3–5), review the remaining cases in I-02–I-05/I-07. I-01 (all residence types receive settlement priority), I-06 and membership-grace behavior are resolved.

Work:

1. Implemented: derive unique full-member capacity; persist shortage start/deadline/reasons and event/login notifications.
2. Implemented: expiry-driven newest-founded disabling and maintenance-only selected reactivation; original founding order is preserved.
3. Build union coverage and continuous influence history, ordered candidate filtering and explicit tie selection.
4. Integrate governing-faction inspection, scoped establishment approval and resulting-parcel checks into wilderness/expansion previews and confirmations.
5. Preserve existing native protection, direct access rules and transfer behavior; territory is not an access grant.

Acceptance scenarios:

- Direct and inherited full sources deduplicate; Initiates do not count; rank/leave/hierarchy changes trigger capacity checks.
- A continuous shortage cannot extend its seven-day UTC deadline through further losses or restarts; game-calendar speed does not alter that deadline. Recovery cancels it. Expiry disables enough newest active records, never deletes records, and never grants automatic reactivation.
- One faction's overlapping/disconnected squares count once. Losing one square while another preserves parcel overlap does not reset priority; losing all and returning does.
- A newly founded parcel overlapping several existing SoIs begins tied at the first criterion. Type, hierarchy, area and owner choice are applied in order and remain deterministic for three or more candidates.
- Enforce the reviewed faction-owned foreign-eligibility OR gate, with neutral foreign admission closed unless enabled; preserve the separate player-policy scope. Evaluate proposed owner and actual full resulting parcel, independently from invoker/funder. Grants cannot waive fees, foreign native claims or geometry constraints.
- New influence does not invalidate existing ownership. Transfers and marker destruction do not reset legitimate priority/owner choice. Restart, disable/reactivate and policy/hierarchy edits preserve or invalidate state according to the reviewed rules.

Exit gate: agreed milestone-2 behavior verified and reviewed, no recurring taxes generated yet.

### Milestone 3: obligations and parcel taxation

The parcel register stores policy drafts, active schedules, cycles and obligations. The administrator and faction command surfaces include a read-only estimate and activation of reviewed drafts. See the [tax specification](TAX_OBLIGATION_SPECIFICATION.md) for current syntax.

The billing engine now processes saved cycles in cutoff order using explicit eligibility evidence, retains closure reasons and persists a restart threshold for deliberate clock changes. Parcel ownership and territorial authority replay record eligibility loss in the same parcel save as the underlying change.

On the installed server build, the native time add, set and set-month handlers record deliberate clock changes when tax cycles are present. The handler stores its intent before running and commits the observed result afterward. An unresolved intent blocks cycle opening and issuance across reload. This hook covers the identified native handlers.

Cycle opening evidence now links the opening ownership and territorial snapshot to retained history. The eligibility reader checks those links and replays authority changes through the cutoff. A change at the cutoff belongs to the next cycle. The parcel store can issue verified bills using a supplied calendar observation horizon and retain the result across reload. A completed expansion updates the footprint used to verify governing authority while keeping the cycle's opening taxable area. Partial release subtracts released land from each affected assessment's recorded taxable footprint. Whole release waives issued unpaid taxes and closes unfinished cycles, retaining financial evidence after parcel deletion. Both release confirmations check the proposed adjustments again before committing them alongside the land change. Subdivision and assembly check outstanding tax debt at preview and commitment and carry forward eligible cycles with an audited link to the original assessment. Subsequent releases subtract the original area rate from a subdivision's assigned share.

Sale, purchase, gift, and administrator transfer terms now disclose outstanding bills and open cycles separately and revalidate those disclosures at commitment. Administrator unassignment clears outstanding tax balances and ends open cycles atomically with the ownership change. Forced assignments retain the disclosed tax terms in the world register and queue a notice for the recipient or current recipient-faction Leader.

The live scheduler observes the native server calendar tick and persists each faction's shared schedule. It issues verified bills at their original cutoffs and records the liable owner at issuance. Out-of-band clock movement skips crossed cutoffs. Days-per-month changes reanchor future openings while preserving running deadlines. Hours-per-day changes suspend the scheduler because the game changes its elapsed-day units. The scheduler sends advance reminders to current owners or their faction Leaders. It also checks the window when a payer logs in or a parcel changes hands.

The economy register commits each automatic ledger debit with its creditor credit or a held payment record. Daily retries process bills oldest first per payer and currency. Funded bills leave the unpaid balance as soon as the debit commits. Held payments retry daily and after a creditor ledger is unfrozen. Authorized payers can inspect bills and confirm full manual payment of a selected bill from inventory or a selected ledger. Manual payments use the same funding records and the existing inventory journal for recovery. The creditor log exposes full billing history and a delivered-payments view. It consolidates repeated deferrals for each bill and outcome. Authorized issuers can create a physical notebook tied to either live view, and possession controls reading. Administrators can confirm an audited transfer to the server treasury or a refund to the original funding source. The original payer can claim an approved inventory refund after reconnecting.

Entry gate: review T-01 through T-08, persisted obligation/payment schema, migration and interaction with every parcel lifecycle operation.

Single-bill forgiveness records the cleared balance, actor, reason and in-game date on confirmation. The original assessment stays in the creditor's full history, and the bill leaves payment, transfer and collection previews. Creditor dissolution confirms a separate disposition for unpaid bills, blocks on unresolved held payments, and saves the disposition with final faction removal. Reassigned bills preserve their original assessment and pay into the server treasury.

Work:

1. Implement obligation identities, basis/liability, status/audit and transaction evidence separately from payment attempts.
2. Add per-faction tax policy and direct financial permissions without bundling spending authority.
3. Implement in-game shared calendar boundaries, full-cycle eligibility and snapshot/issuance idempotency.
4. Integrate disclosed unpaid-debt acceptance with transfers, reviewed restructuring/release transitions and creditor dissolution.
5. Implement immediate own-ledger collection, daily oldest-first retries, explicit manual source selection and audited forgiveness.

Acceptance scenarios:

- Configured month lengths, first/last-day boundaries, delayed processing, restart, calendar edits/jumps and same-boundary events follow reviewed rules without duplicate periods.
- Mid-cycle eligibility and lost authority/policy disable produce no incomplete-cycle bill; full uninterrupted cycles issue exactly once. Self-owned faction parcels are exempt; Leaders' and members' personal parcels are not automatically exempt.
- Whole parcel area/rates/currency are snapshotted at cycle start. Later edits do not mutate issued debts. Transfers disclose debt and reject stale confirmations; departure cancels only membership-basis obligations.
- Automatic collection never touches inventory, never overdraws and never partially pays. An unaffordable oldest obligation blocks newer same-currency collection while another currency can proceed.
- Offline debtors/creditors, frozen/unavailable ledgers, repeated retries, competing manual payment/transfer/forgiveness, before/after-write failures and interrupted credit/settlement cannot erase or duplicate money/debt.
- Split/merge/release and faction dissolution preserve the agreed liability/creditor routing. Server receivable reassignment and stored-fund disposal remain distinct and audited.
- Verify actual restart with pending obligations, snapshots, retries, already-committed ledger credit and unfinished status writes.

Exit gate: scoped regressions, fault and restart evidence, guide review and a manual beta checklist.

#### Parcel taxation verification

Milestone closeout verified **152 distinct checks** across the three reports below. The combined Release run (`parcel-tax-milestone-regressions.trx`) ran 149 checks across parcel taxes, ownership and boundaries, parcel payments, and economy workflows. It passed 148 on the first run. The sole failure passed after the injection correction below. The Release mod and Debug test-project builds completed with zero warnings and errors.

The two-stage `ParcelTaxRestartScenarios` test passed on Vintage Story 1.22.7 (`parcel-tax-milestone-restart.trx`, **2/2**). It seeds issued bills to isolate persistence from calendar issuance, saves one unpaid bill, one held payment and one credited payment, and restarts the Atlas world. Unfreezing delivers the held funds once. Later collection settles only the unpaid bill. Repeated retries and unfreeze leave exactly three funding transactions and one deferred delivery, with the expected final balances.

The first Release regression run exposed a fault-injection test that patched the native item setter. The callback did not fire. The corrected test injects after the real inventory plan applies and verifies the reduced stack before attempting a second ledger write. It then verifies that the stale outer deposit rolls back and the second ledger write persists. The targeted Release rerun also checked known and uncertain authority storage outcomes (`parcel-tax-milestone-faults.trx`, **2/2**).

##### Manual beta checklist

- In the real game client, open a notebook whose log spans at least two pages. Verify first-page formatting and read page 2 with `/parcel taxnotebook 2`. Add a payment and reopen both a full and an incoming-only notebook to verify their live contents and scope. The first-page appearance and item issuance already passed the user's initial check.
- With two real players, verify that the payer receives a reminder and that the creditor sees payments through their own log. Hand the notebook to a player without log privileges and confirm they can read the book, while issuing a new copy requires the issuer permission.
- With two real players, complete a parcel transfer near a cutoff. Check the recipient's preview and notices, bill ownership, and which ledger is charged. Check reconnect behavior for an offline recipient and confirm that a frozen creditor's held payment appears once after delivery.
- Keep the previously deferred native parcel-protection repair on the separate parcel beta checklist.
- In a test world, verify global maintenance notices, bill labels and treasury receipts in the game client. Save and restart with an open maintenance cycle and an unpaid maintenance bill, then verify the next cutoff and outstanding amount.
- Verify membership dues in a real world across a full restart during final testing for the initial public release.

## 5. Reviewed command layout (milestone-one subset implemented)

The command structure below is implemented for milestone one; see [the runtime guide](SOI_FOUNDATION.md) for configuration inspection and administrative corrections. Quoted names and stable IDs follow the existing command conventions. Territorial rights and ledger spending are checked independently. Grant duration/selection, naming/read scope and [the data-model structure](SOI_DATA_MODEL.md) are reviewed; serialized field names and schema-8 migration are documented in that guide.

```text
/faction soi <faction> list
/faction soi <faction> info <soi>
/faction soi <faction> config
/faction soi <faction> maintenance
/faction soi <faction> history [page]
/faction soi <faction> found [name] [inventory | ledger <ledger>]
/faction soi <faction> relocate <soi> [inventory | ledger <ledger>]
/faction soi <faction> delete <soi>
/faction soi <faction> disable <soi>
/faction soi <faction> activate <soi>
/faction soi <faction> confirm <token>
/faction soi <faction> cancel
```

Found/relocate target the selected permitted marker and derive origin from its support. Mutation commands create a preview rather than immediately changing territory. A shared confirm dispatches the caller's exact previewed operation and faction. Cancellation only clears the preview; it cannot reverse a committed action. Activate implements the agreed reactivation right. Founding names may be generated if omitted; the approved naming/read rules are in [the specification](SOI_SPECIFICATION.md#reviewed-naming-and-inspection).

Administrator grant commands, also approved at the command-layout level:

```text
/faction soi <faction> grants
/faction soi <faction> grant [expiry]
/faction soi <faction> revokegrant <grantId>
```

All three grant commands require server administrator authority. No expiry is the default; a positive relative real-time duration such as `30m`, `2h` or `7d` sets a persisted UTC deadline from issuance. Automatically select valid unused grants by earliest expiry, non-expiring last, then oldest issuance and stable ID. Show ID/expiry in the founding preview. Recheck that selected grant without silent substitution at confirmation. No additional manual selection argument has been agreed.

## 6. Final configuration and initialization housekeeping

Agreed direction from the first defaults review:

- Use functional temporary configuration values while developing. Final balancing is deferred.
- At final review/housekeeping, revise the JSON files into boilerplate configurations with basic structures representing the mod's discussed use cases. Populate the minimum valid attributes/values needed for successful loading and actual in-game use.
- Plan a shared initialization service to create missing files on a genuinely fresh server, or when the associated configuration file is missing and no associated saved world data exists. This was a planned item at the time of this design review and is now implemented; see [CONFIGURATION.md](CONFIGURATION.md). Existing operator files remain protected during initialization.

Proposed implementation safeguards, to review with that service:

| File/data state | Bootstrap behavior |
|---|---|
| Existing valid file | Load/preserve it; do not overwrite user settings with boilerplate. |
| Missing file and positively established absence of associated saved state | Create and validate the minimal boilerplate file. |
| Missing file but associated saved state exists | Preserve saved state and report the missing dependency; do not manufacture replacement economic/territorial terms. |
| Existing unreadable/malformed file | Preserve it and report the validation failure; unreadable is not the same as absent. |
| Saved state unavailable/corrupt or association uncertain | Do not interpret a failed read as proof of no data; require diagnosis before creating a potentially conflicting file. |

"Initial runtime" must not be a bypass for the saved-state guard when the mod is installed/upgraded on an existing world. The file-to-state dependency map must account for saved register existence even when its lists are empty, retained financial evidence/journals, dependencies between files and potentially shared configuration across worlds. Define the map before consolidating existing loaders.

Housekeeping acceptance should include fresh initialization, missing-file/no-data initialization, existing settings preserved, missing-file/existing-state refusal, malformed-file preservation, unavailable-state refusal and restart idempotency. Review example assets and cross-file references so boilerplate does not require an absent optional mod or silently enable unconfigured charges. Exact example contents remain for that final review.

Current loaders already perform some creation and preservation checks independently (for example faction-type loading and economy initialization). The future service should consolidate reviewed behavior without weakening those checks; it is not a claim that no initialization behavior exists today.

## 7. Later work

Membership taxation, recurring fees and penalties are outside the parcel taxation milestone. Boilerplate configuration and the shared initialization service remain final housekeeping.
