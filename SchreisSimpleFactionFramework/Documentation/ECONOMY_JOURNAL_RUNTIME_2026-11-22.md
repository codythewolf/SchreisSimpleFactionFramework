# Economy journal runtime and ledger adapters — 2026-11-22

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

## Result and activation boundary

The replacement now has an explicit server-lifetime host, a real caller/permission policy and native currency planning for ledger payments. It remains **inactive**: `FactionFrameworkModSystem` does not construct `JournalRuntime`; commands, billing, inventory, parcels and Coffers still use the existing economy. There are no new commands, configuration keys, migration or automatic reset.

This is the next phase after [archive export and native-page retirement](ECONOMY_JOURNAL_ARCHIVING_2026-11-22.md). The coordinator and earlier synthetic fixtures remain useful lower-level coverage; they should not be mistaken for gameplay activation.

## Host lifetime and maintenance

`Economy/Journal/JournalRuntime.cs` owns the buffer, coordinator, policy, adapter, tick listener and save listeners. An explicit constructor subscribes to save-game loading; tests may also call `Load` after their scratch world has loaded. Disposal unregisters those resources without forcing a save.

The internal options default to fresh initialization disabled, a checkpoint threshold of 64 journal pages, a 100 ms listener, automatic archives enabled, 30 real days of retention and 256 transactions per archive batch. They are code-level trial settings, not exposed server configuration. Each checkpoint pulse performs one writer step. A fresh two-stage payment first checks capacity for both commits; insufficient capacity starts checkpoint work and asks for the unchanged request to be retried before opening the payment.

Archive checks checkpoint outstanding journal work first, then perform one bounded archive operation. Empty checks wait a day; a nonempty batch schedules another check after a minute. Native retirement is prepared immediately before normal save publication, protecting both retained roots and respecting the existing cleanup bounds. Maintenance failures retain evidence and back off rather than logging every listener tick. Synchronous audit callbacks cancel a queued retirement plan and prevent maintenance during enumeration; asynchronous or escaping lazy audit results are rejected.

Durability remains the normal world-save boundary. An accepted in-memory payment is not a separately fsynced disk transaction. There is no new large-scale runtime scheduling benchmark in this phase.

## Startup safeguards

- Refuse to run alongside the active legacy economy writer, including a later write-time check.
- Require explicit fresh-world initialization when no journal root exists.
- Refuse fresh initialization when framework faction/parcel data or current-world recovery/archive evidence exists, including corrupt data. No old data is interpreted as an empty balance.
- Open and validate existing journal/checkpoint data, native coin templates and accepted catalogue values.
- Refuse a configured catalogue that differs from the accepted world catalogue; catalogue-change recovery is not yet adapted.
- Refuse unresolved feature/provider work outside the implemented ledger scope. Replay itself uses recorded outcomes and never invokes an external mutation.
- Require owning-server-thread access and block writes if native publication is uncertain.

The fresh-world gate is deliberately conservative. A later all-path startup cutover must establish service ordering; this host must not be enabled beside the old writer to experiment on an existing world.

## Real authorization and currency planning

`JournalLedgerPolicy` binds the actual `Caller` only for a synchronous operation on its server thread. An actor string such as `server` cannot grant authority. Personal payments require their owner; faction payments require the existing direct-rank `LedgerPay` permission or Leader/server-administrator authority. Existing pending-removal and ownership-recovery checks remain relevant. New administrative issuance/freeze requests require server administration.

The policy validates request data and exact permitted event shapes. It independently rebuilds the proposed currency movement and compares its complete result, including coin identities, versions and balanced postings. A different catalogue entry of equal value is not accepted merely because the totals match. Unknown actions and external provider evidence are rejected.

`JournalCurrencyPlanner` reuses native stack construction, attribute matching, stored stack encoding, `CurrencyMath.Select` and `CurrencyMath.MakeChange`. It validates stored templates and values, respects exact reservations, uses higher denominations first and retains catalogue order for equal denominations. Explicit ledger payments generate the recipient's equivalent currency and source change, matching the existing payment behavior; they do not promise preservation of deposited attributes through a payment/change operation. There is no live player-inventory mutation here.

Two small shared extractions keep the active and replacement paths aligned: `EconomyAuthorization` holds the existing owner/direct-rank checks, and `CurrencyService.CreateStack(world, item)` holds the existing native output factory. The existing service delegates to these helpers without changing its intended behavior.

## Ledger adapter operations

These are internal methods, **not player commands**:

| Operation | Function |
| --- | --- |
| `Register` | Record a ledger and its owner after authorization. |
| `Freeze` | Record an administrator's freeze/unfreeze and reason. |
| `Issue` | Record explicit administrator issuance through balanced system/ledger postings, with a reason. Reserved ledgers are excluded. |
| `Pay` | Open an immutable payment intent, then record its deterministic funding attempt. |
| `RetryPayment` | Attempt an existing unfunded ledger payment using a new request ID. |

A payment has an opening receipt and a separate attempt receipt. A normal preparation failure, such as insufficient funds or a frozen ledger, records a rejected attempt and leaves the intent unfunded. It does not waive the charge. Repeating the same request returns its previous outcome without a second debit; a deliberate retry needs a new ID. A previously rejected request stays rejected even if a later request successfully settles the payment. Publication/I/O uncertainty is not converted into an ordinary rejected preparation.

## Verification

Validation targets the installed Vintage Story **1.22.7** engine and **1.22.0** API assemblies on .NET 10. Atlas uses isolated scratch worlds. The full isolated journal run passed **170/170**, with no failures or skipped cases, including 15 new runtime cases and two actual runtime server restarts. Production and both test projects build with zero warnings/errors. Final counts and binary/source fingerprints are recorded in [the verification record](Profiling/2026-11-22-journal-runtime.json).

New cases cover native coin/change selection, direct faction authorization and revocation, caller forgery, same-value wrong-entry plans, duplicate and changed-input requests, explicit retries, page-capacity admission, maintenance/audit/disposal, fresh-world refusal, corrupt prior data, archive evidence, unsupported provider work and accepted-catalogue mismatch. Three ordered restart stages verify balances and receipts over two actual server restarts. An active-mod compatibility case separately verifies that the host refuses the legacy writer before creating a journal root.

The targeted active-mod run passed **14/14**: the legacy-writer guard, eleven faction authorization cases and two existing economy scenarios covering native deposit/withdrawal, offline recipient payments, inventory capacity and independent direct-rank rights. Production DLL hashes match the isolated journal and active-mod test copies. Initial fixture-only failures from overlong synthetic player names were corrected before the passing runs.

This is server/API verification. It does not validate connected-client Coffer rendering or new commands, and the full active-mod gameplay suite was not repeated. The targeted existing economy/authorization cases protect the two shared helper extractions.

## Still required before activation

Inventory debit/credit evidence and recovery; parcel/domain receipts and compensation; tax/billing/held-delivery integration; Coffer synchronization; catalogue edits; dissolution; administrator review/refund adapters; and a coordinated single-writer cutover remain. Core record types for some of these already exist, but this ledger policy intentionally does not authorize them. In particular, an unfunded intent is not automatically retried by the maintenance listener.

The next implementation should adapt the inventory/provider boundary and prove its interrupted-operation recovery before wiring gameplay to the new host. No Git commit is made by this phase.
