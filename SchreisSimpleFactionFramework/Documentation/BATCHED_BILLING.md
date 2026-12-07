# Batched billing

Parcel taxes, membership dues and SoI upkeep keep separate policy, eligibility and assessment records. The selected economy backend records their payments and held credits. In the default journal, the billing continuation and financial results are published through the journal's checkpoints and native save requests. The detached whole-economy batches described below apply to the legacy economy. The collection order and administrator controls apply to both backends. [Journal billing and save-barrier measurements](ECONOMY_BILLING_SAVE_2026-11-24.md)

## Processing and recovery

One detached working economy is used per batch. Each staged bill captures its own affected-ledger before-images, so its evidence excludes other bills' changes. A single world-register publication commits the batch's money changes, individual evidence, retry bookkeeping and continuation cursor. A rejected publication leaves that whole batch uncommitted; preceding committed batches remain settled. Uncertain persistence retains the existing recovery safeguards.

The saved continuation records the effective billing day, phase, cursor, blocked groups, remaining faction passes, scoped restrictions and administrator pause state. A restart resumes that state. Successful records are checked before funding, so replay or a revisited candidate does not charge twice. Incoming credits can restart eligibility passes; they do not automatically net opposing debts.

Held credits are attempted first, then players' bills with membership dues before parcel bills and oldest issuance first. Faction collection retries while actual sequential credits allow more bills to settle. Upkeep follows faction taxes and uses oldest-founded SoI order; a failed upkeep bill blocks the remaining SoIs of that faction. Each bill is paid completely or stays unpaid. A blocked group does not prevent unrelated payers or currencies from proceeding.

The scheduler finishes a cutoff's attempts and influence consequences before evaluating the next cutoff, returning between overdue cutoffs even when no payment attempts are needed. Financial consequences retain the cutoff's effective day, even when processing spans later ticks. Daily retries are also bounded. Unfreezing a creditor requests a bounded held-delivery retry; it does not independently bring unrelated debt collection forward.

## Pacing settings

`factionframework-economy.json` accepts these defaults.

```json
{
  "BillingBatchAttempts": 32,
  "BillingBatchIntervalMilliseconds": 1000
}
```

The allowed ranges are 1–1024 attempts and 0–60000 milliseconds. Zero is useful for deterministic calendar-jump tests. Reload through administrator `/ledger reload`. The interval starts after an attempted batch, including a rejected save; the server thread never sleeps to enforce it. Insufficient-funds and skipped/already-funded candidates consume the attempt budget, preventing unsuccessful work from creating an unbounded tick.

This is an attempt limit, not a hard tick-time limit. A batch's detached copy, validation, serialization, native publication and Coffer refresh remain synchronous. Cutoff assessment and final influence updates also require measurement. Reducing batch size cannot guarantee a strict millisecond ceiling for those operations.

## Commands and temporary restrictions

| Command | Access | Function |
|---|---|---|
| `/ledger billing status` | Existing ledger command access | Show the pending day, phase, attempts and pause state. Does not expose payer identities or balances. |
| `/ledger billing pause` | Server administrator | Persist a pause; unfinished-run restrictions remain in effect. |
| `/ledger billing resume` | Server administrator | Persist resumption and permit the next batch to run. |

Inspection and deposits remain available. The shared transaction path rejects withdrawals, payments, parcel spending and Coffer withdrawals from affected ledger/currency pairs. Incoming credits and unrelated currencies remain usable. Manual obligation payments are permitted after priority/idempotency checks; earlier obligations still take precedence. Blocked actions return retry/progress information and are not stored for later execution.

Affected membership, hierarchy, rank, parcel ownership/boundary and influence changes wait. Before the first cursor publication, assessment targets may still be incomplete, so these sensitive record changes wait across the register until the cohort is known. Currency catalogue edits also wait. Administrator freezing, inspection and recovery remain available, including pausing a cutoff whose first batch was rejected. Final influence consequences are applied before restrictions are released. Unpaid debt alone does not prolong these locks after the run's attempts finish.

The sustained profiler records individual batch times, native queue/tick observations, total cutoff time, unrelated-currency activity and affected ledger/currency restriction intervals. Headless Atlas evidence does not replace rendered-client or live multiplayer testing.
