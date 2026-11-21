# SoI foundation: implemented milestone one

This guide covers persistent, faction-owned spheres of influence (SoIs), their creation requirements, administration and payment recovery. See the separate guides for [membership maintenance](SOI_MAINTENANCE.md), [territorial authority and parcel establishment](SOI_AUTHORITY.md) and [parcel taxation](TAX_OBLIGATION_SPECIFICATION.md).

## Commands and normal workflow

Place an ordinary native sign or plaque, look at it within normal interaction range, then request and confirm a foundation. The origin is the block supporting the sign/plaque, including wall-mounted variants. Placing or breaking a marker alone does not create, move or remove an SoI.

```text
/faction soi "Test Town" found "Town Centre"
/faction soi "Test Town" confirm <token>
/faction soi "Test Town" list
/faction soi "Test Town" info "Town Centre"
/faction soi "Test Town" config
/faction soi "Test Town" maintenance
/faction soi "Test Town" history [page]

/faction soi "Test Town" found "Second Centre" ledger "faction:Test Town"
/faction soi "Test Town" relocate "Town Centre"
/faction soi "Test Town" disable "Town Centre"
/faction soi "Test Town" activate "Town Centre"
/faction soi "Test Town" delete "Town Centre"
/faction soi "Test Town" cancel
```

Founding, relocation, deletion, disabling and reactivation return a caller/faction-bound, single-use preview lasting 60 real seconds. Confirm with the returned command. Mutation previews are replaced by another mutation preview and cleared on disconnect/restart. Relevant faction, membership, configuration, currency and marker changes are rechecked; an expired/revoked selected authorization is never silently replaced. Omit a new SoI's name to generate an unused `Influence N` name. Existing SoIs accept their stable ID or current name. Names are unique within their faction, ignoring case, and cannot shadow another SoI's ID.

The origin may be wilderness or a parcel owned by the founding faction. Registered unowned, player-owned and other factions' parcels are ineligible origins. Existing native protections and interaction range still apply. The complete square must fit within dimension 0; no clipping occurs. Reach 10 covers X/Z `origin-10` through `origin+9`, giving 20 × 20 blocks. Chat coordinates are relative to the world's spawn. Multiple SoIs may overlap or be disconnected; a faction cannot reuse an owned horizontal origin, including at another height or while disabled.

Payment defaults to carried inventory. An explicit trailing `inventory` selects that source, or `ledger <ledgerReference>` selects an authorized ledger without fallback. Item requirements still come from carried inventory when a ledger pays currency costs. All configured currencies are required together, without exchange. Ambiguous overlapping physical currency definitions in the same carried-payment bundle reject rather than charge the same coins twice. Previewing never takes payment. A minimum **faction** ledger-balance condition is checked before payment and may no longer be met after successful foundation.

Disabling retains ownership and does not lower the next foundation's cost or evade the ownership cap. Reactivation checks resulting active membership capacity; it repeats no founding cost, age, balance or grant requirement. Relocation uses its separate requirements and preserves ID, reach, founding date/order and active/disabled state. Deletion refunds nothing. Marker/support loss after registration has no record effect.

## Permissions and administration

Leader/server administrator authority remains available. Direct faction ranks may explicitly receive `FoundSoI`, `RelocateSoI`, `DeleteSoI`, `DisableSoI` and `ReactivateSoI`. The alias expands to these five stored grants:

```text
/faction rank "Test Town" permission officer manageSOI true
```

The alias grants no ledger-spending authority. Ledger payment still requires its existing independent permission. Ordinary inherited membership gives no administrative authority. Anyone able to use faction commands can inspect basic `list`/`info` territory; detailed state and `config` require a direct SoI management permission or administrator authority. Configuration inspection shows evaluated owned counts 0/1/2 and active counts 1/2/3 without revealing ledger balances. `history [page]` separately requires the existing `ReadAudit` permission or administrator authority, displaying ten retained event summaries per page without coin templates or ledger balances. Administrators can use a deleted faction's stable ID to read its retained SoI history.

Server administrators additionally have:

```text
/faction soi "Test Town" grants
/faction soi "Test Town" grant
/faction soi "Test Town" grant 2h
/faction soi "Test Town" revokegrant <grantId>
/faction soi "Test Town" age <verifiedFoundingGameDay> "Reason for correction"
/faction soi "Test Town" reach "Town Centre" 48
```

A grant with no duration has no expiry. Positive integer `m`, `h` and `d` durations use real time. Valid unused grants are selected by earliest expiry, permanent grants last, then issuance time and ID. Only successful founding consumes the selected grant. Changing stored reach requires its returned confirmation and world-boundary validation. Age corrections must be nonfuture, nonnegative in-game dates with a reason.

Faction removal previews owned active/disabled SoIs and unused grant cleanup. Existing `/ledger dissolve` confirmation includes that cleanup when treasury disposal is required. Only completed faction removal deletes SoI records and revokes unused grants; retained operation/grant history and physical marker blocks remain. Existing relationship, parcel and financial prerequisites still apply.

## Configuration

An optional `Influence` object belongs inside each faction type in `ModConfig/factionframework.json`. Existing files are not rewritten during initialization. Omission selects uniform reach 32 for every type, maximum four owned SoIs, one rusty gear plus one per already-owned SoI, free relocation, and one effective full member for any positive active count. The starter region example explicitly configures reach 64; runtime fallback no longer depends on the name `province`. Existing founded boundaries remain stored on each SoI. Automatic membership maintenance uses a seven-real-day default grace; see [maintenance behavior](SOI_MAINTENANCE.md). See [configuration initialization and boilerplates](CONFIGURATION.md); final gameplay balancing remains a separate review.

Example settings:

```json
{
  "Reach": 32,
  "MaximumOwned": 4,
  "MembershipGraceDaysRealTime": 7,
  "MarkerFamilies": ["game:sign", "game:plaque"],
  "Founding": [
    {
      "Type": { "Kind": "ItemCost", "Reference": "game:gear-rusty" },
      "BaseValue": 1,
      "Increment": 1
    },
    {
      "Type": { "Kind": "EffectiveMembers" },
      "BaseValue": 5,
      "Increment": "50%",
      "WhenTotalSoiIs": "[2:4]"
    }
  ],
  "Relocation": [],
  "Maintenance": [
    {
      "Type": { "Kind": "EffectiveMembers" },
      "BaseValue": 1,
      "Increment": 1,
      "MinimumActiveCount": 1
    }
  ]
}
```

Founding/relocation rule kinds: `EffectiveMembers`, `FactionAgeDays`, `LedgerBalance`, `ItemCost`, `CurrencyCost`, `AdminAuthorization`. Only item/currency/balance rules have `Reference`: full item code or currency tag respectively. Authorization is a founding-only gate with base zero and no increment; it cannot be configured as a relocation requirement. Maximum ownership is a separate integer, not an incremented rule. All applicable conditions must pass; identical costs add after individual upward rounding. A zero-cost rule charges nothing. Empty rule lists deliberately impose none of that list's requirements; null/malformed lists reject configuration.

For owned count O and lower bound L (default 0), the whole rule is inactive outside inclusive bounds. Inside, K=O−L: fixed increments calculate B+K×I; percentage increments calculate B×(1+P/100)^K. The first applicable count uses the base only. Whole-number requirements round up once per rule; faction age may use fractional in-game days. No mutable base or inverse rounding is stored. Bounds accept `[:4]`, `[2:]`, `[2:4]`; omitted bounds mean `[0:]`.

Maintenance currently permits effective full membership only, with `MinimumActiveCount` and no ceiling/owned-count bounds. Evaluate the resulting active count; zero active requires none. Effective full members are deduplicated across direct/inherited qualifying memberships and include the Leader; Initiates alone do not qualify. Foundation/reactivation enforce this capacity now. Automatic warnings, persisted deadlines and newest-first forced disabling are now implemented in [the maintenance stage](SOI_MAINTENANCE.md); reactivation remains explicitly selected.

## Persistence, audit and verification limits

Faction world data is schema **9**, with an `Influence` register, revision, founding sequence, records, grants and retained operations. The component is now schema 2 with required shortage evidence; its schema-1 upgrade and separate backup key are documented in [SOI_MAINTENANCE.md](SOI_MAINTENANCE.md). Versions 2–7 migrate with an original-byte backup under `schreissimplefactions:factiondata:backup-vN`. New factions have actual founding dates; existing factions begin persisted age tracking once, explicitly labelled `tracked`. No historical date is inferred. Schemas 8/9 require intact SoI data; invalid records/evidence preserve bytes and block writes for review.

Founding/relocation journal the full currency bundle and physical inventory plan. Ledger debits, SoI records, grant consumption and completion evidence commit in one faction world snapshot. Retained operation evidence records actor, real/in-game dates, IDs, before/after territorial state and financial references even after record deletion; ledger debits also remain in economy history. Known write failures restore the previous image and physical payment. Uncertain outcomes retain evidence and block unsafe continuation; an administrator uses the existing `/ledger recover <transactionId> "reason"` path after reconciling consistent world/player/journal backups. Recovery verifies the SoI operation and its exact payment bundle against durable world evidence, rather than guessing or independently refunding a completed foundation.

Automated tests use isolated Atlas worlds, actual native sign/plaque placement and actual server restarts. Test-only selection fixtures supply the block target normally supplied by a client. They do not replace real-client targeting/rendering or multiplayer beta checks. No live world/configuration is edited by these tests. Executed report counts are recorded in [feature status](FEATURE_STATUS.md).

Territorial authority and establishment are implemented in [SOI_AUTHORITY.md](SOI_AUTHORITY.md), with retained source events in the faction register and a separate parcel authority component.
