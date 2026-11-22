# Economy specification and implementation

This specification consolidates the agreed design of 2026-10-27. Implementation and executed verification are tracked separately below. Existing currency catalogue tags, coin identity/output templates, named base units and denomination ordering remain in use. See [parcel taxation](TAX_OBLIGATION_SPECIFICATION.md) for automatic ledger payments and held-fund recovery.

Parcel taxes use shared in-game billing and ledger-only automatic collection. SoI membership grace uses real time. See the [tax milestone verification](SOI_TAX_IMPLEMENTATION_REVIEW.md#parcel-taxation-verification) for evidence covering the tax integration.

Economy commit candidates copy the supplied replacement economy directly, while detaching all mutable world records. Ledger movement checks inspect current published reservation and inventory-recovery evidence without cloning the economy journal. Posted/held-tax completion checks include archived summaries without changing their proof data. Pending/posted publications, validation, world-save authority and recovery behavior remain unchanged.

See [write-preparation verification](ECONOMY_WRITE_PREPARATION_2026-11-21.md) for copy-isolation/recovery coverage, actual restarts and measured large-history improvements.

Payment replay checks use immutable transaction summaries and a captured published revision, with preparation revalidating that revision. Territorial-only consumers receive detached outbox copies, and final world publication serializes directly to UTF-8 bytes. See [scoped registry reads and encoding](ECONOMY_SCOPED_READS_ENCODING_2026-11-21.md). These refinements do not combine pending/posted publications or remove proof/size validation.

Whole-economy snapshots now use explicit deep copies of persisted fields, preserving detached records/collections, opaque coin templates, proof metadata and the legacy reset of transient archive evidence. See [explicit-copy verification](ECONOMY_EXPLICIT_COPIES_2026-11-21.md). Serialized formats and required save/size-check serialization remain unchanged.

Archive checksum verification can reuse a private witness only when every persisted receipt payload value still matches its detached verified snapshot. The witness is not serialized; cold/changed data is rehashed, and all context/structure/domain checks still run. See [proof-reuse verification](ECONOMY_ARCHIVE_PROOF_REUSE_2026-11-21.md). This does not grant trust based solely on a transaction ID or stored hash.

## Agreed behavior

- Personal, faction and administrator-controlled server ledgers hold multiple currencies. Coin groups preserve item code and complete typed attributes, with a quantity and stable group ID; individual coin objects are not persisted. Holdings are authoritative, with calculated current base-unit totals. There is no gameplay capacity limit; checked quantities, values, serialized sizes and bounded operations provide technical safeguards.
- Personal access is owner-only in ordinary gameplay. Faction Leaders/server administrators have full faction access. View, deposit, withdraw, payment and Coffer management are separately delegated through direct faction ranks. Inheritance alone grants no authority. Administrator intervention is explicit and audited.
- Deposits target the invoking player's selected hotbar stack, defaulting to its whole quantity. Withdrawals identify a stored coin group and quantity. Both preserve exact coin data and use the invoker's carried inventory. Operations are all-or-nothing, with no dropped-item fallback. Ordinary inventory stack limits apply.
- Ledger amount payments require only sender authority and explicit source selection. Known offline players and existing factions can receive funds without a Coffer. Automatic denomination selection, generated exact recipient value and generated payer change follow the existing currency rules. No silent source fallback or mixing of funds. Existing `/currency pay` remains online inventory-to-inventory.
- Identity edits migrate stored coins to the updated output template, preserving quantities. Removing a denomination converts its pre-removal value into remaining enabled denominations of the same currency. All affected holdings validate before commitment. Historical audit snapshots are retained. Disabling definitions retains stored coins for withdrawal but prevents their use for deposits/payments. Price changes revalue quantities. Catalogue/holding migrations require durable recovery evidence.
- Each ledger/currency entry may reserve one Coffer identity, including while its assigned item is carried. Acquisition is command-based initially, using configurable item requirements/optional currency cost from the invoking inventory. Newly acquired Coffers are unassigned. Crafting and final artwork are deferred.
- A Coffer is a server-authorized, paginated inventory view, not another persistent store of coins. Only one viewer may use it at a time. Commands refresh an open view. Every action rechecks authority, local protection, range, session and current holdings. Unauthorized callers get neither contents nor valid movement. Automation has no inventory endpoint. Withdrawn stacks respect ordinary limits; virtual slots support large counts within tested integer safeguards.
- Binding/placement requires Coffer-management and local build permission; use requires ledger rights and local interaction permission. Assignment uses stable IDs. Authorized breaking closes the view, marks the assignment unplaced, and drops the assigned block item. Placing it revalidates the reservation and active location. Environmental loss preserves funds; explicit invalidation allows replacement and permanently invalidates the old identity. Unbinding requires confirmation and leaves an unassigned block. Invalid/copy identities cannot establish duplicate active links.
- Server settings allow any subset of destroy/server-transfer/split dissolution policies; server transfer is the default. The Leader configures policy/percentages with audit. Preview/confirmation binds current holdings, policy/settings, leadership and eligible membership. Unresolved transactions require review; ordinary remaining funds do not block dissolution.
- Split operates separately per currency in base units. Percentages are assigned to direct-rank precedence groups, including Leader. Configured groups are excluded from the general pool. Empty groups return allocations to the general pool. Remaining full effective members, deduplicated and excluding configured direct groups, divide that pool. Initiates receive only explicit rank allocations. Percentage flooring/division remainders go to the departing Leader. An empty general pool recipient set awards that pool to the Leader. Recipients get generated denominations in personal ledgers, including offline players.
- Audited administration supports inspection, freeze/unfreeze, Coffer invalidation, evidence-based transaction recovery and explicit coin-group corrections with a reason. Ambiguous outcomes are never silently overwritten. Histories are retained.
- Automatic parcel-tax collection uses the liable owner's ledger, with no inventory fallback, overdraft or partial collection. Failed funding leaves the obligation outstanding. If funding succeeds but the creditor ledger cannot receive payment, the economy holds the funds for delivery. Manual payment allows inventory or an authorized ledger.

## Implementation phases

1. Ledger records, permissions, atomic world persistence, inventory recovery and audit.
2. Commands, online/offline ledger payments, technical safeguards and catalogue migrations.
3. Configurable faction dissolution and verified allocation previews.
4. Command acquisition and Coffer block/UI/session/link lifecycle.

## Commands

Arguments containing spaces use quotes, for example `"faction:Test Province"`. A ledger reference is `me`, `player:<knownNameOrUid>`, `faction:<nameOrId>`, `server`, or its stable ledger ID. Ledgers are created on first authorized reference. Known offline players can receive payments; unknown players cannot.

| Command | Behavior |
|---|---|
| `/ledger info <ledger> [page]` | Current holdings, values, group IDs and attribute summaries; 20 coin groups per page. |
| `/ledger deposit <ledger> <currencyTag> [quantity]` | Store the selected hotbar currency stack, or the specified quantity. |
| `/ledger withdraw <ledger> <currencyTag> <groupId> <quantity>` | Return original coin attributes to carried hotbar/bag storage. Requires space. |
| `/ledger pay <sourceLedger> <recipientLedger> <currencyTag> <baseUnits>` | Transfer value, issuing generated recipient denominations and payer change. |
| `/ledger history <ledger> [page]` | Newest transaction date first, 20 per page, including archived records; large details are abbreviated in chat. |
| `/ledger archive info` or `/ledger archive preview` | Administrator inspection of retention, eligible history, next batch size and archive directory. No history is removed. |
| `/ledger archive run` | Administrator archives one verified batch of eligible completed records, retaining operational proof in the world save. |
| `/ledger disposal <factionLedger> policy Server\|Destroy\|Split` | Leader/admin selects one server-allowed disposal policy. |
| `/ledger disposal <factionLedger> share <rankNameOrId> <percent>` | Set a direct-rank precedence group's positive percentage, up to two decimal places. Combined shares cannot exceed 100%. Equal-precedence ranks share one allocation. |
| `/ledger disposal <factionLedger> removeshare <rankNameOrId>` | Remove that precedence group's configured allocation. |
| `/ledger reconcilepayments` | Administrator reconciliation of known parcel reservation/proceeds outcomes. |
| `/ledger dissolve <factionLedger>` | Preview and issue a 60-second confirmation command. Confirmation starts ordinary faction removal and its relationship/parcel prerequisites. |
| `/coffer create` | Buy/receive an unassigned Coffer in carried inventory using server-configured requirements. |
| `/coffer bind <ledger> <currencyTag>` | Assign the Coffer being looked at. |
| `/coffer info` | Inspect the targeted Coffer's assignment after authorization. |
| `/coffer unbind` | Preview invalidating the targeted assignment and leaving an unassigned block. |
| `/coffer invalidate <ledger> <currencyTag>` | Preview invalidating a lost assignment, including one reserved by a carried item. |
| `/coffer confirm <token>` | Confirm the displayed invalidation within 60 seconds. |

Example: select 12 configured copper coins, run `/ledger deposit me crowns`, then `/ledger pay me "player:Test Player" crowns 5`. The ledger stores the remaining value; the recipient can inspect and withdraw it after reconnecting. `/currency balance` still counts physical carried coins, not stored ledger funds.

Coffer interaction opens a 9-by-6 paginated proxy view. Pick currency up onto the ordinary cursor and click a Coffer slot to deposit it. Left click withdraws up to a normal cursor stack, right click withdraws up to half the visible virtual stack, and shift click withdraws into carried inventory. Right-click deposits one coin; wheel actions transfer single coins. Shift-click deposit directly from the player's inventory is not implemented. Views refresh following command-based changes. A competing viewer is rejected until the first session closes/disconnects/leaves range or loses access. Virtual stacks split at 2,147,483,647 coins and never grant an overstacked physical withdrawal.

## Access and configuration

Faction permission names are `LedgerView`, `LedgerDeposit`, `LedgerWithdraw`, `LedgerPay`, and `ManageCoffers`. They are independent; deposit authority does not grant inspection or payment authority. Assign them through the existing `/faction rank <faction> permission <rank> <permission> true|false` command. Mandatory Initiate/Member and configured entry ranks retain their existing safeguards against administrative delegation. Leader/server-admin access requires no additional grant. Opening a Coffer requires view permission; each movement checks its own permission again. Local native/parcel protection and native interaction range also apply. A frozen ledger remains inspectable but rejects fund movements.

`ModConfig/factionframework-economy.json` starts with:

```json
{
  "SchemaVersion": 1,
  "AllowedDisposalPolicies": [0, 1, 2],
  "CofferRequirements": [],
  "CofferCost": null,
  "HistoryArchiveEnabled": true,
  "HistoryRetentionDays": 30,
  "HistoryArchiveBatchSize": 256
}
```

Disposal values are `0=Server`, `1=Destroy`, `2=Split`; configure a nonempty allowed subset. A Coffer is free unless requirements are configured. An item requirement has `ItemCode`, positive `Quantity`, and `Consume` (false means retain/reserve during the operation). Optional `CofferCost` has `CurrencyId` (the catalogue tag) and positive `BaseUnits`. Both item requirements and currency cost may apply. Costs come from the invoking player's carried inventory, not a selected ledger. Run administrator `/ledger reload` after editing settings. Missing existing configuration fails closed instead of silently restoring free acquisition defaults.

History defaults retain 30 real days after finalization, then start a daily archive sweep. Each pass handles at most 256 records, with further batches spread across minute checks while a backlog remains. Retention accepts 1–36500 days and batch size accepts 1–1024 records. Disabling automatic archival leaves explicit administrator preview/run available. See [history archival](ECONOMY_HISTORY_ARCHIVE.md) for eligibility, recovery safeguards and backup requirements.

Ledger-to-ledger payments and ledger charges also fund explicit parcel purchases, wilderness acquisition and expansion. Currency defaults to carried inventory. A trailing `ledger <reference>` option selects an authorized ledger, independently of recipient ownership. Sale proceeds credit the seller's personal or faction ledger offline. `/currency pay` pays an online player's carried inventory. See [parcel payments and recovery](PARCEL_SALES_LEDGER.md).

## Persistence, audit and recovery

Funds, Coffer reservations, retained audit decisions and catalogue migration intents are part of faction world data **schema 9**, alongside the SoI, territory, membership-tax and diplomacy components. Existing migrations from versions 2–8 retain an original-byte backup under `schreissimplefactions:factiondata:backup-vN`. Rank/membership migrations preserve their previous version-specific rules. Versions 7 and later require an intact economy component; versions 8 and later also require their SoI component. Current data also validates territorial evidence and the versioned diplomacy component. Missing financial fields cannot silently reset balances. Older mod builds do not support this save schema.

The shared transaction service owns the records for ledger payments, inventory deposits and withdrawals, Coffer currency movements and acquisition, administrative adjustments, and denomination conversions. The register shares a world save with the ledger balances, so posting the record and applying the ledger changes are atomic. A ledger payment records both sides under the same ID. An exact retry with that ID returns its previous outcome and reuse with different payment details is rejected. Rejected payments retain the reason with no posted debit or credit.

Inventory transfers use the durable inventory journal for replay evidence, with the same ID as the authoritative transaction. An interrupted operation uses the saved transaction decision and the player's recorded inventory snapshots on reconnect. Known failures restore only recognized inventory states. Uncertain writes retain evidence and block unsafe further movement. A revision check rejects stale snapshots, and nested register writes are rejected. Catalogue edits first persist an intent, then verify the actual configuration and complete or reject that same transaction ID. Denomination conversions retain coin-group details even when the net base-unit change is zero.

The shared register also records parcel sales, unowned-parcel purchases, wilderness acquisition, expansion, faction founding, and SoI founding and relocation. A fee completes after the gameplay action has a saved receipt. Parcel ledger payments reserve funds before the action and restore the original coin groups after a verified rejection. SoI ledger fees post in the same save as the SoI change, including every currency in the bundle. Carried item requirements use the inventory receipt. Completed fees credit the system's fee destination and are consumed. Players can use `/currency ledger <transactionId>` to view their fee outcome. Administrators can inspect the full record with `/ledger transaction <transactionId>`.

Faction dissolution posts one transaction in the same world save as the faction deletion, ledger closure and Coffer invalidation. For each currency it records the departing ledger's debit and the credits to the server, to the approved recipients, or to `system:destroyed` when funds leave circulation. A failed save leaves the funds and posting together in their prior state when rollback is verified. Personal recipients see their own credits in ledger history. Administrators can inspect the full distribution and before/after coin groups.

| Administrator command | Purpose |
|---|---|
| `/ledger transaction <transactionId>` | Inspect a live or archived audit record (large records are abbreviated). |
| `/ledger export <transactionId>` | Export the full record under the server data path `FactionFrameworkEconomyAudit/<id>.json`. |
| `/ledger freeze <ledger> true\|false "<reason>"` | Explicit audited freeze/unfreeze. |
| `/ledger adjust <ledger> <currencyTag> add <entryId> <quantity> "<reason>"` | Add generated coins to a frozen, open ledger as an explicit correction. |
| `/ledger adjust <ledger> <currencyTag> remove <groupId> <quantity> "<reason>"` | Remove existing quantities from a frozen, open ledger without allowing negatives. |
| `/ledger recover <inventoryJournalId> "<reason>"` | Resolve only a review whose world proof, online inventory images and receipts establish the outcome; unknown images remain blocked. |
| `/ledger reconcilecatalogue` | Retry validated catalogue/holding initialization after repairing configuration/evidence. |

Reasons are required for recovery, freezes and corrections (1–1000 characters). Adjustments are not an automatic repair mechanism. Retain consistent world, player and currency-journal backups; restoring only one can produce an intentionally blocked inconsistency. Do not clear audit/receipt data to force a replay. A missing pending catalogue result must be resolved against its before/after evidence.

Technical safeguards currently include checked whole-number arithmetic, up to 1,000,000,000,000 base units per ledger/currency, up to 100,000 coin groups per ledger/currency, a 1 MiB encoded template limit and a 64 MiB economy register limit. Eligible finalized history is copied to verified JSON archives before its full live records are replaced with compact operational receipts. Receipts and unresolved work still count toward the register bound; reaching it requires administrative review. These are safety bounds, not advertised gameplay storage capacities. Full item attributes can contain substantial data; they are preserved without per-coin objects. No universal transaction guarantee across arbitrary process termination, external-mod mutation or inconsistent backup restores is claimed.

## Scoped runtime reads

The authoritative economy remains in the existing world-save register. `EconomyReadState` provides a server-thread read context for one published world state, with direct indexes for ledger IDs, owner identities, Coffer IDs and faction references. It does not copy or index the transaction journal. Requested ledger records are detached copies; Coffer currency holdings are immutable projections that preserve separate attributed coin groups. Pending parcel reservation IDs are indexed for ledger inspection.

Contexts are invalidated on successful state publication and on load, including reloads that retain the same economy revision. Cached currency projections belong to that context. Catalogue fingerprints are cached against a detached published catalogue, so retained edit drafts cannot mutate active configuration. Readiness checks still reject unavailable state and unresolved or incompatible catalogue migrations.

The 250 ms Coffer safety check and synchronous change notifications remain in use. A refresh pass shares a scoped read context while rechecking each viewer's connection, native interaction range, local claim access, assignment and current direct ledger authority. Unchanged selected-currency fingerprints retain the current view without sending packets. Clicks compare the displayed holdings basis with current state as well as the session revision; a stale click refreshes the view without moving funds. Inventory changes continue through the authoritative transaction service and its existing recovery receipts.

Scoped reads do not create records. Existing commands that ensure a ledger exists retain their explicit transaction-backed creation path. Mutable transaction preparation, journal persistence, storage safeguards and saved schemas are unchanged. Targeted/coalesced notifications and segmented persistence remain separate follow-up work.

The initial implementation and repeated profiling are recorded in [the scoped-read report](SCOPED_ECONOMY_READS_2026-11-21.md).

## Verification status

Automated verification covers conservation/rounding, typed coin attributes, offline recipients, independent direct-rank permissions, capacity rejection, known/uncertain storage failures, recovery, actual server restart, catalogue migrations, stale dissolution previews, all disposal modes, private Coffer packets, single-viewer access, stale packet replay, large virtual stacks, local protection and relocation/invalidation. See the test project's economy scenarios and recorded test results. The final focused run passed 39/39, including all 24 economy checks and the corrected legacy restart fixtures. Combined with the full 315-case run, every distinct case has a passing outcome. Report filenames and exact full-run/rerun counts are recorded in `FEATURE_STATUS.md`.

The user has confirmed the main Coffer deposit/rejection, acquisition/placement/breaking, binding, displayed quantities/balance, stack interaction and world-restart persistence in game. The reported window alignment defects have been corrected and the user confirmed the improved window; assigned relocation and broader multiplayer gameplay still require manual beta checks. Atlas exercises server handlers and persistence. The Coffer uses a simple wooden placeholder model. Crafting, final artwork and Coffer automation remain deferred.


## First manual smoke check

Use a disposable test world and a configured, enabled currency tag.

1. Select a stack of its coins; run `/ledger deposit me <tag>`, then `/ledger info me`. Check quantity, value and attributes against the original stack.
2. Run `/coffer create`, place the block and look at it; run `/coffer bind me <tag>`. Interact to open the view.
3. Withdraw a normal stack, deposit it from the cursor, try right click and shift-withdraw, and confirm physical plus stored value is conserved. Check the player inventory/cursor updates visually.
4. While the view is open, run a ledger command and check the refreshed contents. Close/reopen the GUI and check quantities again.
5. Break the assigned block as its authorized owner, place the recovered item elsewhere and verify the same funds appear. An old copied item must not place while that assignment is active.
6. Save/restart, inspect the ledger and interact with the placed Coffer. Use `/coffer invalidate me <tag>` and its displayed confirmation only when intentionally replacing the assignment; old items must then stay invalid.

A later multiplayer beta should check two real clients, denied viewers, permission removal while open, disconnects with coins on the cursor and real native land/parcel protections. These client checks supplement the already automated server/restart checks.


Currency catalogue schema 2 uses stable numeric denomination IDs. Legacy IDs are remapped through the retained catalogue mapping; the migration preserves stored coin templates, quantities, group IDs, freezes, Coffer assignments and valid fund-disposal approvals. Existing audit/credit/recovery snapshots keep their historical IDs. See `CURRENCY.md` for configuration backup and numbering details.


Window layout and block-model editing are explained in `COFFER_DESIGN.md`. `Client/Coffers/CofferDialogLayout.cs` groups spacing and bounds in one presentation component. The outer background/title bar share a frame; the content is padded below the title, and page text is centred within its own footer bounds. The physical placeholder model is unchanged. Plain-text ledger/Coffer notifications preserve literal quotes while escaping markup, and ledger help escapes its argument placeholders. Invalid `/ledger balance` returns a correction pointing to `/ledger info me`; balance is not a new command alias. The follow-up report `coffer-layout-chat-verified.trx` passed19/19 targeted checks.


## SoI foundation payments

[SoI foundation](SOI_FOUNDATION.md) can require several currencies together. Its `influence` journal records use `Costs` for the full bundle while existing single-currency journal records retain `Cost`. Ledger debits, grant consumption, territorial records and completion proof share one faction-world outcome. Physical item requirements still use the carried-inventory plan. Known failures restore the prior image; uncertain results retain evidence and use the existing administrator `/ledger recover` workflow. Reconciliation checks the recorded bundle and matching ledger debit evidence. Historical audit values remain historical when catalogue values change.

## World-save preparation

World data retains one private copy of its last validated loaded or successfully published native payload for restoration. Native input/output arrays cannot mutate that private copy. A replacement is prepared before native storage and promoted only after success; rejection retains the old payload, uncertain restoration discards it and invokes existing recovery, and every load clears it before reading. Exact loaded bytes, including formatting, are restored on known failure. A new world without saved bytes retains the existing first-write fallback.

Both 64 MiB economy size checks still serialize and count the full UTF-8 payload, now through a counting stream without retaining the complete output array. Finalization can change size, so its final check remains independent. Pending/posted publication, detached copies, validation, save format and commands are unchanged. The restoration snapshot costs one additional whole-world byte array in retained memory. See [implementation and verification](ECONOMY_SAVE_PREPARATION_2026-11-21.md).
