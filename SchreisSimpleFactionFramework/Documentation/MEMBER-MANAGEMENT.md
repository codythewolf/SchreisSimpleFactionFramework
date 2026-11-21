# Removing faction members

Both commands require a known player name and an explicit faction name. Faction names may contain spaces.

```text
/faction kick "PlayerName" "Test Province"
/faction kickdown "PlayerName" "Test Province"
```

`kick` removes only the player's direct membership in the named faction. Their descendant memberships remain, so they may retain inherited access to the named faction. If they have only inherited membership, the command explains that removal must happen at its source or through `kickdown`.

`kickdown` removes that player's direct memberships in the named faction and every descendant connected by saved parent relationships. The named faction's leader or a server administrator can authorize the whole operation, including descendants led by other players. Direct memberships above or outside that subtree remain.

If the target leads any faction whose membership would be removed, the entire operation is rejected and lists where leadership must be transferred first. Pending removal or membership recovery anywhere in the selected scope also blocks the operation.

A leader of an immediate child must also retain direct parent membership at the parent's configured minimum rank. Even a direct-only `kick` cannot remove that membership while the leadership relationship exists. Transfer child leadership or explicitly resolve the relationship first; see `FACTION-RANKS.md` for the `childleader` policy and explicit `separate "child name" leaveparents` option.

All affected memberships are validated and saved together. Pending leadership nominations for the removed member are cleared in those factions. Native groups synchronize after the save, using the existing retry mechanism if synchronization cannot finish immediately. Successful command replies distinguish synchronized groups from synchronization that remains pending.

A successful kick also saves a temporary admission restriction with the membership removal. Each affected faction supplies its own `KickBlockMinutes` setting, defaulting to 1440 real minutes (24 hours). Zero disables new kick restrictions. Existing restriction deadlines are retained when the policy changes. The restriction prevents direct admission through invitations, open joining, applications and ordinary required parent-membership grants until expiry or authorized clearing. It preserves any remaining memberships and inherited benefits. Explicit admission blocks are independent and remain effective until cleared. See [admission policies and commands](FACTION-ADMISSION.md).

The reply lists the affected factions and any remaining inherited access. An online target also receives a notification. These commands remove faction memberships; they do not disconnect the player from the game server. Offline players are supported through their saved player records.

Atlas coverage lives in the sibling test project's `../SchreisSimpleFactionFramework.Tests/Factions/KickScenarios.cs`: direct removal with inherited access, parent authority over descendants, subtree boundaries, all-or-nothing leadership protection, and administrator removal of an offline member.
