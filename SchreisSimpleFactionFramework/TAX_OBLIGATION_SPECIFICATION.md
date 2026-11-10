# Obligations and parcel taxation: agreed design

Status: **design for review; not implemented**. Consolidated on 2026-10-28. The implemented ledger/payment foundation does not yet schedule bills, create taxes or enforce SoI restrictions. See [SoI rules](SOI_SPECIFICATION.md), [implementation gates](SOI_TAX_IMPLEMENTATION_REVIEW.md) and [existing ledger behavior](ECONOMY.md).

## 1. Obligations are distinct from payment attempts

An obligation records its stable identity, basis, creditor, liable subject, currency, fixed base-unit amount, reason/source policy, billing period and due date, status and settlement/cancellation audit. This is a conceptual record; the persisted schema and exact status names remain to be designed.

- An obligation is not deleted because an attempted payment fails.
- A payment/collection attempt has its own durable identity and outcome, linked to the obligation.
- Issued amounts/due dates do not silently change when a policy, calendar configuration, owner or currency denomination changes.
- Completed, cancelled, forgiven and reassigned records retain audit history.
- Parcel tax is the first planned recurring producer. Broader taxation and maintenance charges remain later producers, not automatically part of the first milestone.

## 2. Basis and ownership

### Membership basis

Leaving a faction immediately relinquishes all outstanding obligations arising from membership of that faction and stops future membership billing. Cancel records with an auditable reason rather than erase them. Previously completed payments are not refunded.

This does not cancel parcel obligations, even when faction membership originally helped the owner acquire the land. Exact treatment of loss of inherited membership, rank changes and future membership-tax policy definitions requires later design; do not invent those producers in the initial parcel-tax implementation.

### Parcel basis

An obligation belongs to the parcel, not permanently to its owner at issuance. The current owner is responsible for fulfilling it. Leaving the governing faction does not cancel it.

On a completed purchase/gift/other ownership transfer:

- Unpaid parcel obligations transfer automatically to the recipient with the parcel.
- Before acceptance, disclose each unpaid obligation's creditor, currency, amount, due status and totals by currency, separately from purchase price.
- Confirmation is bound to the disclosed obligation state. Payment of an old debt, a newly issued bill or another relevant change requires a refreshed preview and renewed acceptance.
- The seller can settle debts and update the offer. Negotiation occurs outside the mod.
- No transfer proceeds or purchase price silently pay outstanding taxes unless a later explicit feature provides that operation.

Normal player/faction transfers, administrator transfers, subdivision and assembly must preserve financial evidence; administrator-forced recipient acceptance semantics and unpaid debt on complete wilderness release are open gates. Responsibility for an unissued in-progress cycle during ordinary ownership transfer also remains to be settled.

## 3. Taxing authority and amount

Authority is the same governing faction used for parcel establishment, selected using the [SoI precedence rules](SOI_SPECIFICATION.md#8-governing-authority-and-influence-history). One governing faction applies its tax policy to a parcel. Partial intersection still makes the whole parcel liable; the influenced fraction does not discount tax.

Initial parcel tax policy fields:

- Enabled/disabled state.
- Currency.
- Fixed charge per parcel per cycle.
- Optional charge per square block.
- Shared billing cycle and billing date.

```text
Cycle amount = fixed charge + (parcel area at cycle start * per-block rate)
```

Area counts the whole registered X/Z parcel once across its subplots, excluding holes. No Y/volume multiplier applies. Numeric precision and rounding for fractional rates are not yet specified. Illustrative fields are not a supported configuration format.

Automatic exemption: a parcel owned by its governing faction generates no tax owed to itself. It retains its authority record. There is no automatic exemption for the Leader's personal parcels, members' parcels, descendants' parcels or affiliated factions' parcels. A formerly self-owned parcel transferred to another owner starts normal eligibility at the next full cycle. Broader discounts/exemptions are deferred.

## 4. Calendar billing and complete-cycle eligibility

- Tax schedules use the world's **in-game calendar**, not elapsed real time.
- The default interval is **one in-game month** with a shared billing boundary on the **first day** of the month.
- Cycle length/date is configurable by server administrators or faction members explicitly permitted to configure tax policy. Proposed supported units are in-game days, months and years.
- Resolve month length through the world's configured calendar. Never equate a month with a fixed real-time duration or hard-coded day count.
- A last-day option resolves the actual configured month end. Time-of-day, custom day anchors, short-month behavior and calendar reconfiguration need review before coding.
- Store explicit period identity/anchor and processing evidence so delayed processing does not shift boundaries or issue a period twice after restart.

Newly eligible subjects receive no partial-period bill. They enter at the next shared boundary and owe their first bill after their first complete qualifying cycle.

Example with first-day monthly billing: eligibility begins on day 12 of April; May 1 starts the first eligible cycle; June 1 issues the first obligation. This example describes calendar labels, not a promise of a fixed month length. Eligibility occurring exactly on a boundary requires an ordering rule (open item).

At cycle start snapshot:

- Parcel area.
- Governing faction/creditor.
- Currency, fixed charge and per-block rate.
- Relevant schedule/policy identity and eligibility evidence.

Boundary changes and policy edits affect subsequent cycles. Existing issued obligations remain unchanged. The same faction must govern the parcel throughout the complete cycle. Losing authority cancels its unfinished cycle without issuing a partial bill; the new authority begins at its next complete shared cycle. Previously issued debts remain owed to their original creditor.

Disabling the tax policy also cancels unfinished cycles and stops future billing; it does not forgive issued obligations. Re-enabling starts eligibility at the next complete shared cycle. Loss of one SoI does not break the faction's authority if another active SoI preserves coverage and the resolved authority remains unchanged.

Calendar jumps/rollback, missed-period catch-up and boundary-time ordering must be addressed explicitly by the scheduler. No real-time bills accrue merely because the server is stopped and the game calendar has not advanced. The separate SoI membership grace period still advances in real time.

## 5. Issue, collect and retry

At the boundary ending a complete eligible cycle:

1. Issue a stable, immediately due obligation exactly once.
2. Attempt automatic collection from the liable player's or faction's own ledger only.
3. Credit the creditor faction's ledger and link settlement to durable debit/credit evidence.
4. If funds are insufficient, leave the **whole obligation** unpaid. No negative balance or partial automatic collection is permitted.

Automatic collection never takes carried inventory and never uses some other ledger as fallback. A missing/unavailable ledger cannot turn debt into a waived bill. Stored currency quantities/change use the existing currency rules; an obligation's base-unit amount does not depend on the current price of a particular coin item.

Retry outstanding obligations **once per in-game day**:

- Within each currency, attempt the oldest-due obligation first.
- If it cannot be paid in full, stop automatic collection for that currency for this attempt. Other currencies remain independent.
- Do not repeatedly notify the same insufficient balance; preserve useful status/audit without chat spam.
- Exact ordering for equal due dates, ordering across multiple creditors and the daily retry anchor are open implementation-review items.

Manual payment is an explicit transaction. An authorized player may choose a particular obligation and pay from carried inventory (default) or an explicitly selected authorized ledger. `LedgerPay` is required for spending from a faction ledger independently of tax/SoI management rights. Manual selection need not follow automatic oldest-first order. Partial manual obligation payments have not been agreed and must not be introduced implicitly.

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
- Existing issued debts must not be cancelled or duplicated. **Which resulting parcel receives each pre-existing obligation has not yet been chosen.**

Assembly:

- Resolve one authority for the complete combined parcel.
- Retain all unpaid obligations from incorporated parcels, each with its original creditor and amount.
- Do not retroactively recompute issued bills.

For now, subdivision may increase future parcel-based tax and assembly may reduce it, depending on policy. Neither repeats establishment eligibility checks since no wilderness is acquired. Handling unissued cycle snapshots through restructuring must be settled separately from already-issued debt routing.

## 7. Creditor dissolution, forgiveness and access

Collected taxes credit the creditor faction ledger, including while its members are offline. A change of current taxing authority does not change an old obligation's creditor.

Before creditor-faction dissolution, explicitly resolve outstanding receivables. Agreed available resolutions are forgiveness or transfer to the server rather than leaving debts payable to a deleted faction. Do not conflate this with distribution of coins already stored in the faction ledger. Exact server-creditor representation, transferred-term handling and confirmation/disposal workflow are open design items.

Separate delegable rights:

| Right | Scope |
|---|---|
| Configure parcel taxes | Rates, currency, schedule, enable/disable. |
| View faction receivables | Inspect obligations owed to that faction. |
| Forgive obligations | Explicit cancellation of selected debts with required reason and audit. |
| Approve parcel establishment | Grant owner/operation/boundary-scoped establishment permission. |

Leader and server administrators have these rights; delegation uses direct ranks and existing rank safeguards. None implies `LedgerPay`. Final persisted permission names and debtor inspection/payment delegation still require a concrete command/security design. `manageSOI` covers the five territorial operations, not automatic inclusion of financial rights.

## 8. Implementation evidence and deferred scope

Already implemented foundations: personal/faction ledgers, ledger spending permissions, currency denomination/change handling, explicit parcel-payment sources, offline sale proceeds, stable parcel identities, retained financial evidence and known/unknown outcome recovery. These do **not** establish that this obligation design is implemented or tested.

Still planned: SoIs, authority history, establishment restrictions, recurring tax schedules, obligation storage and ownership-linked liability, daily collection and receivable resolution. Recurring membership-tax producers, maintenance fees, penalties, interest, enforcement, additional discounts, broader influence policies and automatic debt negotiation remain deferred.

Tests and acceptance gates are specified in [the implementation review](SOI_TAX_IMPLEMENTATION_REVIEW.md). Human testing of the already implemented parcel-protection repair remains deferred until further parcel development by prior agreement.
