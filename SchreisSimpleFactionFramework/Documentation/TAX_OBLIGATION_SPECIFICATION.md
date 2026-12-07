# Obligations and parcel taxation: agreed design

The public schema 1 parcel register stores tax drafts, active schedules, cycle snapshots, obligation records and live notebook references. Enabled policies issue bills and send payer reminders on the server's in-game calendar. The selected economy backend records automatic and manual collections, held funds, and delivery evidence. Fresh worlds record these outcomes in the journal. The faction and parcel registers retain the rules and domain records used to issue bills. See [authority behavior](SOI_AUTHORITY.md), [implementation gates](SOI_TAX_IMPLEMENTATION_REVIEW.md) and [existing ledger behavior](ECONOMY.md).

The current command family uses the faction name or ID. Quote names containing spaces. Access is granted to server administrators, the faction Leader, and direct ranks with `ConfigureParcelTaxes`.

| Command | Function |
|---|---|
| `/faction tax <faction> info` | Show the active policy, its next shared cutoff and the saved draft. |
| `/faction tax <faction> draft <currency> <fixed> <perBlock> [<months> <first\|last\|day>]` | Save a draft. The optional schedule defaults to one month on the first day. |
| `/faction tax <faction> enable` | Activate the saved draft. Run again after editing the draft to apply it to future cycles. |
| `/faction tax <faction> disable` | End unfinished cycles and stop future billing. Issued bills stay payable. |
| `/faction tax <faction> estimate <parcel>` | Estimate a complete cycle for a taxable parcel governed by that faction. Show the amount and a sample window in elapsed game days. |

Server administrators can run `/parcel taxnotice` to view the global reminder lead time or `/parcel taxnotice <days>` to change it in whole in-game days. The default is three days. A value of `0` disables upcoming reminders. Offline payers receive their reminder on login if the cycle is still within the advance notice window.

`/parcel taxbills <parcel>` lists issued bills and their payment status. `/parcel taxpay <parcel> <billIdOrAlias> [inventory | ledger <ledger>]` previews full payment of a selected bill. The preview shows the amount, creditor, funding source, and any inventory deduction and change. Confirm within 60 real seconds with `/parcel taxpay confirm <billAliasOrId> <quoteCode>` or `/parcel taxpay confirm <token>`. Request a fresh preview if the amount or payer changes, the selected source can no longer fund the bill, or the bill has been settled. Carried currency is the default. Faction ranks can separately hold `ViewParcelTaxBills` and `PayParcelTaxes`. A faction ledger source also requires `LedgerPay` on that ledger.

`/faction membertaxbills [faction]` lists your membership bills. Use `/faction membertaxpay <billIdOrAlias> [inventory | ledger <ledger>]` to preview a payment. Confirm within 60 real seconds with `/faction membertaxpay confirm <billAliasOrId> <quoteCode>` or `/faction membertaxpay confirm <token>`. A new preview issues a fresh code for its funding source. Confirmation rechecks that the bill is payable by you and that its amount and funding terms still match.

`/faction taxlog <faction> [parcel|membership|both] [full|incoming] [page]` opens the creditor's log. The full view groups activity by billing period and includes bills, cycle closures, release adjustments, waivers, held funds and retry summaries. The incoming view lists delivered payments in delivery order. Faction Leaders, direct ranks with `ViewParcelTaxReceivables` and server administrators can read the log.

`/faction taxforgive <billId> "<reason>"` previews forgiveness of one unpaid bill. Confirm within 60 seconds with `/faction taxforgive confirm <billAliasOrId> <quoteCode>` or the printed full token. Server administrators, the creditor faction's Leader and its direct ranks with `ForgiveParcelTaxes` can use this command. Confirmation rechecks the payer, outstanding amount and permission. The payer's bill list shows the bill as forgiven and the full creditor log records the amount, actor, reason and date.

Administrators can inspect undelivered payments with `/ledger taxresolve list` or `/ledger taxresolve info <billId>`. Use `/ledger taxresolve <billId> treasury|refund <reason>` to preview a disposition, then confirm within 60 seconds with `/ledger taxresolve confirm <billAliasOrId> <treasuryOrRefund> <quoteCode>` or the printed full token. Treasury resolutions credit the server ledger. Ledger refunds credit the original ledger. Inventory refunds reserve the full value for the original payer to claim with `/ledger taxrefund <billId>`. The bill stays settled and the full creditor log retains the outcome.

`/faction taxnotebook <faction> [parcel|membership|both] <full|incoming>` issues a physical notebook with the chosen scope. Faction Leaders, direct ranks with `IssueParcelTaxNotebooks` and server administrators can issue it. Anyone holding the notebook in their hotbar can use it to open the current first log page in the native book dialog. `/parcel taxnotebook [page]` reads a selected page in chat. The server stores the notebook's scope, and the item links to that scope in the issuing world.

## 1. Obligations are distinct from payment attempts

Implementation uses `Shared/BillingSchedule.cs` for calendar arithmetic across parcel taxes/general parcel maintenance, membership dues and SoI upkeep. Schedule fields remain `Months` and `Day`. Each feature owns its eligibility and cycle records, including the snapshotted rate and due date. `ParcelTaxScheduler` coordinates the earliest cutoff across these features and completes its collection and influence changes before proceeding to the next cutoff. The transaction system handles currency movements. See [current implementation and verification](FEATURE_STATUS.md#shared-billing-calendar-2026-11-17).

Parcel obligations retain the assessed amount and issuance order. Their cycle records the parcel, original creditor, currency, assessed terms and due date. The parcel and economy registers retain subsequent changes, including liability transfer, reduction, forgiveness and funding.

- An obligation is not deleted because an attempted payment fails.
- A payment/collection attempt has its own durable identity and outcome, linked to the obligation.
- Issued amounts/due dates do not silently change when a policy, calendar configuration, owner or currency denomination changes.
- Reviewed 2026-11-10 exception: explicit release/abandonment may waive or recalculate unpaid parcel taxes under section 6. Retain the original assessment and an audited adjustment/waiver rather than silently rewriting historical financial evidence. Completed payments are unaffected: no recalculation or refund of past-paid obligations.
- Completed, cancelled, forgiven and reassigned records retain audit history.
- Parcel taxes, membership dues, general parcel maintenance and SoI upkeep are implemented recurring producers. Each retains its own eligibility and assessment rules while using the shared scheduling/transaction infrastructure. See the current feature index and the maintenance guide for verification scope.

## 2. Basis and ownership

### Membership basis

A faction can bill its direct full members, including its Leader. Initiates and inherited-only members are exempt. Each faction has an independent currency, billing schedule and enable setting for dues. A policy has a default amount in whole base units and optional exact-rank overrides stored by stable rank ID. Zero exempts that rank. Editing a draft in the same currency preserves its overrides. Changing the draft currency clears those amounts so they can be entered in the new currency.

The cycle snapshots qualifying membership, exact rank, amount, currency and due date at opening. Members joining or becoming full mid-cycle begin at the next shared cutoff. Full-rank changes and policy edits apply to future openings. Rank deletion discloses affected overrides and removes them from the draft and active policy on confirmation. Disabling dues closes unfinished cycles. Issued bills remain payable while direct full membership continues.

Leaving, removal and demotion to Initiate close unfinished cycles and clear unpaid dues for that faction. Paid and held payments and parcel debts remain settled or payable under their own records. Dissolution clears unpaid dues when the faction is removed. The existing held-payment rule and the parcel-bill disposition still apply.

At a common cutoff, billing issues both kinds of bill before automatic collection. Within each payer and currency, membership dues are collected first and oldest first, followed by parcel taxes in issuance order. An unpaid membership bill that cannot be covered blocks automatic collection of that currency for the payer. Manual payment remains available. At the cutoff, billing and collection run before membership changes, and a departure clears any remaining unpaid dues.

An issued bill appears as an outstanding charge under its bill ID in the transaction register. The record retains the original terms and later changes to the amount, payer, or creditor while the bill is unpaid. Clearing the obligation closes the charge with zero outstanding. Funding posts under the same ID, and any inventory recovery receipt links to that record.

During catch-up from verified calendar progression, the scheduler finishes collection and applies any SoI financial suspension at the earlier cutoff before evaluating the next one. It saves the cutoff it is working on so an interruption resumes there. The calendar-jump and rewind rules still govern unverified progression.

Administrators and faction Leaders can administer both systems. Delegate the rights separately using `ConfigureTaxes`, `ViewTaxReceivables`, `ForgiveTaxes` and `IssueTaxNotebooks`. Existing parcel-tax grants and command spellings map to those same rights. Members can view and pay their own dues. A faction ledger still requires its own spending permission.

Tax logs and live notebooks support `parcel`, `membership` and `both`, each as `full` or `incoming`. Existing notebooks keep their parcel scope. Both tax types use the same reminder lead time. Unsent charges for one payer and due day are grouped into a single notification.

See the [membership tax commands](COMMAND-SYNTAX.md#membership-taxes) for examples.

### Parcel basis

An obligation belongs to the parcel, not permanently to its owner at issuance. The current owner is responsible for fulfilling it. Leaving the governing faction does not cancel it.

On a completed purchase/gift/other ownership transfer:

- Unpaid parcel obligations transfer automatically to the recipient with the parcel.
- Before acceptance, disclose each unpaid obligation's creditor, currency, amount, due status and totals by currency, separately from purchase price.
- Confirmation is bound to the disclosed obligation state. Payment of an old debt, a newly issued bill or another relevant change requires a refreshed preview and renewed acceptance.
- The seller can settle debts and update the offer. Negotiation occurs outside the mod.
- No transfer proceeds or purchase price silently pay outstanding taxes unless a later explicit feature provides that operation.

Reviewed 2026-11-09: an ordinary sale or gift preserves an unfinished qualifying cycle when governing authority and tax eligibility remain valid. Its original area, terms and billing date remain snapshotted; the owner at issuance receives the resulting obligation. Before acceptance, disclose the running cycle's expected amount and billing date separately from issued debts and purchase price. Bind confirmation to that disclosed cycle state as well as issued obligations; a relevant change requires a refreshed preview. Entering the governing faction's self-ownership exemption cancels an unfinished cycle without forgiving issued debt. Leaving that exemption starts eligibility at the next full shared cycle, as agreed below.

For a gift with unpaid taxes or open cycles, the recipient views the offer with `/parcel gift info <offerId>` before accepting it. A sale's `/parcel buy` preview and an administrator's `/parcel owner` preview already show those terms directly.

Normal player/faction transfers, administrator transfers, subdivision and assembly must preserve financial evidence. Reviewed subdivision/assembly restrictions, running-cycle treatment, release rules and final-total rounding are recorded below.

Reviewed 2026-11-10 administrator-forced transfer: a server administrator may complete an ownership transfer without recipient acceptance. The preview must disclose unpaid parcel taxes and qualifying running cycles, and confirmation must bind to that disclosed state. Transfer those liabilities under the ordinary ownership-transfer rules; do not forgive them implicitly. Retain an audit identifying the administrator, recipient and transferred liabilities. Notify the recipient, with notification delivered on their next login when offline. Forgiveness remains a separate explicit action. This exception does not remove recipient acceptance from ordinary sales/gifts.

When an administrator marks a parcel unowned, clear its unpaid obligations and end its unfinished billing cycles as part of the confirmed ownership change. Show the obligations and cycles affected in the preview and retain an audit of the cleared amounts and ended cycles. When the parcel gains an owner, it enters the next complete eligible cycle.

## 3. Taxing authority and amount

Authority is the same governing faction used for parcel establishment, selected using the [SoI precedence rules](SOI_SPECIFICATION.md#8-governing-authority-and-influence-history). One governing faction applies its tax policy to a parcel. Partial intersection still makes the whole parcel liable; the influenced fraction does not discount tax.

Initial parcel tax policy fields:

- Enabled/disabled state.
- Currency.
- Fixed charge per parcel per cycle.
- Optional charge per square block.
- Shared billing cycle and billing date.

Reviewed 2026-11-10 policy defaults: taxation starts disabled. Enabling requires an explicitly selected valid currency. Charges must be nonnegative. If a newly calculated bill rounds to zero, record the completed period/processing evidence without creating a payable obligation. If release reassessment reduces an existing unpaid bill to zero, retain the obligation and audit the adjustment as clearing its debt; do not delete its financial history or represent the adjustment as a payment/refund. These rules do not waive a nonzero debt when its currency or ledger becomes unavailable.

```text
Cycle amount = fixed charge + (parcel area at cycle start * per-block rate)
```

Area counts the whole registered X/Z parcel once across its subplots, excluding holes. No Y/volume multiplier applies. Reviewed 2026-11-10: configurable per-block tax rates use increments of 0.01 currency base units (up to two decimal places), such as 0.01, 0.25 or 1.50. Values requiring finer precision fail validation. Calculate with exact decimal/scaled-integer arithmetic. This defines rate precision, not fractional coin denominations or ledger balances. Reviewed 2026-11-10: calculate the complete bill total (fixed component plus area-based component) exactly, then round once to the nearest whole base unit. Apply the same final-total rounding to release reassessments using original assessment terms; do not round each block/component or subtract separately rounded release amounts. Reviewed 2026-11-10: exact halfway totals round upward to the next whole base unit (1.50 becomes 2; 2.50 becomes 3). This supersedes the proposal to always round upward. Illustrative fields are not a supported configuration format.

Automatic exemption: a parcel owned by its governing faction generates no tax owed to itself. It retains its authority record. There is no automatic exemption for the Leader's personal parcels, members' parcels, descendants' parcels or affiliated factions' parcels. A formerly self-owned parcel transferred to another owner starts normal eligibility at the next full cycle. Broader discounts/exemptions are deferred.

## 4. Calendar billing and complete-cycle eligibility

- Tax schedules use the world's **in-game calendar**, not elapsed real time.
- The default interval is **one in-game month**, with a shared billing boundary at **midnight on the first day** of the month.
- Server administrators and faction members with permission to configure tax policy may set the cycle length and billing date. Set the interval as a positive whole number of in-game months. For example, an interval of three bills every three in-game months at the configured cutoff.
- Anchor each faction's schedule at the first eligible cutoff after the policy takes effect, subject to the transition rule for a running cycle below. Persist the anchor and count the configured number of months between cutoffs. Parcels that become eligible later enter at the next cutoff on this shared cadence. For example, a three-month schedule enabled May 12 with a first-day cutoff opens June 1 and first bills September 1.
- Resolve month length through the world's configured calendar. Never equate a month with a fixed real-time duration or hard-coded day count.
- Monthly schedules support the first day, the last day, or a numbered day, all at in-game midnight. If the selected numbered day exceeds a month's configured length, use that month's last day and retain the selected number for future months. Optional time-of-day settings remain open.
- Store explicit period identity/anchor and processing evidence so delayed processing does not shift boundaries or issue a period twice after restart.
- A faction schedule change preserves the running cycle's original cutoff. After it closes, start the next cycle at the first cutoff on the new schedule at or after that date. If the faction changes from the first to the fifteenth on May 12, the current cycle bills on June 1 and the next cycle runs June 15 to July 15. The gap does not produce a partial bill.
- World calendar configuration edits preserve running cycles' saved cutoffs and issued bills' due times in elapsed in-game time. The calendar may display a different date for the same instant. After the running cycle closes, open the next cycle at the first eligible cutoff under the new calendar.
- Changing days per month reanchors future openings. Changing hours per day changes the units used for elapsed days, so the scheduler suspends billing pending calendar verification.

The current scheduler handles changes to days per month. A change to hours per day suspends active scheduling because it changes the game's elapsed-day units. Restoring the prior hours per day resumes scheduling.

Newly eligible subjects receive no partial-period bill. They enter at the next shared boundary and owe their first bill after their first complete qualifying cycle.

With first-day monthly billing, eligibility beginning on April 12 enters its first eligible cycle on May 1. June 1 issues the first obligation. Use the world's configured month length.

Process the billing boundary before ownership or eligibility changes recorded at the same instant. Close the completed cycle and take the next cycle's opening snapshot using the state before those changes. For a transfer at midnight on June 1, the May bill is issued under the seller's ownership. Any unpaid balance then follows the parcel under the agreed transfer rule.

At cycle start snapshot:

- Parcel area.
- Governing faction/creditor.
- Currency, fixed charge and per-block rate.
- Relevant schedule/policy identity and eligibility evidence.

Expansion and policy edits affect subsequent cycles. The reviewed subdivision/assembly carry rules and explicit release adjustments in section 6 govern changes to existing cycles; release also has an explicit exception for unpaid issued taxes. The same faction must govern the parcel throughout the complete cycle. Losing authority cancels its unfinished cycle without issuing a partial bill; the new authority begins at its next complete shared cycle. Previously issued debts remain owed to their original creditor, subject to the explicit release adjustment/waiver rules.

Disabling the tax policy also cancels unfinished cycles and stops future billing; it does not forgive issued obligations. Re-enabling starts eligibility at the next complete shared cycle. Loss of one SoI does not break the faction's authority if another active SoI preserves coverage and the resolved authority remains unchanged.

A deliberate forward calendar jump that crosses a billing boundary skips the crossed boundaries and ends the interrupted unfinished cycle. Start the next cycle at the first scheduled boundary after the jump. Already issued bills keep their due dates. Bills follow the in-game calendar. The separate SoI membership grace period advances in real time.

After an ordinary processing delay while the calendar advances normally, process missed cutoffs in chronological order. Bill each complete cycle once using its original due date when retained history establishes its terms and continuous eligibility. If the evidence is incomplete, record the skipped cycle and the reason, then resume accrual at the next scheduled cutoff.

A calendar rewind ends the unfinished cycle and keeps previously issued bills payable. Start a fresh cycle at the first scheduled cutoff strictly after the pre-rewind date. Preserve that restart threshold across saves and successive rewinds so revisiting a date cannot issue a duplicate bill. On a first-of-month schedule, rewinding from July 12 to June 12 restarts accrual on August 1 and first bills that cycle on September 1.

## 5. Issue, collect and retry

At the boundary ending a complete eligible cycle:

1. Calculate and round the full cycle charge. For a nonzero result, issue a stable, immediately due obligation exactly once. For a zero result, retain period-processing evidence without a payable obligation.
2. Attempt automatic collection from the liable player's or faction's own ledger only.
3. Collect the full amount from the payer if they can pay. Credit a usable creditor ledger immediately. If the creditor ledger is frozen, hold the collected funds in a durable pending payment tied to the obligation, currency, amount and intended creditor. Link collection and delivery to durable transaction evidence.
4. If funds are insufficient, leave the **whole obligation** unpaid. No negative balance or partial automatic collection is permitted.

Automatic collection never takes carried inventory and never uses some other ledger as fallback. A missing/unavailable ledger cannot turn debt into a waived bill. Stored currency quantities/change use the existing currency rules; an obligation's base-unit amount does not depend on the current price of a particular coin item.

Retry outstanding obligations **once per in-game day**, at the start of the in-game day (reviewed 2026-11-10):

- For each liable owner and currency, combine outstanding debts across all creditors. Process payable obligations in recorded issuance order, oldest issued first. Due dates determine when an obligation becomes payable. They do not determine its position among payable obligations.
- If it cannot be paid in full, stop automatic collection for that currency for this attempt. Other currencies remain independent.
- Record creditor-side tax activity, including incoming payments, in a dedicated log for the payee. Consolidate repeated retries with the same outcome in the player-facing view. Notify payers directly of upcoming obligations. Configure the advance notice period globally in whole in-game days, defaulting to three. When a transfer completes within the configured notice window for an upcoming bill, notify the incoming owner at transfer. Send payer notices for faction-owned parcels to the faction Leader by default.
- Reviewed 2026-11-10. A frozen creditor ledger delays delivery. After the full charge and pending payment are durably recorded, the bill is funded and collection may move to newer payable bills in issuance order. Retry delivery at the start of each in-game day and immediately after the destination ledger is successfully unfrozen. Both triggers use the same pending payment record and credit the intended creditor exactly once from the held funds. A bill awaiting delivery is distinct from an unpaid bill. Receiving a currency for the first time creates its holdings entry on a usable ledger.
- If a pending payment's destination cannot be restored, keep the funds held for administrator review. Require an explicit, audited administrator resolution that identifies the pending payment, the amount and currency, and the disposition of the funds. The rule for insufficient payer funds still applies.
- Manual payment may select a particular bill. Provide a command that creates an in-game notebook linked to the creditor-side log. At issuance, check the creator's permission and bind the notebook to one of two scopes: the full creditor log or incoming payment entries only. Anyone with possession of or access to the item can read current and future entries within that scope. A recipient of an administrator-forced transfer receives the direct notice specified in section 2.

Manual payment is an explicit transaction. An authorized player may choose any payable bill within their authority and pay it in full from carried inventory (default) or an explicitly selected authorized ledger. Spending from a faction ledger also requires `LedgerPay`.

Payment source, liability, obligation amount/status, current authority to spend and creditor destination are revalidated before commitment. Attempts racing with another payment, transfer, forgiveness or a daily retry must not collect twice. Unknown storage/inventory outcomes retain recovery evidence and block unsafe retries instead of inventing a refund or a second credit.

## 6. Territorial changes and restructuring

- New influence over an existing parcel does not invalidate its ownership.
- Authority changes stop the former faction's future accrual. They do not erase or redirect already-issued obligations.
- New authority requires a full qualifying shared cycle before billing.
- Unresolved owner-choice ties wait without accumulating retroactive tax bills.
- Disabling/deleting/moving an SoI cannot erase issued parcel debts. Another active SoI may preserve authority.
- Relocation maintains SoI identity/reach/founding order and follows its separately configured costs; taxation consequences appear in its preview.

Subdivision:

- Resolve authority separately for resulting parcels and preserve applicable influence history.
- Each resulting parcel becomes independently taxable from its next complete eligible cycle.
- Reviewed 2026-11-09: reject subdivision while the source parcel has any unpaid debt obligation. The parcel must be in good standing before subdivision; no debt allocation between results is needed.
- Reviewed 2026-11-09: preserve a qualifying unfinished cycle's original billing date and total expected charge by allocating it between results in proportion to the cycle's original taxable land each receives. Allocate the original fixed charge as part of that total; do not introduce a new fixed charge for the additional parcel during the carried cycle. Retain the cycle-start footprint as allocation evidence. Land added by expansion after cycle start does not acquire a share of this earlier cycle merely because it is included in a resulting parcel. Normal independent charges apply from subsequent complete eligible cycles.
- Reviewed 2026-11-09 allocation rounding: use exact proportions in whole currency base units. Round the new parcel's share down and assign the remaining amount to the original parcel, independently for each carried cycle. The shares must sum exactly to that cycle's original expected charge; never round both shares upward. An equal split of 101 base units assigns 50 to the new parcel and 51 to the original. This subdivision allocation rule remains in force independently of nearest-whole-unit bill rounding. Per-block rate precision is 0.01 base units; complete bill totals use nearest-whole-unit rounding with exact halfway totals rounded upward.

Assembly:

- Resolve one authority for the complete combined parcel.
- Reviewed 2026-11-09: reject assembly while any participating parcel, including the survivor, has an unpaid debt obligation. Every participating parcel must be in good standing. This supersedes assembling parcels while carrying their unpaid debts into the survivor.
- Do not retroactively recompute issued bills.
- Reviewed 2026-11-09: retain each source parcel's qualifying unfinished cycle separately on the assembled parcel, preserving its original expected amount, billing date and terms. Combining parcels does not restart those cycles or collapse their pending charges into a newly calculated amount. Subsequent complete cycles calculate tax for the assembled parcel as one parcel.

For both operations, check unpaid obligations before presenting an executable preview and again at commitment. A newly issued or otherwise unresolved debt must prevent stale confirmation from bypassing this requirement. Process elapsed cutoffs before restructuring so an unissued bill cannot bypass the good-standing check. Preserve historical settlement/cancellation evidence; the operation neither pays nor forgives debt automatically.

These carried cycles remain conditional on the resulting parcel retaining the original governor and tax eligibility. A changed governor or an ungoverned result ends the affected unfinished cycle under the existing no-partial-bill rule; a new governor begins at its next full qualifying cycle. Disclose carried cycle amounts and dates in subsequent transfer previews. Preserve lineage and allocation evidence without duplicating a source cycle's charge.

For now, subdivision may increase future parcel-based tax and assembly may reduce it, depending on policy. Neither repeats establishment eligibility checks since no wilderness is acquired. An unissued cycle is not itself an unpaid debt obligation. These decisions supersede resetting all running cycles at restructuring.

Release/abandonment to wilderness (reviewed 2026-11-10):

- Permit whole-parcel or whole-subplot release even while unpaid obligations exist. This is an explicit exception to the debt-free requirement for subdivision and assembly; the proposal to block release while debt exists was not adopted.
- Whole-parcel release waives all unpaid taxes associated with that parcel. Remove the live parcel record/native protection under the existing release workflow, retaining the necessary financial waiver and completion evidence.
- Partial release recalculates unpaid parcel taxes based on the reduced parcel size. Reviewed 2026-11-10: retain each unpaid bill's existing fixed-charge component and recalculate its area-based component using that bill's original rates, independently of current policy rates. Example: a bill of 20 fixed plus 2 per block on 100 blocks is 220; releasing 40 blocks reduces it to 20 + (2 * 60) = 140. Do not proportionally reduce the fixed charge. Round the complete reassessed total once to the nearest whole base unit, using the same exact-halfway-up rule as initial bills.
- Reviewed 2026-11-10 taxable-footprint rule: calculate release reductions separately against each unpaid bill's or unfinished cycle's recorded taxable land, retaining applicable lineage through restructuring. Expansion does not add land to an older assessment. If an assessment covered 100 blocks before a 50-block expansion, releasing only the 50 new blocks leaves that assessment unchanged; releasing 25 of its original taxable blocks leaves an area basis of 75. Remove released land from the assessment's remaining taxable footprint and retain the adjustment evidence. Later expansion cannot increase or restore an older assessment's released area. Completed payments remain unchanged.
- For an assessment allocated by subdivision, start with the assigned whole-unit share and subtract the original area rate for cumulatively released taxable land. Floor the exact result at zero and round once to whole units. Assembly carries that calculation forward separately for each share.
- Only unpaid obligations are affected. Previously paid obligations and completed payments remain unchanged and produce no refund or retrospective adjustment.
- Preview the proposed unpaid-tax adjustments/waivers and bind confirmation to the relevant current debt and geometry state. Apply release and financial outcomes consistently, preserving before/after amounts and an explicit release reason in retained audit evidence.
- Reviewed 2026-11-10 unfinished-cycle treatment: partial release reduces the expected area-based charge while retaining that cycle's existing fixed component, original rates and billing date, provided the remaining parcel retains the original governor and tax eligibility. Do not restart the cycle. Whole-parcel release cancels all its unfinished parcel-tax cycles without issuing a final bill. If a partial release ends qualifying authority/eligibility, apply the existing unfinished-cycle cancellation rule.
- The explicit whole-release waiver and cycle cancellation apply to parcel taxes. Treatment of future non-tax obligation types requires separate review; no blanket forgiveness of unrelated debt is implied. Completed payments remain unaffected by either operation.

## 7. Creditor dissolution, forgiveness and access

Collected taxes credit the creditor faction ledger, including while its members are offline. A change of current taxing authority does not change an old obligation's creditor.

The creditor faction's dissolution preview requires an explicit choice to forgive its unpaid bills or reassign them to the server treasury. Bind confirmation to the disclosed bills and selected resolution. On completed dissolution, record forgiveness or change the creditor to the server. Reassignment preserves each bill's amount, currency, due date and original issuance order. Future payments on reassigned bills credit the server treasury. Keep an audit of the resolution and apply treasury distribution separately.

Use `/ledger dissolve <faction-ledger> forgive` or `/ledger dissolve <faction-ledger> treasury`, then follow the confirmation command in the preview. The ordinary dissolution command remains available when there are no unpaid bills. An interrupted native group removal retains the confirmed terms until the faction record is removed. Administrators can view reassigned receipts in `/faction taxlog server incoming`.

Deliver held tax payments to the creditor faction's ledger before finalizing its dissolution preview. Include the credited funds in the treasury balance subject to the faction's existing dissolution rules. If delivery is blocked, pause dissolution until it is resolved. Apply the receivable resolution separately to unpaid bills.

Separate delegable rights:

| Right | Scope |
|---|---|
| Configure parcel taxes | Rates, currency, schedule, enable/disable. |
| View faction parcel bills | Inspect bills on parcels the faction owns. |
| Pay faction parcel bills | Select and pay bills on parcels the faction owns, subject to the permissions of the payment source. |
| View faction receivables | Inspect obligations owed to that faction. |
| Forgive obligations | Explicit cancellation of selected debts with required reason and audit. |
| Approve parcel establishment | Grant owner/operation/boundary-scoped establishment permission. |

Players may view and pay bills on parcels they personally own. Faction Leaders and server administrators have the rights above within their authority. Leaders may delegate them separately through direct ranks under the existing rank safeguards. Forgiveness requires a reason and an audit entry. Access to spend from a faction ledger still requires `LedgerPay`.

## 8. Global parcel maintenance

An administrator can enable a global maintenance policy for registered, owned parcels that lack active territorial taxation. A parcel awaiting a governing-authority choice remains on global maintenance. An enabled territorial policy replaces maintenance, including when that policy produces a zero charge or the governing faction owns the parcel and is exempt. Registered unowned parcels and drafts accrue neither charge.

Maintenance uses the same fixed and per-block calculation, currency, rounding, shared in-game schedule and reminder lead time as parcel taxes. It is disabled until an administrator activates a draft. A policy switch ends the unfinished cycle without a partial charge. The new policy starts a full cycle at its next shared cutoff. Issued bills survive policy switches and carry the same transfer, restructuring and release rules as territorial bills.

After membership dues, automatic collection tries maintenance and territorial bills in a single oldest-first queue per payer and currency. Maintenance receipts go to the server treasury. Bill inspection, transfers, reminders and the treasury log identify the original charge type. Administrators can forgive maintenance bills with the existing reason and confirmation workflow.

See the [maintenance command reference](COMMAND-SYNTAX.md#global-parcel-maintenance).

## 9. Implementation evidence and deferred scope

Tax drafts and records build on the existing territory authority, parcel ownership and ledger systems. The first tests cover exact charge calculation, short-month cutoffs, cycle snapshots, duplicate issuance, zero-charge cycle evidence, draft command permissions and legacy parcel register migration.

Automatic collection runs on issuance and on the daily in-game retry. One shared transaction records the payer debit and either a creditor credit or funds held for delivery. A successful retry posts the credit on that same transaction ID and records when the creditor received it. Held payments retry daily and when the creditor ledger is unfrozen. An administrator resolution or refund records a separate posting linked to the original funding transaction. Manual inventory payments and refunds keep their inventory recovery receipts under the corresponding transaction IDs. The creditor log and live notebooks read the billing and transaction records and group repeated deferrals by bill and outcome. Confirmed administrator dispositions end creditor delivery retries for that payment. See [SoI upkeep](SOI_MAINTENANCE.md#recurring-fees-and-financial-suspension) for recurring SoI fees and financial suspension. Penalties, interest and broader influence policies remain future work.

See the [verification record and beta checklist](SOI_TAX_IMPLEMENTATION_REVIEW.md#parcel-taxation-verification).
