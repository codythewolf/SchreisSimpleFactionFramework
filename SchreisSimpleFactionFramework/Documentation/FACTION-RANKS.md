# Faction ranks: agreed design and implementation stages

Each faction owns its rank definitions, names, precedence and direct-member assignments. Stable IDs survive renaming. Exactly one Leader exists. Mandatory types are Initiate, Member, Officer and Leader; optional custom ranks sit strictly between Member and Officer and may be peers. Permissions are explicit, not inherited from precedence. Administrative powers apply only in the faction granting them.

Rank IDs are scoped to the faction: the pair of faction ID and rank ID is the permanent identity. Mandatory default IDs are `initiate`, `member`, `officer`, `leader`; custom IDs are generated. Rank names cannot shadow another rank's ID. Initiate and Member remain free of administrative permissions, so automatic recognition and future automatic promotion cannot confer administration.

Initiates count for eligibility, capacity and conflicts but their membership grants no native chat or ancestor benefits. Member and higher qualify for ordinary benefits up residential ancestors. Affiliations grant none. Qualifying sources combine; administration never inherits. Full descendant standing raises existing direct ancestor Initiates to Member permanently. Direct admission to an ancestor grants at least Member when qualifying descendant standing exists, otherwise the configured entry rank (default Initiate). Entry ranks cannot contain administrative permissions or be Officer/Leader. Founders are Leader. Legacy direct members migrate to Member. Former Leaders become Officer on leadership transfer.

Delegated invite, revoke, kick, promote and demote permissions are separate. Both the target's current and assigned rank must be strictly below the actor; no delegated self-assignment. Assignment also requires an explicit destination-rank allowlist. Officer defaults: invite, revoke and kick only. Kickdown, rank configuration, leadership, hierarchy, affiliations and dissolution remain Leader/server-administrator powers. Entry policy and rank permission edits are validated together. Rank deletion requires an explicit replacement and review of affected members and references; mandatory ranks cannot be deleted. Configuration changes are atomic.

Delegable faction settings in stage one: name, description, faction-specific charter title/text, invitation lifetime (within server limits). These never modify the shared faction type. New configuration privileges default off. Audit reading is a separate permission. Future admission/visibility/claim settings require their own design.

## Stages

1. Rank storage and schema migration; configuration, assignment, entry ranks, delegated membership and configuration permissions; rank-aware native Member/Owner chat synchronization; inspection and global faction-tagged audit history. No native Op authority is granted. Existing saves need no manual edits.
2. Owner-configured automatic Initiate-to-Member promotion, disabled by default, all conditions required: uninterrupted faction duration, first-server-join tenure, explicitly submitted item requirements. Time is elapsed UTC including offline time; check login and periodically. Rejoining resets faction duration. Payment must not double-charge or partially complete.
3. Parent-record minimum rank for immediate child leaders: reference exact parent rank ID, Member default, never Leader. Equal/higher precedence satisfies standing; initial grants are exact and parent-approved. Child leadership transfer needs parent consent if successor lacks standing. Prevent demotion below floor. Review promotions when raising floor. Former child leadership retains parent standing. Separation may remove conflicting memberships through explicit friendly departure or the unilateral loyalty rules; retained memberships keep their ranks.
4. Claims: distinguish ordinary member benefits, Initiate restrictions and per-claim individual exceptions; verify native claim behavior before enforcement. Native ranks alone do not implement these policies. Future tax configuration separates policy, collection, financial inspection and spending.

Invitation-only, open and application-based player admission use the configured entry policy and shared membership commit path. Application review and admission-block permissions are independently assignable; only Leaders/server administrators configure admission policy. See [admission policies](FACTION-ADMISSION.md). Automatic promotion and child-leader minimum ranks are implemented below.

Audit: one server-wide, world-separated rotating JSON-lines history outside faction save records. Record successful state changes (not read-only commands), event ID, UTC, actor UID/name, administrator use, affected faction IDs and before/after data. Leaders and delegated audit readers see only their own faction's portion; administrators see all. Retention is server-configured. Audit-write failure must not reverse or misreport committed gameplay state.

## Stage one commands

All `/faction` commands use space-separated arguments. Enclose each faction/rank name or value containing spaces in double quotes; see `COMMAND-SYNTAX.md`. Rank references accept the stable ID or current name, ignoring case. Faction names use their current display name. Only Leader/server administrators can configure the rank system.

```text
/faction ranks "Test Town"
/faction rank "Test Town" create Treasurer 500
/faction rank "Test Town" create "Guard Captain" 500
/faction rank "Test Town" rename Treasurer Steward
/faction rank "Test Town" precedence Steward 600
/faction rank "Test Town" permission "Guard Captain" Kick true
/faction rank "Test Town" permission officer Promote true
/faction rank "Test Town" permission officer Demote true
/faction rank "Test Town" assignable officer "initiate,member,Steward,Guard Captain"
/faction rank "Test Town" entry initiate
/faction setrank "Test Town" PlayerName member
/faction setrank "Test Town" PlayerName "Guard Captain"
```

Default precedence is Initiate 0, Member 100, Officer 10000, Leader 20000. Custom ranks must lie strictly between Member and Officer. All precedence values may be adjusted while preserving these boundaries and assignment references. Maximum 100 definitions per faction; names are 1–48 letters/numbers, spaces, apostrophes or hyphens, beginning with a letter/number.

Permission names:

| Permission | Scope |
|---|---|
| Invite | Issue invitations and view outgoing invitations |
| RevokeInvitations | Withdraw invitations |
| Kick | Remove strictly lower-ranked direct members; never kickdown |
| Promote | Assign a permitted destination above the target's current rank |
| Demote | Assign a permitted destination below the target's current rank |
| RenameFaction | Rename the faction and synchronize its linked chat name |
| EditDescription | Edit the faction's descriptive text |
| EditCharter | Edit faction-record charter title/text |
| ConfigureInvitationLifetime | Override invitation duration for this faction |
| ReadAudit | Read this faction's administrative history |

Both Promote and Demote are needed to move a member between peer ranks. Delegated assignment requires the destination in the actor's assignable list; both the current and destination rank must be strictly below the actor. `assignable "rank" none` clears that list. Permission counts never determine precedence. Rank changes do not grant native Op status.

### Permission aliases

The Leader or a server administrator can use a bundle name wherever the rank `permission` command accepts an individual permission.

| Alias | Explicit permissions |
|---|---|
| `manageMembers` | Invite, RevokeInvitations, Kick |
| `manageRankAssignments` | Promote, Demote |
| `manageFactionDetails` | RenameFaction, EditDescription, EditCharter, ConfigureInvitationLifetime |
| `manageLedger` | LedgerView, LedgerDeposit, LedgerWithdraw, LedgerPay, ManageCoffers |
| `manageSOI` | FoundSoI, RelocateSoI, DeleteSoI, DisableSoI, ReactivateSoI |
| `manageEstablishment` | ConfigureEstablishmentPolicy, IssueEstablishmentAuthorization, RevokeEstablishmentAuthorization |
| `manageTaxes` | ConfigureParcelTaxes, ViewParcelTaxBills, PayParcelTaxes, ViewParcelTaxReceivables, IssueParcelTaxNotebooks, ForgiveParcelTaxes |
| `manageApplications` | ViewApplications, ApproveApplications, RejectApplications |
| `manageAdmissionBlocks` | BlockAdmissions, UnblockAdmissions |

```text
/faction rank "Test Town" permission officer manageLedger true
/faction rank "Test Town" permission officer manageMembers false
```

Names ignore case. The command expands an alias immediately and saves individual permissions. Enabling is idempotent. Disabling removes every permission in that bundle, including permissions granted individually earlier. There is no persistent bundle assignment or grant-source tracking. Future permissions require explicit assignment. `/faction ranks` shows the resulting individual grants. The existing `configureTaxes`, `viewTaxReceivables`, `issueTaxNotebooks` and `forgiveTaxes` shortcuts remain supported.

`ReadAudit` remains individually assigned. Bundles do not grant structural powers, rank-definition editing, ownership, or assignable-rank lists. Existing entry-rank safety and delegated assignment limits still apply. `manageTaxes` covers both parcel and membership tax administration.

### Authorization during recovery

Pending removal, native ownership recovery and membership recovery block ordinary faction changes, including cosmetic edits and administrator-issued changes. The faction register checks locked records again before committing. Explicit recovery completion may update only the recovering faction's locked record. Invitation, hierarchy, ledger/Coffer management, parcel management, influence and tax-configuration entry points share the faction availability check.

Authorized inspection remains available under its existing permission rules. Native synchronization, membership-recovery completion and removal completion remain available. Background financial settlement retains its own transaction and ledger safeguards.

Entry ranks must be Initiate, Member or a custom rank without permissions or assignment privileges. Changing permissions on the configured entry rank must preserve that rule. Entry-policy changes affect future admissions. Existing members are not reassigned.

Deletion is reviewed before application:

```text
/faction rank "Test Town" previewdelete Steward member
```

The preview lists affected members and supplies a confirmation command with IDs and a token. Run the supplied command to apply. Changing any faction record invalidates the token. Deletion redirects entry, child-leader minimum and assignable-rank references, checks the resulting definitions and assignments, and saves once. Mandatory types cannot be deleted. A replacement that would leave a child leader below the new minimum is rejected; promote affected leaders explicitly before retrying.

Faction creation and renaming reject names that match another faction's stable ID, ignoring case. Saved-record validation enforces the same rule, so name-or-ID lookups cannot select a different faction through a name collision.

## Delegated faction settings

```text
/faction rank "Test Town" permission officer EditDescription true
/faction config "Test Town" description "Our riverside settlement"
/faction config "Test Town" name "Riverside Town"
/faction config "Riverside Town" chartertitle "Charter of Riverside Town"
/faction config "Riverside Town" chartertext "Our settlement rules"
/faction config "Riverside Town" invitationlifetimeminutes 120
```

Text overrides accept up to 2000 characters of plain text without markup or line breaks. `description none` clears the description. Charter values of `default` return to the type template; existing physical charter parchments are not rewritten. Invitation lifetime accepts 1–10080 minutes, or `default` to inherit the type setting. Existing invitation expiry timestamps are unchanged. No faction configuration command changes the shared faction type.

## Inspection and audit

```text
/faction access "Riverside Town"
/faction access "Riverside Town" PlayerName
/faction members "Riverside Town"
/faction info "Riverside Town"
/faction audit "Riverside Town" 1
/faction audit "*" 1
```

Access inspection explains direct rank, qualifying chat sources and local administrative permissions. Another player's detailed access is Leader/server-admin only. Initiates may inspect their own status/rank definitions and leave; roster/tree inspection requires full qualifying membership. Read-only inspection writes no audit events. The global `*` audit view is server-admin only. Faction-filtered audit views show only that faction's part of multi-faction events; the server's JSON-lines files retain full before/after snapshots.

Audit files are stored under `VintagestoryData/FactionFrameworkAudit/<world-identifier-hash>/audit-*.jsonl`. Server settings in `ModConfig/factionframework-audit.json` default to 90 days retention and 5 MiB per file. Retention supports 1–3650 days and file limits at least 65536 bytes; rotation occurs before the next append once a file reaches the limit. An individual event may exceed the limit. Settings are read on first write after startup; restart to apply manual edits. An audit failure logs a warning and notifies a connected command actor, while preserving a successful gameplay change.

Schema 2–8 saves migrate to schema 9 on load (including the economy component); version 5 preserves its existing policies and approvals. Version 2 preserves leaders and assigns other direct members Member; later versions preserve existing ranks. Original bytes are retained once under the world-save key `schreissimplefactions:factiondata:backup-v2`, `:backup-v3`, `:backup-v4`, `:backup-v5`, `:backup-v6` , `:backup-v7` or `:backup-v8`; migration is audited. Versions 2/3 start previously unknown membership clocks at migration and disable automatic promotion. Version 4 preserves its promotion policies and clocks. Parents migrating from versions 2–4 default their child-leader minimum to the mandatory Member ID. Existing immediate child leaders gain direct Member standing where needed; higher direct ranks are preserved. When migrating versions 2–4, pending founding/admission/successor approvals are cleared so they cannot silently authorize a new rank grant. If a parent's member limit cannot accommodate migration, the original save is preserved and faction functionality is disabled with an explanatory log message; increase that type's limit in the config and restart. Unsupported or malformed saves also remain preserved. Newly founded factions default to Initiate admission. Rank-based parcel policies and shared tax administration grants are implemented. See [the tax guide](TAX_OBLIGATION_SPECIFICATION.md) for the available grants.

## Automatic promotion

Each faction stores its own policy. Only its Leader or a server administrator may configure it. Policies start disabled, apply to existing and future direct Initiates, require all conditions, and promote only to the mandatory Member type (using its configured name). Other ranks are untouched.

Configure the conditions first, then enable:

```text
/faction promotion "Test Town"
/faction promotion "Test Town" membershipminutes 60
/faction promotion "Test Town" serverminutes 1440
/faction promotion "Test Town" item game:gear-rusty 2 consume
/faction promotion "Test Town" item game:stick 1 keep
/faction promotion "Test Town" enabled true
```

Durations accept 0–5256000 minutes. Zero disables that duration condition. An enabled policy with no time/item requirements promotes eligible online Initiates immediately. Policy edits check online Initiates immediately; checks also run on admission, login and every 30 seconds. Disabled faction types and factions undergoing removal/recovery do not promote. Disabling a policy never demotes existing members.

Membership duration uses elapsed UTC since the current uninterrupted direct membership began, including offline time. Leaving or being kicked deletes that timestamp; rejoining starts again. Rank changes do not reset membership duration. Thus a manually demoted Initiate may qualify again under the enabled policy; this is not a suspension mechanism.

Server tenure uses the game's persisted UTC `FirstJoinDate`, independent of faction rejoining. The engine stores that date only to the minute. We conservatively use the end of the recorded minute, so tenure qualification may take up to an extra minute but never occurs early. Unavailable or invalid native dates block a nonzero server-tenure requirement rather than bypassing it.

Any item requirement, including `keep`, requires explicit submission:

```text
/faction access "Test Town"
/faction submitpromotion "Test Town"
```

No items are taken by background checks. Submit only when all time requirements and all carried-item requirements are satisfied. Hotbar and backpack storage count; equipped bags do not. Requirements support item codes, not blocks; quantities are 1–1000000, at most 32 distinct items. The entire submission is checked before any inventory change. Consumed items can span stacks; kept items remain. Failed faction storage restores consumed items, and retry after successful promotion cannot charge again. There are no partial deposits, escrow or reusable payment credits.

```text
/faction promotion "Test Town" removeitem game:stick
/faction promotion "Test Town" clearitems
/faction promotion "Test Town" enabled false
```

Automatic promotions are audited as system actions. Explicit submissions retain the player's identity in the audit. Access inspection shows enabled state, time remaining and item requirements. Qualifying full descendant membership still supplies the agreed permanent ancestor Member recognition independently of these policies.

## Child-leader minimum ranks

Each parent stores `ChildLeaderMinimumRankId`, defaulting to its mandatory Member ID. Only the parent Leader or a server administrator can configure it. Choose Member, a custom rank, or Officer by name or stable ID; Initiate and Leader are forbidden. Only immediate children are affected. A town leader's parent rank never grants an administrative rank in the grandparent.

```text
/faction childleader "Test Province"
/faction childleader "Test Province" preview Steward
```

The preview names the exact office, its permissions and affected leaders, and supplies a `set` command with a confirmation token. Run that command to save the policy and all reviewed grants atomically. Any saved faction change invalidates the preview. Existing direct ranks at equal or higher precedence are preserved, including differently named peer offices. Leaders below the floor receive the exact selected rank. Lowering the floor never demotes anyone.

Founding and attachment approval now explicitly include the configured parent rank if needed. They still require parent Leader/server-admin consent through `approvechild` or `approveparent`, or direct action by a shared leader/admin. The grant bypasses the ordinary entry rank, so an Officer minimum is allowed even though an administrative entry rank is forbidden. Capacity and membership conflicts are checked before founding charges and before attachment commits.

For a leadership successor who already has a qualifying direct parent rank, ordinary nomination and acceptance suffice. Otherwise:

```text
/faction nominateleader "PlayerName" "Test Town"
/faction approvechildleader "Test Town"
/faction acceptleader "Test Town"
```

The child Leader nominates, the parent Leader approves the exact parent office, and the nominee accepts. `/faction revokechildleader "Test Town"` withdraws that consent. Consent is tied to that nomination, parent, parent leader, rank definition and nomination expiry. Replacing/cancelling a nomination, changing the relationship or changing the selected office invalidates it. Capacity failure consumes no consent and changes neither leadership nor membership; retry after resolving the limit. Server administrators may explicitly force transfer with `setleader`; all rank and capacity invariants still apply.

Demotion, departure and kick cannot remove a current direct child leader's required parent standing. Rank reordering and deletion must preserve all child-leader floors as well as ordinary rank constraints. After a leadership change, the former child leader keeps their parent membership/rank; ordinary authorized changes can then be made. `/faction access` identifies the floor and the children causing it.

Friendly separation requires immediate-parent approval. A child leader may explicitly relinquish their own conflicting former ancestor memberships while separating:

```text
/faction separate "Test Town" leaveparents
```

Run `/faction approveseparation "Test Town"` as the immediate parent Leader first, then copy the preview's confirmation command. This saves the explicit departures and separation atomically. It never removes other players' memberships, never permits leaving a faction the caller leads, and rejects unresolved conflicts or other child-leader obligations. Moving between parents requires separation first, followed by fresh destination approval. `/faction secede` provides unilateral separation with loyalty-based removals, Mutiny and optional traitor consequences; see `FACTION-SEPARATION.md`.


## Ledger delegation

`LedgerView`, `LedgerDeposit`, `LedgerWithdraw`, `LedgerPay` and `ManageCoffers` are independent direct-rank permissions. Leaders and server administrators have full access; inherited membership grants no ledger administration. Mandatory Initiate/Member and entry ranks retain their administrative-permission restrictions. Ledger disposal configuration belongs to the Leader/server administrator. See [ECONOMY.md](ECONOMY.md) for commands and fund-disposal rules.


## SoI management

Direct rank permissions `FoundSoI`, `RelocateSoI`, `DeleteSoI`, `DisableSoI` and `ReactivateSoI` are independently assignable. `manageSOI` expands to those five explicit stored grants in `/faction rank <faction> permission <rank> manageSOI true|false`; it grants no `LedgerPay` or future permissions. Existing entry-rank safety checks apply. See [SOI_FOUNDATION.md](SOI_FOUNDATION.md) for commands, inspection visibility and administration. Related permission aliases are listed above, including application and admission-block management.

SoI shortage notifications and maintenance inspection use direct SoI management permissions; inherited membership affects capacity but does not inherit administrative rights. Episode start/recovery/disabling history remains behind `ReadAudit`. See [SOI_MAINTENANCE.md](SOI_MAINTENANCE.md).

## Governing establishment permissions

`ConfigureEstablishmentPolicy`, `IssueEstablishmentAuthorization` and `RevokeEstablishmentAuthorization` are separate explicit direct-rank permissions. They are not included in `manageSOI` and are not implicitly added to Officer. Leader/server-administrator authority remains. They confer no applicant-faction or parcel management rights. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md).
