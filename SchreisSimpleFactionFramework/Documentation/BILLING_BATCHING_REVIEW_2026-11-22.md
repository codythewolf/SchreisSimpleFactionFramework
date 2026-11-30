# Billing batching review — 2026-11-22

## Outcome and remaining decision

The shared transaction service now stages a bounded number of billing attempts against a detached working economy and publishes the batch with a durable cursor. It retains an independent authoritative record and coin-group evidence for each bill. Daily retries, held-credit deliveries, membership dues, parcel taxes and SoI upkeep use the coordinator. Separate automatic tax/upkeep settlement loops were removed.

The trial uses 32 attempts and at least 1,000 real milliseconds between attempted batches. These are evaluation settings, not a guarantee of tick latency or final acceptance of the temporary restrictions. See [the operational guide](BATCHED_BILLING.md).

The full sustained workload and native restart passed **2/2** in 13 minutes 42 seconds. The former continuous monthly pauses of approximately 422/393 seconds became shorter passes spread over approximately 38/37 seconds. The initial pass still takes approximately 6.5–7.6 seconds. Reducing that initial pass is the next performance candidate; the trial should be reviewed before treating it as a final operating policy.

## Measured full workload

The fixture retains 64 known players, 24 connected players/open Coffers, 43 factions, 326 parcels, 103 SoIs, three currencies and 35,690 synthetic retained-history records. It executes 120 ordinary payments, 12 Coffer round trips, 12 native saves and two full monthly cutoffs, followed by a real restart, all 24 persisted Coffers and 16 payment replays. Two additional unrelated-currency payments and two rejected locked-currency payment requests exercise interleaving during billing.

| Observation | Live history | Archived history |
|---|---:|---:|
| Ordinary payment median | 1.913 s | 1.746 s |
| Ordinary payment maximum | 2.326 s | 2.116 s |
| Late/early window-median ratio | 0.949 | 1.021 |
| Bills attempted at the cutoff | 355 | 355 |
| Settlement batches | 12 | 12 |
| Longest settlement batch | 2.235 s | 2.381 s |
| Initial cutoff callback | 6.451 s | 7.591 s |
| Whole cutoff elapsed time, including yields and probes | 38.115 s | 37.035 s |
| Instrumented published-cohort restriction window | 28.607 s | 26.851 s |
| Restricted payer/currency pairs | 107 | 107 |
| Unrelated-currency payment during billing | 2.216 s | 1.636 s |

Each cutoff contains 165 membership bills, 87 parcel bills and 103 upkeep bills. Every batch stays within the 32-attempt cap and the observed gap respects the one-second trial interval. All 107 cohort scopes share its release time; settling one bill does not unlock that payer early. Debts remaining unpaid after the processing attempts do not retain the lock.

The initial callback includes assessment, clock tracking, charge preparation and the first settlement batch. It is not an isolated assessment-only measurement. The largest following-queue probe observations were 6.455/7.593 seconds. Later batches permit native ticks and other tasks between them. Ordinary-payment windows show no material upward latency trend in this bounded run; selected full-GC observations do not show runaway retained growth.

The archived phase follows the live phase in the same world and contains additional legitimate activity, so the two phases are not an identical-history archival experiment. The old comparison used one uninterrupted cutoff call; the new elapsed measurement intentionally includes yield time and interleaved probes. These are observed headless Atlas timings, not guaranteed bounds, rendered-client responsiveness, real network latency, an overnight memory test or filesystem fsync measurements.

[Structured measurements](Profiling/2026-11-22-batched-billing.json) include per-batch timings and per-scope restriction intervals. Full raw output is retained under `C:\Users\Schrei\Documents\Codex\work\batched-billing-2026-11-22\full`.

## Behavior and safeguards

- Held credits precede collection. Membership dues precede parcel bills for players, with oldest issuance first within a type and failed-group blocking per payer/currency.
- Faction collection uses fixed-point passes: actual earlier credits can fund later payments, while opposing debts are not automatically netted. Upkeep follows taxes in founding order; unpaid faction tax also blocks upkeep when its creditor is pending removal.
- Every candidate, including an insufficient-funds or already-funded candidate, consumes the attempt budget. A cursor and its money changes commit together. Rejected saves preserve earlier batches and restore the uncommitted batch; uncertain persistence retains existing recovery requirements.
- Incoming credits revisit a failed group when it can now progress. Unattempted candidates see new funds without resetting the queue. Small repeated deposits do not continually rewind completed candidates.
- A later cutoff is evaluated only after the earlier cutoff's attempts and influence effects finish. Overdue cutoffs get separate callbacks even when no money attempts are necessary. Influence consequences retain the cutoff's effective day.
- Shared transaction guards cover command payments, withdrawals, parcel spending and Coffer withdrawals. Inspection, deposits, unrelated currencies and coordinated manual obligation payments remain available. Manual payments respect earlier obligations, including the interval before the first cursor publication.
- Sensitive ownership, boundary, membership, hierarchy, rank, influence and catalogue changes wait as described in the guide. Before assessment targets are known, sensitive record changes wait across the register. Administrator inspection, freeze, pause/resume and recovery remain available.

## Commands and configuration

| Command | Function |
|---|---|
| `/ledger billing status` | Show day, phase, attempted-candidate count and pause state, including a cutoff still preparing its first batch. |
| `/ledger billing pause` | Server administrator: persist a pause, retaining unfinished-cutoff restrictions. |
| `/ledger billing resume` | Server administrator: persist resumption and allow the next batch. |

`factionframework-economy.json` contains `BillingBatchAttempts: 32` and `BillingBatchIntervalMilliseconds: 1000`. Valid ranges are 1–1024 and 0–60000 respectively; zero interval is used only by deterministic test fixtures here. Administrator `/ledger reload` reloads these settings. Blocked actions are rejected with retry information and are not queued for automatic replay.

## Verification and review notes

The corrected pilot passed 2/2 before the full run. It used the full topology/bill count with a smaller history, so it is instrumentation evidence rather than a substitute for the full measurement. An earlier pilot exposed empty-run writes at startup; the no-work path was corrected and the corrected pilot/full restart preserve the saved revision and funds.

Focused checks cover config bounds, detached continuations, credit fairness, real command status/authorization, a 35-bill cap, held credits, priority, locked/unrelated currencies, Coffer packets, known save rejection, native restart and chronological influence suspension. The final recovery scenario injects a failure after the native store accepted a candidate, then checks exact restoration of the prior bytes and retained earlier payments.

The profiling run preceded final correctness refinements for first-batch preparation guards, marker pause/resume, deposit fairness, required continuation fields and yielding between empty overdue cutoffs. These paths receive final regression coverage; measured timings describe the recorded profiling build and workload, not a certification of every final recovery branch.

Final ordinary regression verification covers **723 distinct discovered cases with passing latest results**, zero missing cases and zero unexpected cases. Four isolated batches initially passed 721/723. The two failures were the restart fixture's redundant extra advancement after deposits stopped rewinding unattempted groups, and its dependent restart stage. That fixture was corrected; both stages and the strengthened 35-bill recovery scenario passed the focused three-case rerun. Repeated cases are not counted twice. The production DLL hash matches across the broad run, focused rerun and restored ordinary build.

Both ordinary and opt-in profiling builds finish with zero warnings/errors. Tracked/new-file whitespace checks pass. See [the regression coverage record](Profiling/2026-11-22-billing-regression.json). The ordinary suite contains twelve new cases: ten limit/copy/fairness unit cases and two Atlas scenarios; existing restart/catch-up scenarios were extended. The 39 opt-in profiling cases remain separate from ordinary discovery.

No live game save/configuration, Git commit or push is changed by this work. Existing rendered-client/multiplayer beta checks remain deferred.
