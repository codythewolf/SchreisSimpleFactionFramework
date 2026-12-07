# Economy journal deposits and Coffers — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

Work began on 2026-11-22; final verification completed on 2026-11-23 (America/Whitehorse).

## Activation boundary

The inactive replacement economy now supports exact selected-stack deposits and Coffer transfers through the central journal. `JournalRuntimeOptions.CofferAdapters` is an internal opt-in, defaults to false and requires `InventoryAdapters`. The normal mod startup does not construct `JournalRuntime`. Existing commands, acquisition requirements, live ledgers and billing continue using the existing economy; no migration or new configuration keys are enabled.

`ICofferBackend` is a narrow server-side boundary for the existing physical block and packet handler. Its default implementation forwards to the existing economy. Only an explicitly loaded replacement host installs a journal backend for its world, and disposal detaches it. The window, assets, packet contracts and absence of a real persistent container inventory are preserved.

## Exact deposits and cursor transfers

`JournalInventoryAdapter.Deposit` selects the actual active hotbar stack. An omitted quantity means the whole selected stack; an explicit quantity must be positive and available. The stack must match an enabled entry in the specified currency. The captured template retains every attribute and is normalized to a one-item template; equivalent exact templates merge, while differing attributes remain separate groups.

The journal first records the deposit business input, then a specific native inventory intent. The inventory provider records the actual debit and persistent player receipt. Completed debit evidence funds the transaction's held balance; a separate journal movement credits the target ledger. No catalogue-generated replacement coin is used for this storage flow. Duplicate request IDs compare the original arguments and return the original result without consulting or charging the current selected stack again.

Coffer deposits use the native mouse slot. Withdrawals use an exact stored group, atomically reserve its funds in the transaction, and deliver the same template to the cursor or carried inventory. Virtual quantities may exceed native limits; physical withdrawals always respect actual native item/slot capacity. Left/right/wheel/shift behavior follows the existing Coffer frontend. An unsuccessful or held transfer reports its transaction ID and status, and refreshes the view.

The provider's allowed native scope now includes the player's actual owned mouse slot as well as carried inventories. It verifies ownership, exact changed-slot fingerprints, value conservation and persistent receipts. A completed deposit additionally verifies that precisely its selected template/quantity was removed. A changed or incompatible selection cannot silently become a different deposit.

## Recovery

Opening a Coffer transfer requires a live authorized session. Recovery of already accepted work does not require that session, block, location or permission to open a new transaction. Thus closing or breaking the Coffer cannot discard an already deducted payment. The original recorded participant and server recovery authority remain enforced.

An uncertain provider-file publication stops new native work and retains the evidence. After a host reload, matching player receipts establish whether the debit actually occurred. Already applied items are not removed again. A frozen deposit destination retains the existing funds in the transaction until delivery is possible. Completed receipts also prevent reconciliation from overwriting later legitimate inventory use. Initial frozen/closed destination checks reject before removing items.

This phase retains inventory roots and provider evidence rather than retiring them. Existing technical limits, including retained per-player provider operations and bounded journal/checkpoint sizes, still apply.

## Coffer assignment authority

`CofferChanged` records creation, placement, detachment and invalidation as zero-money administrative transactions. The immutable Coffer definitions are checkpointed in dedicated pages and survive replay/restart. They identify the ledger, currency, stable assignment ID, revision, invalidation state and optional location.

An active reservation remains unique per ledger/currency even when its assigned block is carried. A second location cannot activate a cloned assignment. Authorized breaking detaches the location and leaves the reservation and funds intact. Invalidation preserves the audited old record, frees its reservation, and prevents old copies from activating. Assignment changes never issue, destroy or spill currency.

Binding publishes journal authority before updating the physical block. If the block update fails, the result is a reserved, unusable assignment requiring explicit invalidation/review; no funds are changed. Physical block state and journal state must agree before access. This is a conservative failure boundary rather than an atomic native-world/block transaction.

## Sessions and scoped reads

Each Coffer permits one viewer, and each player has at most one session. Opening and every action recheck the player connection, current assignment/location, native interaction range, local land-claim access and direct ledger View permission. Deposit, Withdraw and ManageCoffers are independent permissions. Losing local access or View permission closes the session; frozen balances remain inspectable.

A view uses the immutable account's coin groups, with 54 virtual slots per page and slices of at most `int.MaxValue`. Its refresh fingerprint includes only the Coffer revision, ledger status/revision, selected currency account revision and accepted catalogue hash. Unrelated ledger activity does not cause a resend. Commands changing the selected account refresh it, and an independent 250 ms timer checks changed access without waiting for checkpoints or financial-maintenance backoff. Financial callbacks cannot recursively process another Coffer action. Session/revision checks reject stale or replayed packets; each completed or rejected click rotates the view revision.

## Commands and remaining integration

No new commands or arguments are introduced. `Bind`, `Invalidate`, exact deposits and Coffer transfer methods are internal adapter entry points exercised by scratch hosts. The existing `/ledger` and `/coffer` commands still invoke the existing economy. Coffer acquisition fees/items, domain/parcel receipts, catalogue edits, billing, dissolution, provider-history retirement and the coordinated gameplay cutover remain future adapter work.

## Verification

The final isolated journal regression passed **220/220**, with no failures or skipped cases. This includes all **11 new deposit/Coffer cases**: eight behavior/fault scenarios and three ordered stages across two actual native server restarts. It also repeats the existing contract, coordinator, provider, refund, archive, retirement and profiling checks. Release production and both test-project builds have no warnings or errors, and their production DLL copies match. Tests use Vintage Story engine 1.22.7 / API 1.22.0 and .NET 10.

The first focused run exposed two incorrect test expectations (frozen withdrawals reject; uncertain provider-file publication requires reload) and a restart-fixture directory setup issue. Those fixtures are corrected. An intermediate full run was cancelled to separate Coffer refresh from financial-maintenance pacing; the final 220-case run includes the independent native timer check. These earlier attempts are not counted as passing verification.

The final targeted active-mod regression passed **17/17**: the legacy-writer compatibility guard, eleven faction-authorization cases, two existing economy scenarios and three actual Coffer block/packet/range/claim scenarios. Their production DLL matches the one used for the 220-case journal run. The full active-mod gameplay suite is outside this phase's verification. [The verification record](Profiling/2026-11-22-journal-coffers.json) retains exact test names, report paths/hashes and DLL hashes.

The replacement's scratch servers deliberately do not stage the production mod/assets. `IJournalCofferWorld` supplies an explicit test oracle for block assignment, local access decisions and sent views; native players, cursor/carried inventories, currency planning, journal reduction, provider files, save hooks and restart recovery are production code. Separate existing active-mod tests exercise actual Coffer blocks, native range/claim protection, packets and the default backend route.

Atlas harvests worlds into new scratch directories for restart stages. The fixtures explicitly carry provider/player evidence across these directories. Build preparation creates the seed directories before Atlas resolves its data sources. Controlled publication faults and normal saves/restarts are tested; abrupt operating-system power loss is not claimed.

No new connected-client visual test, sustained multiplayer Coffer workload or complete active-mod gameplay regression is claimed by this phase. Normal saves/configuration are untouched and no Git commit is made.
