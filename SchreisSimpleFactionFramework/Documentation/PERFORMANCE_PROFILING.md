# Stress profiling

The opt-in Atlas workloads live in the sibling test project's `Profiling/` directory. They are excluded from ordinary compilation and Test Explorer discovery unless built with `RunStressProfiling=true`. Run `Run-StressProfiling.ps1` in that project to build, execute, export results and restore the ordinary test assembly.

## Payment write-stage attribution

`Run-StressProfiling.ps1 -Suite PaymentStages` runs two fresh-world cases: live and archived history, each at 1,000, 10,000 and 35,690 synthetic completed transfers. Both use the largest layout, three currencies, 64 known/24 online players and no open Coffer sessions. Each size restores the starting register before seeding its history. Archival uses the real service and retains operational receipts.

At each size, an excluded warmup precedes three uninstrumented payments; the test then installs Harmony call-site wrappers, executes an excluded warmup and three instrumented payments, removes those wrappers and repeats the uninstrumented control. The measured operation is a real one-unit ledger payment. All twelve payments must conserve total currency value and produce exactly 24 register revisions. Current captures assert six economy copies, two economy snapshots, five economy validations, two economy commits and native register submissions, plus nonnegative, reconciled exclusive timings. Two world UTF-8 serializations cover the two candidates; two isolated byte-array copies supply their rollback payloads. Four counted UTF-8 serializations retain both economy size checks per commit without full output arrays. There is no whole-world string serialization. Historical baselines retain the original thirteen-copy/five-snapshot and intermediate nine-copy/three-snapshot results.

Call-site wrappers retain the original target and call opcode, covering methods that Release would inline. Installation is excluded from samples. Delegate callbacks remain included in the payment total; work without an instrumented child call remains in its parent's self time. The wrappers aggregate inclusive and exclusive (`self`) time and current-thread allocation; inclusive rows nest and must not be summed. Individual exclusive samples partition their root sample, but independently calculated stage medians need not sum to the median total. Coverage metadata records the instrumented callers and call sites rather than claiming every callback is individually attributed.

The fixed before/instrumented/after order and small samples permit JIT, GC and cache bias. Use uninstrumented controls for observed payment latency and instrumented captures for attribution. No per-receipt tracing is installed: the archive-validation stage includes proof hashing without creating a profiler frame for every receipt. `StoreData` measures register submission, not physical disk persistence. The suite does not cover inventory payment, multi-party sale recovery, billing ordering or open-Coffer rendering.

`Profiling/Summarize-PaymentStages.ps1 -InputPath <results>` exports both controls, per-stage medians, per-sample shares, call counts, coverage metadata and all captures. The one-size `Stage00_Pilot` is available through a direct test filter; it is excluded from the `PaymentStages` suite.

Results and proposed refactor boundaries are recorded in [the payment write-stage report](PAYMENT_WRITE_STAGES_2026-11-21.md).

The subsequent [write-preparation refactor report](ECONOMY_WRITE_PREPARATION_2026-11-21.md) records the nine-copy/three-snapshot implementation, affected regressions and matched before/after controls. Historical baseline captures remain separate from the post-refactor export.

The next [scoped-read/encoding report](ECONOMY_SCOPED_READS_ENCODING_2026-11-21.md) describes payment replay projections, detached territorial reads and direct UTF-8 publication. These changes preserve size safeguards, validation and transaction recovery boundaries.

The subsequent [explicit-copy report](ECONOMY_EXPLICIT_COPIES_2026-11-21.md) replaces the full-economy JSON round trips with detached persisted-field constructors. Current captures still assert six copy calls but reject any `Serialize<EconomyWorldData>` or `Deserialize<EconomyWorldData>` copy stages. UTF-8 size/save serializations and all five validation passes remain.

The next [proof-reuse report](ECONOMY_ARCHIVE_PROOF_REUSE_2026-11-21.md) reuses receipt checksums only after complete payload comparison with private immutable validation evidence. Cold checksum call sites are instrumented; unchanged warmed captures must not enter them. Full contextual/domain validation still runs. After all archived-case latency samples, a separate probe warms a detached deserialized near-limit receipt set and observes the managed-heap difference around full GC. It estimates additional retained witness memory, with process-wide/background noise and no native-memory or long-term leak claim; the exporter includes it in case metadata.

## Workloads

All cases use 64 known player identities. Matrix measurements run with 24 online, followed by 16 online, using ordinary player permissions. Each case has a fresh disposable world and the same seed for a given layout.

| Layout | Residence factions | Associations | Total |
|---|---:|---:|---:|
| Three roots, each with three children and nine grandchildren | 39 | 4 | 43 |
| Independent settlements | 8 | 16 | 24 |
| One root, four children and sixteen grandchildren | 21 | 0 | 21 |

Primary residence membership is distributed across branches. Child Leaders have the required direct parent standing. Associations have additional overlapping direct memberships and randomized valid affiliations. Faction types are fixture-only framework definitions; the tests do not make any particular settlement name mandatory.

Personal parcels cycle through zero to four per player, producing 126 parcels. Faction parcel counts are 12–16 for roots/independent settlements, 6–10 for intermediate settlements, 1–4 for leaves and 1–8 for associations. Normal parcels have one to four connected subplots. A separate geometry sweep uses sixteen connected subplots enclosing a hole.

Each faction has one to six SoIs: roots/independent settlements get five or six, intermediate settlements three or four, leaves one or two and associations one to six. Their square footprints overlap. Test configuration permits six owned SoIs without changing embedded or live server defaults.

Each layout is measured with:

1. One currency with one item valued at one unit.
2. One currency with items valued at 1, 8 and 32 units.
3. Three currencies: the preceding two plus items valued at 1, 5, 10, 25, 100 and 200 units.

Ten distinct installed vanilla item codes provide non-overlapping identities. Coinage is not required. Ledgers contain every currency and denomination in their case. The matrix's sampled payments and Coffers use the first currency; a focused mixed-currency case exercises all three payment paths and divides 24 Coffers equally between them.

Each ledger starts with one coin group per denomination and 100,000 items per group. Coffer views fit on one page. The sweeps do not establish performance for large numbers of differently attributed coin groups, full inventory-payment workflows or multi-page Coffer navigation.

The matrix covers faction/economy snapshots, membership-model construction, unchanged authority checks, membership maintenance, native-group reconciliation, ledger inspection, real ledger payments and Coffer refreshes. Coffer viewer counts are zero, eight and all online players, with distinct links. Tests verify session counts, suppression of unchanged packets, updated views after payments and total-value conservation.

Focused cases vary retained history to 10,000 records and approximately 60 MiB, verify rejection beyond the existing 64 MiB safeguard, exercise sixteen-subplot geometry, and run simultaneous monthly membership dues, parcel taxes and SoI upkeep with funded, insufficient-funds and unavailable-creditor outcomes. The creditor case includes held-payment delivery after unfreezing.

## Method and limits

Fixtures are seeded before measurement, including native groups, actual native parcel claims, retained SoI founding evidence and territorial history. Synthetic alternating historical payments have balanced debit/credit legs and zero net effect; they are existing fixture input, not evidence that thousands of service payments were executed. Funding during setup and measured payments use the authoritative transaction service.

Each repeatable operation receives an excluded warmup. Reports retain individual Stopwatch wall-time observations, current-thread allocated bytes and process-wide generation collection deltas. Baseline reads normally have seven samples; slower payments and Coffer/history sweeps have three. With these small samples, reported p95 is an upper order statistic, often the maximum, rather than a stable production tail estimate. Mutating warmups are real excluded transactions and remain in the world history.

Billing boundaries are one-shot measurements using the native calendar/scheduler path. Their duration includes the test's short calendar advancement wait. A separate instrumented pass counts world-register commits and candidate byte payloads; instrumentation is excluded from latency samples. These counters measure register submissions, not physical disk writes or fsync latency. The original workloads do not report snapshot-copy counts because Release inlining makes their method-entry instrumentation incomplete. The separate payment-stage suite below uses call-site instrumentation for that purpose.

Run profiling serially on an otherwise idle machine. Setup, world startup and Coffer binding are excluded from operation samples. Online phases run in a fixed order; differences between 16 and 24 players can include warmup and GC effects. Allocations count bytes allocated during an operation, not retained memory. GC deltas can include native background work. Atlas does not render clients or reproduce real network latency, complete gameplay, mod packs or long-term server operation. These results identify service bottlenecks; they do not establish FPS, leak freedom or a supported live-player limit.

Results and resulting recommendations are recorded in [the 2026-11-21 profiling report](PERFORMANCE_PROFILING_2026-11-21.md). Live settings, player worlds and Git commits are not modified by the runner.

## Registry and archive comparison

`Run-StressProfiling.ps1 -Suite Registry` selects twenty additional opt-in cases. The nine layout/currency combinations compare a 1,000-transfer history in three states at both 24 and 16 online players:

- `live`: all synthetic finalized history remains in the live register.
- `archived`: the same starting balances and history, with eligible detail replaced by archived receipts.
- `mixed`: half of that history is recent and remains live; the remainder is archived. Real held membership-tax funding and an unpaid bill coexist with sixteen synthetic pending and sixteen review markers. The marker records have no inventory/ledger side effects. This is an operational stress condition, not an identical-balance control for the first two states.

The largest layout (43 factions, 326 parcels, 103 SoIs) also sweeps 10,000 transfers and a calculated approximately 58 MiB live economy. It repeats both online counts and all history states. The near-limit live state verifies rejection beyond 64 MiB without a revision or holding change. This is a focused large-history sweep; it does not repeat every large size across all nine layout/currency combinations.

Nine separate fresh-world billing cases compare funded, insufficient-funds and held-creditor cutoffs in each history state. Fresh worlds keep starting calendar cutoffs equivalent; restoring mod registers alone does not rewind the native calendar. Mixed billing uses half-recent history plus pending/review markers, with actual unpaid/held outcomes determined by its billing mode. Existing billing assertions verify assessments, collection, suspension and delivery after unfreezing.

The final case simulates ten completed retention waves of 1,000 additional records, retaining compact receipts between waves. It measures payments at 1,000, 5,000 and 10,000 receipts. Synthetic timestamps establish eligibility; this is not a long-running server simulation.

Each registry state measures service reload, ledger inspection/payment, unchanged authority and maintenance work, Coffer refreshes with zero/eight/all online viewers, payment updates with all viewers, and direct transaction/history-page queries. Additional configured currencies receive real payments too. Payments here use one base unit; higher-denomination/change-search and many distinct attributed groups are not stress dimensions of this comparison. Reads have seven samples and slower operations have three after an excluded warmup.

The first archive pass uses the default 256-record limit; remaining passes use 1,024 to bound the duration of large fixture sweeps. Every pass records its actual production service-call time and allocation. These samples span a shrinking live register and are not an isolated experiment on batch-size effects. Automatic archival is disabled in fixture configuration to prevent an uncontrolled maintenance pass during measurement. Archive removal and holding/pinned-record assertions use the actual transaction service. Restoring a control snapshot may leave unreferenced archive files in disposable test storage; reported archive bytes count referenced batches.

Native `World.SaveNow()` completion is timed separately: one excluded save followed by three observations, on the 24-player phase and at selected retention waves. It includes native player/chunk/world work and does not establish filesystem `fsync` latency. Allocation is not measured across asynchronous save continuations. Service reload timing is an in-process reload, not a cold host startup. First audit lookup is not a forced cold-disk lookup; OS caches remain enabled.

Raw results retain live/economy/faction/parcel/archive sizes, receipt counts, held/unpaid/review counts and operation allocation/GC samples. Allocation volume is not retained heap size and does not establish leaks or a live-player capacity. Cases run serially; states run in fixed live/archived/mixed order, so warmup/background-GC effects remain possible.

Use `Profiling/Summarize-RegistryProfiling.ps1 -InputPath <results>` in the test project to export matched comparisons. The [registry benchmark report](REGISTRY_BENCHMARK_2026-11-21.md) records the completed run and recommended next investigation.

## Save-preparation and cold-load measurements

The [save-preparation refinement](ECONOMY_SAVE_PREPARATION_2026-11-21.md) replaces rollback re-encoding with an isolated previous-publication byte snapshot and counts economy size through a stream. The current payment captures assert two `restore.world-bytes`, four `json.MeasureUtf8.EconomyWorldData`, two world UTF-8 encodings, six copies, two snapshots, five validations and two commits/submissions. No full economy output byte array is created for size checking, and unchanged receipt proofs are not rehashed.

After all payment samples for each scale, `cold-load-and-initialize` measures an in-process faction-register deserialization/validation plus economy initialization. Each observation starts from JSON with no proof witnesses, but uses an already running engine and warm OS/JIT caches. One excluded warmup precedes three samples. Assertions require no register writes, unchanged native bytes and the same revision. This is neither a fresh process/world startup nor a cold-disk benchmark. The exporter retains these summaries separately as `ColdLoad`; they do not contribute to payment latency. The retained-witness heap probe remains after all archived latency samples.

## Sustained economy stability

`Run-StressProfiling.ps1 -Suite Stability` selects an ordered workload/restart pair. It uses the largest existing fixture, near-limit synthetic history, 120 new payments in twelve windows across live then archived phases, twenty-four open Coffers with actual inventory round trips, two complete monthly cutoffs and native saves. The restart checks exact holdings/identity/issuance, persisted Coffer assignments and cross-currency payment replay. `SSFF_STABILITY_PILOT=1` selects a smaller instrumentation pilot, which must not be substituted for the full run.

Native main-thread tasks execute the operations. A probe queued behind each operation and `World.MeasureTicks` expose queue delay and native busy passes. The monthly workload is reported separately from individual payments. Memory samples include natural usage and selected post-GC observations, alongside revisions/history counts and saved payload size. Forced GC diagnostics perturb subsequent behavior. This is bounded controlled-tick/headless evidence, not a live-player FPS, network, overnight-memory or disk-fsync claim.

Use `Profiling/Summarize-Stability.ps1 -InputPath <results> -OutputPath <summary>` to require completed non-pilot workload/restart reports and export phase drift, queue/busy-pass observations, memory, saves and restart results. See [the stability report](ECONOMY_SUSTAINED_STABILITY_2026-11-21.md). Operational correctness and acceptance of observed server pauses are separate conclusions.

The [batched billing trial](BILLING_BATCHING_REVIEW_2026-11-22.md) uses the same sustained workload with 32-attempt batches and a real one-second interval. It records all settlement callbacks, per-scope publication-to-release intervals, total cutoff elapsed time and interleaved locked/unrelated payments. The initial cutoff callback includes assessment and the first batch; neither it nor final financial-state work is covered by a hard tick-time cap. Older service-only profiling helpers deliberately drain zero-interval fixture batches synchronously; use the sustained pair for pacing/responsiveness measurements.

`SSFF_BILLING_PREPARATION_ONLY=1` selects a preparation-focused variant of that pair: the full 35,690-history fixture, two cutoffs and a native restart, with two one-payment windows per history state. Its files use the `sustained-preparation-` prefix and carry `PreparationOnly=true`. It is a matched preparation/collection comparison, not a substitute for the 120-payment stability run; the full stability exporter intentionally does not accept its filenames. Remove the environment variable afterward to return to the normal workload.

Archive access is evaluated as maintenance/audit work. Give live operations and consolidation/archive creation priority when assessing pauses, allocations and recovery. Full audit lookup speed is a secondary diagnostic; see [the archival performance policy](ECONOMY_HISTORY_ARCHIVE.md#performance-limits).
