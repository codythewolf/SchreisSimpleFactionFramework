# SoI membership maintenance

## Recurring fees and financial suspension

To enable recurring fees for a faction type, set `Influence.Upkeep` in that type's configuration. For example:

```json
{
  "Currency": "coins",
  "Amount": 10,
  "Schedule": { "Months": 1, "Day": 1 }
}
```

`Amount` is a positive whole number of base units per SoI. `Day` is one-based and `0` means the last day of the in-game month. An omitted or null upkeep policy disables fees. Run `/factiontype reload` to apply edits. A running cycle keeps its amount, currency, and due date. Disabling the policy ends unfinished cycles and retains issued bills.

Each SoI must stay active for a full cycle to incur a bill. At a cutoff the server issues taxes and eligible upkeep bills before applying suspension. It collects incoming player payments and retries faction tax payments while credits allow further settlements. If a faction still owes taxes, all its active SoIs are suspended, including when upkeep is disabled. Once taxes are settled, automatic upkeep collection uses the faction ledger and charges whole bills in due-date and founding order. The first failed upkeep payment leaves that and the later unpaid SoIs disabled. Settlement funds the server treasury.

Financially suspended SoIs reactivate after their bills are settled and membership capacity allows, oldest-founded first. Manual suspension remains under player control. Tax delinquency blocks founding and manual reactivation. A specific SoI's unpaid upkeep also blocks its manual reactivation. Relocation preserves the cycle and founding order. Deletion ends open accrual and waives that SoI's unpaid upkeep, with bill history retained.

`/faction soi <faction> upkeep info` lists unpaid bills with `LedgerView`. `/faction soi <faction> upkeep pay <billIdOrAlias> [ledger <source>]` previews payment in full and uses the faction ledger by default. The preview shows the faction, SoI, bill alias, amount, currency, and funding ledger. The payer needs `LedgerPay` in the liable faction and spending access to the chosen ledger.

Confirm within 60 seconds with `/faction soi <faction> upkeep confirm <billAliasOrId> <quoteCode>` or `/faction soi <faction> upkeep confirm <token>`. Confirmation rechecks the unpaid bill, quoted terms, selected ledger, and the faction's outstanding taxes before collecting. Request a new preview to switch funding sources. `/faction taxlog server [full|incoming]` shows treasury upkeep activity.

## Membership capacity

This guide covers membership capacity, persisted real-time grace, notifications and automatic disabling. The [foundation guide](SOI_FOUNDATION.md) covers creation, payments, permissions and manual controls. See the separate guides for [territorial authority and parcel establishment](SOI_AUTHORITY.md) and [parcel taxation](TAX_OBLIGATION_SPECIFICATION.md).

## Capacity and deadlines

Maintenance counts effective **full** faction members, deduplicating direct and inherited sources. Offline members count. The Leader counts; an Initiate alone does not. Only effective-member conditions are maintained; founding fees, age, administrator grants and minimum ledger balances are not recurring conditions.

Rules evaluate the current active count. All applicable conditions must pass; their membership thresholds are not added together. Maintenance has a minimum active-count floor and no ceiling. Zero active SoIs always require no members and retain no shortage after evaluation.

When membership cannot support the active count, the server records one shortage episode: its original start, fixed UTC deadline, grace duration and initial membership/capacity evidence. Default grace is **seven real days**. Offline time, server downtime and a paused game calendar do not extend an existing deadline. A shortage first discovered after this feature is installed begins its grace then; earlier losses are not inferred.

Further membership loss and changed requirements do not restart a continuous shortage. Changing the configured grace affects future episodes only. Recovery, eased rules or manual reduction to a sustainable active count cancel the shortage. A later independent shortage receives a new identity and deadline.

At expiry, the server rechecks actual membership and disables the most recently founded active SoIs until the remaining count is sustainable. It retains records, ownership, boundaries and original founding order. An authorized manager chooses which records disabled by a membership shortage to reactivate once the resulting count is supportable. Financially suspended records can reactivate automatically after settlement, subject to the membership capacity described above. Reactivation repeats no founding charge or grant requirement.

Manual disabling records `manually disabled`; automatic disabling records `membership shortage`. Re-enabling or relocating an old record does not move it to the end of the original founding order. A grace of zero means immediate disabling on discovery; it does not shorten an already recorded deadline.

## Inspection and notices

```text
/faction soi "Test Town" maintenance
/faction soi "Test Town" info "Town Centre"
/faction soi "Test Town" config
/faction soi "Test Town" history [page]
```

`maintenance` and the management portion of `info` show current effective membership, required membership, active count and any original start/deadline/grace. They require a direct SoI management permission or server administrator authority. Ordinary public territory inspection does not reveal shortage details. History continues to use the separate existing `ReadAudit` permission.

General-chat notifications go to the Leader and connected direct members with at least one of the five SoI management permissions. Notify on shortage start, recovery and automatic disabling. A returning authorized player receives the current outstanding warning once per connection. Newly authorized connected managers receive it on the next check. Repeated checks do not repeat a warning for the same episode. There are no periodic chat reminders. Past resolved events remain in history rather than being resent as login warnings; this is not a persistent offline mailbox.

Warnings state the fixed UTC deadline and current membership requirement. Automatic-disabling notices summarize affected records and retain the full list in saved history. No ledger inspection or spending authority is granted by receiving these notices.

## Evaluation and configuration

Membership/rank/hierarchy changes and successful faction-configuration reloads queue a check on the server thread after the initiating operation finishes. Startup and player login also check. A 15-second listener checks deadline expiry and catches other changes. Existing shortages that expired during downtime are enforced on startup without a replacement grace period.

Unavailable faction data or unresolved ownership/membership/removal recovery prevents unsafe maintenance writes. The original deadline remains; once the problem is resolved, an overdue shortage is rechecked. Missing/disabled faction types or invalid rules are reported for correction, without guessed requirements or a reset deadline. Notifications follow verified saves, not attempted writes.

The faction type's existing `Influence.Maintenance` and `MembershipGraceDaysRealTime` settings are used. For example, this rule requires 1/2/3 effective full members for 1/2/3 active SoIs:

```json
{
  "MembershipGraceDaysRealTime": 7,
  "Maintenance": [
    {
      "Type": { "Kind": "EffectiveMembers" },
      "BaseValue": 1,
      "Increment": 1,
      "MinimumActiveCount": 1
    }
  ]
}
```

This is an example fragment inside a faction type's `Influence` section. Existing temporary defaults remain unchanged: one full member supports any positive permitted active count. Configure an increment or higher threshold to require a larger membership. Final balancing and boilerplate initialization remain housekeeping work.

## Persistence and recovery

The public faction register and its influence component both use schema 1. The influence component requires the `Shortages` list and retains grace period, recovery and disabling outcomes. Closed-development registers are rejected without rewriting their bytes.

Current shortage entries must match their retained starting evidence. Missing entries, extended dates or contradictory resolutions preserve saved bytes and block loading instead of silently granting fresh grace. State changes across factions commit through the existing verified world-register write. Known failures restore the prior image and send no success notices. An uncertain write blocks further faction writes until the existing administrator recovery process establishes consistent world evidence.

Confirmed faction dissolution clears its outstanding shortage with territorial cleanup and retains the episode/history. Automatic disabling changes no treasury balance, founding-payment evidence or physical marker block.

Tests use isolated Atlas worlds and injected UTC clocks, without changing the computer clock. Actual server restarts verify both an unexpired deadline and an overdue shortage in the same saved world. Real-client rendering and broader multiplayer beta verification remain separate from these server checks. Executed results are recorded in [feature status](FEATURE_STATUS.md).
