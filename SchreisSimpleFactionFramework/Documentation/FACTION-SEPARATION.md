# Separation and secession

All names containing spaces use double quotes. Separation is a preview followed by the exact confirmation command printed in chat. A preview expires after five minutes, is bound to the caller and operation, and becomes stale when faction state or global policy changes. Restarting discards unconfirmed previews.

## Friendly separation

The immediate parent's Leader or a server administrator approves the attached child:

```text
/faction approveseparation "Test Town"
/faction revokeseparation "Test Town"
```

Approval uses the parent's faction-type `ParentAdmissionApprovalLifetimeMinutes`. It identifies the current child, parent and both Leaders. Changing either Leader or the parent invalidates it.

The child Leader then previews:

```text
/faction separate "Test Town" leaveparents
```

`leaveparents` explicitly relinquishes only the caller's conflicting former-ancestor direct memberships. It is needed because a child Leader must retain parent membership until the relationship ends. The parent approval, membership departures and separation are validated and saved together. The option cannot remove an ancestor ownership, another player's membership, a compatible membership, or a membership still required to lead another attached child. Without that option, `/faction separate "Test Town"` retains all direct memberships and rejects conflicts.

Resolve other members' conflicting memberships before friendly separation. Friendly separation never applies Mutiny or a new traitor tag. The caller can copy the confirmation command from the preview to commit.

## Unilateral secession

```text
/faction secede "Test Town"
```

The separating Leader must personally preview and confirm; administrators cannot accept Mutiny transfers on their behalf. Parent consent is not required.

- Ordinary dual members keep ancestor-side memberships and lose conflicting departing-side memberships.
- The separating Leader and descendant Leaders keep departing-side ownership and relinquish conflicting ancestor memberships.
- A descendant Leader who also owns a former ancestor gives priority to ancestor ownership. Their departing-side factions transfer to the separating Leader through **Mutiny**. The former owner is removed entirely from each transferred faction; they do not become Officer there.
- If the separating Leader themselves owns a former ancestor, secession is rejected completely. Transfer ownership and arrange friendly separation instead.

Only conflicting memberships are removed, except the explicit complete removals from factions transferred by Mutiny. Compatible memberships and retained ranks remain. Transferred Leaders receive the immediate parent's exact configured minimum office where needed, with permissions shown in the preview. All capacities, rank floors and hierarchy constraints still apply.

Owners may own sibling residences within one hierarchy. The exception also covers direct ancestor memberships supported by those owned descendants. It does not authorize ordinary sibling memberships or memberships spanning independent trees. After ownership changes, the remaining memberships must still satisfy those rules.

To relinquish a sibling ownership without retaining a conflicting ordinary membership, the current Leader may use `/faction nominateleader "Successor" "Faction" leave`. The successor still must be an existing direct member, obtain any required parent-rank approval, and accept. Acceptance removes the former Leader from the transferred faction and removes only their conflicting non-owned ancestor memberships where no remaining child leadership requires them. Without `leave`, ordinary transfers retain the former Leader as Officer and reject resulting membership conflicts. Administrative nominations cannot opt someone else into departure. Dissolution also checks memberships supported by ownership before native cleanup starts.

All authoritative changes save once. A failed save changes no relationship, ownership, membership or tag. Native chat-group changes run after saving; persistent ownership journals and existing synchronization retries handle offline players and interruptions. Separation is blocked while affected removal or native ownership recovery is pending.

## Traitor tags

Server-wide settings live in `ModConfig/factionframework-separation.json`:

```json
{
  "ApplyTraitorTags": false,
  "TraitorDurationHours": 168,
  "BlockTaggedAdmission": true,
  "HostilityOnSecession": false,
  "HostilityForHostingTraitors": false
}
```

Tags are disabled by default. Administrators can inspect, update, or reload the policy:

```text
/faction secessionpolicy
/faction secessionpolicy true 168 true
/faction secessionpolicy reload
```

Arguments are `apply-new-tags`, `duration-hours` (1–87600), and `block-tagged-admission`. Settings apply across the server's worlds. Invalid policy files disable faction loading while preserving world data. A rejected reload retains the current policy.

When enabled, ordinary unilateral secession applies an originating tag recording the betrayed immediate parent's stable ID and UTC application/expiry times. Real elapsed time includes offline time. Descendants inherit current ancestor tags dynamically; they have no copied tags or separate timers. Later duration changes affect future tags only. The admission-effect switch governs existing active tags immediately; disabling creation of new tags does not erase existing tags. An existing active originating tag is retained with its original expiry rather than replaced by another secession.

An active tag prevents its bearer from acquiring another parent when admission restrictions are enabled. This includes inherited tags: separate first, lose inheritance, then apply to another parent. Founding a child beneath a tagged faction and admitting compatible children to it remain allowed. Those children inherit the tag while attached.

Leaving a parent with any active originating or inherited tag grants an exemption from a **new** originating tag, for either friendly or unilateral separation. Existing originating tags remain until expiry or administrative clearing. Membership resolution and Mutiny still apply. A faction with only an inherited tag becomes untagged after it leaves.

`/faction info` shows active originating/inherited tags and friendly approval status. Administrators can inspect or clear an origin:

```text
/faction traitor "Test Province"
/faction cleartraitor "Test Province"
```

Clearing an origin removes its inherited effects throughout the current subtree. It does not clear independently originating tags on descendants. Audit history records approvals, membership changes, Mutiny, originating tags, clearing and global policy changes.

Changing to another parent requires separating first, then obtaining fresh admission approval. This prevents direct reparenting from bypassing separation consequences. The former `separate ... leaveparents` command now produces a preview and requires parent approval and confirmation.

Diplomacy supports optional automatic secession/hosting hostility, both disabled by default. Leaving a tagged parent is exempt from automatic secession hostility. Hosting a tagged faction requires additional root consent whenever admission would create hostility, and still obeys admission restrictions. The policy command accepts optional fourth/fifth booleans for secession/hosting hostility; omission preserves the current settings. Tag expiry/clearing does not end established hostility. See [FACTION-DIPLOMACY.md](FACTION-DIPLOMACY.md). Currency fines remain deferred.

## Save compatibility

Separation approvals and originating tags were introduced in world schema 6. The current faction register is schema 9, with existing versions 2–8 migrations and original-byte backups; see [the rank/save guide](FACTION-RANKS.md) and [the feature index](FEATURE_STATUS.md). Version 5 preserves existing ranks, clocks, promotion policies and approvals. Versions 2–4 retain their existing rank/floor migration rules. Existing factions start without separation approvals or originating tags.
