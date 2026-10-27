# Parcel milestone: closeout and review baseline

Assessment date: 2026-10-26 (America/Vancouver).

This document records the state to preserve before the agreed code review. It does not change gameplay or resolve the findings below. Production code stays unchanged during closeout. The user will make the baseline commit, then findings will be discussed individually before a coordinated implementation/refactoring phase.

## Closeout status

Ready for the user's baseline commit. Scope assessment and integrated verification are complete: no blocking implementation gap was found, and no additional feature implementation has been identified as necessary to make the current parcel lifecycle reviewable. All 181 selected tests passed. This is a development/review baseline, not a release or a claim that the subsequent architectural review has already been completed. The two findings below remain open for individual discussion after the commit.

## Agreed scope and implementation evidence

| Area | Current implementation | Automated evidence in the test project |
|---|---|---|
| Record and geometry foundation | Stable parcel/subplot IDs, computed inclusive X/Z area, full-height projection, connected rectangular subplots, holes, overlap checks, saved drafts, in-game dates, spawn-relative display. `ParcelRecords.cs`, `ParcelService.cs`, `ParcelCommands.cs`. | `ParcelGeometryTests`, `ParcelScenarios`, `ParcelRestartScenarios`. |
| Native protection | Managed ownerless native claims, per-player resolved access, guarded native edits, reconciliation, mismatch detection and compensating rollback. `ParcelNativeProtection.cs`, `ParcelNativeClaimCommandGuard.cs`. | `ParcelProtectionScenarios`; rollback/projection coverage in operation-specific classes. |
| Ownership | Player/faction identity, shared transfer execution, ownership history, cleared old access, copied recipient defaults, leadership access refresh and dissolution safeguards. `ParcelTransferService.cs`, ownership methods in `ParcelService.cs`. | `ParcelOwnershipScenarios`, `ParcelOwnershipRestartScenarios`. |
| Rules and reusable faction policies | Independent applied copies, explicit refresh, exact/minimum rank selectors, interaction specificity, direct-member management, hierarchy/affiliation/player interaction and dormant faction rules on personal parcels. `ParcelPolicies.cs`, `ParcelPolicyService.cs`, `FactionParcelPolicies.cs`, `ParcelRelationshipContext.cs`. | `ParcelPolicyRuleTests`, `ParcelPolicyScenarios`, `ParcelPolicyRestartScenarios`, `ParcelRelationshipRuleTests`, `ParcelRelationshipScenarios`, `ParcelRelationshipRestartScenarios`. |
| Acquisition | Administrator-listed unowned offers and independent server-configured wilderness acquisition; consumed/retained items, fixed and per-area currency fees, preview/confirmation and payment recovery. `ParcelPurchaseService.cs`, `ParcelWildernessService.cs`, `ParcelWildernessConfig.cs`, `ParcelWildernessRegistration.cs`. | `ParcelOfferValidationTests`, `ParcelPurchaseScenarios`, `ParcelPurchaseRestartScenarios`, `ParcelWildernessCostTests`, `ParcelWildernessScenarios`, `ParcelWildernessRestartScenarios`. |
| Expansion and release | Independently configured expansion fees; whole-subplot release and whole-parcel deletion; explicit delegation, revalidation and retained financial completion evidence. `ParcelBoundaryService.cs`, `ParcelBoundaryOperations.cs`, `ParcelWholeRelease.cs`. | `ParcelBoundaryScenarios`, `ParcelBoundaryRestartScenarios`, `ParcelWholeReleaseScenarios`, `ParcelWholeReleaseRestartScenarios`. |
| Subdivision and assembly | Whole subplots move into a new same-owner parcel; same-owner assembly retains survivor rights. Identity/history, geometry validation, rollback and restart evidence are retained. `ParcelSubdivision.cs`, `ParcelSubdivisionCommands.cs`, `ParcelAssembly.cs`, `ParcelAssemblyCommands.cs`. | `ParcelSubdivisionScenarios`, `ParcelSubdivisionRestartScenarios`, `ParcelAssemblyScenarios`, `ParcelAssemblyRestartScenarios`. |
| Voluntary gifts | Owner-initiated offers, recipient acceptance, expiration, recipient authority checks and shared transfer/access reset. `ParcelGiftService.cs`. | `ParcelGiftHistoryTests`, `ParcelGiftScenarios`, `ParcelGiftRestartScenarios`. |
| Player-owner sales and settlement | Persistent listings, buyer confirmation, durable offline seller credits, whole-credit payout, current denomination resolution, audit visibility, mismatch safeguards and restart recovery. `ParcelSaleService.cs`, `CurrencyLedgerRecords.cs`, `CurrencyLedgerService.cs`, `CurrencyJournal.cs`. | `ParcelSaleScenarios`, `ParcelSaleRestartScenarios`, `CurrencyLedgerValidationTests`, currency tests/restart cases. |
| Physical reference documents | Multiple parchment copies, explicit issuance authority, held lookup, current/outdated/deleted status, no bearer rights, world identity and inventory persistence. `ParcelDocumentService.cs`. | `ParcelDocumentScenarios`, `ParcelDocumentRestartScenarios`. |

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

## Review findings awaiting individual discussion

No resolution in this section is approved merely by its inclusion. Each finding will be discussed in terms of current behavior, concern, options and the chosen resolution. Agreed decisions will be recorded before production changes; feature documentation will be updated after the coordinated implementation is verified.

### MR-001: completion descriptions differ between documents

Status: confirmed documentation mismatch; discussion pending; no changes applied.

Current behavior: gifts, player-owner sales and offline seller credits exist and have dedicated implementation/test documentation. `CURRENCY.md` under "Current boundaries" still lists offline delivery and parcel sales as future integrations. `PARCEL_PURCHASES.md` still refers to other-player gifting as a later transfer case.

Concern: a reader can mistake implemented features for unfinished work and derive conflicting expectations from different documents. The supported scope is also narrower than an unrestricted offline-payment service: offline credits currently arise from parcel sales.

Options for discussion: update affected cross-references and scope summaries, and decide whether one feature/status index should govern future completion claims. No gameplay change has been selected.

Closeout impact: does not prevent preserving the review baseline. Existing descriptions are retained for comparison, and this discrepancy is recorded rather than silently corrected before discussion.

### MR-002: declared game dependency and verification coverage differ

Status: confirmed verification gap; compatibility failure is not established; discussion pending; no changes applied.

Current behavior: `modinfo.json` declares a game dependency of `1.21.0`. Current development builds and Atlas verification use the installed Vintage Story `1.22.7` game/API. The test project targets .NET 10.

Concern: the declared dependency does not by itself prove that this baseline works on the older declared game version. A passing run on 1.22.7 is evidence only for that environment.

Options for discussion: establish a supported-version policy, verify the older declared target, or align metadata/tooling with the intended supported environment. No metadata or framework changes have been selected.

Closeout impact: does not prevent a private development/review commit; supported-version claims must be settled before release.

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
- All new `Parcel*.cs`, `CurrencyAmountFormatter.cs`, `CurrencyLedgerRecords.cs`, `CurrencyLedgerService.cs` and `FactionParcelPolicies.cs` files.
- All new parcel/formatter/ledger validation test source files in `SchreisSimpleFactionFramework.Tests/`.
- The parcel guides, modified `CURRENCY.md` and this assessment. The tracked test project, fixture, solution and existing source files remain part of the baseline.

At the final readiness check there were 13 modified tracked files and 74 untracked additions, including this assessment. Nothing was staged. The source and test additions are currently untracked; a commit containing only already-tracked modifications would omit most of the parcel implementation.

Build outputs, dependency caches, test results, local working files and IDE state are ignored. No DLL/PDB/TRX files or game database files were found among tracked files in the commit-readiness check. Preserve the existing exclusions; generated test worlds and local outputs are not baseline source.
