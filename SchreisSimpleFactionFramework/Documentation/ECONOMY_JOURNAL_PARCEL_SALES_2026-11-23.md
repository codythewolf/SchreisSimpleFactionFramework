# Economy journal parcel-sale adapter — 2026-11-23

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

## Scope and activation

This stage implements **listed sales of owned parcels** in the inactive replacement economy. It covers inventory-funded and ledger-funded purchases, the ownership change, seller settlement, failed-transfer refunds and recovery. It is the first parcel/domain adapter, not the completed migration of every parcel operation.

`JournalRuntimeOptions.ParcelAdapters` is an internal opt-in, disabled by default. It requires the native inventory/recovery adapter, at least seven staging pages and a loaded `ParcelService`. Normal mod startup still constructs the existing economy. Existing `/parcel buy`, sale, gift and administrator commands continue using their existing services. There are no new chat commands, configuration keys or migration, and no Git commit is made.

Administrator-listed unowned purchases with item conditions, wilderness acquisition, expansion, other conditional acquisition requirements, catalogue changes, dissolution and billing remain future adapters. The eventual gameplay switch must cover those paths together. The two economy writers cannot run simultaneously.

## Responsibilities

| Component | Responsibility |
| --- | --- |
| `JournalParcelAdapter` | Preview/confirmation, funding stages, seller delivery, linked refunds, login/periodic recovery and duplicate handling. |
| `JournalParcelPolicy` | Bind the actual caller and accepted business input to permitted events, shared currency plans and verified receipts. |
| `JournalParcelDomain` | Validate the current parcel agreement and establish the ownership outcome through `ParcelService`. It does not mutate balances. |
| `ParcelService` | Persist ownership, copied recipient policy, tax-responsibility changes and native protection, together with an ownership receipt. |
| Existing journal/coordinator | Own the sole authoritative financial record, reservations, collected/held/delivered/refunded amounts and checked replay. |
| Existing inventory provider | Apply native slot changes and retain independent persistent player/evidence receipts. |

The replacement sale does not create the old `CurrencyCredit` or legacy inventory-sale journal. Its parcel receipt stores the world, request ID, accepted-order hash and domain outcome; it has no currency balances or independent payment status.

## Preview and authority

A preview lasts 60 real seconds and binds its buyer, parcel/listing IDs, price/currency, payment source, receiving owner, current recipient access identity, copied default policy, tax disclosure and accepted catalogue. Parcel/policy fingerprints are stored as hashes; the financial record does not duplicate the parcel's entire historical document. Confirmation validates them again before funding, and the domain action checks the current agreement before changing ownership.

Personal purchases are for the invoking player. Faction purchases require that faction's current available Leader, preserving the existing sale rule. Choosing a funding ledger independently requires its direct `Pay` authority. Permission is checked again on confirmation. A server actor string cannot substitute for a bound caller. New purchases require a playing buyer; later recovery uses the original recorded participant or a server administrator.

## Ledger-funded purchases

The opening transaction records a conditional payment, an exact coin reservation and a prepared ownership action. The buyer's ledger balance is initially unchanged, but other payments cannot consume the reserved coins.

`FundingReservation.Change` explicitly binds any overpayment implied by whole-coin selection. For a 32-unit coin buying a 13-unit parcel, 32 units of exact coins are protected and 19 units of change are recorded; the assessed/reserved charge remains 13. After ownership is proven, collection removes the selected coins, returns the bound change and moves the net 13 into the transaction's held funds. Currency selection and change use the existing shared denomination rules.

Collection uses current account versions and exact reserved identities, rather than restoring a complete old ledger snapshot. Spending other unreserved coins while the purchase is pending is preserved. Before ownership completes, failure releases the reservation without replacing the original stored coins. Existing exact-value reservations retain their previous validation; unexplained excess reservation value is still rejected.

## Inventory-funded purchases and refunds

The shared native planner prepares the buyer's carried payment and change. An accepted inventory intent and completed native debit receipt establish the transaction's held funds. The parcel action then attempts the ownership change.

Successful ownership permits delivery of the held amount to the seller's ledger. A failed ownership action requires a durable `NotCompleted` receipt before refunding. Inventory refunds are linked refund transactions that debit the original transaction's existing held funds and insert equivalent currency value into the original buyer's carried inventory. They never issue an arbitrary adjustment or erase gross payment history.

If refund coins cannot fit or the buyer is offline, the existing funds remain held. A refund applied to native inventory before its financial settlement is recorded can resume from the persistent receipt without crediting the buyer twice. Initial unavailable funding is rejected before changing land or deducting money.

## Ownership receipts and recovery

The optional parcel-register receipt collection is omitted when unused. A prepared receipt binds the accepted world and order hash. Successful ownership writes its completed receipt in the same candidate register as the ownership history/completion marker, cleared old rights, copied recipient policy and transferred tax responsibility. Existing native projection/rollback checks still govern that commit.

Recovery reads this receipt rather than assuming that a returned exception means failure. A completed ownership receipt resumes collection/seller settlement. A prepared action with no completed ownership receipt is explicitly fenced as not completed; it is not blindly executed again after restart. This allows reservation release or a refund while preventing a late invocation from transferring the land afterward. Rollback uncertainty, missing required receipts, orphan evidence and inconsistent hashes block normal recovery/startup instead of reconstructing balances or inventing success.

Receipts survive later ownership changes and remain valid for the original sale. Seller settlement does not require the land still to have its original buyer. Proven inventory funding can settle with both players offline; reconciliation that still needs an unsettled native player receipt waits for that player.

A seller ledger is created lazily if necessary, through an audited journal registration bound to the accepted creditor. After proven ownership, the recorded player UID is sufficient even when the offline native player-data cache lacks that entry. This does not create a native player account, reopen a closed ledger or bypass faction recovery checks. Frozen/closed destinations retain held proceeds until delivery is possible or administrator resolution is provided.

The host processes bounded pending work and retries at minute intervals; player login also reconciles relevant native receipts. Domain and provider evidence remain retained in this phase. Archive/retirement support for these records is a later activation requirement.

## Internal entry points

These are server adapter methods, **not chat commands**:

| Method | Arguments | Result |
| --- | --- | --- |
| `Preview` | Actual caller, parcel name/ID, receiving player/faction `Party`, source ledger ID or `null` for carried inventory, UTC time | Bound quote with confirmation token and expiry. |
| `Confirm` | Actual caller, token, UTC time | Opens and attempts the sale; a repeated token returns its existing outcome. |
| `Resume` | Recorded buyer or administrator caller, transaction ID, UTC time | Reconciles accepted work; it does not create a new purchase agreement. |

Results distinguish completed, reserved, held, refunded, cancelled and review states, with an explanatory detail when an operation cannot finish.

## Verification

The final complete isolated journal regression passed **239/239**, with no failures or skipped cases. It includes all **19 new parcel cases**, the earlier inventory/Coffer/ledger tests, contract/reducer checks, checkpoint/replay, refund, archive/retirement and profiling fixtures. Production and both test projects build in Release with no warnings or errors; their production DLL copies match. Engine/API baseline: Vintage Story 1.22.7 / API 1.22.0, .NET 10.

The focused suite contains 19 cases: twelve native scenarios, four reservation/checkpoint assertions and three ordered stages across two actual server restarts. It exercises real native claims and player inventories, the production caller policy/planner/provider, late listing changes, independent funding permissions, concurrent unreserved spending, offline seller settlement, missing ownership evidence, frozen proceeds, full refunds, applied refund recovery and duplicate confirmations after later ownership changes. Controlled stop boundaries simulate interruption around ownership receipts; they do not claim abrupt power-loss testing.

Initial runs found and corrected the new seller-ledger registration origin, an unnecessary dependency on online native inventories during proven settlement, and the offline player-cache dependency. Those earlier failing runs remain diagnostic evidence rather than passing verification. The final focused run passed **19/19**.

The expanded active-mod compatibility run passed **60/60**, with no failures or skipped cases. It covers existing parcel sales and their restarts, unowned purchases, gifts, administrator ownership changes/restarts, native rollback behavior, and the prior ledger/Coffer/authorization compatibility checks. It uses the same production DLL as the 239-case journal run. The [verification record](Profiling/2026-11-23-journal-parcel-sales.json) preserves exact case names, report paths/hashes and DLL hashes.

No new connected-client purchase UI, sustained multiplayer sale benchmark, complete active-mod gameplay regression or coordinated runtime activation is claimed. All new operations run in isolated scratch worlds; normal saves/configuration are untouched.
