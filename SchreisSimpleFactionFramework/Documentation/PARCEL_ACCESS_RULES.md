# Parcel interaction rules

These rules extend reusable faction templates and independent parcel rule copies. Applying/refreshing a template still copies rules; relationship changes recalculate the players matched by the copied rules without re-copying that template.

## Resolution order

| Priority | Condition |
|---|---|
| Highest | Player ownership or current faction Leader: full ownership authority |
| 1 | Exact rank ID(s), or ranks at exactly `allranks=N` precedence, in the owning faction |
| 2 | Minimum rank precedence in the owning faction |
| 3 | Direct ancestor or direct descendant |
| 4 | Indirect ancestor or indirect descendant |
| 5 | Direct association affiliation |
| 6 | Ally/enemy diplomacy |
| Lowest currently implemented | Individual player UID |

Ally/enemy rules use `diplomacy ally` or `diplomacy enemy`. They share a tier between affiliation and individual references. They match full direct members of related factions, including descendants whose faction obligatorily inherits diplomacy from its root. See [FACTION-DIPLOMACY.md](FACTION-DIPLOMACY.md).

Only matching rules participate. At the highest matching interaction tier, the most restrictive scope wins: `none < traverse < use < build`. Ancestors and descendants at the same distance category share a tier. Ownership overrides every rule. An individual `none` cannot override a higher-priority faction grant, just as an individual `build` cannot override a higher-priority faction restriction.

## Relationship sources

`ancestor direct` matches full direct members of the immediate parent of the parcel-owning faction. `ancestor indirect` matches full direct members of ancestors two or more parent edges away. `descendant direct` matches full direct members of immediate child factions; `descendant indirect` matches those in descendants two or more edges below.

Distance is measured from the faction in which the player actually holds direct full membership. Inherited standing cannot make a grandchild member count as a direct child member. Multiple direct memberships can supply multiple matches; the priority rules above resolve those matches. Initiates in related factions do not qualify. Rank-specific rules can still explicitly grant an Initiate access to a particular parcel.

`association affiliated` requires a direct affiliation record. For a residence-owned parcel, it recognizes full direct members of associations explicitly affiliated with that residence. For an association-owned parcel, it recognizes full direct members of the residences explicitly affiliated with that association. Members inherited from an affiliated residence's children do not qualify automatically. On a residence-owned parcel, membership in another residence linked to the same association is also insufficient. Association-to-association paths do not qualify. Such access needs another applicable rule.

Losing full membership, leaving a related faction, moving a faction in the hierarchy or removing an affiliation recalculates grants. An independent matching player rule remains applicable after a relationship source disappears. Faction leadership changes update ownership access without transferring the parcel.

## Individual players and personal parcels

Use `player <playerNameOrUid>` to reference a known online or offline player. Names are resolved to stable server UIDs when configured; unknown players reject without changing the rules. Names containing spaces require double quotes.

Individual-player rules work on faction-owned and player-owned parcels. Faction conditions always resolve relative to the owning faction; on a player-owned parcel they may be stored but remain inactive. Its owner still receives ownership authority regardless of configured scopes. Unowned parcels must receive ownership before direct access rules can be configured.

Ownership transfers discard all previous interaction/management rules, including dormant conditions and individual grants. The recipient receives its copied faction default or owner-only fallback. Personal parcels do not inherit faction templates.

## Commands

Both template and parcel rules use the same four-part rule declaration:

```text
/faction parcelpolicy <faction> set <policy> <ruleTag> <condition> <selector> <scope>
/parcel rules <parcel> set <ruleTag> <condition> <selector> <scope>
```

| Condition | Selector |
|---|---|
| `exactrank` | Rank ID/name list, optionally `allranks=N` |
| `minrank` | Integer precedence threshold |
| `ancestor` | `direct` or `indirect` |
| `descendant` | `direct` or `indirect` |
| `association` | `affiliated` |
| `diplomacy` | `ally` or `enemy` |
| `player` | Known player name or UID |

`scope` is `none`, `traverse`, `use` or `build`. `unset` is only useful for a rank rule carrying separate management grants. Scope progression and native door behavior are described in [PARCEL_POLICIES.md](PARCEL_POLICIES.md).

Management permissions remain restricted to exact/minimum rank conditions and actual full direct membership in the parcel-owning faction. Relationship and player rules cannot grant management. Neither inherited membership nor an affiliation gives template editing, ownership transfer or parcel administration authority.

`ManageParcelMarkers` permits linking, lifting, and replacing markers on a registered parcel. Placing a relocation item also requires normal building access at the corner. Relocation changes the marker's elevation while preserving the parcel boundary. See [the marker commands](COMMAND-REFERENCE.md#parcel-marker).

Examples:

```text
/faction parcelpolicy "Test Province" set "Communal" children descendant direct use
/faction parcelpolicy "Test Province" set "Communal" outertowns descendant indirect traverse
/faction parcelpolicy "Test Province" set "Communal" associations association affiliated use
/parcel rules "Town Square" set visitors ancestor direct traverse
/parcel rules "Personal Workshop" set guest player "Player Name" use
/parcel policy "Personal Workshop" info
```

`/parcel policy <parcel> info` separates configured rules from resolved players, their direct rank where applicable, the winning membership source(s), and management authority. Personal inspection identifies inactive faction conditions. Native protection status indicates whether projection synchronization is pending or blocked.

## Persistence and enforcement

Condition identifiers retain the existing rank values; new conditions are appended. Rule copies persist stable player UIDs and conditions, while effective per-player native grants are stored separately. Relationship context and membership lookups are rebuilt from the authoritative faction snapshot, so hierarchy/affiliation changes do not depend on a player reconnecting. Revoked use/build access is denied by current-rule checks while native projection retries are pending. Existing native administrator bypass and protection rollback behavior remain intact.

Automated tests cover direct/indirect distance, same-tier conflicts, rank/relationship/player precedence, both affiliation directions, Initiates, membership and affiliation removal, personal ownership, inactive conditions, offline player references, management restrictions and world restart persistence. Real-player and visual door interaction checks remain deferred to beta.
