# Inspecting faction hierarchies and membership

```text
/faction tree "Test Province"
/faction tree "Test Province" 2
/faction members "Test Province"
/faction members "Test Province" 2
```

Both commands show ten entries per page. Page numbers start at one; the default is the first page. A correctly quoted next-page command is included when more entries remain. Enclose faction names containing spaces in double quotes.

The tree includes the selected faction and all descendants linked by saved parent relationships. Each entry shows its complete path, type display name and ID, and leader's player name. Paths use arrows, for example `testProv → testTown2`, which display safely in the game's formatted chat. Entries use depth-first order, with siblings sorted alphabetically. Complete paths preserve context when a parent appeared on an earlier page.

The member roster lists each effective member once. It shows their role in the selected faction and whether membership is direct, inherited, or both. Every descendant supplying direct membership is named as an inheritance source. Leading a child faction does not grant leadership in its ancestors. The selected faction's leader appears first; other players are sorted alphabetically. Offline players use their last known names; unavailable names fall back to the player's UID.

An ordinary player can inspect a faction where they have direct or inherited membership, including their ancestors. A permitted tree includes its descendants' names, types, and leaders. An ancestor's roster shows its full effective population, including members inherited from sibling branches and their source factions. Reading a descendant's own roster or info still requires direct or inherited membership in that descendant. Administrators can inspect any faction. `/faction info` uses the same visibility rule and identifies inherited membership or administrator access without membership.

Omitting the faction name selects the player's only direct faction. Multiple direct memberships require an explicit name. An administrator without direct memberships can omit the name only when exactly one faction exists. Use an empty quoted first argument, for example `/faction members "" 2`, to request another page for an unambiguous default target.

Inspection does not change membership, leadership, native groups, or saved faction data. Membership changes continue to use their existing authorization rules; access through inheritance does not grant authority to invite, kick, or otherwise manage an ancestor.

No faction configuration or save-schema changes are needed. Atlas coverage is in the sibling test project's `../SchreisSimpleFactionFramework.Tests/Factions/InspectionScenarios.cs`.
