# Reusable faction parcel policies

Faction parcel policies are templates. Applying one replaces the parcel's configured rules with an independent copy. Later edits to either record do not affect the other. A parcel records the last applied policy ID for explicit refresh; there is no revision number or automatic template propagation.

## Authority

Only the faction Leader or a server administrator can create/edit/delete templates or select a default. Full direct members can inspect faction templates. Parcel owners, current faction Leaders and server administrators always retain ownership authority. Other full direct members may receive explicit parcel management permissions through exact-rank or minimum-rank rules. Inherited membership, faction Officer status alone and native group membership do not grant parcel management. Initiates cannot receive delegated management.

## Faction template commands

Quote every name/argument containing spaces. Templates have stable generated IDs; commands accept names or IDs. Names are unique within their faction. Rule tags are chosen lowercase identifiers of 1-64 characters: start with a letter, then letters, digits, underscores or hyphens.

```text
/faction parcelpolicy <faction> list
/faction parcelpolicy <faction> create <policyName>
/faction parcelpolicy <faction> info <policy>
/faction parcelpolicy <faction> rename <policy> <newName>
/faction parcelpolicy <faction> set <policy> <ruleTag> exactrank <selectors> <scope> [management]
/faction parcelpolicy <faction> set <policy> <ruleTag> minrank <precedence> <scope> [management]
/faction parcelpolicy <faction> remove <policy> <ruleTag>
/faction parcelpolicy <faction> default <policy|none>
/faction parcelpolicy <faction> delete <policy>
```

Selecting `default none` restores owner-only fallback for future acquisitions. Clear/replace the default before deleting that template. Deleting a non-default template leaves applied parcel copies and their last-applied IDs intact. Refreshing a deleted template rejects without changing the parcel. Policies support at most 128 rules, with at most 64 templates per faction.

## Selectors and interaction scopes

- `exactrank member,officer` selects those stable rank IDs. Rank names are also accepted and resolved to IDs when configured. Renaming or reordering those ranks preserves exact assignments.
- `exactrank allranks=500` selects all current ranks whose precedence equals 500, including peers with different permissions. One such numeric selector may be combined with explicit rank references in a rule.
- `minrank 500` selects all direct members at precedence 500 or greater. Precedence changes deliberately affect matching.
- Rank conditions always refer to the parcel-owning faction. Hierarchy, direct affiliation and individual-player conditions are also supported; see [PARCEL_ACCESS_RULES.md](PARCEL_ACCESS_RULES.md). Ally/enemy interaction conditions use diplomacy ally|enemy; see FACTION-DIPLOMACY.md.

Interaction scopes form a progression: `none`, `traverse`, `use`, `build`. Use includes traversal; build includes use and traversal. Native traversal controls traversal-enabled interactions such as doors, not ordinary walking through land. `unset` means this rule configures management only and does not participate in interaction resolution.

Ownership overrides all interaction rules. Exact-rank matches override minimum-rank matches, followed by direct hierarchy, indirect hierarchy, direct affiliation and individual-player conditions. Among equally specific matching interaction rules, the most restrictive scope wins. No matching rule means no interaction grant. An explicit `none` can therefore override a broader grant. An Initiate can receive an explicit claim-specific interaction grant, but gains no administrative authority from it.

Management grants are separate from interaction scope and are explicit, additive permissions:

| Permission | Allows |
|---|---|
| `ApplyPolicy` | Apply, refresh or clear the parcel's copied policy. Templates must belong to the owning faction. |
| `EditInteraction` | Add/edit interaction rules. Existing management grants and their rank selectors are preserved; this permission cannot grant management, retarget management grants or remove management-bearing rules. |
| `RenameParcel` | Rename the parcel, preserving IDs, geometry, rules and ownership history. |
| `ExpandParcel` | Expand through the paid batch selection workflow. |
| `ReleaseLand` | Release a whole subplot, subject to connectivity/final-subplot checks. |
| `ReleaseParcel` | Release all land and delete the entire parcel record through explicit preview/confirmation. |
| `SubdivideParcel` | Move whole subplots into a new parcel with the same owner and copied applied rules. |
| `AssembleParcel` | Incorporate parcels with identical ownership into one survivor; required on every participating parcel. |
| `ChooseAuthority` | Choose among final tied governing factions; direct full membership and an explicit rank grant are required. It cannot override automatic precedence or establish/expand land. |
| `IssueDocuments` | Issue physical parcel reference copies; direct full membership and an explicit rank grant are required. |

Specify comma-separated management permissions or `none`. Omitting the optional management argument on a template rule sets no management grants. Only ownership authority can create/change parcel management grants directly. Delegated policy application can apply owner-approved management grants already present in the selected template. Management does not grant interaction automatically. Acquisition, transfer, dissolution and administrative geometry editing are not delegated. Paid expansion, whole-subplot release and whole-parcel release use their separate permissions; see [PARCEL_BOUNDARIES.md](PARCEL_BOUNDARIES.md).

## Parcel commands

```text
/parcel policy <parcel> info
/parcel policy <parcel> apply <policy>
/parcel policy <parcel> refresh
/parcel policy <parcel> clear
/parcel rules <parcel> list
/parcel rules <parcel> set <ruleTag> exactrank|minrank <selector> <scope> [management]
/parcel rules <parcel> remove <ruleTag>
/parcel rename <parcel> <newName>
```

Template application/refresh/clear requires faction ownership. Direct `/parcel rules` commands also support personal parcels: individual-player rules resolve normally, while faction conditions remain inactive. Dormant exact-rank conditions on personal parcels require stable rank IDs because no owning faction exists to resolve rank names. `clear` removes copied rules and the last-applied ID, returning to owner-only access. Editing a parcel's rules retains its last-applied ID as provenance; `refresh` deliberately replaces those edits with the current template. Inspection shows configured rules separately from resolved players, membership sources, scopes and management permissions, along with native protection status.

The current schema retains existing unowned/player-owned owner-only records. Native projections store effective per-player interaction grants separately from configured rules. Membership, rank, hierarchy, affiliation and leadership changes recalculate those grants without re-copying templates. Authorization uses current direct membership/rank rules; a stale native grant cannot retain use/build access after revocation while synchronization retries. Creative administrator bypass behavior remains native.

Rank deletion is blocked while templates or applied copies explicitly reference the rank ID. Update/remove all such rules before deletion. Numeric precedence selectors do not require redirection. Template changes use faction auditing; parcel edits are logged with the acting player and in-game date.

## Example

```text
/faction parcelpolicy "Test Town" create "Communal Land"
/faction parcelpolicy "Test Town" set "Communal Land" citizens minrank 100 build
/faction parcelpolicy "Test Town" set "Communal Land" officers exactrank officer unset ApplyPolicy,RenameParcel
/faction parcelpolicy "Test Town" default "Communal Land"
/parcel policy "Town Square" apply "Communal Land"
/parcel policy "Town Square" info
```

Existing parcels change only when explicitly applied/refreshed. Future acquisitions copy the faction's default. Ownership transfer always discards the previous owner's rules and management grants before applying the recipient's copied default, or owner-only fallback. Transfer confirmation rejects if the recipient's default changes after preview.

## Verification

Atlas scenarios cover default acquisition, invalidated ownership previews, template/parcel independence, explicit refresh, deleted templates, direct-versus-inherited management, restricted delegated editing, rename authority, rank/precedence changes, membership revocation and save/restart persistence. Rule tests cover peer ranks, specificity, equal-priority conflicts and ownership override. Real-player and visual door interactions remain deferred to the agreed beta round.

## Extended interaction selectors

The same `set` commands additionally accept:

```text
/faction parcelpolicy <faction> set <policy> <ruleTag> ancestor direct|indirect <scope>
/faction parcelpolicy <faction> set <policy> <ruleTag> descendant direct|indirect <scope>
/faction parcelpolicy <faction> set <policy> <ruleTag> association affiliated <scope>
/faction parcelpolicy <faction> set <policy> <ruleTag> player <playerNameOrUid> <scope>
/parcel rules <parcel> set <ruleTag> ancestor direct|indirect <scope>
/parcel rules <parcel> set <ruleTag> descendant direct|indirect <scope>
/parcel rules <parcel> set <ruleTag> association affiliated <scope>
/parcel rules <parcel> set <ruleTag> player <playerNameOrUid> <scope>
```

Hierarchy/association matches require actual direct full membership in a related faction; Initiates and inherited standing alone do not qualify. Direct means one parent/child edge; indirect means two or more. Association matches require an explicit affiliation and work in either direction, with no transitive affiliation or inherited-member expansion. The player selector resolves a known online/offline server player to a stable UID when configured. Relationship/player conditions cannot carry management permissions.

Whole-subplot subdivision uses its own `SubdivideParcel` permission; see [PARCEL_SUBDIVISION.md](PARCEL_SUBDIVISION.md).

Assembly uses `AssembleParcel` on every participating parcel and retains only the survivor's rights across the result. See [PARCEL_ASSEMBLY.md](PARCEL_ASSEMBLY.md).

Voluntary gifts require the owner/current faction Leader, not delegated management. Acceptance clears the previous rules and copies the recipient faction's default policy (or owner-only fallback). See [PARCEL_GIFTS.md](PARCEL_GIFTS.md).
