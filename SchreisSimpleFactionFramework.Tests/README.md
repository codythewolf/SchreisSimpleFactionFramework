# Atlas multiplayer tests

This project runs the faction mod inside an isolated, headless Vintage Story server using `Pixnop.Atlas.XUnit` 0.16.1. It is a sibling of the production project and is included in both solution files. Its default fixtures select the legacy economy. Use the [journal integration test project](../SchreisSimpleFactionFramework/Prototypes/EconomyJournal/README.md) for the packaged default-backend startup and restart checks.

Source files are grouped under Commands, Factions, Economy, Parcels, Influence, Taxation, Client and Shared. Assembly attributes live in Properties. Shared contains the common scenario helpers and fault injectors. Fixtures and Run-AtlasTests.ps1 remain at their existing project locations.

Use `dotnet test -p:EnableDeveloperDiagnostics=true` from this test project for scenarios that deliberately arm faction creation or removal faults. The standard build checks ordinary command registration and recovery with the diagnostic command tree excluded. [Developer build instructions](../SchreisSimpleFactionFramework/Documentation/CONFIGURATION.md#developer-diagnostics)

## Economy history archival, 2026-11-21

Archive scenarios cover stable payment IDs after compaction/reload, missing/corrupt JSON, rejected checkpoint writes and orphan retry, finalization age, unresolved-work pinning, inventory-review rehydration, carried-payment proof without full archive detail, held/delivered tax and creditor logs, SoI fees, parcel-sale payout markers and automatic backlog/daily scheduling. `EconomyArchiveTests` and `EconomyArchiveValidationTests` cover compact evidence and bounds. Configuration rules include retained archive JSON in the first-run guard.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~HistoryArchive|FullyQualifiedName~EconomyArchive'
```

`HistoryArchiveCompactionMeasuresLargeHistoryWithoutChangingHoldings` inserts 1,000 synthetic completed transfers, checks holdings and full audit resolution, and measures real payments before/after batching. Its size assertion is deterministic; timing is recorded rather than used as a pass threshold. `SSFF_ARCHIVE_PROFILE_OUTPUT` optionally selects the report directory for `history-archive-scale.json`; otherwise it uses the test output's TestResults directory. This is a focused archive fixture, separate from opt-in stress profiling.

See the production [archive guide](../SchreisSimpleFactionFramework/Documentation/ECONOMY_HISTORY_ARCHIVE.md) and [verification report](../SchreisSimpleFactionFramework/Documentation/ECONOMY_HISTORY_ARCHIVE_2026-11-21.md). Tests use isolated Atlas data and do not archive live-world history. Run the entire two-stage `HistoryArchiveRestartScenarios` class together; its setup archives real transactions and its restarted stage checks the external files, native checkpoint and exactly-once outcome. The November 21 archival verification recorded passing outcomes for 121 selected cases, including 22 added at that milestone. The recorded discovery total was 659.

## Project review, 2026-11-21

All 630 cases present at that review have passing outcomes across `review-final-batch-1.trx` through `review-final-batch-4.trx` plus `review-final-corrections.trx` (56/56 overlapping follow-up checks). The complete batches initially passed 628 cases; two fixtures were corrected for native ownership-recovery timing and the removed province-specific fallback. Each class, including all restart stages, remained in one batch with its own test output/seed directories. Coverage was checked against discovery for gaps/overlap. Six new cases cover atomic configuration publication and stable-ID/name collisions; notebook recovery coverage was extended. See the production [review report](../SchreisSimpleFactionFramework/Documentation/PROJECT_REVIEW_2026-11-21.md) for scope and limits.

## Visual Studio

1. Open or reload `SchreisSimpleFactionFramework.sln` or `.slnx` from the parent directory. Accept the reload if Visual Studio notices external solution changes.
2. Restore NuGet packages and build the test project. Use a Visual Studio installation with .NET 10 support.
3. Open **Test → Test Explorer**. The faction and currency scenarios and fast validation cases should appear under `SchreisSimpleFactionFramework.Tests`.
4. Select **Run** or **Debug** for the desired test. Breakpoints in mod source can be used while debugging the test.

The test runner boots the server and players. F5 on the normal game project remains the manual game workflow; it does not run these scenarios.

`VINTAGE_STORY` must point to the game installation directory containing `VintagestoryAPI.dll` and `VintagestoryLib.dll`. It was already set on this computer. If you change it, restart Visual Studio so the process inherits the new value. Do not point it at VintagestoryData.

## Command line

From PowerShell in this test project's folder:

```powershell
.\Run-AtlasTests.ps1
```

Or run a specific scenario:

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~FactionLifecycleScenarios'
```

The script restores, builds, runs the tests, and writes a Visual Studio-readable report to `TestResults/atlas.trx`. A zero exit code means success. It sets the documented test-host shutdown timeout for Atlas 0.16.x so the engine has time to finish its own shutdown and scratch cleanup. In Visual Studio, failed scenarios retain a scratch folder and the server log path is reported in the test output.

## What the tests do

- `TwoPlayersConnectAndReceiveFactionCommandReplies` loads the mod and its fixture config, connects two distinct players in Playing state, and checks both receive replies through the real chat-command path. It also checks boot diagnostics for errors.
- `TwoOrdinaryPlayersCompleteInvitationLeadershipTransferAndSeparation` assigns ordinary survival-player roles, explicitly denies server-control privileges, and asserts those permissions before testing:
  - Found a province and child town using actual rusty-gear inventory requirements.
  - Invite the second player and accept.
  - Check town and inherited province native memberships.
  - Nominate the second player, require acceptance, and check native ownership and member ranks.
  - Reject separation while the former leader holds conflicting direct residences.
  - Let the former leader leave, then separate successfully and verify inherited group access is removed.
  - Reject unapproved rejoining, approve it as the destination's leader, and rejoin successfully.

Each scenario uses a fresh world. xUnit parallelization is disabled because Atlas hosts one server per process. The fixture in `Fixtures/ModConfig/factionframework.json` is an independent snapshot of the project's two-type configuration; edits to your live game config are not picked up automatically.

## Separation and ownership coverage

`SeparationScenarios` covers:

- Ordinary dual members retain ancestors; separating and descendant owners retain departing ownership.
- Preview changes nothing, and changing faction state invalidates its confirmation.
- Friendly approval is restricted to the immediate parent and invalidated by Leader changes.
- An owner of a former ancestor cannot initiate unilateral secession; friendly departure remains available after ownership conflicts are resolved.
- Mutiny transfers multiple sibling factions to the separating Leader, removes former owners entirely, and reconciles native ownership with the former owners offline.
- Explicit `nominateleader ... leave` permits relinquishing a sibling ownership without retaining a conflicting ordinary membership.
- Originating/inherited tag status, admission direction, founding/admission beneath tagged parents, leaving a tagged parent, global effect changes and administrative clearing.
- A failed authoritative save changes no memberships, relationship or tag; retry succeeds.
- Schema 5 migrates without changing rank floors, membership clocks or existing admission consent.

Run the entire `SeparationRestartScenarios` class in order: its two stages verify an originating tag's original expiry, derived child inheritance, friendly approval and native groups across a real server restart. It uses isolated restart seeds. `OwnershipMembershipTests` checks sibling ownership, required ancestor memberships, ordinary sibling rejection, independent-tree rejection and absolute tag expiry boundaries. The governance expiry scenario also checks friendly separation approval against the real clock.

See the production `FACTION-SEPARATION.md` for command syntax and the agreed gameplay rules. Fines remain deferred. Diplomacy and its optional secession/hosting hostility consequences are implemented; see the production Documentation/FACTION-DIPLOMACY.md.

Verified on 2026-10-19: `TestResults/atlas-membership-regression.trx` passed 84/84 cases. After final review changes, `TestResults/atlas-membership-final.trx` passed 15/15 focused cases, including the added migration, expiry, ownership-departure and dissolution checks. Together the reports cover all 87 distinct current tests. The final production build completed without warnings or errors.

## Isolation and scope

The server uses Atlas scratch storage under the system temporary directory. The tests do not open your normal saves, write your live faction config, or require extra game accounts. They load the installed game's base assets and the staged build of this mod. Keep unrelated third-party mods out of the game's installation-level Mods folder, since the engine searches that folder too.

The test project references the mod one way, using `AtlasMod=true` so Atlas stages the built assembly, modinfo, and assets. The production project has no test-package references, and test code is outside its source tree.

These tests exercise real server commands, player records, inventories, native groups, and server-to-client group-list packets. They do not render the client UI. The restart class performs two genuine graceful server restarts with the saved world and native player/group files carried forward. Forced process termination, power loss, and graphical client behaviour remain outside its coverage.

## Verified setup

On 2026-10-19, the complete suite passed together against the installed Vintage Story **1.22.7** and .NET SDK **10.0.402**: **58 passed, 0 failed** (`TestResults/atlas-promotion-regression.trx`). This includes eight rank scenarios, six automatic-promotion scenarios, four fast validation tests, six affiliation scenarios, the extended two-restart persistence workflow, the client VTML parser regression, existing governance and membership scenarios, and real expiry/retry timers. Gameplay actors explicitly lack administrator privileges; tests needing configuration or administrative access use a separate administrator.

Final strengthened time-boundary and exact timestamp-persistence assertions also passed: **5 passed, 0 failed** (`TestResults/atlas-promotion-final.trx`). This includes both restart stages and a policy edit where faction duration is satisfied but server tenure independently blocks promotion. The final production/test rebuild completed without compiler warnings or errors. The corrected post-login check also passed with both restarts in `TestResults/atlas-promotion-reconnect.trx` (4 passed).

References:

- https://github.com/Pixnop/Atlas
- https://github.com/Pixnop/Atlas/wiki/Getting-Started
- https://github.com/Pixnop/Atlas/wiki/Mod-Staging
- https://github.com/Pixnop/Atlas/wiki/Writing-Scenarios

## Additional multiplayer regression scenarios

All gameplay actors below are ordinary players with server-control privileges explicitly denied. Only the capacity scenario uses a separate administrator to configure its isolated fixture limits.

1. **Invitation privacy and cancellation** — only the recipient receives the notification; another player cannot accept it; declining or leader revocation removes the invitation and prevents joining.
2. **Eligibility changes after invitation** — an invitee who subsequently founds an unrelated residence cannot accept; the invitation remains available and succeeds after the conflicting faction is removed.
3. **Child-founding approval** — a different founder needs parent consent; approval is specific to that player, can be revoked, and is consumed by one successful founding.
4. **Overlapping direct and inherited access** — ambiguous departure requires a faction name; leaving direct province membership retains access inherited through the town, without granting leadership; native `/group leave` cannot bypass the framework; leaving the town then removes both inherited group access and town access.
5. **Leadership nomination and consent** — inherited-only members cannot lead the ancestor; ordinary members cannot nominate; replacing a nominee prevents the former nominee accepting; the current nominee can decline; accepting changes only that faction's leader and native ranks.
6. **Leadership change invalidates prior consent** — the old leader's pending invitations and child-side parent admission approval are cleared; the new leader must obtain fresh destination approval before parenting.
7. **Dissolution with multiple members** — an ordinary member cannot dissolve the faction; a parent with a child cannot be removed; that rejection leaves commands usable; dissolving the child cleans both players' native memberships and inherited access while preserving the parent's direct member, after which the parent can be removed.
8. **Capacity at acceptance** — two invitations may compete for one remaining slot; accepting the first blocks the second without consuming its invitation; departure frees the slot; inherited province members do not consume its direct-member capacity.

The source is `Factions/DeferredMultiplayerScenarios.cs`. Each scenario has its own fresh world and uses real chat commands, serialized faction data, and native group state. Assertions on rejection replies examine only messages received after that command.

## Member removal scenarios

`Factions/KickScenarios.cs` adds six scenarios through the real command path:

1. **Direct removal and inherited access:** ordinary members cannot remove others; kicking a direct province member preserves their town membership and inherited province access, clears their pending nomination, and notifies them. Names containing spaces are exercised.
2. **Parent authority:** a province leader can remove an ordinary member from both province and town even when another player leads the town. Other members and the town leader remain.
3. **Inherited-only removal and subtree boundaries:** `kick` rejects inherited-only membership; `kickdown` removes its descendant source. Another town and its members remain intact, and targeting a town preserves the removed player's direct province membership.
4. **Leadership protection and atomic rejection:** a target who leads a descendant blocks the whole operation, preserving the serialized faction data byte for byte. Administrators cannot bypass this protection. A narrower direct removal remains possible when it does not remove leadership.
5. **Offline administrator removal:** disconnect a member, remove their province and town memberships as a separate administrator, and verify both authoritative rosters and saved native-group memberships are cleaned while the founder remains.

6. **Multiple hierarchy levels and independent association:** create a realm above a province and town, remove a member through the realm, and verify all three native memberships disappear while the same player's independent guild membership and leadership remain.

Run only these scenarios with `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~KickScenarios'`.

## Restart, reconnect, and synchronization stability

`Shared/StabilityScenarios.cs` adds seven scenarios:

- `RestartPersistenceScenarios.S01`: found a province and town, transfer town leadership, remove a disconnected member, and issue an offline invitation. Disconnect everyone and wait for the engine's native player/group writers before preparing the restart.
- `RestartPersistenceScenarios.S02`: restart the engine against the saved world and the engine-written native player/group files; verify owner/member ranks, inherited access, removed access, and invitation reminders in real client packets. Accept the invitation, transfer leadership again, and record a departure.
- `RestartPersistenceScenarios.S03`: perform a second restart; verify the new owner and departure persist, then leave and dissolve the town successfully.
- Reconnect with the same player UID after an offline invitation and after removal; check reminders and the complete client group listing.
- Let the actual 30-second retry and native file writer finish a leadership recovery journal, without manual synchronization or a forced save, then nominate another successor.
- Temporarily remove a native group from the server registry, save a member removal, and confirm both the removal and refresh replies report incomplete synchronization. Restore that same group and let the periodic retry remove access without recreating the group.
- Inject an unexplained native owner mismatch, verify reconciliation does not silently change ownership or grant the unexpected owner access, then restore the original owner and let the periodic retry finish the saved removal.

**Run the entire `RestartPersistenceScenarios` class**, rather than an individual stage. Its three deliberately ordered stages share one world. In Test Explorer select the class and Run; on the command line use `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~RestartPersistenceScenarios'`. Running a later stage alone intentionally fails with setup instructions.

Atlas's restart carries the world database into a new scratch directory. The restart fixture additionally carries the two engine-written `Playerdata/playerdata.json` and `Playerdata/playergroups.json` files, the edited `ModConfig/factionframework.json` and generated faction audit files through a temporary `RestartSeeds` folder inside the test output. This preserves faction types created during the scenario and administrative history. The class fixture seeds its initial config from the test fixture and clears its generated files before and after the class. No normal game save or native player/group file is read or modified. The test assembly's fixed location is used because the engine changes the application base directory while running.

## Additional governance boundaries

`Factions/GovernanceBoundaryScenarios.cs` adds five fresh-world scenarios:

- **Real expiry:** configure one-minute lifetimes, wait for real time to expire, and reject invitation acceptance, leadership acceptance, parent admission, and child founding without changing membership.
- **Moving between parents:** require the destination leader's approval while verifying that the former parent cannot veto the move; migrate both players' inherited access.
- **Parent leadership changes:** invalidate both admission and child-founding approvals issued under the previous parent leader, then accept fresh consent from the new leader.
- **Safe configuration rejection:** reject cyclic type rules, reducing an in-use member limit below the current roster, changing an in-use category, and removing a required parent permission. Verify the config file remains byte-for-byte unchanged and a valid child can still be founded.
- **Independent native groups:** create, invite, accept, and leave an ordinary native group alongside a faction; the framework guard still blocks direct departure from the managed group.

The expiry scenario intentionally waits about one minute. The retry scenarios intentionally wait for the actual 30-second listener. These use live timing rather than accelerating clocks or editing saved timestamps.

## Hierarchy and effective-member inspection

`Factions/InspectionScenarios.cs` contains six fresh-world scenarios:

- **Client text parsing:** reproduce `testProv` with child `testTown2` and pass its font-wrapped tree reply through the game's actual VTML parser. Assert the parent-to-child path survives as text and no formatting errors are logged. This test failed against the original literal `>` separator; the fixed tree uses `→`. Every tree reply in the other inspection scenarios also passes through the parser, including paginated and multi-level results.

- **Membership sources and roles:** show direct, inherited, and combined membership once per player; identify the sources; retain offline names; show child leaders as ordinary members in an ancestor. Inherited inspection access does not grant invitation authority.
- **Visibility:** allow ancestor inspection and descendant tree metadata; reject unrelated trees and rosters, including a child's own roster when the caller belongs only to its parent; allow administrators to inspect any faction. `/faction info` uses the same visibility rules.
- **Default targets:** choose the player's single direct faction, reject ambiguous defaults, and allow an administrator without memberships to default only when one faction exists.
- **Pagination:** use twelve real players/factions to verify alphabetical order, ten entries per page, no duplicate or omitted rows, names containing spaces, next-page hints, unnamed default targets, and invalid or out-of-range page rejection.
- **Multiple levels and associations:** show both direct source factions for inherited access across several levels while keeping independent association membership separate.

The inspection scenarios also compare saved faction data before and after queries to verify the commands are read-only. In-game syntax and visibility rules are documented in the mod project's `FACTION-INSPECTION.md`.

## Association affiliations

`Factions/AffiliationScenarios.cs` adds six fresh-world scenarios:

- **Two-leader consent and isolation:** require residence approval and association acceptance, consume the matching approval, show both directions in info, and verify memberships, native groups, chat access, roster permissions, and residential trees remain independent.
- **Scoped multi-residence consent:** prevent one pair's approval being used for another, allow revocation and several independent links, reject duplicates and unauthorized removal, and let either leader end links even when the type is disabled.
- **Authority and categories:** allow a shared leader or administrator to establish a link, deny ordinary members even when they belong to both endpoints, and reject invalid categories, identical endpoints, and malformed arguments.
- **Leadership changes:** invalidate pending approval when either endpoint changes leader, preserve established links, and require fresh consent from the new leaders.
- **Dissolution:** block removal of either linked endpoint without leaving removal pending; allow deletion with only pending approvals, clear those approvals, and prevent a newly founded faction with the old name reusing consent.
- **Real expiry and configuration:** validate lifetime bounds, wait for a one-minute approval to expire, reject its use, show its expiry status, renew it, and affiliate successfully.

The existing three-stage `RestartPersistenceScenarios` workflow now also verifies an established affiliation and a pending approval after the first restart, establishes a second link, preserves both through another restart and leadership transfer, and lets the residence's new leader unlink before dissolution. Its runtime guild type is carried forward with the test config.

The two original fixture types include `AffiliationApprovalLifetimeMinutes: 60`. Tests create their own association type inside the scratch config; the installed game's live faction config is not changed. Command usage is documented in the mod project's `FACTION-AFFILIATIONS.md`.

## Faction ranks, access and auditing

The eight fresh-world `RankScenarios` cover:

- Initiate admission without town/ancestor chat groups, promotion/demotion synchronization, reconnect and departure cleanup.
- Existing ancestor Initiates gaining permanent Member standing from a full descendant membership; recognized direct admission and prevention of contradictory demotion.
- Equal-precedence ranks with different explicit permissions; rejection of peer/self administration; controlled lower-rank assignment; native Member rank and Leader-only structural boundaries.
- Safe entry ranks, stable IDs across renaming, atomic validation, required-rank protection and stale deletion-preview rejection.
- Delegated faction description, invitation lifetime and naming; isolation from other factions and type defaults; revocation of an inviter's authority.
- Global audit storage, faction-filtered read authority, before/after snapshots, multi-faction relationship tags and read-only command exclusion.
- Version-2 migration, original-data backup, repeated loading and former-Leader Officer assignment without native Op authority.
- Audit-write failure with successful gameplay commit, subsequent recovery, file-size rotation and retention cleanup.

Three `RankValidationTests` check peer permission isolation, identity/reference corruption and prevention of administrative authority through ordinary Member recognition.

The restart workflow also persists an Initiate with no native group, custom rank definitions/permissions, a delegated rank assignment, configuration changes and audit files through two server restarts. Only test-generated audit files are copied through `RestartSeeds`; normal game data is not used.

Existing full-member scenarios now explicitly configure Member as their entry rank in their founding helpers. This preserves the behavior each regression is intended to exercise without weakening the production default of Initiate. New rank scenarios use the unmodified production default.

Usage and the staged design are documented in the mod project's `FACTION-RANKS.md`. Open joining, claims and taxes are later stages.

## Automatic promotion

`PromotionScenarios` adds six fresh-world cases:

- Owner/admin-only policy configuration and invalid-setting rejection; disabled defaults; item submission checks every requirement before consuming anything, spans stacks, preserves kept items and cannot charge a successful retry twice.
- Real uninterrupted-membership and native server-tenure requirements, periodic promotion, native chat access and system audit identity. Native first-join dates have minute precision, so the conservative end-of-minute boundary is tested.
- Reconnect preserves membership start time, departure deletes it, rejoining resets it, policy edits apply to existing Initiates and higher ranks are untouched.
- Test-only Harmony injection makes faction storage fail after inventory application, verifies restoration and then verifies exactly one charge on retry. This intentionally produces a diagnostic error; the patch exists only in the test assembly and is always removed.
- Kept-item requirements never silently promote or consume, even across the real 30-second listener; an eligible offline Initiate promotes promptly on login after the native connection transition.
- Schema-3 migration preserves rank identities and assignments, disables the new policy, initializes previously unknown clocks conservatively and retains original bytes under the versioned backup key. Migration cases now expect the current schema, version 5.

`PromotionRuleTests` adds one fast boundary test for native UTC minute precision, exact elapsed-time eligibility, invalid dates and future timestamps.

The three-stage restart workflow carries an enabled item policy and uninterrupted membership timestamp across restart, submits the cost once, preserves the resulting rank and inventory through another restart, and rejects a repeated submission without another charge.

Production has no test-failure switch or Harmony promotion patch. Automatic promotion and child-leader rank floors are implemented; open joining, claims and taxes remain later stages.

## Child-leader minimum ranks

`ChildLeaderScenarios` adds seven fresh-world scenarios:

- Exact configured parent-office grants on founding, preservation of peer ranks and their distinct permissions, native Member mapping, restricted policy authority, preview confirmation/staleness, automatic reviewed promotions and no automatic demotion when lowering the minimum.
- Successor consent, revocation, invalidation after renomination or office-permission changes, capacity failure without partial transfer, exact grant on acceptance and retention of the former leader's standing.
- Attachment and founding capacity checks, ordinary separation preserving records on conflict, and explicit `separate "child name" leaveparents` removing only the caller's former ancestor memberships atomically.
- Rank reordering rejects invalidated child-leader floors; deletion redirects a minimum-rank reference only when the resulting assignments qualify.
- Schema-4 migration adds missing direct Member standing, preserves promotion policy/clocks and retains the original bytes in a versioned backup.
- Three-level hierarchy applies each floor only to immediate child leaders, grants no grandparent administrative rank, and lets an already-qualified successor accept without additional consent.
- An over-capacity migration preserves the original save, reports the limit problem, and succeeds after the limit is raised. This case intentionally checks the resulting diagnostic error.

Founding audit checks cover the two-record transaction's founder identity, and parent audit visibility includes successor approvals. Access/info output exposes the configured floor. All new command replies pass the client's markup parser.

The existing three-stage restart workflow now configures an Officer minimum, verifies it and the first successor's direct Officer standing after restart, saves a second successor approval, and accepts that still-valid approval after another full restart. Former leaders retain their parent rank after leaving the child. Earlier lifecycle, movement and kick cases explicitly follow these new invariants instead of bypassing them in test helpers.

Validation on 2026-10-19: `TestResults/atlas-childleader-regression.trx` records 64/64 passing regression checks. `TestResults/atlas-childleader-final.trx` records 10/10 passing final policy/restart checks, including the newly added migration-capacity recovery case. Together these cover all 65 distinct tests. The final solution build has no warnings or errors.

## Quoted command arguments

The existing scenarios and their founding/joining helpers now issue actual space-separated, quoted `/faction` commands. They do not translate legacy pipes at runtime. The gameplay assertions remain the same; malformed-argument assertions now follow the declared argument parser's errors.

`CommandArgumentTests` adds seven fast cases: an installed-assembly baseline proving `CmdArgs.PopWord` does not group quotes, round-trip formatting of names/text with Unicode, apostrophes, repeated spaces, escaped quotes/backslashes, literal pipes and empty values, plus five malformed/legacy-input rejections.

Two `QuotedCommandScenarios` run through real server chat dispatch. They cover multi-word creation/child founding, rank creation/assignment, invitation acceptance, free text with literal quotes/pipes, copied deletion/policy confirmations, explicit/default pagination, and rejection of bad quotes, missing/extra arguments and old pipe syntax without changing saved faction data. Replies pass the native client markup parser.

The resulting suite contains 74 tests: 63 Atlas scenarios/stages and eleven fast cases. Command syntax and API findings are documented in the mod project's `COMMAND-SYNTAX.md`.

Validation on 2026-10-19: `TestResults/atlas-quoted-regression.trx` records 73 passing checks and one audit-test command-construction failure introduced while converting its generated description string. That test was corrected. `TestResults/atlas-quoted-verified.trx` records 10/10 passing final parser, game-handler and audit checks, including identifier normalization, missing arguments and the installed native whitespace behavior. The passing results together cover all 74 distinct cases; the final build has no warnings or errors.

Vintage Story's `CmdArgs` constructor normalizes repeated whitespace even inside quotes before handing arguments to custom parsers. The lexical helper preserves the input it receives; live tests explicitly account for the native normalization. Earlier `atlas-quoted-final*.trx` reports retain the investigation of that whitespace behavior; use `atlas-quoted-verified.trx` for final focused results.






## Native currency verification

Run the focused suite with:

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Currency'
```

The currency suite adds 23 cases (12 fast checks and eleven Atlas scenarios/stages):

- Exact smaller-denomination payment, highest-first overpayment/change, noncanonical combinations and equal-value catalogue ties.
- Insufficient funds, integer overflow, invalid costs, required one-unit definitions and overlapping item predicates.
- A thousand seeded randomized payments checking conservation and inventory bounds.
- Real chat payment previews/confirmation, exact recipient proceeds, replay rejection and administrator permissions.
- Payment from slots provided by an equipped backpack while preserving the bag itself.
- Currency-only faction founding, deliberate native founding failure with full refund/group cleanup, and prepared-action recovery.
- Full payer/recipient inventories reject without taking items.
- Retained founding requirements cannot also be spent as currency, including where the same item is a denomination.
- Captured attributes distinguish items; long integer design/shape-style identifiers retain their types and full precision during change generation.
- Catalogue changes invalidate previews, prices remain stored as base units and referenced currencies cannot be removed.
- Durable payment replay is idempotent; ambiguous inventory snapshots block rather than overwrite.
- Interrupted founding without a stored action restores original currency.
- Two ordered restart stages save catalogue, prices, player balances, receipts and journals, restart the actual server, verify no duplicate settlement, and complete a subsequent payment.

Run the entire `CurrencyRestartScenarios` class, in order; its second stage requires its first stage's saved world. Test fixtures and journal files are isolated from live game data. See the production project's `CURRENCY.md` for setup, command syntax and recovery limitations.

Capture now omits the entry-ID argument. Dedicated checks verify automatic unique IDs, quoted display names, failure/duplicate rejection without replacing entries, reload persistence and legacy entry-ID compatibility.


## Coordinated review regressions (2026-10-26)

`ReviewBatchTests`, `ReviewBatchScenarios`, the workflow/caller partial files, and `ReviewBatchDraftRestartScenarios` add 24 checks: three fast unit tests and 21 Atlas scenarios/stages. Run them with:

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~ReviewBatch'
```

Coverage includes:

- Exact-search budget exhaustion with both an impossible exact amount and an exact solution beyond the budget; highest-first deduction/change remains bounded and conserves value.
- Typed rollback classification through exception wrappers, misleading message text, and actual native rollback quarantine.
- Unowned Use/BuildOrBreak denial despite permissive/missing native claims, preserving traversal, wilderness, native creative bypass and prior protection denials.
- Missing-identity ledger denial through the service and command API, participant/administrator visibility and journal-only fallback privacy.
- Actual payer disconnect/reconnect cancelling old payment previews, fresh confirmation, participant binding and single use.
- Unchanged stack identity, validation failures before writes, partial slot setter failures before/after accepting a stack, unknown-image preservation, durable review and blocked replay.
- Parcel before/after-write restoration, uncertain restoration blocking writes, offer edits, initial native-link compensation, and draft discard restoration with retained global financial markers.
- Real founding commands with known and uncertain faction stores; corresponding refund/group cleanup or retained deduction/group; unavailable evidence, rolled-back/completed contradictions and advanced receipts without proof.
- Document and item-promotion uncertain outcomes recorded as durable `inventoryreview` entries rather than independent refunds/overwrites.
- Shared held references across purchase/sale/gift/ownership/expansion/release/subdivision/assembly paths, literal new names, no fallback for invalid held documents and stable target IDs after switching documents.
- An unrelated full-member access refresh preserving an otherwise unchanged ownership preview.
- Administrator-only draft deletion, caller-bound/stale confirmations, unexpected native links, selection cleanup, reusable names and actual server restart persistence.

Six existing failure-path assertions now require `RecoveryRequiredException` explicitly instead of the old exact `InvalidOperationException` type. They still check the same quarantine, access-denial, inventory and recovery outcomes.

Final executed result counts are recorded in the production project's `PARCEL_MILESTONE_REVIEW.md`. Fault-injection cases intentionally produce diagnostic errors; fixtures and native mutations stay within isolated Atlas worlds. The established manual multiplayer/visual beta deferrals remain unchanged.


## Economy milestone

`EconomyTests`, the `EconomyScenarios` partials and `EconomyRestartScenarios` cover stored ledgers, independent permissions, attribute preservation, offline payments, all faction-disposal modes, explicit administration, catalogue migration, failure/recovery and concurrency. Coffer scenarios drive the actual server block handlers and capture private network snapshots, checking cursor/shift transfers, stale requests, large stack boundaries, local protection and assigned-block relocation/invalidation. Restart stages boot again with saved player/world/journal data and verify balances, placed and carried reservations, and interrupted journal finalization without replay.

Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Economy'`. These tests do not render the client GUI or replace manual survival/multiplayer beta checks. Fault injection deliberately emits diagnostics in isolated worlds. See the production project's `ECONOMY.md` and `FEATURE_STATUS.md` for scope and executed results.


## Numeric catalogue IDs and inspection

`CurrencyCatalogueMigrationTests` covers structured inspection, selective attribute details, schema2 numeric-ID validation, suffix collisions and stable counters. `CurrencyNumericRestartScenarios` boots a saved schema1 catalogue/world again and verifies that frozen holdings, templates/group IDs, Coffer assignment, pending inventory recovery, historical IDs and a dissolution approval survive ID remapping. `CurrencyScenarios.NumericIdsRemainStableAcrossMoveDeleteAndReloadAndAttributeOrderDoesNotHideDuplicates` also rejects duplicate/reused numbers and invalid reloads. `EconomyScenarios.UnknownOrMismatchedStoredDefinitionsCannotBeConvertedDuringCatalogueMigration` preserves inconsistent saved references/values for review instead of guessing conversions.

Reports: `currency-numeric-final.trx`83/83 and `currency-numeric-safety.trx`19/19,84 distinct passing cases. Current fixture IDs are numeric; dedicated historical fixtures retain legacy IDs deliberately. These are targeted follow-up results, not another complete-suite run.

## Missing native parcel protection repair

`ParcelRepairScenarios` exercises administrator command previews/confirmation, quoted names, cross-administrator token isolation, expiry/disconnect/revoked privileges, changed geometry/leadership, native overlap and altered/duplicate links, native add/cleanup faults, known/uncertain register failures and reentrant changes. `ParcelRepairAuditTests` verifies compatibility with old registers and rejects invalid audit records. `ParcelRepairRestartScenarios` restarts an actual Atlas server to verify restored claims and audit persistence, then releases the parcel and verifies that the audit remains without archived parcel geometry.

Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~ParcelRepair'`. Worlds and fault injection are isolated; the user's test world is not modified.

## Ledger-funded parcel payments

`ParcelPaymentScenarios` covers explicit inventory/ledger source selection without fallback, faction funding of personal ownership, revoked direct payment permissions, carried requirements with ledger-funded wilderness/expansion fees, player/faction sale proceeds, offline recipients, known/unknown reservation recovery, actual quoted commands and a failed payout-status write without duplicate credit. `ParcelPaymentRestartScenarios` restarts the real server with a reserved committed purchase and an already-delivered seller credit missing its parcel status marker; both reconcile once. `ParcelPaymentTests` validates register compatibility, exclusive reservations, debit consistency and legacy-credit defaults.

`ParcelSaleScenarios` and `ParcelSaleRestartScenarios` explicitly retain the legacy inventory-credit delivery fixture. They verify old pending payouts, capacity rejection, receipts and actual restart replay; new command-created sales use ledger delivery. Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~ParcelPayment|FullyQualifiedName~ParcelSale'`.

## SoI foundation

`InfluenceRuleTests` covers square bounds, lower-bound increments, exact percentage arithmetic, ceiling rules, membership-only maintenance floors, authorization gates, configuration serialization and the five-right `manageSOI` expansion. `InfluenceScenarios` covers actual native ground/wall sign and plaque support, owned versus active counts, effective membership, direct-rank authority, private inspection, multi-currency payment, grant expiry/revocation, origin/config revalidation, relocation, combined dissolution and malformed financial evidence. Faults before/after register writes verify known-image restoration and conservative uncertain-outcome recovery. `InfluenceRestartScenarios` reboots the server with saved world/player/config/journal files and checks persisted territory, age, grant consumption and one-time payment finalization.

The selected-block fixture patches only Atlas test players' `CurrentBlockSelection` getter to retain the client target across ticks. Native block placement, support, range/protection and server services are exercised directly; production has no test selection hook. Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Influence'`. Runtime scope, provisional defaults, commands and deferred enforcement are in the production project's `SOI_FOUNDATION.md`.


## SoI membership maintenance

`InfluenceMaintenanceTests` checks active-count floors, zero-active exemption, maximum applicable membership conditions and original newest-founded order. Maintenance scenarios in `InfluenceScenarios` cover continuous deadlines under further losses/config changes, calendar independence, direct/inherited full membership and Initiate exclusion, rank/configuration event listeners, authorized event/login notices without repeated warning spam, manual capacity reduction/reactivation, zero grace, recovery guards, faction dissolution, schema-1 component migration and known/uncertain write failures. Required deadline/history evidence rejects omitted or extended shortages while preserving bytes.

`InfluenceMaintenanceRestartScenarios` reboots a real server with two saved shortages: one still in grace and one overdue. Startup must retain the unexpired original deadline and disable only enough newest-founded records on the overdue side, exactly once. Injected UTC clocks leave the computer clock unchanged; no user world/configuration is edited. Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Influence'`. See the production project's `SOI_MAINTENANCE.md` for implemented behavior and remaining authority/tax design gates.


## Territorial authority and direct establishment grants

`TerritoryGeometryTests` checks union/intersection/subtraction against independent enumeration, holes, canonical geometry and large coordinates. `TerritoryHistoryTests` covers ordered resolution, spatial day-20 subdivision versus day-10 whole-parcel continuity, complete loss/return, once-only coverage, invalidated choices, retained source replay, jurisdiction-safe assembly and audit-evidence corruption.

The authority cases in `InfluenceScenarios` exercise native quoted commands, owner choices, custom categories, direct affiliation, full effective membership, explicit rank delegation, grant revocation/expiry, exact approved acquisition/expansion, ledger funding, known/uncertain write failures, reentrancy guards and original-byte migration backups. Standalone native-failure fixtures attach the same authority dependency as production.

`TerritoryRestartScenarios` restarts an actual server twice to replay a durable source event saved ahead of its parcel cursor, retain consumed/unused approvals, reconstruct an approved selection after disconnect and verify exactly-once completion evidence. Existing parcel and maintenance restart cases remain separate regressions. Run `./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Territory|FullyQualifiedName~InfluenceScenarios.Authority'`. See the production project's `SOI_AUTHORITY.md` for scope and recorded verification results.

Authority verification 2026-10-29: 140 distinct cases have passing latest outcomes across `authority-core`, `authority-and-influence`, `authority-faults-and-parcels`, `authority-final` and `authority-followup` TRX reports. Intermediate failures and their passing reruns are recorded in `SOI_AUTHORITY.md`; totals overlap and are not a full-suite result. Debug/test and Release builds reported zero warnings/errors.

## Shared billing calendar

`BillingScheduleTests` covers monthly cutoffs, shorter months, exact boundary times, replacement schedules, cadence-preserving skips, invalid calendars, overflow and unchanged JSON for parcel, membership and SoI policy records. `SharedBillingCalendarAlignsAllThreeFeaturesAndPreservesRunningRatesAfterReload` runs inside `InfluenceScenarios` and checks the three live billing paths together on a two-month, month-end cadence. Rate edits and register reloads preserve running cycles; subsequent cycles use the edited rates.

Run the new checks with:

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~BillingScheduleTests|FullyQualifiedName~SharedBillingCalendar'
```

The scoped reports `billing-calendar-regression-1.trx` through `billing-calendar-regression-3.trx` pass 32/32, 15/15 and 4/4 checks. The third report runs the complete `ParcelTaxRestartScenarios` and `InfluenceRestartScenarios` classes. These are real server restarts; the new integrated calendar scenario performs register reloads.

## Admission policies

`AdmissionRulesTests` checks policy defaults and bounds, zero-duration kick settings, UTC expiry, independent manual/kick restrictions, non-shortening repeated kicks, immutable application deadlines, deep copies, JSON round-trips and explicit permission bundles. `AdmissionScenarios` exercises all three admission modes through real commands, separate reviewer/block rights, application outcomes, capacity revalidation, inherited standing, hierarchy blocks, recovery restrictions, forged historical-Mutiny evidence and verified failed-save rollback.

`AdmissionRestartScenarios` must run as a complete two-stage class. It saves a pending application, explicit block, kick restriction, rank grants and faction-type defaults, then restarts the server and checks exact deadlines, offline approval and defaults on a newly founded faction. The existing Mutiny scenario now includes blocked compulsory ownership transfers and a blocked required parent-membership grant, retaining the restrictions and their exception evidence.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~AdmissionRulesTests|FullyQualifiedName~AdmissionScenarios|FullyQualifiedName~AdmissionRestartScenarios'
```

Existing kick/rejoin fixtures explicitly clear temporary restrictions before readmission. Ordinary post-transfer commands wait for native ownership recovery, preserving the shared authorization rules.

## Diplomacy verification

The diplomacy scenarios target Vintage Story 1.22.7 with the installed Atlas runner. Production code has no Atlas dependency.

```powershell
./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~Diplomacy'
```

The new selection contains 20 cases: nine pure rule/validation cases, seven fresh-world command/recovery scenarios, two territory integration scenarios, and two genuine server-restart stages. Run the entire `DiplomacyRestartScenarios` class together; its ordered stages preserve one isolated world and staged native/configuration files.

Coverage includes mutual alliance/peace consent, unilateral hostility/alliance withdrawal, root-only authority, mandatory inheritance across both settlement trees, affiliation independence, expiry and leadership invalidation, hostility-preserving parent admission, secession exemptions, root hosting approval/revocation and atomic rejected saves. Territory scenarios check alliance eligibility, stale acquisition confirmation, ordinary-grant rejection after hostility, root-only enemy exceptions, and live native parcel grants after diplomacy changes. Corruption checks preserve world bytes when a marked diplomacy register is missing. Relationship history retains creation and ending reasons separately.

The existing affiliation leadership-change scenario now waits for native ownership recovery before checking the subsequent approval rejection. Command-registration coverage includes diplomacy. Final report names and distinct latest outcomes are recorded in the production FEATURE_STATUS.md. Real graphical-client interaction and broader multiplayer beta checks remain deferred.

## Configuration initialization and starter profiles

Production defaults are the seven embedded JSON files under `Configuration/Defaults`. The ordinary `Fixtures/ModConfig` folder now explicitly defines the older isolated test profile, including an empty currency catalogue and disabled land fees. `FixtureConfiguration.CopyDefaults` stages all of those files for the first stage of restart fixtures; later stages preserve their live world settings.

```powershell
./Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~ConfigurationRulesTests|FullyQualifiedName~ConfigurationScenarios|FullyQualifiedName~ConfigurationRestartScenarios'
```

The selection contains 25 new cases: 18 resource/filesystem/preservation rule cases, four fresh-server scenarios, and three ordered configuration restart stages. The first-run class intentionally has no ModConfig fixture and checks example founding, the vanilla gear currency, ledger deposits and item-funded parcel acquisition. The partial-profile class checks operator-defined type/currency names and exact file preservation. Missing/invalid settings and retained evidence reject replacement. The restart class saves custom settings and funds, boots with its currency file intentionally absent, then restores that exact file and restarts to verify settings, balances and withdrawals.

Run all of `ConfigurationRestartScenarios` together. Its middle stage deliberately retains an expected unavailable-catalogue startup diagnostic; it is a preservation test. The deferred billing scheduling/restart work is not part of this selection. Report results are recorded in the production Documentation/FEATURE_STATUS.md.

## Opt-in stress profiling

`Profiling/` is excluded from ordinary compilation. To build and run its Atlas workloads explicitly:

```powershell
.\Run-StressProfiling.ps1 -Suite All
```

Choose `Matrix`, `History`, `Billing`, `MixedCurrencies`, `Registry`, or `PaymentStages` for an individual suite. The script builds Release with `RunStressProfiling=true`, writes TRX and structured JSON reports to a timestamped `TestResults/Profiling` directory, and restores the ordinary test assembly afterward. Restore packages using the existing `Run-AtlasTests.ps1` workflow first if needed. Set `VINTAGE_STORY` to the installed 1.22.7 game directory. Run suites serially on an otherwise idle machine; parallel profiling processes distort timings.

The matrix uses 64 known players with 16/24 online, nine faction/currency combinations, 0–4 personal parcels, tiered faction parcels and 1–6 SoIs. Coffer measurements verify actual distinct server sessions, packets and conservation. History is synthetic fixture input, independently checked for balanced alternating transfers; timed payments use the real transaction service. Geometry and monthly billing are separate focused sweeps. Reports distinguish setup from sampled operations, record individual wall-time/allocation/GC observations, and count world-register commits in a separate instrumented pass. These are embedded server service measurements, not rendered-client FPS or proof of live-server capacity.
## Registry/archive comparison benchmark

Run the twenty opt-in registry cases serially:

```powershell
.\Run-StressProfiling.ps1 -Suite Registry -OutputPath C:\Path\To\DisposableResults
.\Profiling\Summarize-RegistryProfiling.ps1 -InputPath C:\Path\To\DisposableResults
```

These reuse the 64-player faction/parcel/SoI layouts and currency profiles. The matrix compares live, archived and mixed history at 24/16 online players; the largest layout additionally tests 10,000 transfers and approximately 58 MiB of live economy JSON. Additional fresh-world cases compare the three billing outcomes in all history states, and a ten-wave case measures receipt growth. The runner restores the ordinary test assembly afterward. `-Suite All` includes the fourteen original cases, these twenty, and the three payment-stage cases below (including the pilot).

Read the production [profiling guide](../SchreisSimpleFactionFramework/Documentation/PERFORMANCE_PROFILING.md#registry-and-archive-comparison) for controls, batch-size choices, save/reload timing scope and sampling limitations. Use the whole fresh-world billing cases: copying a mod register cannot rewind the native calendar. These tests do not alter live configuration, normal world data or gameplay services. All twenty current cases have passing outcomes; the three initial calendar-restoration comparisons were replaced by nine passing fresh-world billing cases. See the production [registry benchmark report](../SchreisSimpleFactionFramework/Documentation/REGISTRY_BENCHMARK_2026-11-21.md) for results and limits.

## Payment write-stage attribution

```powershell
.\Run-StressProfiling.ps1 -Suite PaymentStages -OutputPath C:\Path\To\DisposableResults
.\Profiling\Summarize-PaymentStages.ps1 -InputPath C:\Path\To\DisposableResults
```

`Stage01_Live` and `Stage02_Archived` each run the 1,000 / 10,000 / 35,690-history scales in the largest layout, with three currencies, 24 online players and no open Coffers. `Stage00_Pilot` exercises only 1,000 live history and can be selected directly. All remain excluded from normal discovery. The runner restores the normal assembly after completion.

The test-only `PaymentStageProbe` rewrites reachable payment call sites, preserving targets/opcodes, to measure methods that Release can inline. Publication callbacks remain included in the payment total; unclassified callback work remains in parent self time. Captures distinguish inclusive time from exclusive self time; only exclusive samples partition a payment. Before/after uninstrumented controls expose JIT/GC/order bias. Assertions retain currency conservation, the expected 24 revisions for twelve payments at each scale, two commit/publication calls per payment, coverage counts and timing reconciliation. Setup and patch installation are outside samples. No production source or persistent format changes.

The summarizer requires two completed reports and six scales. It preserves raw captures and reports both time and allocation shares; independent medians are not an additive partition. Read the production [profiling guide](../SchreisSimpleFactionFramework/Documentation/PERFORMANCE_PROFILING.md#payment-write-stage-attribution) for scope and limits.
## Economy write preparation

`EconomyWritePreparationTests` adds sixteen unit cases for replacement-candidate serialization/copy isolation, live inventory-guard eligibility, and posted/held-tax completion evidence in both live and archived records. Four fresh-world Atlas cases cover draft isolation after publication, inventory review and clearance across new states/reload, new parcel reservations and cancellation, and exactly-once acknowledgement of archived prepared receipts. They use the existing `EconomyScenarios` and `ParcelPaymentScenarios` fixtures.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~EconomyWritePreparationTests|FullyQualifiedName~ReplacementEconomyCommitDetaches|FullyQualifiedName~ScopedRecoveryReads|FullyQualifiedName~ScopedCompletionEvidence'
```

The payment-stage suite now asserts nine complete economy copies and three whole-economy snapshots per payment, while retaining five economy validations, two commits, two native register submissions and the existing conservation/revision checks. The historical baseline report retains the original thirteen-copy/five-snapshot counts. Changes in copy count are checked independently of noisy wall-time comparisons; no timing threshold is used as a correctness assertion.
## Scoped replay, territory reads and UTF-8 publication

`RegistryReadEncodingTests` adds five unit cases for immutable live/archived replay projections, duplicate-ID rejection, captured revision and exact legacy/direct UTF-8 equivalence across escaped text and Unicode. Three fresh-world `EconomyScenarios` cases check replay across archival/reload, canonical bytes at the native StoreData boundary, and detached territorial source history through publication/reload.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~RegistryReadEncodingTests|FullyQualifiedName~RegistryReadReplay|FullyQualifiedName~RegistryUtf8Payload|FullyQualifiedName~RegistryTerritoryReads'
```

The current payment-stage benchmark asserts six economy copies, two whole-economy snapshots, five validations and two commits/native submissions per payment. Direct world serialization now produces four UTF-8 payloads (two candidate and two rollback), with no `Serialize<FactionWorldData>` string stage. Historical thirteen-/nine-copy reports remain separate baseline artifacts. Current benchmark conservation, expected revisions and timing reconciliation assertions are retained.
## Explicit full-economy copies

`EconomyDeepCopyTests` compares an independently populated complete model graph against the former JSON round trip and checks detachment of every non-string reference. Eight unit cases cover nested collections/arrays, null shapes, aliased inputs, transient evidence, malformed UTF-16/dictionary behavior, checked values and non-finite numbers. The reflection fixture populates writable public properties/fields so future model additions cannot silently default in an omitted copy assignment.

`ExplicitEconomyCopiesPreserveLiveArchivedAuditAndReplayWithoutAliasing` adds a fresh-world Atlas check for real live/archived snapshot equivalence, validation, audit detail, isolation and exactly-once replay across reload.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~EconomyDeepCopyTests|FullyQualifiedName~ExplicitEconomyCopies'
```

Current payment-stage captures retain six copies, two snapshots, five validations and two commits/submissions, but assert that neither full-economy JSON serialization nor deserialization occurs during the copy path. Required UTF-8 size/save serialization remains. Copies are still detached; the runtime copier uses explicit constructors rather than reflection or serialization.
## Archive proof-checksum reuse

`ArchiveProofReuseTests` adds five unit cases for private witness reuse/transfer, more than one hundred generated nested payload mutations, changed-valid-proof replacement, transient fields, JSON/cold-start behavior and independent context/structure rejection. `ArchiveProofReuseRetainsTamperRejectionReloadAndExactlyOnceReplay` checks warm/cold tamper rejection, unchanged native bytes/revision, restored reload and replay/audit in a fresh Atlas world.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~ArchiveProofReuseTests|FullyQualifiedName~ArchiveProofReuseRetains'
```

The payment-stage profiler now instruments cold `EconomyArchiveReceipt.Checksum` call sites and asserts that unchanged warmed-payment captures never enter that stage. Five validation passes, six copies, two snapshots and two commits/submissions remain. A separate near-limit managed-heap probe warms deserialized receipts only after the latency samples, with full-GC before/after observations; it estimates retained witness cost but includes process-wide/background noise and excludes native memory. The export preserves that probe with the case metadata.
## World-save preparation

`WorldSavePreparationTests` verifies private byte-array isolation, counted UTF-8 equality across payloads/escaping, serialization exceptions and the actual 64 MiB minus-one/exact/plus-one boundaries. Three fresh-world `EconomyScenarios` cases cover exact formatted-byte restoration and cache promotion, uncertain writes/corrupt reloads, and both early and post-finalization economy size guards without native publication.

```powershell
.\Run-AtlasTests.ps1 -Filter 'FullyQualifiedName~WorldSavePreparationTests|FullyQualifiedName~CachedRestorationRetains|FullyQualifiedName~UncertainPublicationAnd|FullyQualifiedName~StreamedSizeChecks'
```

Current payment-stage captures retain both publications and all five validation passes. They expect two world UTF-8 encodings, two private restoration-byte copies and four counted economy UTF-8 size passes. Cold deserialization/initialization is measured separately after each scale's payments, with zero native writes, unchanged bytes/revision and three samples after an excluded warmup. It is an in-process reload with cold proof witnesses, not a new engine process or cold OS cache.

## Sustained economy and native queue stability

The opt-in `StressProfilingScenarios.Sustained01_MixedWorkloadAndSave` and `Sustained02_RestartRetainsFundsCoffersAndExactlyOncePayments` must run together. They reuse the largest fixture with 64 known/24 online players, 43 factions, 326 parcels, 103 SoIs and three currencies. The full workload seeds 35,690 balanced historical transfers and executes 120 real payments, Coffer inventory round trips, two complete monthly cutoffs and native saves, then performs a real restart and verifies funds, issuance, all 24 Coffers and cross-currency duplicate-payment protection.

```powershell
.\Run-StressProfiling.ps1 -Suite Stability -OutputPath C:\path\to\results
.\Profiling\Summarize-Stability.ps1 -InputPath C:\path\to\results -OutputPath C:\path\to\summary.json
```

For a setup/instrumentation pilot only, set `SSFF_STABILITY_PILOT=1` in the invoking process and clear it before the full run. The pilot uses 1,000 history records and two windows of three payments per phase. It still executes both full billing cutoffs and the restart. Its output files have a `sustained-pilot-` prefix; the full-result exporter rejects pilot-only reports.

Work executes through the native server task queue, with a following probe and Atlas busy-pass measurements. Individual payment timing, complete monthly-batch timing and native save completion are reported separately. Periodic diagnostic full GC occurs outside operation timing; retained memory is interpreted alongside legitimate record growth. Atlas's controlled ticks/headless clients do not establish rendered-client responsiveness, real network latency, overnight leak freedom or an acceptable maximum server pause. There are 39 opt-in cases after adding these two; ordinary discovery remains separate.

The profiling class uses the existing ordinal stage orderer and a private restart seed fixture. Its other scenarios still use fresh worlds; their initial seed configuration is the normal test fixture. No production test dependency or game command is added.

## Batched billing trial (2026-11-22)

The production trial uses `BillingBatchAttempts=32` and `BillingBatchIntervalMilliseconds=1000`. The ordinary fixture explicitly sets a zero interval for deterministic calendar-jump cases. Individual bounded-work and pacing scenarios override that setting; the sustained workload uses the real one-second interval.

- `BillingProgressTests` covers limits, detached continuation data, invalid cursors and retry fairness: an incoming credit revisits a failed group only when its earliest bill can now be paid.
- `InfluenceScenarios.BatchedBillingBoundsAttemptsRetainsCommittedBatchesAndResumesSavedCursor` issues 35 bills, checks the 32-attempt boundary, status/authority, deposits, blocked spending, unrelated currencies, oldest-debt priority and exact native-byte restoration after an accepted write throws. It reloads the saved cursor and delivers held credits without charging twice.
- `EconomyScenarios.CofferRemainsReadableAndAcceptsDepositsButCannotSpendAnAffectedCurrencyDuringBilling` exercises actual Coffer packets and inventory movement while a cohort is paused, then verifies withdrawal after completion.
- The ordered `ParcelTaxRestartScenarios` pair now saves a real paused cursor with already-credited, held and unpaid bills, restarts the server and finishes exactly once.
- `CatchUpSuspendsAtTheEarlierCutoffBeforeBillingLaterTerritory` retains the earlier-cutoff suspension assertions, uses the new batch-publication fault point, tests pause/resume before a cursor exists and drains separate chronological callbacks.

The sustained profiling pair records every batch, the initial callback, total cutoff time, per-payer/currency lock windows and locked/unrelated payment probes. Older unpaced service profiles drain fixture callbacks synchronously and do not establish pacing responsiveness. See [the billing review](../SchreisSimpleFactionFramework/Documentation/BILLING_BATCHING_REVIEW_2026-11-22.md) and [operator controls](../SchreisSimpleFactionFramework/Documentation/BATCHED_BILLING.md).
Final billing-trial verification: 723 distinct ordinary cases have passing latest outcomes, with no gaps. Four isolated batches initially passed 721/723; the restart fixture's obsolete extra advancement and its dependent stage were corrected and passed the three-case focused rerun (which also strengthens after-write rollback). The full-size sustained/restart pair passed 2/2 separately. Normal discovery excludes the 39 opt-in profiling cases. The normal and profiling builds are clean, and the restored production DLL matches the full-regression/rerun hash. See the review's structured coverage record for the initial and replacement outcomes.
## Scoped billing preparation reads (2026-11-22)

`ChargePreparationAvoidsHistoryCopiesForUnchangedTermsAndPreservesRevisionsAndBalances` checks zero economy/whole-world snapshots for no-op synchronization, one economy candidate for changed terms, preserved duplicate-request history, conflict rejection and unchanged balances. `ChargeAndCutoffMetadataRestoreNativeBytesWhenAcceptedWriteThrows` verifies accepted-write rollback for both kinds of metadata. Archived-payment coverage also forbids archive detail resolution during charge synchronization. The targeted run passed 32/32; normal discovery is 725, with the full suite not repeated in this iteration.

For a matched preparation comparison, set `SSFF_BILLING_PREPARATION_ONLY=1` and run the sustained pair. It retains the full 35,690-history fixture but uses two one-payment windows per history state. Reports use `sustained-preparation-*` and are not accepted as full 120-payment stability evidence. Baseline/refined pairs passed 2/2 each. Remove that environment variable to return to the full workload. See [the scoped preparation review](../SchreisSimpleFactionFramework/Documentation/BILLING_PREPARATION_READS_2026-11-22.md).