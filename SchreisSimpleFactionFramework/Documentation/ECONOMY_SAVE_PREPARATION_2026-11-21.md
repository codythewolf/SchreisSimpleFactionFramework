# Economy save preparation, 2026-11-21

## Scope

This follows [archive proof-checksum reuse](ECONOMY_ARCHIVE_PROOF_REUSE_2026-11-21.md). The world-save register remains authoritative. Save format, commands, transaction states, validation, audit and restart recovery are unchanged. Pending and posted publications remain separate. All six detached economy copies remain: removing their isolation would require a broader ownership change.

## Isolated restoration bytes

[WorldRegisterSnapshot](../Shared/WorldRegisterSnapshot.cs) exclusively owns one cloned byte array. [FactionService](../Factions/FactionService.cs) captures the exact validated native payload on load, or the newly published migration payload. A new world without saved bytes retains the existing serialized-initial-state fallback for its first restoration attempt.

For each subsequent publication, the previous payload is copied from this private snapshot rather than serialized again. A prospective snapshot is allocated before native storage can accept the candidate. It is promoted only after storage returns successfully, before activation and projection callbacks. Rejected writes retain the prior snapshot. Uncertain restoration discards it and disables operations through the existing recovery path. Every load clears old evidence before attempting to read or validate another payload; corrupt/unavailable load cannot retain a usable snapshot.

The constructor and every restoration read clone their arrays. Neither the native save API nor a caller receives the private array. This prevents mutation of a native input/output array from corrupting future restoration evidence. Known failure still writes the previous bytes back and verifies them using the existing native read-back path. It now preserves the exact loaded representation, including noncanonical formatting, rather than regenerating JSON for rollback.

This retains one additional complete world-register payload in memory, not an unbounded publication history. During preparation, transient copies coexist with it and the candidate. The exact retained size depends on the whole world JSON, including the economy, factions, influence, territory and membership taxes. It is independent of the archive-proof witness heap. No cache or serialization flag is saved to world data.

## Counted UTF-8 size checks

[JsonSize](../Shared/JsonSize.cs) serializes through the same default System.Text.Json serializer into a counting stream. It counts every emitted UTF-8 byte using checked 64-bit arithmetic, without retaining the complete JSON document. The serializer still performs its normal encoding, escaping, converter and failure handling. Serializer buffers and large individual tokens can still allocate; this is not a zero-allocation serializer.

Both economy checks in [FactionEconomy](../Factions/FactionEconomy.cs) remain, with the same 64 MiB limit and strict `>` comparison. Finalization can add timestamps between the initial check and final world validation, so the early result is deliberately not reused. This removes full-payload output arrays from size-only work, rather than eliminating either serialization pass. Actual native publication still uses the existing UTF-8 world byte array.

## New verification

The dedicated run passed **9/9** on Vintage Story 1.22.7/.NET 10.0.14, with a clean Release build:

- Snapshot input/output isolation and null rejection.
- Counted sizes matching standalone UTF-8 publication for null, empty, escaped, Unicode, malformed-surrogate, long-string, complete economy and world payloads.
- Actual 64 MiB boundary-minus-one, exact-boundary and boundary-plus-one cases.
- Preserved cycle and non-finite-number serialization exceptions.
- Native accepted-write failure followed by exact formatted-byte restoration, repeated rejection without promoting a candidate, successful publication replacing the snapshot, deliberate native-array corruption, and a valid reload retaining funds.
- Uncertain restoration clearing the snapshot/requiring recovery, a valid recovery load, corrupt-load preservation/clearing, and restored operation after repair.
- Both real economy size guards: an oversized draft rejected early, and an exactly-at-limit draft rejected after finalization adds a timestamp. Neither reaches native storage, changes the revision/balance, or promotes a snapshot.

Raw reports, the discovery list, isolated full-suite batch plans and benchmark captures are under `C:\Users\Schrei\Documents\Codex\work\world-save-preparation-2026-11-21`.

## Full regression

All **711/711 ordinary cases passed** on their first full-suite execution in this iteration. The nine dedicated new checks are included in that total. No production correction, fixture edit or expectation relaxation was needed after the new checks or full run.

| Report | Cases | Passed | Failed |
|---|---:|---:|---:|
| `full-batch-1.trx` | 165 | 165 | 0 |
| `full-batch-2.trx` | 186 | 186 | 0 |
| `full-batch-3.trx` | 197 | 197 | 0 |
| `full-batch-4.trx` | 163 | 163 | 0 |

Each class, including every ordered restart workflow, remained in one batch. Four independent test processes used detached binary/asset roots and separate fixture seed directories. SHA-256 checks confirm that all four copies match the production and ordinary test binaries used by the new-test run. A verifier matches the union of TRX case names against discovery and rejects incomplete batches, duplicates, missing/unexpected names or nonpassing outcomes. The result is 711 distinct cases, with zero missing, unexpected or nonpassing cases. The slowest batch took about 34 minutes; the others took about 22, 26 and 33 minutes.

This closes the ordinary regression gap across the registry refinements, including archival, proof reuse, explicit copies, scoped reads, size checks, transaction and native-write recovery, access, configuration, billing and existing restart workflows. The separately deferred combined billing-schedule restart scenario and agreed real-client/multiplayer checks remain outside this completed suite. The full opt-in profiling matrix is not part of the ordinary suite; the matched payment-stage run below is its own verification.

## Matched profiling

Both opt-in cases passed in about four minutes, after all ordinary test servers had shut down. The fixture retains 64 known players, 24 online, 43 factions, 326 parcels, 103 SoIs and three currencies, with no open Coffer sessions. Each scale uses twelve real payments: three captures and two three-sample controls, plus their three excluded warmups. All conserve funds and produce exactly 24 register revisions.

The baseline is the preceding proof-reuse build on the same host. Timing cells give the control medians before and after instrumentation, not a confidence interval. Allocation cells are instrumented current-thread per-payment allocation, not retained heap.

| History | Records | Baseline controls, ms | Current controls, ms | Allocation before → after, MiB |
|---|---:|---:|---:|---:|
| Live | 1,000 | 149.64 / 154.32 | 148.52 / 155.78 | 95.85 → 91.49 |
| Live | 10,000 | 669.15 / 671.17 | 620.90 / 590.55 | 270.96 → 237.73 |
| Live | 35,690 | 2,226.03 / 2,306.60 | 1,930.49 / 1,934.67 | 761.49 → 645.84 |
| Archived | 1,000 | 222.54 / 192.38 | 204.07 / 186.49 | 128.75 → 125.62 |
| Archived | 10,000 | 632.72 / 866.31 | 533.97 / 551.90 | 259.69 → 238.90 |
| Archived | 35,690 | 1,819.79 / 2,208.61 | 1,718.09 / 1,805.81 | 726.14 → 654.98 |

Near-limit controls improve about **13–16% live** and **6–18% archived**, with allocation falling **15.2%/9.8%** respectively. Small live timings are mixed, including an approximately 1% slower end control. Separate runs, small samples, fixed order, JIT, GC and process activity prevent statistical-confidence or stable-tail claims. Native submission does not measure physical world-save completion or disk fsync.

All eighteen captures retain six economy copies, two snapshots, five validations, two commits/native submissions and zero warmed receipt checksum recalculations. World UTF-8 encodings fall from four to two; two restoration-byte copies replace the previous-world encodings. Four counted economy size passes remain, with no complete economy output arrays. Phase-start encoded economy sizes and live/receipt counts match the previous fixtures at all six scales. Candidate-snapshot construction adds its own private byte-array copies, included in total allocation and world-commit self work.

Near the limit, the four size passes allocate a measured **3,776 bytes** in total, including profiling overhead, compared with roughly 244 MB live / 150 MB archived for the previous full output arrays. The passes still consume about 552 ms live / 357 ms archived. They are still serializations; the optimization removes retained output buffers, not traversal or encoding. Detached copies remain expensive: about 471 ms live / 673 ms archived across six instrumented calls.

## Cold-load and retained memory

After payment measurements at each scale, one excluded warmup precedes three observations of faction-register load plus economy initialization. Each observation deserializes fresh data with no proof witnesses, validates it and recreates the private restoration snapshot. The engine, JIT and OS caches are already warm. This is a cold mod-data reconstruction inside the running server, not a new process/engine launch or cold-disk measurement. No native register writes occur; saved bytes and revision remain unchanged. There is no matched pre-refinement cold-load baseline.

| History | Records | Load + initialization median, ms | Current-thread allocation, MiB | Phase-start whole-world payload, MiB |
|---|---:|---:|---:|---:|
| Live | 1,000 | 83.79 | 29.34 | 2.50 |
| Live | 10,000 | 537.66 | 187.47 | 16.94 |
| Live | 35,690 | 1,719.62 | 637.00 | 58.15 |
| Archived | 1,000 | 73.64 | 30.60 | 1.88 |
| Archived | 10,000 | 514.08 | 199.66 | 10.70 |
| Archived | 35,690 | 1,792.04 | 681.47 | 35.89 |

The extra restoration snapshot retains one whole-world byte payload of the corresponding size, plus small object overhead; later payment records slightly increase its size. These sizes are not a measured process-heap delta or a guarantee of total server memory. They are an explicit additional retained-memory cost. The separate post-timing proof-witness probe observes **23,675,056 bytes (22.58 MiB)** retained while warming 35,690 detached receipts, with process-wide/background noise and no native-memory or long-term leak claim. Allocation volume, retained payload size and process-wide GC observations are different measurements and should not be added as if they were the same quantity.

See [complete captures and cold-load summaries](Profiling/2026-11-21-payment-stages-save-preparation.json), [matched comparisons](Profiling/2026-11-21-save-preparation.json) and [reproduction instructions](PERFORMANCE_PROFILING.md).

## Completion

The final restored normal Release build has **zero warnings and errors**. Discovery contains **711 ordinary cases**, with profiling excluded. SHA-256 checks confirm that both restored production and normal test binaries exactly match the binaries used by all four passing full-suite batches. The two profiling cases also passed every scale/capture and cold-load assertion. Documentation links, whitespace and structured-result consistency are checked separately.

This iteration adds no commands, configuration settings or persisted fields. No live player world/configuration, existing archive files or Git commit was changed. Full-world copying, size serialization and validation remain significant: near-limit payments still take about 1.7–1.9 seconds on this host. Further large reductions would need a separate design review of data ownership, validation reuse or persistence layout. The current refinement is ready for review and commit without expanding that scope.
