# Sustained economy stability, 2026-11-21

## Purpose and acceptance

The user accepts the observed approximately 1.7–1.9-second near-limit payment latency, conditional on stable operation. Those values are previous control medians, not a guaranteed upper bound or a server tick budget. This test checks repeated activity, funds, records, memory and native queue responsiveness. Passing operational assertions does not silently approve a longer billing-batch pause.

No production code, gameplay policy, live world or live configuration is changed by this iteration. The opt-in scenarios extend the existing Atlas profiling fixture on Vintage Story 1.22.7/.NET 10.0.14.

## Workload

`StressProfilingScenarios.Sustained01_MixedWorkloadAndSave` uses the largest fixture: 64 known players, 24 online ordinary actors, 43 configurable factions, 326 parcels, 103 SoIs and all three currency profiles. Every participating player/faction ledger is funded through the authoritative transaction service during setup. The 35,690 historical transfers are synthetic balanced fixture input, as in earlier profiling; measured payments, inventory transfers, billing and saves use real services.

The full workload has six windows of ten payments in each of two phases, for **120 new payments**. The live phase precedes archival and the archived phase in the same world. Each window also withdraws and redeposits one real coin through a Coffer's normal packet handler, completes a native save and measures an idle tick window. Twenty-four native Coffer sessions remain open. Platforms keep test actors in native interaction range while physics advances; role permissions remain ordinary. Payment currency and actors rotate, and the first payments are retained as restart replay cases across all three currencies.

Both phases cross a complete monthly cutoff. All factions have one-unit membership dues, one governing root has parcel tax of two units plus 0.01 per block, and all SoIs have five-unit upkeep. In this fixture each cutoff issues 165 membership bills, 87 parcel bills and 103 upkeep bills. Checks require all 103 SoIs active and funded, no held payments, constant value summed across all ledgers/currencies, and server-ledger growth exactly matching upkeep receipts. Upkeep is credited to the server ledger, not removed from the all-ledger total.

The final stage disconnects players, flushes native files, and preserves world-scoped configuration, player/group files, inventory journals and archive files. `Sustained02_RestartRetainsFundsCoffersAndExactlyOncePayments` performs a real graceful server restart, restores the intended 64-client fixture capacity, rejoins 24 actors and reopens all 24 saved Coffers. Holdings hash, IDs, revision, tax issuance and totals must match. Replaying recorded payments must preserve revision and funds. The newly measured payments remain recent/live; archival replaces the older synthetic detail under the normal 30-day rule. Actual archived-service-payment replay and complete archive-audit restoration have separate existing coverage in `HistoryArchiveRestartScenarios`.

## Measurements and limits

Work is enqueued through the native server task queue. A second lightweight task immediately behind it measures head-of-line delay. Atlas `MeasureTicks` records native busy-time statistics, wall time and allocation around queue processing. Payment body allocation is measured on the executing thread. This separates single payments from monthly batches containing many transactions, rather than mixing them into one latency distribution.

Every payment is retained; there is no mutation warmup exclusion. Windows retain upper-middle medians for even sample counts, observed maxima and allocation, with the mean of the first three versus last three window medians reported as a drift indicator. Neither extrema nor small-sample percentiles establish a guaranteed tail. No performance acceptance threshold is invented by the assertion code.

Memory observations include natural managed usage, working set, private bytes, GC counts, publication revision, transaction/receipt counts and native register size. Selected boundary observations force full GC outside operation samples. Those diagnostics perturb later GC behavior. Real history and bill growth must be considered when interpreting retained-memory differences. The test is bounded, not an overnight soak or proof of leak freedom.

Atlas controls server ticks and uses headless clients. Native busy passes and following-task delays are direct measurements; rendered-client FPS, real network latency and continuous real-player gameplay remain outside the test. Save completion includes native world/player/chunk work and does not establish filesystem fsync. The archived phase has additional real payments and bills, so phase comparison is not an identical-history archival A/B experiment.

## Pilot development

Pilot runs use 1,000 history records, two windows per phase and three payments per window. They validate the instrumentation and full billing/restart paths; their small samples are not the sustained near-limit result.

Initial setup findings were corrected in test code:

- An invalid platform block code was replaced with installed vanilla `game:rock-granite`. The first failed workload could not prepare its restart stage.
- The initial conservation assertion incorrectly treated upkeep as a sink. Inspection of the existing payment destination and actual balances showed that it credits the server ledger; the corrected assertion checks both constant all-ledger totals and independent server receipts.
- The workload then passed, but restarting reset native client capacity to 16. The restart fixture now restores the intended 64-client setting before joining its 24 actors.

The final pilot passed **2/2** in about three minutes, including actual restart, all Coffers and exactly-once replay across the three currencies. These are fixture corrections, not production behavior changes. Earlier failed pilot evidence is retained separately.

The pilot also identified a material responsiveness issue: a monthly batch at only 1,000 history records held the following native task for roughly 40–50 seconds while individual payments were around 0.17–0.24 seconds. Its native busy-pass measurement agrees with that delay. This must be assessed separately from the accepted single-payment duration.

Raw logs, all pilot attempts and full-run captures are under `C:\Users\Schrei\Documents\Codex\work\sustained-economy-2026-11-21`.

## Full results

Both full stages passed **2/2** on their first full-size execution, in about **26 minutes**, including setup/restart. The measured workload itself ran about **24.4 minutes**. All 120 payments, 24 Coffer inventory actions (12 withdraw/deposit round trips), 12 native saves, both 355-bill cutoffs, currency totals and server fee-credit checks passed. All 24 actors remained online and their Coffer sessions remained valid during the workload. The real restart restored the expected holdings hash, revision 1072, all transaction IDs and issuance counts; all 24 Coffers reopened. Sixteen previously posted real payments across all three currencies replayed without a new debit or revision.

| History phase | Payments | Body median | Observed body maximum | First-three → last-three window median mean |
|---|---:|---:|---:|---:|
| Live | 60 | 1.966 s | 2.428 s | 2.062 → 1.948 s |
| Archived | 60 | 1.713 s | 2.099 s | 1.865 → 1.709 s |

Later-window medians were about 5.5% lower live and 8.4% lower archived. There is **no upward payment-latency drift in this bounded run**. That is not a guaranteed upper bound or an identical-input comparison of archival strategies. These measurements include open Coffers and active financial policies, unlike the previous isolated payment controls. Median per-payment allocation is approximately 651.4 MiB live / 680.0 MiB archived; allocation volume is not retained heap.

The following task's observed payment-window maximum was 2.701 s live / 2.879 s archived, and the native busy-pass maximum in those windows was 2.885/3.057 s. These include queue dispatch and other native work. Native overloaded-tick warnings appeared during long operations. The accepted payment body duration therefore must not be described as a delay experienced only by its caller.

### Monthly collection

| History phase | Bills at this cutoff | Collection body | Following task delay | Native busy-pass maximum |
|---|---:|---:|---:|---:|
| Live | 355 | 421.748 s | 421.751 s | 421.912 s |
| Archived | 355 | 393.422 s | 393.425 s | 393.617 s |

The entire native server task queue was delayed for approximately **7 minutes 2 seconds live** and **6 minutes 33 seconds archived**. Funds and records were correct when each batch returned. Compaction reduced this observed batch time modestly but did not resolve its responsiveness impact. A monthly cutoff aggregates hundreds of payments/publications on one thread; accepting the individual action's duration does not automatically settle acceptance of this pause.

### Memory and persistence

| Phase | Start post-GC managed heap | Before-billing post-GC | End post-GC | Live transactions / receipts at end |
|---|---:|---:|---:|---:|
| Live | 1,235.05 MiB | 1,029.73 MiB | 1,034.31 MiB | 36,145 / 0 |
| Archived | 1,074.19 MiB | 989.27 MiB | 995.12 MiB | 919 / 35,690 |

The heap settled after startup and did not continually rise. Growth from the later pre-billing diagnostic to each phase's end was about 4.6/5.9 MiB alongside legitimate payments, bills and indexes. This bounded, periodically collected run provides no evidence of runaway retained-memory growth, but is not a long-running leak proof. Private bytes/working set and all natural samples are retained in the structured report rather than equated with managed heap.

Native save completion observations ranged from about 1.47 to 2.14 seconds across twelve saves. They include native chunk/player/world work and are separate from the payment samples. The restart checks add actual persistence evidence; neither proves atomicity under power loss, independently restored backups or external mutations.

See [structured results](Profiling/2026-11-21-sustained-economy.json), [reproduction instructions](PERFORMANCE_PROFILING.md) and the test project's `Profiling/Summarize-Stability.ps1`. The exporter requires both full, non-pilot stages to have completed and retains window drift, queue/tick data, memory, saves and restart assertions.

## Verification and decision

The existing `Stage00_Pilot` payment-attribution scenario passed **1/1** after the sustained run, checking the shared profiling fixture and all current write-stage assertions at 1,000 records. The final profiling and restored ordinary Release builds have zero warnings/errors. Normal discovery remains 711 cases, excluding all 39 opt-in profiling cases. The 711-case full regression remains prior baseline evidence; this test-only iteration does not repeat it.

The user committed the preceding registry refinements as `401ca8a` during the intervening discussion. No production source changes were made in this iteration. Its build's informational version reflects that commit, so it should not be claimed byte-identical to the earlier pre-commit working-tree DLL solely from unchanged source. No commit was made by the agent.

**Operational correctness, restart recovery and bounded individual-payment steadiness passed. Closing the performance phase still requires a decision about scheduled collection pauses.** The user's acceptance of approximately two-second individual payments is recorded; no acceptance of a six-to-seven-minute server pause is inferred.

The recommended next discussion is billing work per server tick and durable publication batching. Any change must preserve incoming-before-outgoing ordering, membership-before-parcel priority, upkeep last, chronological influence effects, exactly-once funding/delivery and restart recovery. No scheduling or transaction semantics have been changed on the strength of this test.

## Agreed batch-settlement direction

Following code review, the user agreed to these design rules. They are not yet implemented:

- The shared transaction system may prepare several bill payments against one working ledger state and publish their combined changes together. Every bill retains its independent authoritative transaction record, identity, outcome and audit evidence.
- Each bill is paid in full or remains unpaid. An unaffordable bill retains its debt and blocks lower-priority bills for that payer/currency, while other eligible payers may still settle.
- A known save failure restores the entire uncommitted batch. Earlier successfully published batches remain settled. Uncertain outcomes retain evidence and require recovery.
- Opposing debts are not automatically netted. The ordered simulation must have sufficient available funds for each payment; only earlier actual/staged credits in that sequence can fund a later payment.
- Incoming-before-outgoing processing, membership priority, oldest-debt ordering, upkeep last and held-credit behavior remain in force.
- Billing will resume between batches from durable progress. A later cutoff cannot be evaluated until collection and influence consequences for the current cutoff are resolved.

Batch sizes, pacing, preparation budgets and which operations may proceed while a cutoff is unfinished still need discussion. A time budget checked between preparations cannot guarantee a strict tick-time cap: validation and native publication are still indivisible and may exceed it. No new configuration defaults are adopted by this decision alone.

The user tentatively agrees to targeted restrictions during an unfinished cutoff, conditional on the delay introduced by the refined handling. The proposal permits inspection, deposits/incoming credits, coordinated manual obligation payments, unaffected gameplay and administrative safety/recovery actions; it temporarily restricts affected ledger/currency spending and changes that could invalidate the cutoff. Currency catalogue changes would also wait. This is conditional design agreement, not final adoption or implementation.

Evaluation must report individual server pauses, total cutoff duration, actual restriction duration for affected ledger/currency balances and responsiveness of unaffected operations, in addition to financial/restart correctness. Restrictions end after the cutoff's processing attempts finish even if debt remains; their duration is not defined by eventual debt repayment. The proposed initial 32-attempt cap and one-real-second pacing interval remain benchmark candidates, not approved defaults. Final limits and restrictions require review against those measurements.
