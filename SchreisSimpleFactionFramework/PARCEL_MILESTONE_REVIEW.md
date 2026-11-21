# Parcel milestone: closeout and review baseline

Assessment date: 2026-10-26 (America/Vancouver).

The baseline sections record the committed pre-refactor milestone. The findings describe behavior observed in that baseline, with their individually agreed resolutions. The user subsequently authorized the coordinated implementation; its current disposition is recorded below. Historical reproduction results are evidence of the original defects, not descriptions of the corrected code.

## Closeout status

The baseline was committed as `17ba709` (`Code baseline for second modsystem refactor.`). Scope assessment and integrated verification are complete: no blocking implementation gap was found, and no additional feature implementation has been identified as necessary to make the current parcel lifecycle reviewable. All 181 selected tests passed. This is a development/review baseline, not a release or a claim that the subsequent architectural review has already been completed. Findings and agreed resolutions are tracked below. Acceptance was followed by a separate implementation authorization; see the coordinated status below.

## Coordinated implementation status

The agreed MR-001 through MR-014 changes are implemented and verified on Vintage Story 1.22.7. No treasury, taxation, payment-container or diplomacy implementation was added. Saved faction/parcel identifiers and schema versions, existing catalogue/configuration fields, and retained financial completion evidence remain compatible.

| Finding | Implemented resolution | Focused evidence |
|---|---|---|
| MR-001 | Corrected currency/purchase summaries and added the central `FEATURE_STATUS.md` index, separating implemented scope from verification and deferred work. | Documentation checked against current service/command registrations. |
| MR-002 | Declared game dependency 1.22.7; documented the verified baseline, loader minimum semantics and unsupported older versions. | Installed 1.22.7 production build and Atlas runtime. |
| MR-003 | Extracted `ParcelFeePolicyService`; wilderness and expansion retain independent settings and workflow state. | Existing wilderness/boundary pricing, configuration, reservation and restart scenarios. |
| MR-004 | Shared changed-slot planner tracks attempted writes, validates layout, preserves unrelated stacks and refuses unknown rollback images. Promotion and documents record unresolved inventory outcomes in review journals. | `ReviewBatchScenarios` planner/setter/recovery cases; existing currency, founding, promotion and document scenarios. |
| MR-005 | Bounded exact search clears partial results and falls back to highest-first overpayment/change, including when an exact solution exists beyond the budget. | Two targeted `ReviewBatchTests`, existing exact/tie/overflow/randomized payment checks. |
| MR-006 | One caller-aware `@held` resolver across all existing-parcel arguments; captured IDs remain bound to confirmations. | Cross-workflow held tests, malformed/foreign/deleted reference and authority tests. |
| MR-007 | Preview fingerprints exclude only the derived per-player interaction projection; authoritative fields, owner/Leader, current authority and native readiness remain checked. | Real membership-refresh/ownership-preview scenario plus existing stale-term and permission-loss cases. |
| MR-008 | Added confirmed administrator-only empty unowned draft discard, with no archive/refund and cleared draft selections/previews. | Authority, staleness, unexpected native links, failed persistence, retained markers and full restart. |
| MR-009 | Added typed recovery/rollback failures retaining both causes; native/parcel handlers classify wrapped exceptions by type. | Classification and misleading-message native rollback/quarantine cases. |
| MR-010 | Authoritative unowned guard denies ordinary Use/BuildOrBreak even with permissive/missing native protection; respects traversal, bypass and existing denials. | Converted reproduced native mismatch/removal case plus existing protection scenarios. |
| MR-011 | All parcel-register stores share verified restoration before known rejection, including draft/offer/link/ledger mutations. Uncertain restoration blocks writes and purchases. | Before/after-write, failed restoration, discard/link and existing transfer/ledger/native rollback cases. |
| MR-012 | Faction commits restore verified prior state on failure; uncertain founding preserves deduction/group. Recovery checks faction proof, reverse markers and contradictory receipts. | Real command founding failures, unavailable proof, reverse-marker/receipt cases; existing faction/rank/membership/promotion/restart scenarios. |
| MR-013 | Payer disconnect cancels direct-payment previews; command disposal unsubscribes and clears state. | Real disconnect/reconnect, fresh payment, caller binding and single-use scenario. |
| MR-014 | Ledger requires explicit administrator privilege or a nonempty player identity before participant filtering. | Real chat-only API caller denial, ordinary outsider/participant/admin views and unavailable-register fallback. |

Completed verification (2026-10-26):

- Full suite: 288 executed; 282 passed and six failed only because their exact exception assertions still expected `InvalidOperationException` instead of the agreed `RecoveryRequiredException`. Report: `../SchreisSimpleFactionFramework.Tests/TestResults/coordinated-review-regression.trx` (54.4 minutes). The six assertions were updated to require the explicit recovery type; their behavioral quarantine/access/recovery assertions were retained.
- Final targeted run: **30/30 passed**, covering all 24 new review checks and all six corrected existing failure paths. It includes the final three document/promotion/link regressions added after the full run. Report: `../SchreisSimpleFactionFramework.Tests/TestResults/coordinated-review-final.trx` (4.7 minutes).
- The reports together contain **291 distinct cases with passing outcomes**, matching final test discovery. No case remains without a passing outcome. This is combined full-suite/focused-rerun evidence, not a claim that a single 291-case run was executed.
- Production Debug and Release builds and the final test-project Debug build: **zero warnings and errors**. Metadata JSON and feature-guide local links validate; `git diff --check` passes.
- Earlier focused runs passed 13/13; the next workflow run passed 7/8 and exposed a missed sale-listing `@held` path. That path was corrected and its standalone retry passed before the complete run. An equivalent restart assertion was changed to `DoesNotContain` to clear an xUnit analyzer warning; the final test build is warning-free.

The 24 new checks comprise three fast tests and 21 Atlas scenarios/stages. Fault tests intentionally log diagnostic errors; these are isolated simulated storage/native/inventory failures, not reports of errors in a live user world. The established beta real-player and visual deferrals remain unchanged. These implementation-stage reports are distinct from the historical baseline reports below. No commit or push has been created by this batch.

## Agreed scope and implementation evidence

| Area | Current implementation | Automated evidence in the test project |
|---|---|---|
| Record and geometry foundation | Stable parcel/subplot IDs, computed inclusive X/Z area, full-height projection, connected rectangular subplots, holes, overlap checks, saved drafts, in-game dates, spawn-relative display. `Parcels/ParcelRecords.cs`, `Parcels/ParcelService.cs`, `ParcelCommands.cs`. | `ParcelGeometryTests`, `ParcelScenarios`, `ParcelRestartScenarios`. |
| Native protection | Managed ownerless native claims, per-player resolved access, guarded native edits, reconciliation, mismatch detection and compensating rollback. `Parcels/ParcelNativeProtection.cs`, `Parcels/ParcelNativeClaimCommandGuard.cs`. | `ParcelProtectionScenarios`; rollback/projection coverage in operation-specific classes. |
| Ownership | Player/faction identity, shared transfer execution, ownership history, cleared old access, copied recipient defaults, leadership access refresh and dissolution safeguards. `Parcels/ParcelTransferService.cs`, ownership methods in `Parcels/ParcelService.cs`. | `ParcelOwnershipScenarios`, `ParcelOwnershipRestartScenarios`. |
| Rules and reusable faction policies | Independent applied copies, explicit refresh, exact/minimum rank selectors, interaction specificity, direct-member management, hierarchy/affiliation/player interaction and dormant faction rules on personal parcels. `Parcels/ParcelPolicies.cs`, `Parcels/ParcelPolicyService.cs`, `Factions/FactionParcelPolicies.cs`, `Parcels/ParcelRelationshipContext.cs`. | `ParcelPolicyRuleTests`, `ParcelPolicyScenarios`, `ParcelPolicyRestartScenarios`, `ParcelRelationshipRuleTests`, `ParcelRelationshipScenarios`, `ParcelRelationshipRestartScenarios`. |
| Acquisition | Administrator-listed unowned offers and independent server-configured wilderness acquisition; consumed/retained items, fixed and per-area currency fees, preview/confirmation and payment recovery. `Parcels/ParcelPurchaseService.cs`, `Parcels/ParcelWildernessService.cs`, `Parcels/ParcelWildernessConfig.cs`, `Parcels/ParcelWildernessRegistration.cs`. | `ParcelOfferValidationTests`, `ParcelPurchaseScenarios`, `ParcelPurchaseRestartScenarios`, `ParcelWildernessCostTests`, `ParcelWildernessScenarios`, `ParcelWildernessRestartScenarios`. |
| Expansion and release | Independently configured expansion fees; whole-subplot release and whole-parcel deletion; explicit delegation, revalidation and retained financial completion evidence. `Parcels/ParcelBoundaryService.cs`, `Parcels/ParcelBoundaryOperations.cs`, `Parcels/ParcelWholeRelease.cs`. | `ParcelBoundaryScenarios`, `ParcelBoundaryRestartScenarios`, `ParcelWholeReleaseScenarios`, `ParcelWholeReleaseRestartScenarios`. |
| Subdivision and assembly | Whole subplots move into a new same-owner parcel; same-owner assembly retains survivor rights. Identity/history, geometry validation, rollback and restart evidence are retained. `Parcels/ParcelSubdivision.cs`, `Parcels/ParcelSubdivisionCommands.cs`, `Parcels/ParcelAssembly.cs`, `Parcels/ParcelAssemblyCommands.cs`. | `ParcelSubdivisionScenarios`, `ParcelSubdivisionRestartScenarios`, `ParcelAssemblyScenarios`, `ParcelAssemblyRestartScenarios`. |
| Voluntary gifts | Owner-initiated offers, recipient acceptance, expiration, recipient authority checks and shared transfer/access reset. `Parcels/ParcelGiftService.cs`. | `ParcelGiftHistoryTests`, `ParcelGiftScenarios`, `ParcelGiftRestartScenarios`. |
| Player-owner sales and settlement | Persistent listings, buyer confirmation, durable offline seller credits, whole-credit payout, current denomination resolution, audit visibility, mismatch safeguards and restart recovery. `Parcels/ParcelSaleService.cs`, `Economy/CurrencyLedgerRecords.cs`, `Economy/CurrencyLedgerService.cs`, `Economy/Currency/CurrencyJournal.cs`. | `ParcelSaleScenarios`, `ParcelSaleRestartScenarios`, `CurrencyLedgerValidationTests`, currency tests/restart cases. |
| Physical reference documents | Multiple parchment copies, explicit issuance authority, held lookup, current/outdated/deleted status, no bearer rights, world identity and inventory persistence. `Parcels/ParcelDocumentService.cs`. | `ParcelDocumentScenarios`, `ParcelDocumentRestartScenarios`. |

The service registration and faction/currency integration are composed in `SchreisSimpleFactionsModSystem.cs`. The baseline must preserve the supporting changes to existing `Faction*.cs` and `Currency*.cs` files as well as the new parcel files.

## Deliberately bounded or deferred

These are outside this milestone's required completion, rather than missing implementations that must be added before review:

- Faction treasury funding and faction-owned parcel sale proceeds; physical payment containers; broader economy accounts/endpoints and taxation. Economy design precedes implementation.
- Diplomacy/ally/enemy parcel conditions, secession fines and annexation. Relationship design remains separate from existing hierarchy and direct-affiliation access.
- Partial-credit payouts and alternative settlement routes. The approved current behavior is whole-credit delivery or a pending credit with retry.
- Additional dimensions and polygon editing. Current parcels use dimension 0 and connected rectangular subplots, including holes, with the documented native size limit and 256-subplot limit.
- Selective-area release. The approved workflow releases whole subplots or the whole parcel.
- Automatic native-data force repair, arbitrary journal reconciliation and log pruning. Existing ambiguous evidence is blocked/reported; no new administrative mutation tools are implied by this closeout.
- Beta real-player/multiplayer and visual checks, including door behavior and parchment presentation. The existing deferral remains in force; Atlas verification does not replace those checks.

Existing recovery safeguards and the limits documented in `CURRENCY.md` and `PARCELS.md` remain part of the baseline. Passing scripted rollback/restart tests does not establish universal crash consistency across game saves, player inventories, sidecar journals or mutations by other mods.

## Verification

- Debug production/test build and test discovery: passed without compiler warnings/errors.
- Release production build (`dotnet build --no-restore -c Release`): passed, zero warnings/errors.
- JSON parsing: native-language asset, test faction configuration and mod metadata all parsed successfully (three files).
- Integrated parcel/currency/faction-lifecycle selection on Vintage Story 1.22.7: **181 passed, zero failed, zero unexecuted** (32.0 minutes). Result: `../SchreisSimpleFactionFramework.Tests/TestResults/parcel-milestone-closeout.trx`.
- Git whitespace check: passed.
- Source preservation: SHA-256 comparison of 83 production/configuration files found zero changes during closeout. No production or test source edits were made. This assessment is the only file added or edited by the closeout task.

Test selection:

```text
dotnet test ../SchreisSimpleFactionFramework.Tests --no-build --no-restore --filter "FullyQualifiedName~Parcel|FullyQualifiedName~Currency|FullyQualifiedName~FactionLifecycleScenarios"
```

The test project requires .NET 10, an installed game/API via `VINTAGE_STORY`, its existing restored packages and the tracked `Fixtures/ModConfig/factionframework.json`. Local test results are generated under the sibling test project's ignored `TestResults/` directory; a result summary is preserved here so the baseline does not depend on committing generated logs.

## Review findings and agreed resolutions

No resolution in this section is approved merely by its inclusion. Each finding will be discussed in terms of current behavior, concern, options and the chosen resolution. Agreed decisions will be recorded before production changes; feature documentation will be updated after the coordinated implementation is verified.

### MR-001: completion descriptions differ between documents

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: gifts, player-owner sales and offline seller credits exist and have dedicated implementation/test documentation. `CURRENCY.md` under "Current boundaries" still lists offline delivery and parcel sales as future integrations. `PARCEL_PURCHASES.md` still refers to other-player gifting as a later transfer case.

Concern: a reader can mistake implemented features for unfinished work and derive conflicting expectations from different documents. The supported scope is also narrower than an unrestricted offline-payment service: offline credits currently arise from parcel sales.

Options for discussion: update affected cross-references and scope summaries, and decide whether one feature/status index should govern future completion claims. No gameplay change has been selected.

Agreed resolution: correct the outdated descriptions and distinguish online-only direct currency payments from offline parcel-sale credit collection. Add one central feature-status index linking to the detailed guides. Track implementation status separately from verification status, explicitly retaining deferred manual/beta checks. This is a documentation-only resolution; gameplay remains unchanged. Apply the feature-guide corrections and create the index during the later coordinated phase, then verify the descriptions against the resulting code.

Closeout impact: does not prevent preserving the review baseline. Existing descriptions are retained for comparison, and this discrepancy is recorded rather than silently corrected before discussion.

### MR-002: declared game dependency and verification coverage differ

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `modinfo.json` declares a game dependency of `1.21.0`. Current development builds and Atlas verification use the installed Vintage Story `1.22.7` game/API. The test project targets .NET 10.

Concern: the declared dependency does not by itself prove that this baseline works on the older declared game version. A passing run on 1.22.7 is evidence only for that environment.

Options considered: establish a supported-version policy, verify the older declared target, or align metadata/tooling with the intended supported environment. The policy below was selected; the actual metadata and framework remain unchanged pending implementation.

Agreed resolution: explicitly support Vintage Story 1.22.7 for this implementation. Support for older game versions is not required. During the coordinated phase, align the game dependency declaration and compatibility documentation with the verified 1.22.7 baseline; the dependency field expresses a minimum and does not certify every newer version. Test newer versions before expanding the supported-version statement or revising the documented minimum-supported-version policy. Preserve the distinction between versions actually verified and the versions admitted by the dependency declaration. No production/runtime changes are required solely to claim backward compatibility.

Closeout impact: does not prevent a private development/review commit; supported-version claims must be settled before release.

### MR-003: expansion reuses the full wilderness workflow to obtain shared fee handling

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `ParcelBoundaryService` constructs a second `ParcelWildernessService`, configured with the separate expansion filename/label/command, to reuse loading, configuration commands, validation, cost/requirement planning, descriptions and fingerprints. The wilderness service also contains new-parcel selection/confirmation state, acquisition execution and dependencies on purchase/transfer services that expansion's fee handling does not use. The current settings and workflows remain independent, as intended.

Concern: shared fee policy is housed inside a complete acquisition workflow. This makes expansion depend on wilderness-specific responsibilities and makes the code boundary harder to understand. Future acquisition changes can require unrelated constructor/dependency changes in expansion. This is a maintainability concern, not evidence of incorrect charges or shared configuration today.

Proposed resolution for discussion: extract the existing common fee-policy configuration, validation and payment-plan preparation into a focused shared service, with separate instances/configuration for wilderness acquisition and expansion. Keep each operation's selection, permission checks, confirmation and execution in its own workflow. Preserve existing configuration filenames/schema, commands, fee calculations, once-per-batch requirements, preview invalidation and journal recovery. This extraction does not introduce treasuries, containers or a general economy framework.

Agreed resolution: proceed with the extraction described above as a behavior-preserving refactor during the coordinated phase. Wilderness and expansion retain independent settings and workflows. No fee, authorization, command, persistence or economy feature change is authorized by this extraction.

Agreed validation scope: existing acquisition/expansion cost, authority, stale-preview, rollback and restart tests continue to pass; verify that changing one operation's settings still cannot affect the other. Apply changes only during the later coordinated phase.

### MR-004: inventory application and rollback write beyond the operation's changed slots

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `CurrencyInventoryPlan.Include` snapshots carried hotbar/bag slots. `Records` and `Notify` select only entries whose encoded before/after contents differ, but `Apply` replaces every included slot with a cloned after-snapshot and `Restore` replaces every included slot with a cloned before-snapshot. Thus issuing a document or spending a coin also replaces unrelated included item stacks. In `CurrencyJournal.Execute`, the rollback flag is set before `Apply`, although `Apply` begins with validation that can reject before writing any slots.

Concern: physical write scope is broader than the journal's changed-slot evidence and notification scope. Unrelated stack replacement creates unnecessary allocations and may interfere with code retaining stack references. If inventory changes between validations or during an operation that subsequently fails, the unrestricted restore can overwrite unrelated changes. The inspection establishes the code paths, not that such interference has occurred during normal gameplay; existing scenarios passed.

Proposed resolution for discussion: retain required preparation/revalidation guards, but apply only changed entries and track which writes actually occurred. Roll back only those applied entries, with known-image checks; do not overwrite unexpected contents. A rejection before the first write must not restore inventory. Report unresolved rollback outcomes through the existing review/blocking paths rather than silently claiming restoration. Preserve payment values, denomination rules, inventory eligibility, ordinary successful outcomes and existing journal formats/replay evidence.

Agreed resolution: implement the changed-slot application, actual-write tracking and guarded rollback described above during the coordinated phase. Audit all planner callers so a validation rejection triggers no restoration and uncertain rollback is reported/blocked consistently. Include the targeted failure/interference and affected integration/restart tests below. No payment amount, denomination, inventory-scope or gameplay feature change is intended.

Agreed validation scope: add targeted failure/interference tests for untouched-slot identity/content preservation, validation rejection before the first write, partial application and an unexpected changed-slot image during rollback. Re-run affected payment, founding, promotion, parcel transaction/document and restart scenarios. This is inventory safety hardening within current functionality, not a new economy feature.

### MR-005: exact-payment search exhaustion rejects a viable payment before the change fallback

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `CurrencyMath.Select` searches for an exact denomination combination with a 100,000-step budget. If it establishes that no exact combination exists, it uses the existing highest-first overpayment/change fallback. If the search exhausts its budget first, it throws instead, preventing that fallback. The error advises consolidating currency stacks, but `CurrencyService.Prepare` already aggregates available counts by catalogue denomination; rearranging identical stacks does not change the search inputs.

Reproduction: calling the baseline compiled helper with denomination values `[20,10,1]`, available counts `[640,640,0]` and cost `9999` rejects with "Payment combination is too complex. Consolidate your currency stacks and retry." Available value is `19200`. No exact payment is possible because all held coins are multiples of ten. The existing highest-first fallback could instead deduct 500 twenty-unit coins (`10000`) and return one base-unit coin as change. `CurrencyMath.MakeChange` successfully constructs the value-one change plan for that catalogue. This diagnostic establishes the selector failure; it is not a full in-game inventory transaction or proof of space/asset availability.

Concern: a payer can have adequate value for a valid overpayment/change plan yet be rejected by the exact-search limit. The suggested remedy does not affect the denomination counts. Removing the search limit would risk excessive server work and is not recommended.

Proposed resolution for discussion: keep exact-search work bounded; when that budget is exhausted, clear the partial search result and attempt the existing highest-first overpayment/change path. Treat exact denomination choice as best-effort within the work limit. Retain full inventory-space, output-asset, authority, price and journal checks before any physical mutation. Preserve exact preference for searches completed within the budget. Correct any related user guidance; inexpensive exact-impossibility checks may reduce wasted search but do not replace the fallback rule.

Agreed resolution: implement the bounded-search fallback described above during the coordinated phase, retaining the work limit and all normal payment safeguards. Exact-search exhaustion must attempt the existing highest-first overpayment/change path rather than reject immediately. This does not authorize unbounded search or partial inventory mutation.

Agreed validation scope: add the reproduced case and a budget-exhaustion case where an exact combination exists; verify value conservation, bounds, catalogue tie order, normal exact/overpayment choices and failure without mutation when change cannot fit. Exercise affected payment/acquisition flows during the coordinated phase. No new economy payment destination is involved.

### MR-006: held-document lookup is inconsistent across parcel command reference arguments

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: the document resolver recognizes `@held` for document issuance and selected `ParcelCommands` paths (info, history, changes, selection, rename, policy and rules). Other paths, including purchases, sales, gifts, ownership assignment and boundary/assembly/subdivision operations, pass their parcel reference directly to ordinary name/ID lookup. Consequently the same token works in one command but is treated as a literal parcel name in another. An existing parcel literally named `@held` can therefore also make the meaning vary by command. The current document guide explicitly lists the limited supported commands.

Concern: a physical reference document has an inconsistent command interface, and players must remember the supported subset or copy its ID. As commands grow, scattered resolver calls make omission easy. This finding proposes an extension to the currently documented behavior, not a claim that the subset violates the original implementation agreement.

Proposed resolution for discussion: use a shared caller-aware resolver consistently in arguments that identify an existing parcel. Preserve ordinary name/ID lookups, reserve `@held` for held-document lookup in those reference positions, and fail clearly for a missing, malformed, foreign or released reference without falling back to a literal name. Existing parcels named `@held` remain addressable by stable ID; do not rename saved records. Do not interpret parcel creation/rename text, subplot IDs, faction names, offer IDs or confirmation tokens as parcel references. Outdated documents may still identify a surviving parcel; current authorization always applies.

Agreed resolution: adopt the consistent lookup behavior above during the coordinated phase. Preserve permissions, explicit confirmations and their captured parcel IDs; changing the held document must not retarget an existing preview. No new bearer rights, automatic record renames or alternate parsing of non-parcel arguments are authorized.

Agreed validation scope: exercise `@held` across read and mutation command paths, including buy-service routing and multi-parcel assembly; verify permission checks, bad-reference rejection and existing name/ID behavior. A confirmation remains bound to the parcel ID captured by its preview even if the held document later changes. Update command help and the document guide during the coordinated phase.

### MR-007: derived access refreshes invalidate otherwise unchanged parcel previews

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `ParcelService.Fingerprint` serializes the entire `ParcelRecord`. Transfers, gifts, purchases and boundary/assembly/subdivision workflows use that snapshot to reject changes after preview. It includes the derived `NativeInteractionAccess` dictionary. Faction membership/rank/relationship changes can cause reconciliation to update that dictionary without changing parcel identity, ownership, geometry, configured rules or offer price. Such an update changes the fingerprint and invalidates the existing preview. This is consistent with the current conservative whole-record guard and is not evidence of an unauthorized successful transaction.

Concern: an unrelated member gaining or losing effective access can require a player to repeat a preview, despite unchanged operation terms and unchanged authority of the acting player. Gift offers have a longer lifetime than short confirmations, increasing the opportunity for unrelated membership activity to invalidate them. Generic "parcel changed" errors do not distinguish this refresh from an owner, price or boundary change.

Options for discussion: retain whole-record invalidation and improve its explanation, or exclude derived per-player access-cache refreshes from the confirmation comparison while keeping authoritative operation terms guarded. Recommended scope for the latter is narrow: keep identity, ownership/leadership safeguards, geometry, names, configured rules, offers, policies, currency/configuration dependencies, expiry and live authorization checks. Native-protection readiness checks must still run; a stale/ambiguous native projection must not become acceptable simply because its cache is excluded from comparison.

Agreed resolution: adopt the second option above. Exclude unrelated derived per-player access-cache refreshes from confirmation equality, while retaining all authoritative terms, ownership/leadership safeguards, live authorization and native-protection readiness checks. Apply this during the coordinated phase. Add targeted scenarios showing that an unrelated member-access refresh leaves an otherwise unchanged preview usable, while loss of the caller's permission, ownership/leadership changes, changed terms and native inconsistencies still reject. Update the confirmation descriptions after implementation.

### MR-008: persisted empty parcel drafts have no direct discard workflow

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: administrator `/parcel create` immediately persists an unowned empty draft and reserves its unique name. `/parcel addsubplot cancel` removes temporary corner selection only; disconnect/restart also leaves the saved draft intact. `WholeReleaseTarget` explicitly rejects drafts, and the other record-removal path is assembly, which also requires registered parcels. There is no command to directly discard an abandoned empty draft. Continuing the draft into a registered parcel and then releasing it is possible but unnecessarily involves land/native protection just to remove an unused record.

Concern: mistaken or abandoned drafts accumulate in parcel listings and reserve names. This is a completion/administration convenience gap, not an ownership exploit or a blocker to reviewing the committed baseline.

Proposed resolution for discussion: add an administrator-only draft-discard operation (suggested syntax `/parcel discard <draftNameOrId>`, followed by confirmation). Recheck that the same record is still an empty unowned draft with no native protection or registered land before deleting it. Reject confirmed parcels and ambiguous native links; do not turn this into a force-delete or land-release shortcut. Preserve the existing deletion-without-archive policy, log the action, retain unrelated financial evidence, and invalidate selections/confirmations that reference the removed ID. Preserve names/IDs and resumability of drafts that have not been explicitly discarded.

Alternative: extend administrator whole-parcel release to handle empty drafts with explicit discard wording, rather than add a distinct command. Either choice is a small new cleanup capability and requires agreement; no automatic draft expiry is proposed.

Agreed resolution: add the separate `/parcel discard <draftNameOrId>` command and its confirmation workflow described above. Preserve the registered-parcel release behavior. Limit discard to administrators and empty unowned drafts with no native protection; do not introduce force deletion, automatic expiry, archival records or refunds. Implement in the coordinated phase with the validation below.

Agreed validation scope: administrator/ordinary-player checks, confirmation binding/expiry, a draft acquiring boundaries after preview, unexpected native markers, cancellation, persistence after restart, cleared stale selections and name reuse after discard. Integrate held lookup only where a real held reference exists; normal documents cannot be issued for drafts.

### MR-009: rollback failure classification depends on exception-message wording

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `ParcelNativeProtection.Apply` and `Remove` throw ordinary `InvalidOperationException` when both the operation and restoration fail. `ParcelService.CommitProjection`, whole-parcel release, subdivision and assembly detect that condition partly by testing whether the exception message contains the English phrase "rollback failed". They use the result to record parcel faults and block affected operations. Direct persistence-restore failures also set fault flags explicitly; this finding does not imply all fault handling relies on text.

Concern: player-facing/diagnostic wording acts as a machine-readable safety signal. Rewording or wrapping an exception during refactoring could change classification without a compile-time indication. An ordinary original error containing the same phrase can also be treated as rollback failure after native restoration succeeded. The current controlled messages match and existing tests pass, so this is a robustness issue rather than evidence that the present safeguards routinely fail.

Proposed resolution for discussion: represent failed rollback with a dedicated exception/failure type carrying the original operation error and rollback error. Catch that type to mark the same affected parcels/register as requiring review, independent of message wording. Retain readable messages and logs as diagnostics, and preserve direct persistence-failure guards and conservative blocking of uncertain outcomes. This can be scoped to parcel rollback propagation without replacing the entire mod's public result model or changing saved formats.

Agreed resolution: adopt the dedicated rollback-failure classification above in the coordinated phase. Safety decisions must use explicit failure information rather than message text, while retaining both error causes, existing blocking boundaries, diagnostics and saved formats. Verify consistent propagation through all affected parcel mutation paths and MR-004's inventory rollback handling.

Agreed validation scope: existing native/store failure, partial-write, silent-cleanup and uncertain-rollback tests continue to pass. Add checks that reworded/wrapped typed failures still trigger blocking and that an ordinary successfully restored operation is not quarantined merely because its error text contains "rollback failed". Apply changes in the coordinated phase, alongside MR-004 where inventory rollback reporting must remain consistent.

### MR-010: unowned parcel access guard trusts a permissive or missing native projection

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `ParcelService.CheckOwnerAccess` returns the native access result early for a loaded unowned parcel when no recorded rollback fault applies. Unlike its owned-parcel path, it does not independently reject an unexpected use/build grant based on the parcel's authoritative unowned status. Reconciliation reports a missing/altered native claim and blocks parcel editing, but that report alone does not set a rollback fault or stop this early access return.

Reproduction: an external temporary Atlas test created an unowned registered parcel and an ordinary non-administrator Survival visitor. Intact native protection denied build access. Setting the claim's `AllowUseEveryone` flag to true made reconciliation fail but the visitor's use query return `Granted`. Removing the native claim then made the build query return `Granted`; calling the mod's access guard explicitly also returned `Granted`, while protection status reported `blocked: Native protection is missing. Administrator review required.` The test restored the original native claim and verified successful reconciliation afterward. This queried permissions; it did not perform a block-placement or container-use action.

Evidence: `../SchreisSimpleFactionFramework.Tests/TestResults/review-unowned-access.trx`; diagnostic output `ALTERED_UNOWNED_USE=Granted` and `REMOVED_UNOWNED_BUILD=Granted; GUARD=Granted`. The temporary source/targets are outside the repository under the local Codex work directory. After the run, the normal test build was restored (zero warnings/errors), and test discovery confirmed that no external `ReviewDiagnostics.ParcelAccessReview` test remained in the normal assembly. The diagnostic intentionally asserted the observed defect; its passing result is reproduction evidence, not a claim that this behavior is safe.

Concern: the parcel register remains authoritative, but unowned land can acquire interaction/build access when its enforcement projection is altered by another mod, inconsistent data or a native-registration/removal failure. Ordinary native editing commands are already guarded; this is not evidence that an ordinary player can remove the claim through those commands. The existing missing-link scenario verified blocked parcel edits; this diagnostic additionally exercised visitor access after the mismatch.

Proposed resolution for discussion: enforce the existing unowned-parcel access policy from the valid parcel record even if native checks unexpectedly grant access. Preserve public traversal and documented native creative/administrator bypass behavior, but deny ordinary use/build/break on registered unowned parcels. Preserve denials from foreign claims and other protection systems; do not grant access by override. Keep missing/altered projections reported and their edits blocked; do not silently repair or adopt ambiguous claims as part of this fix. Drafts and actual wilderness remain outside registered-footprint protection.

Agreed resolution: implement the correction described above in the coordinated phase. Treat the valid registered parcel record as authoritative for the existing unowned access policy, retain traversal and established administrator exceptions, and preserve native inconsistency reporting/edit blocks. Add the diagnostic access cases as regressions; this agreement does not authorize force repair or protection of unrelated wilderness.

Agreed validation scope: regression cases for permissive native flags, removed/missing native claims, reconciliation before/after the fault, normal native restoration, unowned public traversal/traversable doors, ordinary interaction/build denial, existing owned rules, administrators and unrelated wilderness/foreign claims. Verify unavailable-register handling remains conservative without expanding protection to unknown wilderness. Implement during the coordinated phase after agreement.

### MR-011: direct register writes can report unchanged state after an accepted write throws

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: draft creation and unowned-purchase-offer editing validate a candidate, call `Store(candidate)` and activate it in memory only after that call returns. If the save accepts the bytes and then throws, these paths return a failure/unchanged message without restoring the previous stored register. The active in-memory register remains old, but a reload reads the changed candidate. In contrast, existing ledger and native-projection commit paths attempt to restore the previous register after an exception and record a fault when restoration fails. Initial legacy native-link migration also invokes its persistence callback directly and needs auditing for the same store/activation contract.

Reproduction: an external temporary Atlas test used a one-shot Harmony postfix on the real save API's `StoreData` to throw only after accepting parcel-register bytes. Creating an empty draft returned failure with null output and zero live records, while the stored register contained the draft; reloading activated it. Enabling a previously disabled free acquisition offer returned failure and left live `Enabled=false`, while the stored record had `Enabled=true`; reloading activated that offer. No buyer was charged and no purchase was performed. The test removed its hook and restored the original world/native state in `finally`.

Evidence: `../SchreisSimpleFactionFramework.Tests/TestResults/review-parcel-persistence.trx`; diagnostic lines `DRAFT_RESULT=False; LIVE_COUNT=0; STORED_COUNT=1`, `DRAFT_AFTER_RELOAD=1`, `OFFER_RESULT=False; LIVE_ENABLED=False; STORED_ENABLED=True`, and `OFFER_AFTER_RELOAD_ENABLED=True`. Source and MSBuild import remained outside the repository under the local Codex work directory. The normal test build/discovery is restored after the diagnostic; its passing result records the observed defect rather than declaring the behavior correct.

Concern: administrators can be told a mutation failed or left an offer unchanged while a reload applies it. This also creates inconsistent commit/failure rules across mutation paths. An exception alone must not be treated as proof that storage was untouched. This does not establish universal crash consistency or a specific production I/O failure mechanism.

Proposed resolution for discussion: give parcel-register mutations a consistent save/activation contract. Capture the previous known-good register, activate the candidate only after confirmed success, and attempt to restore the prior register on a failed write. If restoration cannot be established, block further affected register mutations/payments and report an uncertain outcome requiring administrator review; do not claim "unchanged." Reuse focused commit/restore handling across direct writes and native-linked operations without changing the ordering required by native rollback or moving seller credits out of their coordinated world snapshot. Audit draft creation, offer edits, legacy linking and other direct mutation callers. Preserve saved IDs/schema, normal prices/commands and existing conservative financial recovery.

Agreed resolution: apply the consistent save-and-restore contract above to parcel-register mutations in the coordinated phase. Retain known-good state, conservative uncertainty blocking and existing native/financial coordination. A failed save must not be reported as "unchanged" unless restoration is established. Include the approved discard operation and regression cases below; no universal cross-file crash atomicity is implied.

Agreed validation scope: before-write and after-write exceptions, successful restoration, failed restoration, no false-success/false-unchanged reporting, reload consistency and legacy linking/native state. Cover relevant draft, offer, ownership and ledger paths during the coordinated phase. Include the new MR-008 discard operation in the same persistence rules. Broader faction-save failure semantics should be assessed separately before claiming this contract covers all mod systems.

### MR-012: founding can refund after an accepted faction write and recovery misses the contradictory marker

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `FactionService.SaveAndActivate` catches a faction-register save exception and returns failure without restoring the prior stored data or distinguishing an uncertain write. `CurrencyJournal.Execute` checks ambiguous world outcomes for parcel actions but not founding before refunding on action failure. The creation workflow also treats a failed result as grounds to clean up the newly created native group. Founding recovery verifies a committed journal against its world marker, but lacks the reverse check used by sale/payout recovery: a rolled-back journal with a completed founding marker is not rejected. `HasCompletedFoundingTransaction` also returns false when faction data is unavailable, so callers must not treat it as negative proof without checking availability.

Reproduction: an external temporary Atlas scenario invoked the real `/faction create` workflow with a founding currency cost and the existing consumed-item requirement. A one-shot Harmony postfix threw after `StoreData` accepted a faction register containing the new faction. The player's starting ten coin items were restored and the live faction list stayed empty, while stored data contained the faction plus its completed-founding marker and the journal said `rolledback`. After reloading faction data and the journal, the faction record loaded and `EnsureReady` accepted the journal without review; the wallet still held ten items. Native group cleanup may already have occurred; this does not establish that a fully operational faction survives a real process restart.

Evidence: `../SchreisSimpleFactionFramework.Tests/TestResults/review-founding-persistence.trx`; diagnostic lines `FOUNDING_WALLET=10; LIVE_FACTIONS=0; STORED_FACTIONS=1; JOURNAL=rolledback` and `FOUNDING_RELOADED=True; MARKER=True; JOURNAL=rolledback; RECOVERY_ACCEPTED=True; WALLET=10`. Hook/source/import stayed outside the repository; the scenario removed the hook and restored original faction data in `finally`. The normal test assembly/discovery is restored after the run. Its passing diagnostic result reproduces the defect; it is not a safe-behavior regression result. This simulated API acceptance followed by an exception and a service reload, not a power-loss test.

Concern: founding failure can leave world and payment evidence contradictory, followed by an independent refund and possibly group removal. Later reconciliation cannot safely infer the intended outcome just from the failed response or an advanced player receipt. Existing before-write-failure and prepared-action tests do not cover this accepted-write exception/reverse-marker case.

Proposed resolution for discussion: extend the agreed known-good-state/restoration/uncertainty contract to faction commits, preserving faction schema, audit and external-change validation. Refund requirements/currency and remove a newly created native group only after a failed founding is known not to be committed or its prior world state has been restored. If the outcome is uncertain, preserve evidence, block affected actions/payments and report recovery required instead of treating it as an ordinary rejected founding. Check founding outcomes through faction-specific world evidence, not parcel markers. Add recovery checks for rolled-back founding journals with completion markers, unavailable faction evidence and prepared founding with contradictory advanced receipts; require review instead of guessing, refunding or charging automatically. Retain normal refunds/group cleanup for confirmed failures and normal completion for successful founding.

Agreed resolution: implement both corrections above in the coordinated phase. Apply the known-good-state/restoration/uncertainty contract to faction commits and add the missing founding evidence/recovery checks. Do not independently refund or delete a new native group while founding outcome is uncertain. Preserve normal confirmed-failure cleanup and successful founding behavior, saved identifiers and audit/replay evidence.

Agreed validation scope: real-command before/after-write failures, successful/failed world restoration, inventory/journal receipts, unavailable faction data, reverse marker contradictions, reload/restart and native group cleanup ordering. Reuse MR-004/MR-009's explicit rollback/outcome reporting where appropriate without merging faction/parcel registers or claiming universal cross-system atomicity. Implement in the coordinated phase after agreement.

### MR-013: direct-payment previews survive payer disconnects unlike parcel previews

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `CurrencyCommands` keeps a payment preview bound to payer UID, recipient UID, catalogue fingerprint and a 60-second expiry. A new payment preview prunes expired entries and replaces the payer's old preview; successful confirmation removes the token. There is no payer-disconnect handler. The same payer can disconnect, reconnect with the same UID and confirm the old token before expiry, provided all current payment checks still pass. Parcel purchase/sale/boundary workflows clear the departing actor's temporary previews/selections.

Reproduction: an external temporary Atlas scenario gave a payer ten one-unit coin items, previewed a three-unit payment, disconnected/rejoined the payer and confirmed the original token. The same UID was retained; the payer ended with seven items, the online recipient with three, and exactly one committed journal entry was created. Evidence: `../SchreisSimpleFactionFramework.Tests/TestResults/review-payment-preview.trx`; output `PAYMENT_OLD_PREVIEW_AFTER_RECONNECT=Accepted; SAME_UID=True; PAYER=7; RECIPIENT=3`. The normal test build/discovery is restored after the diagnostic. This confirms current lifecycle behavior, not a missing authorization check.

Concern: short-lived confirmations have different session-cancellation semantics depending on whether they are for a parcel operation or a direct payment. Players may expect disconnecting to cancel all outgoing payment previews. Keeping the token valid through a brief network interruption is also a defensible policy if documented; this is an explicit usability choice rather than an access-control fix.

Proposed resolution for discussion: cancel outgoing direct-payment previews when the payer disconnects, preserving the 60-second timeout, latest-preview-per-payer behavior, recipient-online requirement and all current affordability/catalogue/identity checks. Clear temporary state on command-service disposal and unsubscribe its new disconnect handler via the composition root. Do not cancel unrelated incoming credits or offline parcel-sale settlements. An alternative is to retain the reconnect-tolerant policy and document the difference; no choice has been approved yet.

Agreed resolution: adopt cancellation on payer disconnect, as recommended, during the coordinated phase. Require a fresh direct-payment preview after reconnecting. Retain pending seller credits, completed transactions, existing payment guards and expiry/replacement rules; add lifecycle/disposal cleanup and the regression cases below. This is a security-conscious consistency policy, not a claim that the baseline allowed unauthorized payment.

Agreed validation scope: an original token fails after payer reconnect without moving funds; a new preview succeeds, other players cannot consume the token, ordinary online confirmation remains single-use, expiry/replacement work, and disposal/handler cleanup is correct. Implement only in the coordinated phase after agreement.

### MR-014: a caller without player identity matches null transaction fields in ledger visibility

Status: implemented in the coordinated batch on 2026-10-26; validation is complete. See the completion summary for the resulting behavior and evidence.

Current behavior: `CurrencyLedgerService.Inspect` sets `uid = caller.Player?.PlayerUID` and grants journal visibility through several UID equalities, including `t.RecipientUid == uid` and `t.CreditPlan?.RecipientUid == uid`. A non-player caller has null UID. Missing recipient/credit-plan fields can therefore compare equal to that missing identity. The ledger command requires chat privilege but has no independent identity-or-administrator guard. The caller need not possess `controlserver` for these null matches to occur.

Reproduction: an external temporary Atlas scenario made a real three-unit payment between two ordinary players and confirmed that an unrelated ordinary player could not inspect it. A non-player caller of type `Unknown` with only `chat` privilege, no attached player and no `controlserver` then successfully listed and inspected that payment, including both participants' UIDs. Calling the registered `/currency ledger <transactionId>` through the command API also returned success and the private details. A privileged console caller retained access as intended. Evidence: `../SchreisSimpleFactionFramework.Tests/TestResults/review-ledger-identity.trx`; output `NONPLAYER_LEDGER_SERVICE=Allowed; ADMIN=False; IDENTIFIED_PLAYER=False; PRIVATE_PAYMENT_DETAIL=True` and `NONPLAYER_LEDGER_COMMAND=Success; PRIVATE_PAYMENT_DETAIL=True`. The external source/import was removed from the normal test build and discovery afterward.

Concern: missing identity is being treated as a matching transaction participant. This concerns non-player/API command sources, not a demonstrated ordinary-player impersonation route or unauthorized withdrawal. It violates the intended own-transactions-or-administrator policy and is relevant before introducing additional non-player economy actors. The diagnostic establishes disclosure through a supported command/API invocation, not exploitation by a normal chat client.

Proposed resolution for discussion: require explicit `controlserver` authorization for unrestricted inspection; otherwise require a nonempty real player UID before reading/filtering any ledger data. Match participant fields only against that known identity; absent fields must never grant access. Deny unidentified non-administrator callers clearly. Preserve participant inspection, privileged console access and buyer/seller visibility through valid credit links, including the existing journal-only diagnostics when world credit data is unavailable. Do not grant blanket administrator access merely because the caller reports a console/non-player type.

Agreed resolution: implement the identity-or-administrator guard above in the coordinated phase. A missing identity or transaction field never establishes participant access. Preserve legitimate participant and privileged administrator/console views, including fallback diagnostics, and add the authorization regressions below. No broader inspection or payment authority is granted.

Agreed validation scope: chat-only non-player callers cannot list or inspect transactions; unrelated ordinary players remain denied; payer/recipient and sale buyer/seller retain their own views; privileged console/administrators retain full views; journal-only fallback enforces the same identity rule. Verify no access to payment mutations is introduced. Implement in the coordinated phase after agreement.

## Coordinated implementation plan for the agreed findings

At the end of the read-only review, MR-001 through MR-014 each had an agreed resolution and production remained unchanged. The user then authorized the coordinated batch. The implementation order below records that agreed plan; the completion summary above records its execution. Any new gameplay decision still requires individual discussion rather than extending scope silently.

Implementation order:

1. Correct authorization/protection boundaries: MR-010's authoritative unowned protection and MR-014's ledger identity guard, with their reproduced cases converted into regression tests.
2. Establish safe failure propagation and inventory write accounting: MR-009's explicit rollback-failure classification and MR-004's changed-slot/actual-write/known-image restoration handling. Audit all inventory-planner callers, including founding, promotion, payments and documents.
3. Apply consistent persistence and financial outcome handling: MR-011 for the parcel register and MR-012 for faction commits/founding journals and native-group cleanup. Preserve record IDs, schema, marker retention, journal formats and native/world coordination; test known failure separately from unresolved outcome.
4. Correct payment selection and session lifecycle: MR-005's bounded exact-search fallback and MR-013's payer-disconnect preview cancellation.
5. Extract shared fee policy without changing behavior: MR-003, retaining distinct wilderness/expansion settings, workflows and commands.
6. Apply the agreed command/usability changes: MR-006's shared held-reference resolution, MR-007's comparison of authoritative terms independently of derived per-player cache refreshes, and MR-008's confirmed administrator-only draft discard. Use the persistence/rollback safeguards established above.
7. Align metadata and feature documentation: MR-002's verified 1.22.7 support policy and MR-001's corrected summaries plus central feature-status index. Mark implemented behavior separately from verification coverage and deferred manual/beta checks. Document the verified resulting code, not merely this plan.

Verification approach: add focused regressions around each reproduced defect and agreed behavior, run the affected integration/restart scenarios as changes are made, then run a combined regression selection covering all changed systems after the batch is complete. Retest faction/rank/membership/promotion behavior affected by shared persistence/planner changes as well as parcel and currency behavior. Preserve the user's deferred manual/beta checks and explicit older-version non-support decision. Use small reviewable edits within the coordinated phase; do not mix treasury, taxation, payment-container or diplomacy implementation into this batch.

## Decisions already agreed for the next phase

- Pause new feature development after this closeout.
- The user makes the baseline commit before further review/refactoring work.
- Present findings individually, with current behavior, concern, alternatives and recommendation.
- Record agreed resolutions; implement them together in a later coordinated phase with focused validation throughout.
- Update feature documentation to match the verified resolved code afterward.
- Design economy as a separate feature area before adding treasuries/taxation. A container holding currency and accepting/making payments is a desired requirement, not an approved stock/accounting implementation.

## Baseline commit contents

Use the repository root (the parent directory containing both the mod and test projects) when reviewing pending files. The existing parent commit observed at closeout was `43a0b65` (`Add project files.`). This report does not create, stage or amend a commit.

Include:

- All intended modified mod source files, including the existing faction/currency integration changes.
- All new `Parcel*.cs`, `Economy/Currency/CurrencyAmountFormatter.cs`, `Economy/CurrencyLedgerRecords.cs`, `Economy/CurrencyLedgerService.cs` and `Factions/FactionParcelPolicies.cs` files.
- All new parcel/formatter/ledger validation test source files in `SchreisSimpleFactionFramework.Tests/`.
- The parcel guides, modified `CURRENCY.md` and this assessment. The tracked test project, fixture, solution and existing source files remain part of the baseline.

At the final readiness check there were 13 modified tracked files and 74 untracked additions, including this assessment. Nothing was staged. The source and test additions are currently untracked; a commit containing only already-tracked modifications would omit most of the parcel implementation.

Build outputs, dependency caches, test results, local working files and IDE state are ignored. No DLL/PDB/TRX files or game database files were found among tracked files in the commit-readiness check. Preserve the existing exclusions; generated test worlds and local outputs are not baseline source.
