# Faction Framework command reference

Use this reference for the Vintage Story 1.22.7 build. For setup, negative cases and space to log exact in-game replies, use the [manual command testing checklist](COMMAND-TEST-CHECKLIST.md).

## Contents

The index links to each root command and its main multi-step subcommands. Within each root, subcommands are alphabetical.

- [Reading the syntax](#reading-the-syntax)
- [`/faction`](#faction)
  - [`admission`](#faction-admission)
  - [`application`](#faction-application)
  - [`diplomacy`](#faction-diplomacy)
  - [`establishment`](#faction-establishment)
  - [`parcelpolicy`](#faction-parcelpolicy)
  - [`promotion`](#faction-promotion)
  - [`rank`](#faction-rank)
  - [`soi`](#faction-soi)
  - [`tax`](#faction-tax)
  - [`membertax`](#faction-membertax)
- [`/factiontype`](#factiontype)
  - [`requirement`](#factiontype-requirement)
- [`/factiontag`](#factiontag)
- [`/parcel`](#parcel)
  - [`addsubplot`](#parcel-addsubplot)
  - [`authority`](#parcel-authority)
  - [`buy`](#parcel-buy)
  - [`claim`](#parcel-claim)
  - [`expand`](#parcel-expand)
  - [`gift`](#parcel-gift)
  - [`offer`](#parcel-offer)
  - [`policy`](#parcel-policy)
  - [`rules`](#parcel-rules)
  - [`sale`](#parcel-sale)
- [`/currency`](#currency)
- [`/ledger`](#ledger)
  - [`archive`](#ledger-archive)
  - [`billing`](#ledger-billing)
  - [`disposal`](#ledger-disposal)
  - [`dissolve`](#ledger-dissolve)
  - [`taxresolve`](#ledger-taxresolve)
- [`/coffer`](#coffer)
- [`/factionsync`](#factionsync)
- [`/factiongroupdebug` (source builds with diagnostics enabled)](#factiongroupdebug)
- [`.territorymap`](#territorymap)
- [Parcel rule arguments](#parcel-rule-arguments)
- [Vintage Story command guards](#vintage-story-command-guards)

## Reading the syntax

- `<argument>` is required, `[argument]` is optional, and `…` indicates that more arguments may follow. A pipe in the explanatory text separates choices. Type one choice into chat. Wrap individual values containing spaces in straight double quotes, such as `"North Field"`. For native `Word` and `All` parsers under `/factiontype`, `/factiontag` and `/factiongroupdebug`, follow the examples in those sections.
- Use the listed faction or parcel name where an entry says `name`. A `ref` accepts a name or stable ID where documented. `@held` references the parcel named by a held document where supported. Use a faction type ID from your server configuration, such as `region` or `settlement` in the bundled examples.
- Ledger references include `me`, `player:<nameOrUid>`, `faction:<nameOrId>`, `server` and a stable ledger ID. Quote a complete reference containing spaces, for example `"faction:Harbor Council"`. Monetary amounts are whole currency base units unless the argument explicitly represents an area rate or percentage.
- A `page` starts at 1. Commands with an optional faction use their own default-faction lookup and may require an explicit name if the choice is ambiguous. For `members` and `tree`, use `"" 2` to request page 2 of the default faction.
- **Administrator** means `controlserver` unless a command describes an additional privilege. Faction rights generally come from direct rank permissions. Domain-specific ownership, rank precedence, claim access and recovery checks still apply.
- **Journal** is the default for new worlds. **Legacy** refers to worlds using the legacy economy backend. Where both register a command, this reference uses the shared syntax and calls out meaningful differences. Some registered operations also require their service to be available.
- A preview does not commit a change. Follow its displayed confirmation command and expiry. `/parcel claim confirm` and `/parcel expand confirm` accept the current preview without a token. Most previews print a confirmation using names or a short quote code, followed by the full-token command. Use the form shown and keep the same caller and target. Transaction history and receipts display `tx-` aliases alongside full IDs. Ambiguous aliases require the full ID.

`<schedule>` is an optional pair, `<months> <first, last or dayOfMonth>`. Supply both values or omit both to use the monthly first-day schedule. The interval is a whole number of in-game months. Fixed amounts are whole base units, and per-block rates support hundredths of a base unit. Policy edits use the faction's tax administration authority or server administrator authority. Global maintenance and reminder changes require a server administrator.

## Command tree

Subcommands appear beneath their parent. Where a branch shows a syntax template, fill in the required values before adding the operation.

- <a name="faction"></a> **`/faction`**

  Founding, membership, relationships, ranks, influence, and faction taxes.

  - **`accept`** — `/faction accept <factionName>`

    **Arguments and access** Current invitee. Eligibility is checked again on acceptance.

    **Action and chat note** Joins directly at the applicable entry rank.

  - **`acceptleader`** — `/faction acceptleader <factionName>`

    **Arguments and access** Current, unexpired nominee.

    **Action and chat note** Accepts leadership, subject to membership, hierarchy and native ownership checks.

  - **`access`** — `/faction access <faction> [player]`

    **Arguments and access** Omit player for yourself. Inspecting another player requires Leader or administrator access.

    **Action and chat note** Explains direct rank, effective membership, benefits, promotion and applicable rank floors.

  - <a name="faction-admission"></a> **`admission`**

    - **`info`** — `/faction admission <faction> [info]`

      **Arguments and access** Admission policy inspection.

      **Action and chat note** Shows mode and configured real-time lifetimes.

    - **`mode`** — `/faction admission <faction> mode <mode>`

      **Arguments and access** Leader or administrator. Use `invite` (also `invitation` or `invitationonly`), `open` or `application` (also `applications`).

      **Action and chat note** Changes the direct admission route; leaving application mode closes pending applications.

    - **`applicationlifetime`** — `/faction admission <faction> applicationlifetime <minutes>`

      **Arguments and access** Leader or administrator; positive real minutes.

      **Action and chat note** Changes the lifetime for newly submitted applications.

    - **`kickblock`** — `/faction admission <faction> kickblock <minutes>`

      **Arguments and access** Leader or administrator; real minutes. Use `0` to disable.

      **Action and chat note** Changes the temporary readmission block for future kicks.

  - **`affiliate`** — `/faction affiliate <associationName> <residenceName>`

    **Arguments and access** Association Leader with current residence approval, or applicable administrator authority.

    **Action and chat note** Establishes the affiliation.

  - <a name="faction-application"></a> **`application`**

    Example `/faction application "North Harbor" reject TestPlayer "Please contact an officer"`.

    - **`status`** — `/faction application <faction> [status]`

      **Arguments and access** Your own application.

      **Action and chat note** Shows its status and expiry where applicable.

    - **`withdraw`** — `/faction application <faction> withdraw`

      **Arguments and access** Applicant with a pending application.

      **Action and chat note** Withdraws your pending application.

    - **`list`** — `/faction application <faction> list [page]`

      **Arguments and access** Requires application viewing authority.

      **Action and chat note** Lists current applications and identifiers.

    - **`approve`** — `/faction application <faction> approve <playerOrApplicationAliasOrId>`

      **Arguments and access** Requires application approval authority.

      **Action and chat note** Admits the applicant after current eligibility checks.

    - **`reject`** — `/faction application <faction> reject <playerOrApplicationAliasOrId> [reason]`

      **Arguments and access** Requires application rejection authority.

      **Action and chat note** Closes the application and records the reason if supplied.

  - **`apply`** — `/faction apply <faction>`

    **Arguments and access** Player eligible to apply to a faction in application mode.

    **Action and chat note** Submits a pending application.

  - **`approveaffiliation`** — `/faction approveaffiliation <associationName> <residenceName>`

    **Arguments and access** Residence Leader or administrator.

    **Action and chat note** Authorizes an affiliation request to be completed.

  - **`approvechild`** — `/faction approvechild <player> <type> <parentName>`

    **Arguments and access** Parent Leader or administrator.

    **Action and chat note** Approves one founding by that player with the named type and parent.

  - **`approvechildleader`** — `/faction approvechildleader <child>`

    **Arguments and access** Parent Leader or administrator; a valid succession must be pending.

    **Action and chat note** Approves the proposed successor's parent rank.

  - **`approveparent`** — `/faction approveparent <childName> <parentName>`

    **Arguments and access** Destination Leader or administrator.

    **Action and chat note** Approves admission into the target hierarchy.

  - **`approveseparation`** — `/faction approveseparation <child>`

    **Arguments and access** Immediate parent Leader or administrator.

    **Action and chat note** Grants time-limited friendly separation approval.

  - **`audit`** — `/faction audit <faction> [page]`

    **Arguments and access** Requires audit access. Administrators may use `*` for global history.

    **Action and chat note** Lists faction administration events.

  - **`block`** — `/faction block <faction> <player> [reason]`

    **Arguments and access** Requires authority to block admission.

    **Action and chat note** Blocks new direct membership without removing existing membership.

  - **`blocks`** — `/faction blocks <faction> [page]`

    **Arguments and access** Requires admission restriction inspection authority.

    **Action and chat note** Lists active manual and kick restrictions.

  - **`cancelnomination`** — `/faction cancelnomination <factionName>`

    **Arguments and access** Nominating Leader, nominee or authorized administrator.

    **Action and chat note** Withdraws or declines the nomination.

  - **`checkinvite`** — `/faction checkinvite <factionName>`

    **Arguments and access** Player with an invitation.

    **Action and chat note** Checks whether your invitation can be accepted.

  - **`checkleave`** — `/faction checkleave [factionName]`

    **Arguments and access** Direct member.

    **Action and chat note** Checks departure eligibility without leaving.

  - **`childleader`** — `/faction childleader <parent>`

    **Arguments and access** Parent Leader or administrator.

    **Action and chat note** Shows the required rank for immediate child leaders.

    - **`preview`** — `/faction childleader <parent> preview <rank>`

      **Arguments and access** Parent Leader or administrator.

      **Action and chat note** Previews the proposed rank floor and the affected assignments.

    - **`set`** — `/faction childleader <parent> set <rank> <quoteCodeOrToken>`

      **Arguments and access** Requires a matching preview and parent authority.

      **Action and chat note** Commits the new minimum, named by rank.

  - **`cleartraitor`** — `/faction cleartraitor <faction>`

    Administrator clears the selected faction's originating tag.

  - **`config`** — `/faction config <faction> <setting> <value>`

    **Arguments and access** Authorized Leader, administrator or applicable delegated rank. Settings are `name`, `description`, `chartertitle`, `chartertext` and `invitationlifetimeminutes`. Use `none` to clear the description or `default` for the charter and invitation settings.

    **Action and chat note** Saves the setting. A rename also requests native chat-group reconciliation.

  - **`create`** — `/faction create <type> <name>`

    **Arguments and access** Alias `found`. Requires a player and configured founding eligibility, materials and any currency fee.

    **Action and chat note** Founds an independent faction, sets up its native group and issues a charter.

  - **`createchild`** — `/faction createchild <type> <childName> <parentName>`

    Example `/faction createchild settlement "North Harbor" "Harbor Council"`.

    **Arguments and access** Requires compatible types and the parent Leader, administrator authority or a current founding approval.

    **Action and chat note** Founds beneath the selected parent and applies required parent rank standing.

  - **`decline`** — `/faction decline <factionName>`

    **Arguments and access** Current invitee.

    **Action and chat note** Declines the pending invitation.

  - <a name="faction-diplomacy"></a> **`diplomacy`**

    For `/faction diplomacy <faction> <operation>`, use the following operations. Changes require the Leader of an independent faction or an administrator. Descendants inherit the governing root's relationship.

    Example `/faction diplomacy "Harbor Council" alliance propose "River Guild"`.

    - **`info`** — `[info [otherFaction]]`

      Shows effective diplomacy and its source. A target restricts the display to that pair.

    - **`hostility`** — `hostility <otherFaction>`

      Declares hostility and ends any active alliance with the target.

    - **`proposals`**

      Lists current proposals and hosting approvals, with `p-` and `host-` aliases alongside full IDs.

    - **`reject`** — `reject <proposalAliasOrId>`

      Rejects the receiving faction's incoming proposal.

    - **`withdraw`** — `withdraw <proposalAliasOrId>`

      Withdraws the sending faction's outgoing proposal.

    - **`alliance`**

      - **`accept`** — `alliance accept <proposalAliasOrId>`

        Accepts an inbound alliance and applies it to both hierarchies.

      - **`end`** — `alliance end <otherFaction>`

        Ends an active alliance unilaterally.

      - **`propose`** — `alliance propose <otherFaction>`

        Issues a time-limited alliance proposal.

    - **`hosting`**

      - **`approve`** — `hosting approve <joiningFaction> <destinationParent>`

        Records receiving-root consent for configured traitor-hosting hostility.

      - **`revoke`** — `hosting revoke <approvalAliasOrId>`

        Cancels an unused, unexpired receiving-root approval by its `host-` alias or full ID.

    - **`peace`**

      - **`accept`** — `peace accept <proposalAliasOrId>`

        Accepts peace and returns both hierarchies to neutral.

      - **`propose`** — `peace propose <otherFaction>`

        Proposes an end to hostility.

  - <a name="faction-establishment"></a> **`establishment`**

    Use `/faction establishment <governor> <operation>`. Policy changes and grant operations require the applicable governing faction permissions or administrator authority.

    Example `/faction establishment "North Harbor" neutral false`. [Territorial authority and authorization scope](SOI_AUTHORITY.md)

    - **`confirm`** — `confirm <quoteCodeOrToken>`

      Confirms the current policy or grant preview for this governor.

    - **`grant`**

      - **`acquire`** — `grant <playerOrFaction> <owner> acquire <selectionRef> [expiry]`

        Previews single-use permission for the specified acquisition. Use literal `player` or `faction`. Pass the live `sel-` code from `/parcel claim info`, the full `selection:<id>`, or `@selection` for your own selection.

      - **`expand`** — `grant <playerOrFaction> <owner> expand <parcel> <selectionRef> [expiry]`

        Previews single-use permission for that parcel expansion. Pass the live `sel-` code from `/parcel expand info`, the full `selection:<id>`, or `@selection` for your own selection.

    - **`grants`**

      Lists visible grants and their state, with the `eg-` alias and full ID for each grant.

    - **`info`**

      Shows the governor's establishment policy.

    - **`neutral`** — `neutral <trueOrFalse>`

      Previews allowing or disallowing foreign neutral faction establishment.

    - **`player`** — `player <unrestrictedOrFullmember>`

      Use `unrestricted` or `fullmember`. Previews the personal-parcel eligibility policy.

    - **`revoke`** — `revoke <authorizationAliasOrId>`

      Previews revocation of an unused, unexpired authorization.

  - **`info`** — `/faction info [factionName]`

    **Arguments and access** Aliases `myfaction` and `factioninfo` under `/faction`.

    **Action and chat note** Shows the faction's type, parent, children, leadership and membership summary.

  - **`invitations`** — `/faction invitations`

    **Arguments and access** Alias `invites`.

    **Action and chat note** Lists your unexpired incoming invitations.

  - **`invite`** — `/faction invite <playerName> [factionName]`

    **Arguments and access** Invite authority; target must be known to the server.

    **Action and chat note** Sends a direct invitation, including in application mode.

  - **`invited`** — `/faction invited [factionName]`

    **Arguments and access** Requires outgoing invitation inspection access.

    **Action and chat note** Lists invitations issued by the target faction.

  - **`join`** — `/faction join <faction>`

    **Arguments and access** Player eligible for the target's open admission.

    **Action and chat note** Joins without an invitation or approval.

  - **`kick`** — `/faction kick <player> <factionName>`

    **Arguments and access** Removal authority and applicable rank limits.

    **Action and chat note** Removes one direct membership and may apply a temporary block. Inherited access can remain.

  - **`kickdown`** — `/faction kickdown <player> <factionName>`

    **Arguments and access** Requires authority for the affected memberships.

    **Action and chat note** Removes applicable direct memberships in the target and descendant branch.

  - **`leave`** — `/faction leave [factionName]`

    **Arguments and access** Direct member with no blocking ownership or hierarchy requirement.

    **Action and chat note** Leaves the faction and requests native membership reconciliation.

  - **`list`** — `/faction list`

    **Arguments and access** No arguments.

    **Action and chat note** Lists factions in this world.

  - **`members`** — `/faction members [factionName] [page]`

    **Arguments and access** Use `""` for the default faction when giving a page.

    **Action and chat note** Lists direct and inherited members with their membership source or rank.

  - <a name="faction-membertax"></a> **`membertax`**

    - **`info`** — `/faction membertax <faction> info`

      Shows membership dues, default rate, overrides and next schedule.

    - **`draft`** — `/faction membertax <faction> draft <currency> <defaultAmount> [schedule]`

      Drafts membership dues.

    - **`rank`** — `/faction membertax <faction> rank <rank> <amountOrDefault>`

      Sets the named rank override. Use `default` to remove it or `0` for an explicit exemption.

    - **`enable`** — `/faction membertax <faction> enable`

      Enables the configured dues policy or disables future assessment.

    - **`disable`** — `/faction membertax <faction> disable`

      Enables the configured dues policy or disables future assessment.

  - **`membertaxbills`** — `/faction membertaxbills [faction]`

    Lists your issued membership bills. Omit the faction to view all of yours.

  - **`membertaxpay`** — `/faction membertaxpay <billAliasOrId> [paymentSource]`

    Previews full member-bill payment. Source is `inventory` (default) or `ledger <ledger>`.

    - **`confirm`** — `/faction membertaxpay confirm <billAliasOrId> <quoteCode>` or `/faction membertaxpay confirm <token>`

      Confirms the current membership payment preview within 60 seconds. Rechecks the bill, amount, payer and quoted source before charging.

  - **`nominateleader`** — `/faction nominateleader <player> <factionName> [leave]`

    **Arguments and access** Current Leader or administrator; nominee is a different direct member.

    **Action and chat note** Nominates a successor. `leave` also requests the outgoing Leader's departure upon acceptance.

  - <a name="faction-parcelpolicy"></a> **`parcelpolicy`**

    Use `/faction parcelpolicy <faction> <operation>`. Inspection and configuration use their own faction rights. Updating a template leaves existing copied parcel rules in effect until reapplied or refreshed.

    - **`create`** — `create <name>`

      Creates a reusable template.

    - **`default`** — `default <policyOrNone>`

      Chooses or clears the faction default.

    - **`delete`** — `delete <policy>`

      Deletes a template.

    - **`info`** — `info <policy>`

      Shows one template.

    - **`list`**

      Lists templates.

    - **`remove`** — `remove <policy> <ruleTag>`

      Removes a rule from a template.

    - **`rename`** — `rename <policy> <newName>`

      Renames a template.

    - **`set`** — `set <policy> <ruleTag> <condition> <selector> <scope> [management]`

      Adds or replaces a template rule. See [parcel rule arguments](#parcel-rule-arguments).

  - **`parent`** — `/faction parent <childName> <parentName>`

    **Arguments and access** Child Leader or administrator. Destination admission, membership and diplomacy rules apply.

    **Action and chat note** Attaches a faction to a parent; separate from an existing parent first.

  - <a name="faction-promotion"></a> **`promotion`**

    For `/faction promotion <faction> <operation>`, viewing the policy and changing it have separate access checks. Changes require Leader or administrator authority.

    **Without an operation**

    Shows automatic-promotion eligibility requirements.

    - **`clearitems`**

      Removes all configured promotion item requirements.

    - **`enabled`** — `enabled <trueOrFalse>`

      Enables or disables automatic promotion.

    - **`item`** — `item <itemCode> <quantity> <consumeOrKeep>`

      Adds or replaces an item requirement.

    - **`membershipminutes`** — `membershipminutes <minutes>`

      Sets elapsed real minutes required in the faction; `0` clears that requirement.

    - **`removeitem`** — `removeitem <itemCode>`

      Removes the specified item requirement.

    - **`serverminutes`** — `serverminutes <minutes>`

      Sets elapsed real minutes since first joining the server; `0` clears that requirement.

  - <a name="faction-rank"></a> **`rank`**

    For `/faction rank <faction> <operation>`, configuration is reserved for the Leader and administrators. Use a rank name or ID when an existing rank is required.

    Example `/faction rank "North Harbor" permission "Guard Captain" Invite true`. Permission bundles are `manageApplications`, `manageAdmissionBlocks`, `manageMembers`, `manageRankAssignments`, `manageFactionDetails`, `manageLedger`, `manageSOI`, `manageEstablishment` and `manageTaxes`. The tax permission shorthands are `ConfigureTaxes`, `ViewTaxReceivables`, `IssueTaxNotebooks` and `ForgiveTaxes`. [Rank permissions and aliases](FACTION-RANKS.md)

    - **`assignable`** — `assignable <rank> <commaSeparatedRanksOrNone>`

      Sets which ranks the selected rank can assign. Quote the entire list when a rank name contains spaces. Use `none` to clear it.

    - **`create`** — `create <name> <precedence>`

      Creates a custom rank between Member and Officer. Equal custom precedence is allowed.

    - **`delete`** — `delete <rank> <replacementRank> <quoteCodeOrToken>`

      Confirms the displayed deletion and replacement preview.

    - **`entry`** — `entry <rank>`

      Sets the default entry rank. Administrative privileges are prohibited for ordinary entry.

    - **`permission`** — `permission <rank> <permissionOrAlias> <trueOrFalse>`

      Toggles a permission or a supported permission-set alias.

    - **`precedence`** — `precedence <rank> <value>`

      Reorders a custom rank subject to hierarchy and assignment checks.

    - **`previewdelete`** — `previewdelete <rank> <replacementRank>`

      Previews replacing current assignments and checks references to the rank.

    - **`rename`** — `rename <rank> <newName>`

      Changes the display name while retaining the stable rank ID.

  - **`ranks`** — `/faction ranks <faction>`

    **Arguments and access** Faction rank inspection.

    **Action and chat note** Lists rank names, IDs, precedence and rights.

  - **`recoverinvite`** — `/faction recoverinvite`

    Player retries their native group synchronization following invitation acceptance or departure.

  - **`recoverleave`** — `/faction recoverleave`

    Player retries their native group synchronization following invitation acceptance or departure.

  - **`recovermembership`** — `/faction recovermembership <groupId>`

    Retries saved native membership recovery after an interrupted faction removal. It requires a connected administrator with `controlserver` and `manageotherplayergroups` using the account that started the removal.

  - **`refreshmemberlist`** — `/faction refreshmemberlist [factionName]`

    Reconciles native membership for the target. Alias `refreshmembers`. Requires the applicable faction authority.

  - **`remove`** — `/faction remove <name>`

    **Arguments and access** Aliases `delete` and `disband`. Leader or administrator. Relationships, parcels and financial obligations can block removal.

    **Action and chat note** Removes the faction through its native-group and record cleanup; follow any dissolution or recovery instructions.

  - **`requirements`** — `/faction requirements <type>`

    **Arguments and access** Alias `reqs`.

    **Action and chat note** Checks your configured founding requirements for that type.

  - **`revoke`** — `/faction revoke <playerName> [factionName]`

    **Arguments and access** Requires invitation revocation authority.

    **Action and chat note** Withdraws an outgoing invitation.

  - **`revokeaffiliation`** — `/faction revokeaffiliation <associationName> <residenceName>`

    **Arguments and access** Either Leader or administrator.

    **Action and chat note** Withdraws pending affiliation approval.

  - **`revokechildapproval`** — `/faction revokechildapproval <player> <type> <parentName>`

    **Arguments and access** Parent Leader or administrator.

    **Action and chat note** Cancels the matching founding approval.

  - **`revokechildleader`** — `/faction revokechildleader <child>`

    **Arguments and access** Parent Leader or administrator.

    **Action and chat note** Withdraws parent-rank approval for a successor.

  - **`revokeparent`** — `/faction revokeparent <childName> <parentName>`

    **Arguments and access** Authorized participant or administrator.

    **Action and chat note** Withdraws pending parent admission approval.

  - **`revokeseparation`** — `/faction revokeseparation <child>`

    **Arguments and access** Immediate parent Leader or administrator.

    **Action and chat note** Revokes friendly separation approval.

  - **`secede`** — `/faction secede <childName> [quoteCodeOrToken]`

    **Arguments and access** Departing Leader or administrator under secession rules.

    **Action and chat note** Previews or confirms unilateral separation, including removals, Mutiny and any configured penalties.

  - **`secessionpolicy`**

    **Syntax** `/faction secessionpolicy`

    Administrator inspects or reloads the global policy.

    **Syntax** `/faction secessionpolicy <enabled> <hours> <blockAdmission> [secessionHostility] [hostingHostility]`

    Administrator updates global traitor and hostility consequences. All flags use `true` or `false`.

    - **`reload`** — `/faction secessionpolicy reload`

      Administrator inspects or reloads the global policy.

  - **`separate`** — `/faction separate <childName> [leaveparents] [quoteCodeOrToken]`

    **Arguments and access** Requires current friendly separation approval. Follow the exact confirmation printed.

    **Action and chat note** Previews or confirms approved separation. `leaveparents` requests resolution through removal of conflicting former ancestor memberships.

  - **`setleader`** — `/faction setleader <player> <factionName>`

    **Arguments and access** Administrator. Target is an existing direct member.

    **Action and chat note** Transfers ownership without requiring the player's acceptance.

  - **`setrank`** — `/faction setrank <faction> <player> <rank>`

    **Arguments and access** Leader, administrator or authorized rank assigner. Use rank name or ID.

    **Action and chat note** Assigns a direct rank after precedence, delegation and hierarchy checks.

  - <a name="faction-soi"></a> **`soi`**

    Use `/faction soi <faction> <operation>`. Ordinary mutations require the corresponding faction permission or administrator authority. Preview operations use `confirm <quoteCodeOrToken>` under the same faction; founding and relocation also validate the targeted marker. The current marker rules accept configured sign or plaque types on a supporting block in wilderness or on land owned by the faction.

    Example `/faction soi "North Harbor" found "Market Square"`. See [SoI foundation](SOI_FOUNDATION.md) and [SoI maintenance](SOI_MAINTENANCE.md).

    - **`activate`** — `activate <soi>`

      Previews reactivation subject to membership capacity and unpaid obligations.

    - **`age`** — `age <gameDay> <reason>`

      Administrator correction for faction founding age.

    - **`cancel`**

      Cancels your pending SoI preview.

    - **`config`**

      Shows configured reach, eligibility, costs and capacity rules to authorized viewers.

    - **`confirm`** — `confirm <quoteCodeOrToken>`

      Applies the current preview if still valid. Check the operation and target in the preview before confirming.

    - **`delete`** — `delete <soi>`

      Previews permanent deletion and any unpaid upkeep waiver.

    - **`disable`** — `disable <soi>`

      Previews manual deactivation.

    - **`found`** — `found [name] [paymentSource]`

      Previews a new SoI at the selected marker. Omit the name to generate one. Use `inventory` or `ledger <ledger>`; inventory is the default.

    - **`grant`** — `grant [expiry]`

      Administrator issues a single-use founding authorization. Example expiry `2h`.

    - **`grants`**

      Administrator lists founding authorizations with their `sg-` aliases, full IDs, and status.

    - **`history`** — `history [page]`

      Requires faction audit access. Administrators may use a removed faction's stable ID.

    - **`info`** — `info <soi>`

      Inspects an SoI by name or ID, with extra detail for authorized viewers.

    - **`list`**

      Lists the faction's SoIs and their state.

    - **`maintenance`**

      Inspects membership capacity and grace-period status for authorized viewers.

    - **`reach`** — `reach <soi> <reach>`

      Administrator previews a reach correction.

    - **`relocate`** — `relocate <soi> [paymentSource]`

      Previews moving an existing SoI to the selected marker. Use the same payment source options as `found`.

    - **`revokegrant`** — `revokegrant <grantAliasOrId>`

      Administrator revokes an unused, unexpired founding authorization.

    - **`upkeep`**

      - **`info`** — `upkeep [info]`

        Inspects the faction's upkeep bills with ledger-view authority.

      - **`pay`** — `upkeep pay <billAliasOrId> [ledger <source>]`

        Previews paying one upkeep bill. Defaults to the faction ledger.

      - **`confirm`** — `upkeep confirm <billAliasOrId> <quoteCode>` or `upkeep confirm <token>`

        Confirms the current upkeep preview within 60 seconds. Rechecks the bill, currency, amount, funding ledger, and outstanding faction taxes before charging.

  - **`submitpromotion`** — `/faction submitpromotion <faction>`

    **Arguments and access** Direct Initiate meeting the promotion policy.

    **Action and chat note** Submits the item requirements and promotes if the complete policy passes.

  - <a name="faction-tax"></a> **`tax`**

    Example `/faction tax "North Harbor" draft gears 5 0.25 1 first`. [Tax rules and billing lifecycle](TAX_OBLIGATION_SPECIFICATION.md)

    - **`info`** — `/faction tax <faction> info`

      Shows parcel tax policy and billing status.

    - **`draft`** — `/faction tax <faction> draft <currency> <fixed> <perBlock> [schedule]`

      Drafts the parcel rates and schedule.

    - **`enable`** — `/faction tax <faction> enable`

      Enables the configured policy or disables future parcel tax assessment.

    - **`disable`** — `/faction tax <faction> disable`

      Enables the configured policy or disables future parcel tax assessment.

    - **`estimate`** — `/faction tax <faction> estimate <parcel>`

      Estimates a charge for the named parcel.

  - **`taxforgive`** — `/faction taxforgive <billAliasOrId> <reason>`

    **Arguments and access** Authorized creditor or administrator. Quote a reason with spaces.

    **Action and chat note** Previews forgiveness of an unpaid bill.

    - **`confirm`** — `/faction taxforgive confirm <billAliasOrId> <quoteCode>` or `/faction taxforgive confirm <token>`

      **Arguments and access** Caller with the displayed preview.

      **Action and chat note** Confirms forgiveness.

  - **`taxlog`** — `/faction taxlog <faction> [scope] [view [page]]`

    **Arguments and access** Creditor-log access. Scope `parcel` (default), `membership` or `both`; view `full` (default) or `incoming`. Specify a view before a page. Administrators may use `server` or the stable ID of a former creditor.

    **Action and chat note** Displays a page of creditor activity.

  - **`taxnotebook`** — `/faction taxnotebook <faction> [scope] <view>`

    Example `/faction taxnotebook "North Harbor" membership incoming`.

    **Arguments and access** Creditor notebook issue authority. Scope and view use the log values.

    **Action and chat note** Issues an item with a live view of that scope.

  - **`traitor`** — `/faction traitor <faction>`

    Administrator inspects an originating traitor tag.

  - **`tree`** — `/faction tree [factionName] [page]`

    **Arguments and access** Use `""` for the default faction when giving a page.

    **Action and chat note** Shows the target and its descendant tree.

  - **`unaffiliate`** — `/faction unaffiliate <associationName> <residenceName>`

    **Arguments and access** Either Leader or administrator.

    **Action and chat note** Ends an existing affiliation.

  - **`unblock`** — `/faction unblock <faction> <player> [all, manual or kick]`

    **Arguments and access** Requires unblock authority. Default `all`.

    **Action and chat note** Clears the selected admission restrictions.

- <a name="factiontype"></a> **`/factiontype`**

  Manage faction type definitions. Requires administrator authority. Alias `/ftype`.

  - **`create`** — `/factiontype create <id>`

    Creates a default type definition.

  - **`list`** — `/factiontype list`

    Lists configured types and whether they are enabled.

  - **`reload`** — `/factiontype reload`

    Validates and reloads faction type configuration.

  - <a name="factiontype-requirement"></a> **`requirement`**

    Alias `req`. These subcommands use a type ID and, where applicable, a single-word item code and a positive quantity.

    - **`check`** — `/factiontype requirement check <type>`

      Checks item availability. Aliases `checkreqs` and `checkcosts`.

    - **`remove`** — `/factiontype requirement remove <type> <itemCode>`

      Removes one item requirement. Alias `delete`.

    - **`set`** — `/factiontype requirement set <type> <itemCode> <quantity> <consumeOrKeep>`

      Adds or replaces a positive item requirement. Aliases `add` and `update`.

  - **`set`** — `/factiontype set <id> <property> <value>`

    These operations require administrator authority. The type ID and property, item code, tag name and source arguments are single words. For `set` fields using the native remainder-of-line parser, enter the text value directly, for example `/factiontype set settlement displayname Market Town`.

    Type properties include `category` (`Residence` or `Association`), `allowedparenttypeids` (comma-separated type IDs or `none`), `displayname`, `enabled` (`true` or `false`), `maxmembers`, `chartertitle`, `chartertext`, `admissionmode` and the minute-based `applicationlifetimeminutes`, `kickblockminutes`, `invitationlifetimeminutes`, `childfoundingapprovallifetimeminutes`, `affiliationapprovallifetimeminutes`, `parentadmissionapprovallifetimeminutes` and `leadershipnominationlifetimeminutes`.

    Validates and saves one of the properties above. After a successful edit the framework notifies configuration listeners.

  - **`show`** — `/factiontype show <id>`

    Shows a type's full configuration.

- <a name="factiontag"></a> **`/factiontag`**

  Manage charter substitution tags. Requires administrator authority. Tag names and dynamic sources are single words.

  - **`bind`** — `/factiontag bind <name> <source>`

    Supported charter sources are `faction.name`, `founder.name`, `type.displayName` and `faction.id`. The resolver matches these names exactly. Adding a JSON field such as `Description` does not register a new source. [Configuration guide](CONFIGURATION.md) · [Source registry](../Factions/CharterTagSources.cs)

    Binds a charter substitution to a configured dynamic source, such as `faction.name`.

  - **`list`** — `/factiontag list`

    Lists configured charter substitution tags and sources.

  - **`remove`** — `/factiontag remove <name>`

    Removes the specified tag definition.

  - **`set`** — `/factiontag set <name> <text>`

    Sets a literal replacement, such as `/factiontag set motto By the river we thrive`.

- <a name="parcel"></a> **`/parcel`**

  Inspect and manage parcels, land selections, native protection, and parcel bills.

  - <a name="parcel-addsubplot"></a> **`addsubplot`**

    These administrator subcommands use the parcel selected with [`/parcel create`](#parcel-create) or [`/parcel select`](#parcel-select).

    Example `/parcel create "North Field"`, then `/parcel addsubplot start`, `end`, `info` and `confirm` using the full command prefix each time.

    - **`start`** — `/parcel addsubplot start`

      Captures the first corner at your feet.

    - **`end`** — `/parcel addsubplot end`

      Captures the opposite corner and checks the boundary.

    - **`info`** — `/parcel addsubplot info`

      Displays the temporary corners and validation.

    - **`confirm`** — `/parcel addsubplot confirm`

      Registers the subplot.

    - **`cancel`** — `/parcel addsubplot cancel`

      Discards the temporary corners.

  - **`assemble`** — `/parcel assemble <survivor> <absorbedParcel> [additionalParcels…]`

    **Arguments and access** Same owner; boundary, jurisdiction and good-standing checks apply.

    **Action and chat note** Previews absorbing the selected parcels into the survivor.

    - **`confirm`** — `/parcel assemble confirm [token]`

      **Arguments and access** Caller with an assembly preview issued in the last 60 seconds. Omit the token to use your latest assembly preview.

      **Action and chat note** Assembles the parcels under the survivor's rights.

  - <a name="parcel-authority"></a> **`authority`** — `/parcel authority <parcel>`

    For temporary selections, use [`/parcel claim authority`](#parcel-claim) or [`/parcel expand authority`](#parcel-expand).

    Shows current governing authority for the parcel.

    - **`history`** — `/parcel authority <parcel> history`

      Shows changes in governing authority.

    - **`choose`** — `/parcel authority <parcel> choose <faction>`

      Previews an eligible tie choice.

    - **`confirm`** — `/parcel authority confirm <parcel> <governor>` or `/parcel authority confirm <token>`

      Confirms the tie-break preview.

    - **`sync`** — `/parcel authority sync`

      Administrator reconciles territorial history.

  - **`bounds`** — `/parcel bounds [parcel]`

    **Arguments and access** In-game only. Use a parcel name, stable ID, or `@held` with a parcel document. With no argument, show the parcel at your feet or hide your active overlay.

    **Action and chat note** Shows all registered subplots in amber at your current elevation, including for parcels you don't own. Repeat the command with the same parcel to hide it, or name another parcel in your dimension to switch. The display is private and independent of the blue selection preview.

  - <a name="parcel-buy"></a> **`buy`** — `/parcel buy <parcel> [faction <faction>] [paymentSource]`

    Example `/parcel buy "North Field" ledger me`. [Unowned purchase offers](PARCEL_PURCHASES.md) · [Owned parcel sales](PARCEL_SALES_LEDGER.md)

    **Arguments and access** Recipient defaults to yourself. Payment source is `inventory` (default) or `ledger <ledger>`.

    **Action and chat note** Previews the unowned offer or owner-listed sale, including applicable outstanding obligations.

    - **`confirm`** — `/parcel buy confirm <parcelName> <buy-code>` or `/parcel buy confirm <token>`

      **Arguments and access** Buyer with a matching purchase preview issued in the last 60 seconds. A newer purchase preview replaces the previous one.

      **Action and chat note** Rechecks the parcel, offer, pricing, and approved funding before moving funds. Transfers ownership after successful payment.

  - **`changes`** — `/parcel changes <parcel>`

    **Arguments and access** Parcel name or ID.

    **Action and chat note** Lists boundary-change history.

  - <a name="parcel-claim"></a> **`claim`**

    After opening the selection, use the listed operations with `/parcel claim`.

    Example `/parcel claim new "North Field"`, followed by `/parcel claim start`, `end`, `add`, `preview` and `confirm` under the same prefix.

    - **`new`** — `/parcel claim new [name] [faction <faction>]`

      **Arguments and access** Player; defaults to personal ownership and a generated name. Faction recipient requires authority.

      **Action and chat note** Opens a temporary wilderness selection.

    - **`start`**

      Records the start corner at your feet.

    - **`end`**

      Records the opposite corner, checks the rectangle, and shows its area. A valid rectangle is highlighted in-world for the player who selected it. Adding, discarding, or cancelling the selection clears the highlight.

    - **`mark`** — `/parcel claim mark`

      Arms Parcel Marker or vanilla wooden fence placement for one rectangle. Find **Parcel Marker** in the creative inventory. Set both corners by placement, or place just the end fence if you already set the start. A valid pair shows the blue preview and turns fence surveying off. If the end is rejected, place another end fence. Use `mark` again to turn surveying off manually. Use `add`, `preview` and `confirm` as usual. Confirmation locks each Parcel Marker to its subplot corner. Vanilla fences serve as survey points and remain breakable under normal land permissions.

    - **`add`**

      Includes the validated rectangle in the session. Repeat the corner steps for another subplot.

    - **`authority`** — `authority [faction]`

      Inspects potential authority or selects a valid tied authority.

    - **`cancel`**

      Clears the selection and its preview.

    - **`confirm`** — `confirm [token]`

      Commits the current valid preview within 60 seconds. The optional token identifies the specific preview.

    - **`discard`**

      Clears pending corners while retaining rectangles already added.

    - **`info`**

      Shows pending and added geometry, plus applicable fee information.

    - **`preview`**

      Reviews authority, charges and payment source. With no source, uses carried inventory.

      - **`inventory`** — `preview inventory`

        Previews the charges using carried inventory.

      - **`ledger`** — `preview ledger <ledger>`

        Previews the charges using the specified ledger.

    - **`remove`** — `remove <subplotAliasOrId>`

      Removes an already-added rectangle from the temporary selection. Use the `t-` alias or full ID shown in `info`.

  - <a name="parcel-create"></a> **`create`** — `/parcel create [name]`

    **Arguments and access** Administrator in the world. Omit the name to generate one.

    **Action and chat note** Creates and selects an empty unowned draft.

  - **`discard`** — `/parcel discard <draft>`

    **Arguments and access** Administrator. Draft must be empty and unowned.

    **Action and chat note** Previews deleting the draft.

    - **`confirm`** — `/parcel discard confirm <draftNameOrToken>`

      **Arguments and access** Administrator with the matching preview.

      **Action and chat note** Deletes the empty draft.

  - **`document`**

    - **`inspect`** — `/parcel document inspect`

      **Arguments and access** Hold a parcel document.

      **Action and chat note** Resolves its reference and describes the current parcel.

    - **`issue`** — `/parcel document issue <parcelOrHeld>`

      **Arguments and access** Requires issue authority. Accepts a parcel name, ID or `@held`.

      **Action and chat note** Issues a new reference copy of the document.

  - <a name="parcel-expand"></a> **`expand`**

    After opening the selection, use the listed operations with `/parcel expand`.

    Start with `/parcel expand select "North Field"`. Use the expansion operations to add and preview adjacent land.

    - **`select`** — `/parcel expand select <parcel>`

      **Arguments and access** Owner or delegated expansion authority.

      **Action and chat note** Opens a temporary expansion selection on an existing parcel.

    - **`start`**

      Records the start corner at your feet.

    - **`end`**

      Records the opposite corner, checks the rectangle, and shows its area. A valid rectangle is highlighted in-world for the player who selected it. Adding, discarding, or cancelling the selection clears the highlight.

    - **`mark`** — `/parcel expand mark`

      Arms Parcel Marker or vanilla wooden fence placement for one expansion rectangle. Place the two corners, or just the end fence if the start is already set. An accepted rectangle shows the blue preview and turns surveying off. Rejected end corners can be retried. Use `mark` again to turn surveying off manually. Confirmation locks the new Parcel Markers. Existing markers stay locked. Releasing a subplot or the whole parcel unlocks the corresponding markers so they can be removed.

    - **`add`**

      Includes the validated rectangle in the session. Repeat the corner steps for another subplot.

    - **`authority`** — `authority [faction]`

      Inspects potential authority or selects a valid tied authority.

    - **`cancel`**

      Clears the selection and its preview.

    - **`confirm`** — `confirm [token]`

      Commits the current valid preview within 60 seconds. The optional token identifies the specific preview.

    - **`discard`**

      Clears pending corners while retaining rectangles already added.

    - **`info`**

      Shows pending and added geometry, plus applicable fee information.

    - **`preview`**

      Reviews authority, charges and payment source. With no source, uses carried inventory.

      - **`inventory`** — `preview inventory`

        Previews the charges using carried inventory.

      - **`ledger`** — `preview ledger <ledger>`

        Previews the charges using the specified ledger.

    - **`remove`** — `remove <subplotAliasOrId>`

      Removes an already-added rectangle from the temporary selection. Use the `t-` alias or full ID shown in `info`.

  - **`expansion`**

    Shows or configures expansion settings. Changes require administrator authority.

    [Boundary operations](PARCEL_BOUNDARIES.md)

    - **`info`** — `/parcel expansion [info]`

      Shows the current expansion settings.

    - **`enable`** — `/parcel expansion enable <trueOrFalse>`

      Toggles the workflow.

    - **`fees`** — `/parcel expansion fees <currencyTag> <fixed> <perSquareBlock>`

      Sets fixed and area charges.

    - **`free`** — `/parcel expansion free`

      Clears the currency fee.

    - **`limits`** — `/parcel expansion limits <minimumArea> <maximumArea>`

      Sets area limits.

    - **`reload`** — `/parcel expansion reload`

      Reloads the configuration file.

    - **`removerequirement`** — `/parcel expansion removerequirement <itemCode>`

      Removes the item requirement.

    - **`requirement`** — `/parcel expansion requirement <itemCode> <quantity> <consumeOrKeep>`

      Adds or updates an item requirement.

  - <a name="parcel-gift"></a> **`gift`** — `/parcel gift <parcel> <playerOrFaction> <recipient>`

    [Parcel gift workflow](PARCEL_GIFTS.md)

    **Arguments and access** Use literal `player` or `faction` and the appropriate reference. Owner or authorized giver.

    **Action and chat note** Offers a voluntary transfer and shows its `gift-` alias, full ID and expiry.

    - **`list`** — `/parcel gift list`

      **Arguments and access** Participant.

      **Action and chat note** Lists visible pending offers.

    - **`info`** — `/parcel gift info <offerAliasOrId>`

      **Arguments and access** Participant with inspection access.

      **Action and chat note** Shows gift terms and applicable outstanding obligations.

    - **`accept`** — `/parcel gift accept <offerAliasOrId>`

      **Arguments and access** Recipient or authorized recipient representative.

      **Action and chat note** Accepts the gift after revalidation.

    - **`cancel`** — `/parcel gift cancel <offerAliasOrId>`

      **Arguments and access** Giver with authority.

      **Action and chat note** Cancels the outgoing gift.

    - **`decline`** — `/parcel gift decline <offerAliasOrId>`

      **Arguments and access** Recipient with authority.

      **Action and chat note** Declines the incoming gift.

  - **`here`** — `/parcel here`

    **Arguments and access** Player standing in the world.

    **Action and chat note** Shows the parcel at your feet, if any.

  - **`history`** — `/parcel history <parcel>`

    **Arguments and access** Parcel name or ID.

    **Action and chat note** Shows registration and ownership history.

  - **`info`** — `/parcel info <parcel>`

    **Arguments and access** Parcel name or ID.

    **Action and chat note** Shows owner, status, area, subplot coordinates, locked marker coordinates and native protection.

  - **`list`** — `/parcel list`

    **Arguments and access** No arguments.

    **Action and chat note** Lists registered parcels and drafts.

  - <a name="parcel-marker"></a> **`marker`**

    **Arguments and access** In-game only. Parcel owners, faction Leaders, server administrators, and direct faction members with `ManageParcelMarkers` can manage marker links. Normal building permissions apply when placing a marker.

    - **`link`** — `/parcel marker link <parcel> <subplot> <start|end>`

      Look at a placed Parcel Marker on the designated corner. Use an alias such as `s1`, the subplot number, or the full ID shown by `/parcel info`. The command links the marker at its current elevation and locks it.

    - **`lift`** — `/parcel marker lift`

      Look at a locked marker to pick it up as a relocation item. Place it at the same X/Z corner in the same dimension to set its new height and lock it again. Inspect the link by looking at the placed block or hovering over the inventory item.

    - **`replace`** — `/parcel marker replace <parcel> <subplot> <start|end>`

      Issues a new relocation item for a missing marker or a corner awaiting replacement. Load the old location before replacing a missing locked marker. Earlier items lose their link and can be placed as unlinked markers. The land boundary stays in force throughout relocation.

  - **`maintenance`**

    - **`info`** — `/parcel maintenance [info]`

      Inspects global parcel maintenance.

    - **`draft`** — `/parcel maintenance draft <currency> <fixed> <perBlock> [schedule]`

      Drafts global maintenance, applied where active parcel tax does not take its place.

    - **`enable`** — `/parcel maintenance enable`

      Enables the drafted global policy or disables future assessment.

    - **`disable`** — `/parcel maintenance disable`

      Enables the drafted global policy or disables future assessment.

  - <a name="parcel-offer"></a> **`offer`**

    Use `/parcel offer <parcel> <operation>` for an unowned parcel. Changes require administrator authority.

    - **`info`**

      Inspects the offer.

    - **`clear`**

      Removes the offer configuration.

    - **`enable`** — `enable <trueOrFalse>`

      Enables or disables the offer.

    - **`free`**

      Explicitly sets a zero currency price.

    - **`price`** — `price <currencyTag> <baseUnits>`

      Sets the currency amount.

    - **`removerequirement`** — `removerequirement <itemCode>`

      Removes the item requirement.

    - **`requirement`** — `requirement <itemCode> <quantity> <consumeOrKeep>`

      Adds or updates an item requirement.

  - **`owner`**

    - **`player`** — `/parcel owner <parcel> player <nameOrUid>`

      **Arguments and access** Administrator.

      **Action and chat note** Previews assignment to a player.

    - **`faction`** — `/parcel owner <parcel> faction <nameOrId>`

      **Arguments and access** Administrator.

      **Action and chat note** Previews assignment to a faction.

    - **`unowned`** — `/parcel owner <parcel> unowned`

      **Arguments and access** Administrator.

      **Action and chat note** Previews conversion to an unowned parcel and clears applicable unpaid obligations on confirmation.

    - **`confirm`** — `/parcel owner confirm <parcelName> player <playerName>`, `/parcel owner confirm <parcelName> faction <factionName>`, `/parcel owner confirm <parcelName> unowned`, or `/parcel owner confirm <token>`

      **Arguments and access** Administrator with a matching preview issued in the last 60 seconds. For name confirmation, use the parcel and destination shown in the preview.

      **Action and chat note** Commits the assignment and applies the ownership-transfer rules.

  - <a name="parcel-policy"></a> **`policy`**

    - **`info`** — `/parcel policy <parcel> info`

      **Arguments and access** Parcel policy inspection authority.

      **Action and chat note** Shows configured rules, resolved access and any dormant rules.

    - **`apply`** — `/parcel policy <parcel> apply <policy>`

      **Arguments and access** Faction parcel and policy application authority.

      **Action and chat note** Copies the named faction policy onto the parcel.

    - **`refresh`** — `/parcel policy <parcel> refresh`

      **Arguments and access** Faction parcel with a current last-applied template.

      **Action and chat note** Replaces parcel rules with the latest saved template.

    - **`clear`** — `/parcel policy <parcel> clear`

      **Arguments and access** Faction parcel and policy management authority.

      **Action and chat note** Clears current rules and last-applied template reference.

  - **`release`** — `/parcel release <parcel> <subplotAliasOrId>`

    **Arguments and access** Owner or applicable parcel management authority.

    **Action and chat note** Previews releasing an entire subplot to wilderness.

    - **`confirm`** — `/parcel release confirm <parcel> <subplotAliasOrId>` or `/parcel release confirm <token>`

      **Arguments and access** Caller with the current preview. Use the same parcel and subplot shown in the preview. The full token remains valid for 60 seconds.

      **Action and chat note** Confirms the release and applicable unpaid-tax adjustment.

  - **`releaseall`** — `/parcel releaseall <parcel>`

    **Arguments and access** Owner or applicable release authority.

    **Action and chat note** Previews releasing the entire parcel to wilderness.

    - **`confirm`** — `/parcel releaseall confirm <parcelNameOrToken>`

      **Arguments and access** Caller with a preview issued in the last 60 seconds. Use its parcel name or full token. Quote names with spaces. The preview prints `confirm name <parcelName>` for names shaped like full tokens.

      **Action and chat note** Releases the land, deletes the parcel record and waives applicable unpaid obligations.

  - **`rename`** — `/parcel rename <parcel> <newName>`

    **Arguments and access** Owner or delegated authority.

    **Action and chat note** Changes the parcel's name.

  - **`repair`** — `/parcel repair <parcel>`

    Previews or confirms restoring verified missing native protection.

    - **`confirm`** — `/parcel repair confirm <parcelNameOrToken>`

      Previews or confirms restoring verified missing native protection.

  - **`repairhistory`** — `/parcel repairhistory <parcel>`

    Shows up to 20 recent repair events; accepts a released parcel's original ID.

  - <a name="parcel-rules"></a> **`rules`**

    See [parcel rule arguments](#parcel-rule-arguments) for selectors, scopes and permissions.

    - **`list`** — `/parcel rules <parcel> list`

      **Arguments and access** Parcel rule inspection authority.

      **Action and chat note** Lists current rule definitions.

    - **`remove`** — `/parcel rules <parcel> remove <ruleTag>`

      **Arguments and access** Rule management authority.

      **Action and chat note** Removes a direct parcel rule.

    - **`set`** — `/parcel rules <parcel> set <ruleTag> <condition> <selector> <scope> [management]`

      **Arguments and access** Rule management authority. See [parcel rule arguments](#parcel-rule-arguments).

      **Action and chat note** Adds or replaces the named direct rule.

  - <a name="parcel-sale"></a> **`sale`** — `/parcel sale <parcel> <currencyTag> <baseUnits>`

    **Arguments and access** Owner or authorized faction Leader; positive price.

    **Action and chat note** Lists an owned parcel for sale.

    - **`list`** — `/parcel sale list`

      **Arguments and access** No extra arguments.

      **Action and chat note** Lists parcels offered by their owners.

    - **`info`** — `/parcel sale <parcel> info`

      **Arguments and access** Parcel name or ID.

      **Action and chat note** Shows a parcel's current sale offer.

    - **`cancel`** — `/parcel sale <parcel> cancel`

      **Arguments and access** Owner or authorized faction Leader.

      **Action and chat note** Removes the sale offer.

  - <a name="parcel-select"></a> **`select`** — `/parcel select <parcel>`

    **Arguments and access** Administrator preparing an unowned parcel.

    **Action and chat note** Selects the parcel and clears temporary corners.

  - **`subdivide`** — `/parcel subdivide <parcel> <newName> <subplotAliasOrId[,subplotAliasOrId…]>`

    **Arguments and access** Owner or applicable authority. Select existing full subplots; outstanding unpaid debt blocks subdivision.

    **Action and chat note** Previews their transfer into a new parcel.

    - **`confirm`** — `/parcel subdivide confirm [token]`

      **Arguments and access** Caller with a subdivision preview issued in the last 60 seconds. Omit the token to use your latest subdivision preview.

      **Action and chat note** Creates the new parcel and retains the applicable history and billing shares.

  - **`sync`** — `/parcel sync`

    Verifies native protection and reconciles eligible unlinked records.

  - **`taxbills`** — `/parcel taxbills <parcel>`

    Shows issued bills and their status to the owner or authorized viewer.

  - **`taxnotebook`** — `/parcel taxnotebook [page]`

    **Arguments and access** Hold the notebook in the hotbar. Default page `1`.

    **Action and chat note** Reads a page of its current log.

  - **`taxnotice`** — `/parcel taxnotice [days]`

    Inspects or changes global lead time in whole in-game days.

  - **`taxpay`** — `/parcel taxpay <parcel> <billAliasOrId> [paymentSource]`

    Previews full payment of parcel tax or maintenance. Source is `inventory` (default) or `ledger <ledger>`.

    - **`confirm`** — `/parcel taxpay confirm <billAliasOrId> <quoteCode>` or `/parcel taxpay confirm <token>`

      Confirms the current preview within 60 seconds. Rechecks the bill, amount, payer and quoted funding source before charging.

  - **`wilderness`**

    Shows or configures acquisition settings. Changes require administrator authority.

    [Acquisition guide](PARCEL_WILDERNESS.md)

    - **`info`** — `/parcel wilderness [info]`

      Shows the current acquisition settings.

    - **`enable`** — `/parcel wilderness enable <trueOrFalse>`

      Toggles the workflow.

    - **`fees`** — `/parcel wilderness fees <currencyTag> <fixed> <perSquareBlock>`

      Sets fixed and area charges.

    - **`free`** — `/parcel wilderness free`

      Clears the currency fee.

    - **`limits`** — `/parcel wilderness limits <minimumArea> <maximumArea>`

      Sets area limits.

    - **`reload`** — `/parcel wilderness reload`

      Reloads the configuration file.

    - **`removerequirement`** — `/parcel wilderness removerequirement <itemCode>`

      Removes the item requirement.

    - **`requirement`** — `/parcel wilderness requirement <itemCode> <quantity> <consumeOrKeep>`

      Adds or updates an item requirement.

- <a name="currency"></a> **`/currency`**

  Catalogue edits, held-item inspection and global transaction detail require administrator authority. A catalogue ID is the numeric entry ID shown by `info`. Catalogue position is separately editable and starts at 1.

  - **`amount`** — `/currency amount <tag> <baseUnits>`

    Shows the base-unit amount and equivalent denomination breakdown.

  - **`attributes`** — `/currency attributes <tag> <catalogueId> <identityKeys> <outputKeys>`

    For a disabled entry, sets comma-separated captured key lists or `none` for matching or output.

  - **`balance`** — `/currency balance <tag>`

    Example `/currency balance gears`. [Currency setup and capture](CURRENCY.md)

    Counts eligible carried currency.

  - **`capture`** — `/currency capture <tag>`

    Captures the selected hotbar item as a disabled catalogue entry, using a matching preset if available.

  - **`clearcost`** — `/currency clearcost <factionType>`

    Clears the additional currency founding cost for the type.

  - **`confirm`** — `/currency confirm <recipient> <quoteCode>` or `/currency confirm <token>`

    Confirms your carried payment within its 60-second preview window.

  - **`cost`** — `/currency cost <factionType> <tag> <baseUnits>`

    Sets an additional consumed currency cost for faction founding.

  - **`create`** — `/currency create <tag> <displayName>`

    Creates a disabled currency. Tag is 1–32 lowercase letters, digits, underscores or hyphens, starting with a letter.

  - **`enable`** — `/currency enable <tag> <trueOrFalse>`

    Enables or disables a currency. An enabled currency needs an enabled one-unit denomination.

  - **`enableitem`** — `/currency enableitem <tag> <catalogueId> <trueOrFalse>`

    Enables or disables a denomination.

  - **`equivalent`** — `/currency equivalent <tag> <baseUnits> <catalogueId>`

    Expresses the amount using the chosen denomination and a base-unit remainder.

  - **`held`** — `/currency held`

    Shows the selected item's code and available capture attributes.

  - **`info`** — `/currency info <tag>`

    Shows names, denomination values, IDs, enable flags and capture metadata.

  - **`ledger`** — `/currency ledger [transactionAliasOrId]`

    Shows your payout and transaction view, or details one visible transaction. Administrators can inspect global records.

  - **`list`** — `/currency list`

    Lists catalogue currencies.

  - **`move`** — `/currency move <tag> <catalogueId> <position>`

    Moves the denomination in catalogue order and preserves its ID.

  - **`name`** — `/currency name <tag> <catalogueId> <displayName>`

    Sets a denomination's display name.

  - **`pay`** — `/currency pay <onlinePlayer> <tag> <baseUnits>`

    Previews a payment from carried currency to an online recipient.

  - **`plural`** — `/currency plural <tag> <catalogueId> <pluralName>`

    Sets a denomination's plural display name.

  - **`presets`** — `/currency presets`

    Shows available capture patterns and required attributes.

  - **`reload`** — `/currency reload`

    Reloads the currency catalogue after validation.

  - **`remove`** — `/currency remove <tag>`

    Removes a currency when it is eligible for removal.

  - **`removeitem`** — `/currency removeitem <tag> <catalogueId>`

    Removes an eligible denomination and runs the applicable catalogue checks.

  - **`transaction`** — `/currency transaction <transactionAliasOrId>`

    Shows one carried or gameplay-fee transaction. Use `/ledger transaction` for ledger audit records.

  - **`transactions`** — `/currency transactions`

    Lists up to 20 recent currency or gameplay-fee transactions.

  - **`units`** — `/currency units <tag> <singularName> <pluralName>`

    Sets the base-unit names displayed in chat.

  - **`value`**

    - **`confirm`** — `/currency value <tag> <catalogueId> <baseUnits> confirm`

      Revalues a denomination. The literal `confirm` acknowledges the purchasing-power change.

- <a name="ledger"></a> **`/ledger`** — `/ledger [help]`

  Store and transfer currency, inspect transaction history, and administer economy records. `adjust`, `archive`, `export`, `freeze`, `reconcilecatalogue`, `reconcilepayments`, `recover`, `reload` and `transaction` require administrator authority. Billing and tax operations list their own permissions below.

  **Arguments and access** No extra arguments.

  **Action and chat note** Lists commands applicable to the caller and active backend.

  - **`adjust`**

    - **`add`** — `/ledger adjust <ledger> <tag> add <catalogueId> <quantity> <reason>`

      Adds specified coins to a frozen, open ledger as an audited adjustment.

    - **`remove`** — `/ledger adjust <ledger> <tag> remove <groupAliasOrId> <quantity> <reason>`

      Removes a quantity from the selected stored group as an audited adjustment.

  - <a name="ledger-archive"></a> **`archive`**

    - **`info`** — `/ledger archive info`

      Reports eligible historical activity without archiving it.

    - **`preview`** — `/ledger archive preview`

      Reports eligible historical activity without archiving it.

    - **`run`** — `/ledger archive run`

      Archives one eligible batch.

  - <a name="ledger-billing"></a> **`billing`**

    - **`status`** — `/ledger billing status`

      **Arguments and access** No private balance data.

      **Action and chat note** Shows billing progress and restrictions.

    - **`pause`** — `/ledger billing pause`

      **Arguments and access** Administrator.

      **Action and chat note** Pauses or resumes collection processing.

    - **`resume`** — `/ledger billing resume`

      **Arguments and access** Administrator.

      **Action and chat note** Pauses or resumes collection processing.

  - **`deposit`** — `/ledger deposit <ledger> <tag> [quantity]`

    **Arguments and access** Deposit authority; select a matching hotbar stack. Omit quantity for the whole stack.

    **Action and chat note** Stores the selected coins.

  - <a name="ledger-disposal"></a> **`disposal`**

    - **`policy`** — `/ledger disposal <factionLedger> policy <Server, Destroy or Split>`

      **Arguments and access** Leader or administrator; policy must be allowed by server configuration.

      **Action and chat note** Sets how remaining funds are handled at dissolution.

    - **`share`** — `/ledger disposal <factionLedger> share <rank> <percent>`

      **Arguments and access** Leader or administrator. Percentage supports up to two decimal places.

      **Action and chat note** Sets a precedence group's share under Split.

    - **`removeshare`** — `/ledger disposal <factionLedger> removeshare <rank>`

      **Arguments and access** Leader or administrator.

      **Action and chat note** Removes the configured share for that rank's precedence group.

  - <a name="ledger-dissolve"></a> **`dissolve`** — `/ledger dissolve <factionLedger> [forgive or treasury]`

    **Arguments and access** Leader or administrator. When needed, select a disposition for unpaid receivables.

    **Action and chat note** Previews fund disposal and faction dissolution.

    - **`confirm`** — `/ledger dissolve <factionLedger> confirm <quoteCodeOrToken>`

      **Arguments and access** Caller with the displayed preview.

      **Action and chat note** Applies the confirmed plan and continues faction removal when supported.

  - **`export`** — `/ledger export <transactionAliasOrId>`

    Exports the full record to the server's economy audit directory.

  - **`freeze`** — `/ledger freeze <ledger> <trueOrFalse> <reason>`

    Example `/ledger freeze me true "Reviewing ledger activity"`. Run the corresponding `false` form to unfreeze. [Server configuration and recovery](CONFIGURATION.md)

    Freezes or unfreezes a ledger and records a reason.

  - **`history`** — `/ledger history <ledger> [page]`

    **Arguments and access** Ledger view authority.

    **Action and chat note** Lists activity, including archive references where available.

  - **`info`** — `/ledger info <ledger> [page]`

    **Arguments and access** Ledger view authority.

    **Action and chat note** Lists balances and stored coin groups. Use `/ledger info me` for your own stored balance.

  - **`pay`** — `/ledger pay <sourceLedger> <recipientLedger> <tag> <baseUnits>`

    Example `/ledger pay me "player:TestPlayer" gears 2`. [Ledgers and disposal](ECONOMY.md)

    **Arguments and access** Spending authority on the source; positive whole amount.

    **Action and chat note** Transfers value between ledgers.

  - **`reconcilecatalogue`** — `/ledger reconcilecatalogue`

    Retries catalogue reconciliation when available.

  - **`reconcilepayments`** — `/ledger reconcilepayments`

    Reconciles recorded parcel payment outcomes.

  - **`recover`** — `/ledger recover <aliasOrId> <reason>`

    Attempts evidence-based recovery. On Legacy use the inventory journal ID. On Journal use the transaction ID for the recorded operation. Held tax payments use `/ledger taxresolve`.

  - **`reload`** — `/ledger reload`

    Reloads economy configuration.

  - **`taxrefund`** — `/ledger taxrefund [billAliasOrId]`

    **Arguments and access** Payer collecting a pending inventory refund.

    **Action and chat note** Lists refundable bills when omitted or claims the selected refund.

  - <a name="ledger-taxresolve"></a> **`taxresolve`** — `/ledger taxresolve <billAliasOrId> <treasuryOrRefund> <reason>`

    **Arguments and access** Administrator. Use literal `treasury` or `refund`.

    **Action and chat note** Previews an audited held-payment resolution.

    - **`list`** — `/ledger taxresolve list`

      **Arguments and access** Administrator.

      **Action and chat note** Lists held payments or displays one held payment.

    - **`info`** — `/ledger taxresolve info <billAliasOrId>`

      **Arguments and access** Administrator.

      **Action and chat note** Lists held payments or displays one held payment.

    - **`confirm`** — `/ledger taxresolve confirm <billAliasOrId> <treasuryOrRefund> <quoteCode>` or `/ledger taxresolve confirm <token>`

      **Arguments and access** Administrator with the matching preview.

      **Action and chat note** Confirms the selected resolution.

  - **`transaction`** — `/ledger transaction <transactionAliasOrId>`

    Displays one live or archived audit record.

  - **`withdraw`** — `/ledger withdraw <ledger> <tag> <groupAliasOrId> <quantity>`

    **Arguments and access** Withdrawal authority and available inventory space. Use the `g-` alias or full group ID from `info`.

    **Action and chat note** Returns the selected group and quantity to inventory.

- <a name="coffer"></a> **`/coffer`**

  Acquire, bind, inspect and replace linked currency Coffers.

  - **`bind`** — `/coffer bind <ledger> <tag>`

    Example `/coffer bind me gears`. Right-clicking a placed Coffer is the existing non-command way to view and operate its ledger inventory. [Coffer behavior and design](COFFER_DESIGN.md)

    **Arguments and access** Look at a placed, unassigned Coffer. Requires Coffer management and local access.

    **Action and chat note** Binds that ledger and currency to the block.

  - **`confirm`** — `/coffer confirm <quoteCodeOrToken>`

    **Arguments and access** Caller with the displayed preview.

    **Action and chat note** Confirms invalidating the link.

  - **`create`** — `/coffer create`

    **Arguments and access** Player with configured item or currency requirements and inventory space.

    **Action and chat note** Gives an unassigned Coffer.

  - **`info`** — `/coffer info`

    **Arguments and access** Look at a placed Coffer; requires applicable access.

    **Action and chat note** Displays its assignment state.

  - **`invalidate`** — `/coffer invalidate <ledger> <tag>`

    **Arguments and access** Requires management access. Intended for a lost or reserved link.

    **Action and chat note** Previews remote invalidation.

  - **`unbind`** — `/coffer unbind`

    **Arguments and access** Look at a placed, bound Coffer; requires management and local access.

    **Action and chat note** Previews unlinking that block.

- <a name="factionsync"></a> **`/factionsync`**

  Administrator reconciles faction native groups against effective membership.

- <a name="factiongroupdebug"></a> **`/factiongroupdebug`**

  This command tree is compiled only with `EnableDeveloperDiagnostics=true`. Its aliases are `/fgd` and `/fgdebug`. It requires a connected administrator. Use a disposable test world. [Developer build instructions](CONFIGURATION.md#developer-diagnostics) `<access>` is the native test value `-1` through `3`. Native `All` arguments on the two removal-completion switch commands accept the remaining text as the faction name.

  - **`canceladminremovefailure`** — `/factiongroupdebug canceladminremovefailure`

    Clears your administrator removal failure switch.

  - **`cancelfailure`** — `/factiongroupdebug cancelfailure`

    Clears your pending faction creation failure test.

  - **`cancelmembershiprestorefailure`** — `/factiongroupdebug cancelmembershiprestorefailure`

    Clears your membership restoration failure switch.

  - **`cancelremovalcompletionfailure`** — `/factiongroupdebug cancelremovalcompletionfailure <factionName>`

    Clears the selected faction's removal-completion failure switch.

  - **`capturemembership`** — `/factiongroupdebug capturemembership`

    Captures your membership in `FFMembershipTest`.

  - **`checknativechange`** — `/factiongroupdebug checknativechange <groupId>`

    Example `/factiongroupdebug checknativechange 1` using the numeric group ID from the root command.

    Reports framework restrictions on native group changes.

  - **`checkremovalrecovery`** — `/factiongroupdebug checkremovalrecovery <groupId>`

    Checks whether recovery blocks removal of a faction linked to the group.

  - **`confirmremove`** — `/factiongroupdebug confirmremove`

    Confirms removal of the disposable `FFServiceTest` group.

  - **`create`** — `/factiongroupdebug create`

    Creates the disposable native test group.

  - **`failnextadminremove`** — `/factiongroupdebug failnextadminremove`

    Fails your next administrator removal after temporary membership elevation.

  - **`failnextcreation`** — `/factiongroupdebug failnextcreation`

    Fails your next linked-faction addition.

  - **`failnextmembershiprestore`** — `/factiongroupdebug failnextmembershiprestore`

    Fails your next membership restoration once.

  - **`failnextremovalcompletion`** — `/factiongroupdebug failnextremovalcompletion <factionName>`

    Fails once before the selected faction record is deleted.

  - **`recovermembership`** — `/factiongroupdebug recovermembership <groupId>`

    Retries unresolved administrator membership restoration.

  - **`remove`** — `/factiongroupdebug remove`

    Requests removal of `FFServiceTest`.

  - **`restoremembership`** — `/factiongroupdebug restoremembership`

    Restores previously captured test membership.

  - **`testfactionaccess`** — `/factiongroupdebug testfactionaccess <access>`

    Sets your native access in the disposable `FFAdminRemovalTest` faction.

  - **`testinvitejoin`** — `/factiongroupdebug testinvitejoin`

    Tests entry into `FFMembershipTest`.

  - **`testinviterecovery`** — `/factiongroupdebug testinviterecovery`

    Simulates failed acceptance rollback in the test group.

  - **`testinviterollback`** — `/factiongroupdebug testinviterollback`

    Reverts membership created by the test invite.

  - **`testleaverecovery`** — `/factiongroupdebug testleaverecovery`

    Simulates failed departure restoration in the test group.

  - **`testleaverollback`** — `/factiongroupdebug testleaverollback`

    Tests departure rollback in the test group.

  - **`testmembership`** — `/factiongroupdebug testmembership <access>`

    Changes membership in `FFMembershipTest`. Alias `testmemb`.

  - **`testofflinecleanup`** — `/factiongroupdebug testofflinecleanup`

    Tests cleanup using temporary in-memory membership data.

- <a name="territorymap"></a> **`.territorymap`**

  Opens or closes the client’s **Map Boundary Settings** dialog. **Ctrl+Shift+B** opens the same dialog by default. Set layer visibility, names, colours, line width, and opacity for Parcels and Spheres of Influence. The SoI layer also supports fill on the full map. Settings apply on the current client and save across restarts.

## Parcel rule arguments

| Condition | Selector |
| --- | --- |
| `exactrank` | Owning faction rank name or ID, a comma-separated list, or `allranks=<precedence>` for an exact precedence band. Dormant personal-parcel rules use rank IDs. |
| `minrank` | Minimum numeric precedence. |
| `ancestor`, `descendant` | `direct` or `indirect`. |
| `association` | `affiliated`. |
| `diplomacy` | `ally` or `enemy`. |
| `player` | Player name or UID. |

Use `none`, `traverse`, `use`, `build` or `unset` for scope. Supply parcel management permissions as a comma-separated list on an exact-rank or minimum-rank rule, or omit the argument or use `none` for no management permissions. Available permissions are `ApplyPolicy`, `EditInteraction`, `RenameParcel`, `ExpandParcel`, `ReleaseLand`, `ReleaseParcel`, `SubdivideParcel`, `AssembleParcel`, `IssueDocuments`, `ChooseAuthority` and `ManageParcelMarkers`. Example `/parcel rules "North Field" set suppliers player TestPlayer use`. [Policy guide](PARCEL_POLICIES.md) · [Access evaluation rules](PARCEL_ACCESS_RULES.md)

## Vintage Story command guards

The framework guards relevant native `/group`, `/land` and `/time` operations. Vintage Story supplies those command families.
