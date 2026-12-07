# Historical pre-commit project review

> Historical findings from the earlier parcel/upkeep review. Chronological cutoff settlement, shared previews and permission aliases have since been implemented. See the [feature index](FEATURE_STATUS.md) for current behavior and the [2026-11-21 review](PROJECT_REVIEW_2026-11-21.md) for the later historical results.

Review baseline is Vintage Story 1.22.7 with .NET 10 and Atlas 0.16.1. The review inventoried the mod sources, assets, guides, test project and package runner. The detailed runtime trace concentrated on ship-critical workflows and the changed membership, parcel, economy, calendar and influence paths. The repository-wide inventory does not imply a line-by-line audit or full-suite run.

## Corrections

| Issue | Resolution |
|---|---|
| Separation validated the proposed hierarchy against the still-current territory event stream. A legal friendly separation failed before returning a confirmation command. The same preview path serves secession. | Validate the proposed territory graph and the saved event stream against their respective states. On confirmation the existing commit path still captures the change and requires the committed event stream to replay to the saved state. |
| The separation rollback test patched the native save setter, which did not intercept the Release call. | Inject a rejected save at the mod's register boundary. The test verifies the unchanged register and native membership, then retries the same confirmation successfully. |
| A same-day faction-type reload could leave paid SoIs waiting after their membership-capacity requirement was lowered. Financial reevaluation watched the world register and parcel revision but missed edits that changed only faction-type settings. | Include the active configuration in the scheduler's cache check. Test that a paid SoI stays suspended under the old limit and reactivates after the settings change, without advancing to another day. |
| A faction tax bill funded later in the same collection pass could still show a deferral. | Record collection deferrals only for bills still unfunded at the end of the pass. Continue recording held-creditor delivery deferrals. Use one shared predicate to identify parcel charges in the mixed payment register. |
| Packaging cleared the shared `Releases` directory, including older archives. Cake's dependency graph also produced four vulnerability warnings. | Stage the package in a temporary directory and publish only the completed archive for the current version. Pin patched versions of the affected build dependencies. The isolated packaging check rebuilt the archive twice, checked required archive entries and preserved an older release. |
| The template mod class registered as a second mod system and printed sample startup messages. The manifest description was a placeholder. | Remove the unused class and translation. Supply a factual feature description. |

## Documentation discrepancies corrected

- The currency guide described treasuries, Coffers and taxes as deferred. It now links to the implemented economy and tax guides.
- The rank guide still showed migration to faction schema 8 and deferred taxes. It now records migration from 2–8 to 9 and links to the shared tax grants.
- The authority and data-model guides still identified parcel schema 2 as current or treated billing as future work. They now distinguish the schema 3 parcel register from the schema 1 authority component and document migrations from parcel schemas 1–2.
- The tax guide described SoI fees as future work. It now links to the upkeep guide, which names the configuration reload command.
- The original SoI command proposal was still headed as unimplemented. It is now labeled as historical. The implemented command guide is the reference for current syntax.

## Decisions and further refactoring

1. **Settlement when several cutoffs are caught up in one tick.** The scheduler can issue bills from several historical cutoffs before collecting once. In that case incoming revenue from a later cutoff can affect whether a faction would have been suspended at an earlier cutoff. Ordinary single-cutoff runs preserve the reviewed phase order. Decide whether catch-up should reconstruct each cutoff and its suspension effects independently, including the resulting change in later taxable coverage. That requires a multi-register change and a saved-world scenario. Deliberate calendar jumps already have their own skip rules.
2. **Public-release metadata.** The manifest still uses `Unknown` for author and `1.0.0` for version. Choose the author credit and intended public release version before publishing.
3. **Billing performance.** Profile representative worlds before changing storage. The collection loop loads deep register copies per payment, and faction saves revalidate territorial replay. Batch proven same-register updates or introduce revision-bound read views if profiling shows a bottleneck. Keep transaction identities, stale-write checks and recovery tests.
4. **Command previews.** Parcel payments, tax forgiveness, upkeep and several other workflows repeat caller/token/expiry checks. Extract preview storage and expiry handling after inventory, rights and confirmation revalidation are covered. Keep each feature's live authorization and commit logic local.
5. **Permission aliases and production diagnostics.** Review alias names and guest privileges as a gameplay decision. Keep the current individual permission grants and stored values. Review the debug command surface before public release and decide which diagnostics administrators need in the shipped mod.

A full membership-dues or upkeep restart with pending bills and real-client notebook and suspension notices remain release-verification items. Existing tests exercise other save/restart and runtime paths.

## Verification

The mod and patched Cake runner built in Release. Cake validated the asset JSON and the isolated archive test verified that rebuilding a release preserved an older archive. All **84 distinct selected checks** have passing Release outcomes across `project-review-regressions.trx`, `project-review-final.trx`, `project-review-core.trx` and `project-review-separation-release.trx`. The reports retain the initial separation failure and the initial failure to inject a rejected save. Both passed on targeted rerun after their corrections.
