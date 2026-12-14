# Parcel foundation

Parcels are the authoritative land records. Each parcel with confirmed boundaries is protected by one managed native Vintage Story claim, containing one full-height cuboid per subplot. Unowned parcels permit public traversal, while ordinary interaction and building/breaking are denied. Owned parcels start with owner-only access unless a faction default policy is applied. The player owner or current faction Leader has owner access. Other players receive access through the parcel's current interaction rules. Walking across land is not blocked by native claims. Empty drafts have no native claim.

Native claims are enforcement projections with no player or group owner. Ownership remains authoritative in the parcel record. Administrator assignment is available; copied faction policies can grant rank-based interaction and delegated management. Rank, hierarchy, direct affiliation and individual-player interaction rules are available. Administrator-listed unowned parcel purchases are available; wilderness acquisition is available through server-level fees and requirements. Ally/enemy diplomacy rules are available; see FACTION-DIPLOMACY.md. Managed claims do not consume a real player's native claim allowance. Existing native creative-mode administrative access behavior remains in effect.

## Records and boundaries

- Each parcel and subplot has a stable generated ID. Names must be unique across the world (case-insensitive), 1-80 characters, and contain no control characters. Commands accept parcel names or IDs; quote names containing spaces.
- A subplot is an inclusive rectangle of integer X/Z block columns. Opposite-corner order is normalized. A single selected block has area one square block. Vertical selection position is ignored. Native cuboids cover Y=0 through the last valid world block (exclusive upper bound `MapSizeY`). Inclusive parcel maxima become exclusive native maxima by adding one, preserving boundary rows and columns.
- Subplots within one parcel must not overlap. Every subplot must connect to the rest through an edge. Touching at a corner is insufficient. Holes are allowed and excluded from both parcel area and location lookup; a separate parcel may occupy a hole if it does not overlap the surrounding parcel.
- The register rejects overlaps between parcels and with unmanaged native claims, regardless of native owner. Native conflicts are checked on `end` and rechecked on `confirm`, and identify the conflicting claim. Rectangles immediately beside one another are permitted. The current bounded selection limit is 256 subplots per parcel. Full-height volume must fit the native claim API's signed integer size limit; larger parcels must be subdivided.
- This first stage supports the main world (dimension 0), within its X/Z map bounds.
- Area is calculated from boundaries, never independently edited or persisted as an authoritative total.
- `/parcel create [name]` immediately saves an unowned record with a null owner reference. Omitting the name generates the first available `Parcel N` name. An empty parcel is a saved draft: it has zero area, does not reserve any location and is not returned by `/parcel here`. Its first confirmed subplot gives it a footprint. Existing parcels and their IDs remain valid.
- The creation date uses elapsed in-game calendar days, not real time. Its initial ownership-history entry records the registering player's UID and that date.
- Administrator ownership assignment is implemented through the shared transfer executor. Administrator-listed unowned parcel purchases use the shared transfer service and the world's selected [economy backend](CONFIGURATION.md#economy-backend-for-development-worlds). Wilderness acquisition creates owned parcels through server-level fees and requirements. Gifts, player/faction sales, assembly, subdivision, release and physical documents are available; diplomacy interaction conditions are available.

## Commands

All commands require chat access. Creation, selection, subplot changes, draft discard and ownership assignment additionally require `controlserver`. Player-independent list/info commands also work from the server console. New records begin unowned. Ownership changes require confirmed boundaries; empty drafts cannot be assigned. Existing-parcel arguments accept `@held` through the shared [document resolver](PARCEL_DOCUMENTS.md); possession never grants authority.

| Command | Purpose |
|---|---|
| `/parcel create [name]` | Create and select an unowned parcel record. The name is optional; quote names containing spaces. Reports the parcel's ID and directs you to add its first subplot. |
| `/parcel discard <draftNameOrId>` | Administrator preview deleting an empty unowned draft with no native protection. No archive or refund. |
| `/parcel discard confirm <parcelName>` or `/parcel discard confirm <token>` | Confirm the same administrator's single-use preview within 60 seconds. Rechecks the draft and clears selections/previews referring to the removed draft. |
| `/parcel select <nameOrId>` | Select an existing parcel for further subplot additions, including unfinished drafts after reconnect/restart. Selecting a parcel cancels your previous temporary subplot. |
| `/parcel addsubplot start` | Create a temporary subplot with a stable ID and a start corner at your feet. Starting again replaces the previous temporary subplot. |
| `/parcel addsubplot end` | Set its end corner at your feet, normalize the bounds and validate map bounds, overlap and connectivity. No parcel boundaries are changed yet. |
| `/parcel addsubplot info` | Review the temporary subplot ID, start/end corners, area and current validity. Invalid boundaries remain inspectable and can be corrected with `end` or a fresh `start`. |
| `/parcel addsubplot confirm` | Revalidate the temporary subplot against current saved geometry and append it to the selected parcel. Keeps the parcel selected for the next addition. |
| `/parcel addsubplot cancel` | Discard only the temporary subplot, preserving confirmed boundaries. |
| `/parcel list` | List saved parcels and drafts, IDs, areas and subplot counts. |
| `/parcel sync` | Administrator verification of native links, migration of unlinked legacy parcels, and reporting of blocked or orphan links. |
| `/parcel repair <nameOrId>` | Administrator preview restoring a missing native claim; refuses existing or overlapping claims. |
| `/parcel repair confirm <parcelName>` or `/parcel repair confirm <token>` | Restore the previewed protection within 60 seconds after checking authority, parcel data and effective access again. |
| `/parcel repairhistory <nameOrId>` | Administrator inspection of the latest 20 successful repairs; use the stable ID after parcel release. |
| `/parcel info <nameOrId>` | Show the parcel name and labelled ID, pipe-separated status/owner/dimension and area/subplot summary lines, creation/actor details, bracketed start/end coordinates relative to world spawn, and native protection status. |
| `/parcel owner <parcel> player <playerNameOrUid>` | Administrator preview assigning a known online or offline player. |
| `/parcel owner <parcel> faction <factionNameOrId>` | Administrator preview assigning the faction's stable ID. Rejects pending dissolution or leadership recovery. |
| `/parcel owner <parcel> unowned` | Administrator preview clearing ownership and restoring public traversal only. |
| `/parcel owner confirm <parcelName> player <playerName>` | Confirm the parcel and player shown in your current ownership preview. |
| `/parcel owner confirm <parcelName> faction <factionName>` | Confirm the parcel and faction shown in your current ownership preview. |
| `/parcel owner confirm <parcelName> unowned` | Confirm the parcel shown in your current preview and clear its ownership. |
| `/parcel owner confirm <token>` | Confirm the same preview using its full token. |
| `/parcel history <nameOrId>` | Inspect registration and every ownership change, including the displayed owner and actor names and the in-game date. |
| `/parcel here` | Inspect the parcel beneath your feet, regardless of height. Holes and drafts are outside the surrounding parcel's footprint. |

## Administrator ownership confirmation

The preview prints the exact confirmation command, including quotes around names, together with the full-token form. Confirm within 60 real seconds. Any new preview replaces your previous one. A typed confirmation must match the preview's parcel name and full destination. Names match regardless of case.

Either form checks that the displayed names still identify the saved parcel and recipient before transferring to the recorded IDs. It also rechecks administrator authority, parcel details, native protection, recipient leadership and default policy, and tax obligations. If the preview expires or a check rejects the transfer, request a fresh preview.

## Creation workflow

1. Run `/parcel create "Test Parcel"`, or `/parcel create` for a generated name. The empty parcel record is saved immediately and selected for editing.
2. Stand at the first corner and run `/parcel addsubplot start`. This allocates a temporary subplot ID and captures the start X/Z coordinates.
3. Move to the opposite corner and run `/parcel addsubplot end`. A valid boundary reports its area and tells you how to inspect or confirm it.
4. Review `/parcel addsubplot info` if desired.
5. Run `/parcel addsubplot confirm`. Only now does the subplot become part of the saved geometry and native protection. Native update failures retain the previous parcel and restore its prior claim where possible.
6. Repeat `start`, `end` and `confirm` for additional rectangles attached along an edge.
7. Inspect with `/parcel here`, `/parcel list` or `/parcel info "Test Parcel"`.

Chat coordinates use the game API's `BlockPos.ToLocalPosition()` conversion: X/Z relative to the world's default spawn, matching the player-facing coordinate reference rather than personal respawn points. This applies to temporary start/end corners, boundary validation messages and parcel inspection. Authoritative boundaries remain absolute world-block coordinates for stable geometry and native protection integration. Changing default spawn changes the displayed offsets without moving parcels or changing their areas. The temporary subplot belongs to the current player and selected parcel. It is cleared on confirmation, cancellation, selecting/creating another parcel, disconnect or restart. There is no confirmation token or 60-second timer in this workflow. A competing registration can invalidate an earlier valid end corner; `info` and `confirm` check against current saved boundaries again. Failed additions never partially change the parcel. Saved parcel records, including empty drafts, persist across reconnects and restarts; resume with `/parcel select`.

This replaces the previous selection-first `/parcel corner1`, `/parcel corner2`, `/parcel selection`, `/parcel register`, and `/parcel confirm` commands. Native land protection is now active for successfully linked parcels.

## Boundary visualization and markers

Claim and expansion surveys can show the validated rectangle to the surveyor. `/parcel bounds [parcel]` toggles the registered in-world outline for the caller. The world map and minimap have separate Parcel and SoI layers with client display settings. Linked Parcel Markers show the parcel and corner when inspected. Use the marker commands and management checks when moving a locked corner or replacing a linked marker. [Command reference](COMMAND-REFERENCE.md#parcel)

## Persistence

The server-level register lives inside each world's save under `schreissimplefactions:parceldata`, using public schema 1 and the `ssff-release` format marker. Closed-development registers are rejected and their original bytes are preserved. Creation and subplot confirmation each validate and store a candidate before activating it. Periodic and shutdown saves also store loaded valid data. Returned records are copies, preventing inspection callers from changing authoritative data.

Failed register writes restore the previous validated snapshot and read it back, including failures reported after the backend accepted a candidate. A restoration whose outcome cannot be verified blocks further register mutations and purchases for administrator review. Native compensation remains coordinated with these writes. Discarding an empty draft uses this same persistence path, deletes its entry without an archive and frees its name; it cannot release registered land or erase an unexpected native link. Financial completion markers and credits remain in the global register.

Unknown schema versions, missing required fields, inconsistent history, overlapping geometry and other invalid saved data block parcel operations. The original saved bytes are preserved, and subsequent save callbacks do not replace unavailable data with an empty register. Existing faction/currency data uses its existing independent storage.

## Native protection and reconciliation

Managed claims use `FactionFramework.Parcel/<parcelId>` as a reserved description marker, with a readable parcel owner label. No group or player ownership shortcut is assigned. Unowned permission lists are empty with `AllowTraverseEveryone=true`. Owned parcels set public traversal false and grant BuildOrBreak, Use and Traverse to the owning player or faction Leader UID, plus resolved per-player grants from copied faction-rank rules. `AllowUseEveryone=false` and protection level 1 apply in both cases. Native group membership is never an access shortcut.

Startup, world-save and 15-second retry reconciliation verify each parcel against its native claim. Old parcel records whose optional `NativeProtectionLinked` flag is absent/false receive protection only when conflicts are absent. An exact, uniquely marked native claim can be adopted after a previously interrupted link write. The link flag is then saved. Native geometry and permission comparisons do not depend on area-list order.

Already-linked parcels with missing, duplicate, altered or overlapping native claims are reported and their edits are blocked. Drafts with an unexpected native claim and managed claims without a parcel record are also reported. Ambiguous native claims are not overwritten, adopted by geometry alone, or deleted automatically. Inspect `/parcel info`, `/parcel sync` and the server log; restore inconsistent data from a known-good backup or review trusted evidence before editing it.

For a confirmed missing claim, a server administrator may run `/parcel repair <nameOrId>` and review the owner, area, relative subplot corners, full-height projection and access summary. Quote names containing spaces. Run the displayed `/parcel repair confirm <token>` within 60 real seconds. The token belongs to that administrator, is single-use, and is cleared on disconnect or restart. Confirmation rechecks privileges, parcel state, current ownership/leadership, effective rule grants and native overlaps. Empty drafts, existing marked claims (including altered or duplicate claims), unresolved register/parcel recovery faults and overlaps reject. A renamed native claim occupying the land also blocks repair. No existing claim is removed to make room.

Repair restores full-height native protection from the saved parcel and current effective access. It preserves IDs, boundaries, ownership history, offers and copied privilege rules without applying a default policy, transferring ownership, charging a fee or generating financial completion markers. Successful repairs append a world-level audit with a repair ID, parcel ID, actor, real/in-game time and a SHA-256 parcel fingerprint, also reported in the server log. The audit survives later parcel release without archiving its geometry. Inspect it with `/parcel repairhistory <nameOrId>`. Known failures roll back the newly inserted native claim; uncertain storage or cleanup failures block further edits for administrator review and retain available evidence. Save/restart and check `/parcel info` after success. Repair does not explain or prevent the original disappearance, and automatic reconciliation still refuses to recreate a previously linked missing claim.

The authoritative access guard enforces unowned parcels independently of their projection: ordinary Use and BuildOrBreak remain denied when the native claim is permissive or missing, while public traversal and traversal-enabled doors remain available. Native creative/administrator bypass and denials from other protection checks remain respected. This does not automatically repair the native mismatch.

Native update/parcel-storage operations use compensating rollback: the original claim is retained without mutating it, replacement is applied through the native API (including spatial indexes and client synchronization), and parcel data is activated only after that succeeds. Failures remove partial replacement entries and restore the prior claim/data. Failed rollback blocks the parcel for administrator review. World save is still the persistence boundary; universal atomicity through process termination or other mods' concurrent/native API mutations is not guaranteed.

Native `/land` editing/loading/deletion of managed claims is guarded, including aliases. Native saves are checked for collisions with managed claims even if the native edit was prepared before the parcel acquired protection. The marker namespace cannot be introduced through native claim descriptions. Ordinary unmanaged claims retain their native commands. These guards use the installed game's native command context and fail closed if it cannot be inspected; direct API changes by other mods are detected by reconciliation rather than prevented globally.

## Verification

Geometry tests cover inclusive/reversed coordinates, edge connectivity, diagonal rejection, overlaps, holes, map bounds, missing persisted boundaries, checked area arithmetic and seeded connected shapes. Atlas scenarios cover administrator permissions, optional/default names, persistent empty drafts, temporary start/end boundaries, info/confirm, spawn-relative coordinate display, unchanged stored geometry after spawn changes, inspection, immutable returned copies, repeated confirmation, competing registrations, selecting another parcel, disconnect cleanup, invalid-data preservation and an actual world restart retaining IDs, area, dates, history, holes and resumable drafts. Additional native scenarios verify full-height inclusive boundaries, traversal/use/build access, holes, unmanaged-claim conflicts, native editing guards, rollback after a failure following native insertion, legacy migration, orphan reporting, and blocking of missing/duplicate/altered links.

## Ownership transfers

Confirmation comparisons include authoritative parcel data, current owner/Leader, rules, geometry and offers. The derived per-player interaction-access cache is excluded: an unrelated membership refresh alone does not invalidate an otherwise unchanged agreement. Live authority and native protection are still checked on confirmation.

The administrator transfer case resolves player names/UIDs through known server player records and faction names/IDs through the faction register. It previews the old and new owner, clears older previews by that administrator, and binds a single-use confirmation to that administrator for 60 real seconds. Disconnect clears their preview. Changed parcel data, native protection, recipient leadership, lost administrator privilege or expired confirmation reject without transferring ownership. Unknown players/factions and no-op assignments also reject. Server-console administrators can use the same workflow.

`ParcelTransferService` is the shared executor; `ParcelAdministratorTransferService` supplies this case's authorization, recipient checks and confirmation. The core parcel service preserves parcel/subplot IDs, boundaries, area and creation date, replaces ownership and the native access projection, appends an ownership-history entry with administrator UID and in-game date, and stores the candidate with compensating rollback. A fresh projection clears all previous native grants. Faction assignments copy the recipient's current default parcel policy, if configured. Otherwise they fall back to owner-only; player assignments always start owner-only. A default-policy change after an ownership preview invalidates that confirmation. Ordinary players gain no free land acquisition or geometry-editing commands through assignment.

Faction parcel ownership uses the faction's stable ID. Leadership changes and Mutiny update the permitted Leader UID immediately after the faction commit, with retries at startup, save, `/parcel sync` and periodic reconciliation. Membership and rank changes also recalculate native grants from the parcel's own copied rules. These updates do not transfer parcel ownership or append ownership history. Hierarchy changes and secession likewise leave the owning faction ID intact. A server access check denies stale former-owner grants while a leadership update awaits retry; it never overrides a foreign claim or another access denial. Native creative administrator bypass behavior is preserved. Faction dissolution is blocked until its parcels have been transferred away, before its native group is removed.

The public parcel register stores ownership, access and native protection evidence. Saved history must begin with registration, contain valid owner identities and in-game dates, and end with the current owner. Current native owner access is stored separately to distinguish legitimate leadership changes from native tampering. Historical owner references remain valid audit evidence even when a former faction no longer exists.

Manual multi-player and visual door-interaction checks remain deferred to the larger beta testing round, as agreed. Automated scenarios exercise ordinary-player access, administrator confirmation, transfer history, stale/replayed/expired confirmations, offline recipients, native rollback, leadership changes, dissolution safeguards and restart persistence.

## Reusable faction policies

See [PARCEL_POLICIES.md](PARCEL_POLICIES.md) for commands, rank selectors, scopes, management permissions and examples. Templates live on each faction record; parcel copies and the last applied policy ID live on the parcel record. No revision number or live template reference is used. Editing a template, including the default, does not change existing parcels. Only explicit application/refresh copies new rules. Policy/rule operations and delegated parcel rename update native projections using the same rollback path as ownership changes.

## Unowned parcel purchases

See [PARCEL_PURCHASES.md](PARCEL_PURCHASES.md) for explicit administrator offers, per-parcel prices and item requirements, personal/faction buying, confirmation and payment recovery. Existing parcels have no offer by default. Successful ownership changes clear the old offer and rules. Purchase completion IDs are retained separately in the world register; historical purchase entries link to them by transaction ID. Releasing a parcel removes its active record. The world register retains transaction IDs so recovery can recognize completed purchases and avoid repeating a charge or refund.

## Wilderness

See [PARCEL_WILDERNESS.md](PARCEL_WILDERNESS.md). `/parcel claim` stages connected subplots in memory, then registers an owned parcel only after confirmed payment. Server settings use a separate configuration file and support fixed consumed/retained items plus one currency's fixed and per-square-block fees. Wilderness defaults disabled. These rules do not replace per-parcel purchase offers or make existing administrative subplot changes free for ordinary players.

For paid expansion of an existing owned parcel and whole-subplot release, see [PARCEL_BOUNDARIES.md](PARCEL_BOUNDARIES.md). Expansion requirements are independent of wilderness acquisition settings.

Whole-parcel release is available through `/parcel releaseall <parcel>` and its returned confirmation command. Delegated faction members require `ReleaseParcel`; see [PARCEL_BOUNDARIES.md](PARCEL_BOUNDARIES.md).

For moving whole subplots into a new parcel with the same owner, see [PARCEL_SUBDIVISION.md](PARCEL_SUBDIVISION.md).

For combining parcels with identical ownership into one surviving record and rights policy, see [PARCEL_ASSEMBLY.md](PARCEL_ASSEMBLY.md).

Owners can offer voluntary parcel gifts with recipient acceptance. See [PARCEL_GIFTS.md](PARCEL_GIFTS.md) for the ten-minute offer workflow and access-reset rules.

Player/faction parcel sales, explicit ledger payment sources, offline seller ledger proceeds and persistent audit inspection are described in [PARCEL_SALES_LEDGER.md](PARCEL_SALES_LEDGER.md).

Physical parcel reference copies, document inspection, the `IssueDocuments` management permission and supported `@held` lookups are described in [PARCEL_DOCUMENTS.md](PARCEL_DOCUMENTS.md).

Parcel names cannot match another parcel's stable ID, ignoring case. This keeps name-or-ID references unambiguous; the parcel's own ID remains a valid reference and may also be its own name.
