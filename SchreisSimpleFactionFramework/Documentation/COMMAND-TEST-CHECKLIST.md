# Manual command testing checklist

Use this worksheet to review the commands and the text Vintage Story displays. The [command reference](COMMAND-REFERENCE.md) supplies syntax, allowed options, aliases and permissions. Mark each individual command form in your notes as **Pass**, **Formatting issue**, **Behavior issue**, **Blocked**, or **Deferred**. A workflow can include results with different statuses.

## Record the test environment

| Field | Your notes |
| --- | --- |
| Date and mod build or Git commit | |
| Vintage Story version and other active mods | |
| World name and journal or legacy backend | |
| Game mode and whether the server is single-player or dedicated | |
| Player accounts and faction ranks available | |
| Config files or settings changed for this run | |
| Save or backup used to reset destructive tests | |

Create or copy a disposable world. Start with the default journal backend. If checking legacy compatibility, use a separate world and record its backend. Use an administrator, a faction Leader, a regular member and an outsider as available. Record multi-player cases as **Deferred** if you have only one account. Developer faults, clock jumps, catalogue edits, dissolution and administrator balance adjustments belong in the disposable world.

Use consistent fixture names where practical. The examples assume a region called **Harbor Council**, a child settlement called **North Harbor**, an independent **River Guild**, and a parcel called **North Field**. The bundled example currency tag is `gears`. Prepare another parcel for land changes and a separate one for destructive operations. Quote the multiword names in commands. Record the live IDs, preview tokens and ledger group IDs when a scenario needs them.

## Short confirmations and record aliases

- [ ] **Land.** Use the quoted parcel name and subplot alias to release a whole subplot. Try a different parcel or subplot before confirming and check that neither boundary changes. Repeat with the full token on disposable land. Confirm an empty draft discard and a missing-protection repair by parcel name. For a jurisdiction tie, try the wrong governor before confirming the quoted parcel and governor.
- [ ] **Governance.** Try short codes for establishment policies and grants, SoI changes, rank deletion, child-leader minimums, and both forms of separation. Try a replaced code, another caller, and changed terms; check that only the matching current preview commits. Check separation after five real minutes and retry a failed save within its window. Approve or reject a pending application by `app-` alias, and revoke an unused hosting approval by `host-` alias. Check wrong-faction and expired references.
- [ ] **Funds.** Confirm carried payment by recipient and quote code, and retry it with the full token to check there is one posting. Confirm forgiveness by bill and quote code, held payment resolution by bill, disposition and code, and dissolution by named ledger and code. Try a different recipient, bill, disposition or faction and check that no funds move. Confirm Coffer invalidation and verify the ledger balance stays intact.
- [ ] **Audit.** Copy a `tx-` alias from a receipt or history. Try currency inspection, ledger inspection and export with both ID forms before and after archiving. In an isolated recovery fixture, check that the same alias selects the transaction for administrator recovery. Verify that another player cannot use an alias to inspect private records.

## Capture exact text

Complete one record per command form or finding. Record exact replies as displayed in chat, and include a separate server log excerpt when it adds evidence. Preserve line breaks, spacing and punctuation. A screenshot is useful when wrapping, clipping, page alignment or literal markup is the issue.

```text
Scenario and result:
Caller and privileges:
Setup and values before:
Exact command entered:
Expected outcome:
Exact in-game chat output:

Actual state after:
After save/restart, if applicable:
What was hard to understand:
Suggested wording or layout:
Screenshot or server log reference:
```

For each section, try its listed argument variants and aliases. Use a fresh object or preview if an earlier attempt already changed it. Make at least one allowed and one unauthorized attempt for privileged operations. For preview mutations, compare state after preview, rejection and successful confirmation. Confirm that an invalid command leaves the next valid command responsive.

### Chat and usability pass

- [ ] **Text and markup.** Check straight quotes, apostrophes, angle brackets, backslashes and the literal pipe where allowed. Watch for escaped entities such as `&apos;`, markup that changes the rest of the reply, broken formatting and instructions that spill into later commands.
- [ ] **Syntax recovery.** Missing values, an unclosed quote, an extra value and an out-of-range page should identify the problem or give usable syntax. Follow the reply with a safe valid command. Specifically run invalid `/ledger balance`, then `/ledger info me`.
- [ ] **Discoverability.** A player can tell who or what the command targets, which arguments are optional and what to do next. Try copying confirmation commands and examples when appropriate.
- [ ] **Long replies and identifiers.** Check wrapping with long names, several records, a last page and an empty list. Note any player UID or stable ID that is hard to recognize or transcribe, including subplot, bill, proposal and withdrawal group IDs.
- [ ] **Success, denial and no-op.** Distinguish a completed action, a preview, a rejected action and an already-completed result. Check that cost and balance replies name their currency, and that a rejection leaves balances and records as expected.

### First solo run

With enabled wilderness acquisition and enough configured materials, run these commands from a clean selection. Move between the two corner commands. Use the staged acquisition test below for repeat runs with fees or different payment sources.

1. Run `/parcel claim new "North Field"`. Capture the next-step instruction and check that `/parcel list` contains no acquired parcel from this action.
2. Run `/parcel claim start` at one corner and `/parcel claim end` at the other. Capture the geometry, then run `/parcel claim add` and `/parcel claim info`. Verify the area includes both corners.
3. Record the carried balance with `/currency balance gears`, or substitute the configured currency. Run `/parcel claim preview` and record the charge and confirmation prompt. Wait more than 60 seconds, run `/parcel claim confirm`, and capture the rejection. Check the balance and parcel list again.
4. Run `/parcel claim preview` again, then promptly run `/parcel claim confirm`. Record success and run `/parcel info "North Field"`. Save and restart. Compare ownership, coordinates, protection and the final balance with your notes.

## Factions and membership

- [ ] **Faction inspection aliases.** Compare `/faction info`, `/faction myfaction` and `/faction factioninfo` for the same member. Repeat with a quoted faction name. Confirm that the three replies resolve the same record and show the same charter overrides.

- [ ] **Founding and listing.** Check `requirements` and `reqs`. Found a region with `create` or `found`, then found a compatible child with `createchild`. Try a missing material, a duplicate name and an incompatible parent type on throwaway names. Verify the charter, native chat group name, funds and items used, and the `list` result.
- [ ] **Blank Charter.** Issue one with `/faction charter issue settlement` as an administrator and verify a regular player cannot issue one. Check that the item is absent from the creative inventory and that the tooltip shows its type. Copy an issued charter with one parchment in non-adjacent grid slots. Check that the original stays, only one parchment is consumed, and the copy has the same type. Select and right-click the charter, confirm the type is fixed, and review a name with spaces. Wait more than a minute before confirming a valid review. On separate attempts, try closing before confirmation, changing the name, missing costs, a duplicate name, and a changed hotbar selection. Verify a successful founding creates the native chat group and replaces the blank in the original slot with signed parchment. Save and restart to verify the faction and charter persist.
- [ ] **Founder approval.** Try `approvechild` followed by child founding from the approved account. Exercise `revokechildapproval` and retry. Confirm the wrong player, parent or type cannot use the approval.
- [ ] **Inspection.** Run `info` and its two aliases, `members`, `tree`, `access`, `ranks` and `audit`. Include omitted faction, explicit quoted faction, `"" 2` for both paged default-target commands, an unknown faction and a Leader inspecting another player. Compare direct children, ancestry, direct rank and inherited benefits.
- [ ] **Configuration.** Use `config` to change name, description, charter title, charter text and invitation lifetime. Exercise `none` and `default` where supported. Check a quoted description containing an apostrophe, a literal pipe, escaped quotes and a backslash. Save/restart and verify the rename, including the native chat name.
- [ ] **Invitations.** With two players, exercise `invite`, `invited`, `invitations` and `invites`, `checkinvite`, `decline`, `revoke` and `accept`. Check that accepting starts at the applicable entry rank, and an expired, revoked or blocked invite gives actionable feedback and adds no membership.
- [ ] **Open and application admission.** Inspect policy with `admission` and `admission info`. Set `mode`, `applicationlifetime` and `kickblock`. In open mode try `join`. In application mode use `apply`, `application status`, `list` with a page, `withdraw`, `approve` and `reject` across separate applications. Switch out of application mode with one pending and inspect its outcome. Try each reviewer action with and without its permission.
- [ ] **Admission restrictions and removal.** Try `block` with a reason, `blocks` with a page and `unblock` with `manual`, `kick` and `all`. Test `kick` and `kickdown` on separate setups, then attempt rejoining during the configured block. Check `checkleave` and `leave`. Verify direct versus inherited access and that Leaders with unresolved ownership cannot leave unintentionally.
- [ ] **Parent and affiliation.** Exercise `approveparent`, `revokeparent` and `parent`. Repeat for `approveaffiliation`, `revokeaffiliation`, `affiliate` and `unaffiliate`. Check the message when a parent is already assigned or when no eligible approval exists.
- [ ] **Leadership.** Use `nominateleader`, `cancelnomination` and `acceptleader`. On another nomination exercise `leave`. Check the distinct administrator `setleader` path. For a child Leader also use `/faction childleader <parent>`, `preview` and `set`, then `approvechildleader` and `revokechildleader` on a pending succession. Compare the Leader, parent rank and native owner after confirmation.
- [ ] **Separation and secession.** Use `approveseparation` and `revokeseparation`, and exercise friendly `separate` with and without `leaveparents`. In a separate fixture use `secede`; capture the preview and its confirmed membership, Mutiny and traitor effects. Check `traitor`, `cleartraitor` and all `secessionpolicy` forms as administrator. Verify the rejection when the departing Leader also owns an ancestor. Defer multi-account cases if needed.
- [ ] **Diplomacy.** Use `info` with and without a target and `proposals`. From independent factions, propose, accept and end an alliance, declare hostility, and propose and accept peace. Use fresh proposals for `withdraw` and `reject`. Check inherited status on a child and attempt a child declaration. With traitor hosting configured, exercise `hosting approve` and `hosting revoke` and inspect the recorded state.
- [ ] **Ranks and promotion.** Use `rank create`, `rename`, `precedence`, `permission`, `assignable`, `entry`, `previewdelete` and `delete`. Include equal precedence and a privilege alias. Verify `setrank` delegation boundaries. Inspect and set every `promotion` option, then try `submitpromotion` with missing and sufficient materials. Check that Initiate has no faction chat, that promotion enables expected access, and that failed submission consumes nothing.
- [ ] **Removal and synchronization.** Preview or start `remove` on a faction with blocking relationships, then remove an eligible disposable faction. Check aliases `disband` and `delete`. Exercise `refreshmemberlist` or `refreshmembers`, `recoverinvite`, `recoverleave` and administrator `factionsync` in a normal or controlled recovery case. Compare native chat membership, faction data and the resulting messages.

## Faction types and charter tags

- [ ] **Type definitions.** Use `/factiontype list`, `create`, `show`, `set` and `reload`. Check `/ftype`. Exercise the configurable properties on a disposable type, including a text value with spaces, a compatible parent list, real-time minutes and an invalid category. Confirm invalid configuration preserves the previous usable settings.
- [ ] **Founding requirements.** Use `requirement set`, `check` and `remove`. Include a `consume` item and a `keep` item, an unknown item, and at least one run using `req`, `add`, `update`, `delete`, `checkreqs` and `checkcosts`. Use the next faction founding to confirm the item outcome.
- [ ] **Charter tags.** Use `/factiontag list`, `set`, `bind` and `remove`. Use a literal containing spaces and a supported dynamic source. Verify the issued charter with the valid definitions and test an unknown tag in a disposable template.

## Parcels

- [ ] **Gift history.** After a player accepts a gift, run `/parcel history <parcel>`. Check the offer ID, the giver's displayed name and the recipient's displayed name. Reopen the world and repeat while one participant is offline.

- [x] **Existing-world parcel outline.** Confirmed in-game on 2026-12-05. The full map showed a yellow wireframe along the parcel boundary in an existing world.
- [ ] **World map and minimap.** Toggle **Parcels** and **Spheres of Influence** independently on the full map. Pan and zoom across a parcel with adjacent subplots and a hole. Check that only the true boundary edges appear and that the hole stays empty. Hover over overlapping SoIs and check that both factions appear. Disable an SoI and check that its coverage disappears. Check that the minimap uses the same toggles and displays outlines. Pan into unexplored terrain and check that public boundaries remain visible.
- [ ] **Map Boundary Settings.** Open with **Ctrl+Shift+B** and with `.territorymap`. Check alignment at normal and larger GUI scales. Save different colours, line widths and opacity for Parcels and SoIs, and change SoI fill. Compare overlays on both maps. Toggle names individually and check hover details. Hide a layer in settings and test the map tab as an additional filter. Try an invalid colour, close without saving and check that saved settings remain. Restart the client and verify they persist. Reset both styles and save to restore the defaults.
- [ ] **Marker management and tooltips.** Link a placed Parcel Marker to an older parcel with `/parcel marker link <parcel> <subplot> <start|end>`. Inspect the block info box and check that it shows the parcel, corner and **Locked**. Lift it with `/parcel marker lift` and check that its inventory tooltip shows **Awaiting replacement**. Issue a second item with `/parcel marker replace <parcel> <subplot> <start|end>` and confirm the old item's status updates. Try the live item at a different X/Z, then place it at the original corner at a new height. Check the lock and `/parcel info` after restart. Repeat with a delegated member and a player with no marker management permission.
- [ ] **Fence surveying and locks.** Open a wilderness acquisition and run `/parcel claim mark`. Use a Parcel Marker and a vanilla wooden fence for the corners. Check that the blue preview covers both positions. Before confirmation, break the marker and verify it drops as a Parcel Marker. Replace it at the surveyed position, add the rectangle and confirm. Check that `/parcel info` shows the locked position and that the marker resists breaking after restart. Add an expansion using markers, then release its whole subplot and check that only the released subplot's markers can be removed.
- [ ] **Registered boundary display.** Run `/parcel bounds "North Field"` as a non-owner. Check that every subplot is visible in amber at your elevation and that another player sees no overlay. Walk uphill, then run `/parcel bounds` to hide it. Repeat with no argument while standing inside the parcel. While the amber boundary is visible, preview a nearby acquisition or expansion and check that its blue box can be cleared independently.
- [ ] **Subplot aliases.** Open `/parcel info` on an existing parcel and check the alias and full ID next to each subplot. Try marker commands with an alias and a full ID. Release a subplot by alias and confirm that its alias rejects afterward. Expand the parcel, save and restart, and check that remaining aliases are unchanged and new subplots receive higher aliases. Subdivide and reassemble a parcel with a linked marker, then check that the tooltip shows the subplot’s current alias and the original full ID can still be used.
- [ ] **Administrator draft.** Create once with a name and once without, then `select`. Run `addsubplot start`, `end`, `info`, `confirm` and `cancel`. Compare relative coordinates and area against the corners. Try a conflicting rectangle. Use `discard` and its confirmation on an empty draft and attempt it on a parcel with land.
- [ ] **Acquisition.** Use `claim new` with omitted name and with explicit personal or faction ownership. Exercise `start`, `end`, `add`, `info`, `discard`, `remove`, `authority` and `cancel` in temporary selections. Compare `preview`, `preview inventory` and `preview ledger me`; use a fresh preview for `confirm` and `confirm <token>`. Expect a clear expiry message after more than 60 seconds and verify an expired or changed selection charges nothing. Confirm ownership, native protection and funds after restart.
- [ ] **Expansion.** Use `expand select` and repeat the corner workflow on adjacent wilderness. Try a disconnected or overlapping subplot, then a valid one. Test `authority`, `discard`, `remove` and `cancel`. Compare the inventory and ledger fee paths and both confirmation forms. Verify changed area, protection, obligation calculations and saved balances.
- [ ] **Inspection and references.** Run `list`, `here` inside and outside a parcel, `info` by name and ID, `changes`, `history` and `rename`. Check formatted area, dimension, corner positions and links between the history and the current owner. Note where a UID or long subplot ID interferes with reading or performing the next command.
- [ ] **Fee policy.** Test `wilderness` and `expansion` independently. Run `info`, `fees`, `free`, `requirement`, `removerequirement`, `limits`, `enable` and `reload` in both families. Verify a valid fee change applies only to its intended workflow, and a rejected setting preserves the previous policy.
- [ ] **Boundary changes.** Use disposable parcels to test `release` with its printed confirmation and `releaseall` by both parcel name and full token. Preview a different parcel, then try the previous parcel's name and check that both parcels remain intact. For `subdivide` and `assemble`, use separate previews to try bare `confirm` and `confirm <token>`. Wait 60 seconds on a fresh preview, then confirm that it rejects and changes no land. Check changed or released protection, area, ownership and history. Verify that unpaid debt blocks subdivision and assembly, that partial release adjusts unpaid debt, and that full release waives it. Try assembly across different owners or authorities and confirm no geometry changes.
- [ ] **Ownership assignment and documents.** Use `owner` with `player`, `faction` and `unowned`. Try the printed parcel-and-destination command and the full token on separate previews. Verify that a different parcel, destination type, or recipient is rejected. Rename the parcel or recipient after previewing and confirm that the transfer requires a fresh preview. Check debt clearing for the administrator's `unowned` path. Use `document issue` by name and by holding a valid copy with `@held`, then `document inspect`. Check that a stale or wrong-world document gives a clear message without providing ownership authority.
- [ ] **Unowned offers and sales.** Exercise `offer info`, `price`, `free`, `requirement`, `removerequirement`, `enable` and `clear`. Buy with inventory and with a ledger on separate offers. Try the printed parcel name and short quote code as well as the full token. Preview a listed sale after an unowned offer and verify the previous code and token reject. Change the price or inventory tender after preview and verify that the purchase leaves both funds and ownership intact. For owner sales, try `sale list`, `info`, a positive listing price, `cancel` and a completed purchase with an outstanding debt. Verify seller credit or pending delivery before and after restart.
- [ ] **Gifts.** Create player and faction gifts on separate eligible fixtures. Use `gift list`, `info`, `accept`, `decline` and `cancel` with fresh offers. Check that the wrong account cannot accept and that terms disclose unpaid obligations before ownership changes.
- [ ] **Access policies.** Test every `/faction parcelpolicy` operation, then `/parcel policy info`, `apply`, `refresh` and `clear`. Use `/parcel rules list`, `set` and `remove` for personal and faction parcels. Check an exact rank, an exact precedence band, a minimum rank, hierarchy, affiliation, diplomacy and an individual. Compare actual interaction with the reported scope. Edit a saved template and verify an already-applied parcel changes only after an explicit refresh.
- [ ] **Native protection.** In a known repair fixture use administrator `sync`, `repair`, `repair confirm` and `repairhistory`. Verify behavior with a healthy claim, a safely repairable missing claim, and a conflicting claim. Keep a before-and-after record of native protection and ensure unrelated native claims remain intact.

## Influence, jurisdiction and billing

- [ ] **Influence lifecycle.** Use `/faction soi` to test `list`, `info`, `config`, `maintenance` and paged `history`. Create a preview with `found` at a valid marker, cancel it, and make a fresh one to confirm. Repeat preview and confirmation for `relocate`, `disable`, `activate`, `reach` and `delete` with disposable records. Check supported markers, default names, faction ownership and wilderness, denied origin on another parcel, inventory versus ledger fees, and the persistence of bounds after restart.
- [ ] **Influence grants and capacity.** Exercise `grants`, `grant` with and without an expiry, `revokegrant` and `age` as administrator. With a founding rule that needs authorization, verify it is consumed only by a successful confirmation. Exercise an insufficient membership count and the grace-period inspection. Read all capacity text and flag any wording that describes implemented policy or tax features as deferred.
- [ ] **Territorial choice.** Run `/parcel authority` inspection, history, choice and confirmation on a tied parcel. Test administrator `sync` and temporary `claim authority` and `expand authority`. Check a winner from priority rules, an eligible tie and a rejected faction choice. Compare before-and-after authority, ownership and parcel access.
- [ ] **Establishment authorization.** Run `/faction establishment info` and preview/confirm `neutral` and `player` settings. Exercise a player and a faction grant, acquisition and expansion forms, `grants`, `revoke` and confirmation. Verify one-time consumption, an expired or mismatched selection, and unauthorized issuing or private inspection.
- [ ] **Tax policies.** On disposable fixtures, use `/faction tax` and `/faction membertax` with `info`, `draft`, `enable` and `disable`. Test `tax estimate` and `membertax rank` with an amount, zero and `default`. Use `/parcel maintenance` with the four policy operations and read then set `/parcel taxnotice`. Compare fixed plus fractional area rates, default and explicit billing schedules, rank-specific dues and tax replacing global maintenance.
- [ ] **Bills and payment.** Run `/parcel taxbills`, `/faction membertaxbills`, and `/faction soi <faction> upkeep info` before and after assessment. For `/parcel taxpay`, `/faction membertaxpay`, and `upkeep pay`, confirm separate previews using the bill alias and short quote code and using the full token. Switch funding sources, change the tax amount, or waive a bill, then verify the old confirmation charges nothing. Check that a quote can only pay its original bill through the matching command. Include inventory and ledger sources where supported, expiry, insufficient funds, and inspection after a save/restart. Verify dues take priority and SoI activation or suspension matches the actual debt result.
- [ ] **Logs and notebooks.** Inspect `/faction taxlog` under `parcel`, `membership` and `both`, with `full` and `incoming` and a second page. Issue `/faction taxnotebook` with both view modes and read it held with `/parcel taxnotebook` and `2`. Check that possession permits reading, that an unauthorized player cannot issue a copy, and that a later receipt appears in an existing notebook. Check page bounds and layout.
- [ ] **Billing operations.** Run `/ledger billing status` before and after `pause` and `resume`. Create a held payment by freezing the destination in a disposable fixture. Use `taxresolve list`, `info` and each resolution mode on separate bills, with confirmation. Use `taxrefund` with no ID and with a payable refund ID. Run `/faction taxforgive` on an unpaid bill; confirm the preview and verify the ledger and bill once.

## Currency, ledger and Coffer

- [ ] **Literal text.** Give a test currency a display name containing braces, quotes, an ampersand and angle brackets. Check `/currency info` and `/currency list` for the original characters. Check the server log for translation warnings. On the legacy backend, also try `/ledger archive preview` from a data path containing braces.

- [ ] **Catalogue reads.** Run `/currency list`, `presets`, `info`, `held`, `balance`, `amount` and `equivalent`. Compare formatted singular/plural names, captured attribute display, entry ID versus position and carried totals. Include no preset, a matching preset if installed, an empty slot and a missing currency.
- [ ] **Catalogue changes.** In a scratch world, run `create`, `capture`, `name`, `plural`, `units`, `attributes`, `value … confirm`, `enableitem`, `enable`, `move`, `removeitem`, `remove` and `reload`. Include a duplicate capture and an attempt to enable a currency without a one-unit entry. Run `cost` and `clearcost` for a disposable faction type and verify the resulting founding requirements.
- [ ] **Carried payment and history.** With two players, use `/currency pay` and `confirm`, then `ledger` with and without a transaction ID, and the administrator's `transactions` and `transaction`. Include exact payment, change if configured, insufficient funds, invalid recipient and a replay after restart. Record the before-and-after inventories for both players.
- [ ] **Stored funds.** Run `/ledger` and `/ledger help`, `info` with a page, `deposit` with and without quantity, `withdraw` by group ID, `pay` and `history` with a page. Compare stack attributes, available space, balances and transaction amounts. Use an incompatible item, an unauthorized faction ledger, a frozen ledger and an unknown group ID. Verify a successful transfer after restart.
- [ ] **Coffer interaction.** Run `create`, place the Coffer, check `info` before assignment, then `bind` and `info`. Right-click to open it. Deposit, withdraw, use **Previous** and **Next**, and trigger a command-side balance change while the window is open. Read the title, close button, padding, slot alignment and page text. Check denied access, relocation, restart, `unbind`, `invalidate` and `confirm` with disposable links. Verify old assignments cannot reopen the ledger.
- [ ] **Coffer model and lid.** Check front orientation, texture, hinge, and selection box. Verify the lid opens for an authorized session and closes when it ends. Exit while the lid is still opening, and check that it returns to the closed position. Try a second viewer while the first has the Coffer open, then let the first disconnect. Rejoin or reload the chunk and check that the lid shows the current session state.
- [ ] **Economy administration.** Use `freeze` in both directions, `adjust` in both directions on a frozen ledger, `transaction`, `export`, `reload` and, where available, `reconcilecatalogue` and `reconcilepayments`. Compare `archive info` and `preview`, then `run` with eligible history. Verify inspect/export can still find an archived transaction and archive runs do not change balances.
- [ ] **Recovery and dissolution.** Use `recover` only in a prepared evidence case, compare the described outcome against actual inventory and balance, and retry without a second effect. Exercise `disposal policy` for enabled modes, `share`, `removeshare`, and `dissolve` with no disposition and with `forgive` or `treasury` on separate disposable cases. Confirm the preview and check fund delivery and eventual faction removal.

## Developer diagnostics

Use this section with a disposable world and an opt-in source build. For the public build, verify that `/factiongroupdebug`, `/fgd`, and `/fgdebug` are absent and that `/faction recovermembership <groupId>` is available to the administrator who started the removal. [Developer build instructions](CONFIGURATION.md#developer-diagnostics)

- [ ] **Group inspection.** On a disposable world run `/factiongroupdebug`, `/fgd` and `/fgdebug`. Use its `checknativechange` and `checkremovalrecovery` with a known group ID. Verify player and administrator requirements.
- [ ] **Temporary group lifecycle.** Exercise `create`, `remove` and `confirmremove`. Run `testmembership` or `testmemb`, `capturemembership`, `restoremembership`, `testfactionaccess` and `testofflinecleanup` in the corresponding fixtures. Capture the behavior at least once with an out-of-range access argument.
- [ ] **Invitation/departure paths.** Exercise `testinvitejoin`, `testinviterollback`, `testinviterecovery`, `testleaverollback` and `testleaverecovery` in their test group. Compare membership and verify the next ordinary faction command works.
- [ ] **Fault switches.** For each pair below, arm the fault and cancel it. Check that the next operation succeeds. Arm it again and check that only the intended operation is affected. Use `/faction recovermembership` with the recorded native group ID where restoration remains pending.

| Arm under `/factiongroupdebug` | Cancel under `/factiongroupdebug` |
| --- | --- |
| `failnextcreation` | `cancelfailure` |
| `failnextadminremove` | `canceladminremovefailure` |
| `failnextremovalcompletion <factionName>` | `cancelremovalcompletionfailure <factionName>` |
| `failnextmembershiprestore` | `cancelmembershiprestorefailure` |

## Review summary

| Scenario and command | Result | Exact output record or screenshot | Proposed wording or behavior |
| --- | --- | --- | --- |
| | | | |
| | | | |
| | | | |

Record deferred cases and the specific fixture, roles or accounts they require before closing the review.
