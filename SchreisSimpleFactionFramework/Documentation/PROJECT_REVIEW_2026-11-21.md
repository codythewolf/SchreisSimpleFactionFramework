# Project review and refactor — 2026-11-21

## Scope and baseline

Vintage Story 1.22.7, .NET 10 and Atlas 0.16.1. The review inventories the production sources/assets, 34 existing documentation files, the sibling test project and the Cake package runner. Production contains 152 C# source files. The review follows the entry-point wiring, shared infrastructure and the higher-risk persistence, authorization, transaction, billing, territory and client/server paths. Inventory and automated coverage do not constitute a formal proof or a line-by-line audit of every branch.

The checkout already contained configuration initialization/defaults, explicit test profiles and documentation-directory moves. Those changes are preserved. They are distinct from the changes below. No live game save/configuration is used, and no Git commit or push is performed.

## Changes in this iteration

| Finding | Resolution |
|---|---|
| Faction/parcel display names could equal another record's stable ID, making name-or-ID lookups ambiguous. Both cases reproduced in Atlas before the fix. | Reject cross-record ID/name collisions in register validation; faction founding and rename preflight reject them before native work or payment. Keep valid self-ID names. Add case-insensitive rejection, unchanged-register and ordinary-ID lookup regressions. |
| The governance leadership-change fixture checked an approval-specific rejection while native ownership recovery could still be pending. | Wait for the real ownership transition to complete, then retain the original assertions that old founding/admission consent is invalid and fresh consent works. The recovery guard itself remains unchanged. |
| An older influence unit test still expected a special reach-64 fallback for the literal `province` type, removed in the preceding configuration milestone. | Expect the agreed uniform reach-32 fallback. Explicit type settings, including the example region's reach 64, remain independent. |
| Explicit configuration edits still used independent direct file writes. A write failure could damage the on-disk file while the old configuration remained active. The installed 1.22.7 StoreModConfig implementation serializes then calls File.WriteAllText directly. | Reuse the shared configuration writer: serialize completely, flush a temporary sibling, then replace the target. Apply it to faction types, secession settings, acquisition/expansion fees and currency catalogue writes. First-run creation still refuses replacement; catalogue publication still participates in its existing transaction intent/reconciliation. |
| Land-fee configuration logged success inside a broad rejection catch, after activating saved settings. A logging exception could incorrectly report that settings were unchanged. | Treat post-commit notification as diagnostic; it cannot turn a saved edit into a rejected operation. |
| Currency-reference inspection could deep-copy the complete economy register up to five times for one query. | Take one snapshot and reuse it for all reference checks. No reference category or mutation/recovery rule changes. |
| Notebook issuance duplicated part of faction authorization. | Use the shared permission/availability helper. Valid membership recovery already requires pending removal, so this was duplicated logic, not a demonstrated privilege bypass. Extend the existing Atlas recovery scenario to check notebook rejection without adding an issued record. |
| Packaging JSON validation covered assets but omitted the newly embedded defaults. | Include embedded default files and the manifest in package validation. Check both successful validation and rejection of a deliberately malformed default in an isolated fixture. |

No commands, prices, permission grants or save schemas are added or changed. The naming fix rejects ambiguous cross-record references; other gameplay policies are preserved. Existing migration paths are retained; no new migration support is introduced.

## Documentation reconciled

- `ECONOMY.md`: current faction schema is 9, with existing 2–8 migrations and component/evidence checks; the transaction service is no longer described as only Stage 1.
- `FEATURE_STATUS.md`: remove obsolete inventory collection from the current sales table; include diplomacy among parcel interaction selectors.
- Test README: diplomacy is implemented; secession fines remain deferred.
- Separation/tax guides: identify current schema 9, list all implemented recurring producers and include the optional parcel/membership/both log/notebook selectors.
- The older SoI/tax design register now makes clear that its authority/configuration proposals have since been implemented.
- `CONFIGURATION.md`: distinguish conservative default creation from explicit file replacement and describe their failure guarantees.
- `PROJECT_REVIEW.md`: mark the earlier report as historical. Chronological cutoff settlement, shared previews and permission aliases have since been implemented, as recorded in the feature index. Its original verification counts remain historical evidence.

## Verification

Final Release solution build: **zero warnings and errors**. Whitespace and local Markdown file/heading link checks passed. Every one of the **630 current cases has a passing outcome** across complete-suite batches and the corrected-fixture rerun.

| Report | Total | Passed | Initial failures |
|---|---:|---:|---:|
| `review-final-batch-1.trx` | 143 | 143 | 0 |
| `review-final-batch-2.trx` | 160 | 159 | 1: ownership-recovery wait in the governance fixture |
| `review-final-batch-3.trx` | 168 | 167 | 1: obsolete province fallback assertion |
| `review-final-batch-4.trx` | 159 | 159 | 0 |
| `review-final-corrections.trx` | 56 | 56 | 0; includes both corrected cases and the naming/configuration regressions |

The four batch reports cover all 630 discovered cases exactly once, without missing or overlapping case names. The 56-case follow-up overlaps that suite; its count is not added. Both initial failures were fixture corrections, described above. Reports are retained in the sibling test project's `TestResults` directory. `review-reference-red.trx` retains both demonstrated naming failures before the production fix. Six cases were added in this review: four filesystem cases and two Atlas identity scenarios. An existing recovery scenario was extended for notebook issuance.

Earlier focused `review-new-regressions-verified.trx` passed 23/23, and `review-governance-recovery-verified.trx` passed its corrected governance scenario. These are overlapping evidence. Intermediate monolithic runs were deliberately stopped after the late naming fix changed the final source; their partial results are not full-suite outcomes. Each final batch used independent output and restart-seed directories, and every restart class stayed together.

Four new filesystem cases cover successful replacement/native JSON round-trip, a locked-target rejection retaining original bytes, serialization failure before publication and rejection of a path outside ModConfig. Existing Atlas coverage is extended for notebook issuance under removal, ownership and membership recovery for Leaders and server administrators.

Packaging is exercised only in a scratch copy: validate current JSON, reject a malformed embedded default, rebuild the archive twice, inspect required manifest/assembly/Coffer-asset entries and verify that an older archive is retained.

An additional forced rebuild with the SDK's recommended analyzers completed with no errors and 127 advisory warnings. These are not the normal Release build's warning set. The largest groups are broad exception types (46), methods that could be static (29), and naming/allocation/style suggestions. Four warnings concern repeatedly allocating indented JSON serializer options; these are useful measured-cleanup candidates. Native group guards intentionally match the game's culture-sensitive name lookup, so mechanically replacing those comparisons with ordinal comparisons would be inappropriate. Two ignored `ToList` results deliberately force hierarchy traversal/validation. The mod entry point overrides the engine's `Dispose` and disposes its services despite the analyzer's interface-based warning. No blanket suppression or automatic rewrite was applied.

An attempted isolated notebook reproduction initially staged test-runner files as a mod; that setup error was corrected. A later attempt to isolate membership recovery without pending removal was rejected by the real recovery prerequisite. Neither is evidence of a production authorization defect. The fixture retains valid recovery states.

## Follow-up recommendations and decisions

1. **Measure register growth and collection cost.** Economy/territory/tax evidence is intentionally retained, and several operations copy, serialize and validate complete histories. Coffer refresh checks run every 250 ms and reach the full economy snapshot through readiness/authorization/view lookup even when holdings are unchanged. Automatic-promotion polls also copy faction/economy state before determining whether any promotion is needed. Diplomacy/root and audit queries rebuild lookup structures repeatedly. Profile representative large worlds before changing semantics. Prefer revision-bound query views/indexes, cheap no-op checks and measured batching; retain live access checks, stale-write checks and transaction IDs. Any archiving/retention policy for authoritative financial or territory evidence requires an explicit design decision rather than silent deletion.
2. **Review the public administrative surface.** Before release, decide which diagnostic/fault-injection commands remain available, and choose public author credit and version. They currently remain server-admin restricted; no new access is granted here.
3. **Preserve service ownership.** Shared transactions, previews, billing arithmetic, boundary selection, configuration IO and faction authorization now exist. Feature services should keep eligibility, assessment, consequences and confirmation revalidation. A large class merge would not by itself improve those boundaries. Keep the user's single handler file and separate registration class.
4. **Finish release verification deliberately.** The separately deferred combined membership/upkeep billing restart scenario remains open. Existing restart workflows are included in regression. Client rendering, broader real-player multiplayer, door access, Coinage design presentation, assigned Coffer relocation and manual protection repair remain distinct human/beta checks.
5. **Keep future features separate from defects.** Secession fines, annexation, Coffer crafting/final artwork and broader influence policies remain future work. Existing tax/upkeep behavior and the configurable faction-type framework are preserved.
6. **Apply analyzer cleanup in small reviewed batches.** Cache immutable formatting options in journal/diagnostic paths, use specific exception types where catch behavior remains unchanged, and remove incidental allocations after measuring them. Preserve intentional native lookup semantics and validation enumeration. The opt-in analyzer run is a triaged backlog, not a claim of zero advisories.

No additional gameplay decision is required for this refactor. Public-release metadata and future retention/performance design are discussion items before their implementation.
