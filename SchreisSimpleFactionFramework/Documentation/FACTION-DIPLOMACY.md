# Faction diplomacy

Development implementation for Vintage Story 1.22.7. Diplomacy uses configured faction categories and actual parent links; town, province and hamlet are test types, not a fixed selection supplied by the framework.

## Authority and inheritance

Only an independent faction's Leader or a server administrator may change its diplomacy. Address the topmost faction explicitly for changes. Descendant settlements obligatorily inherit its status across both hierarchies and cannot establish local exceptions. Siblings and ancestors in the same hierarchy have no diplomatic relationship with one another. An Association manages its own diplomacy; settlement affiliations do not transmit diplomacy.

A single authoritative relationship record supplies the same status in both directions. Neutral means no active record. Ended records remain as history. Active agreements survive leadership changes. Separating removes inherited sources; the departing hierarchy starts neutral toward other independent hierarchies unless a configured secession consequence creates hostility.

| Transition | Required action |
|---|---|
| Neutral to Allied | Proposal and recipient acceptance |
| Neutral or Allied to Hostile | Unilateral declaration; an existing alliance ends in the same save |
| Allied to Neutral | Either side withdraws |
| Hostile to Neutral | Peace proposal and recipient acceptance |
| Hostile to Allied | Agree peace, then make and accept a separate alliance proposal |

## Commands

Names containing spaces require double quotes; faction references may also be stable IDs.

```text
/faction diplomacy <faction> info [otherFaction]
/faction diplomacy <faction> proposals
/faction diplomacy <faction> alliance propose <otherFaction>
/faction diplomacy <faction> alliance accept <proposalIdOrAlias>
/faction diplomacy <faction> alliance end <otherFaction>
/faction diplomacy <faction> hostility <otherFaction>
/faction diplomacy <faction> peace propose <otherFaction>
/faction diplomacy <faction> peace accept <proposalIdOrAlias>
/faction diplomacy <faction> withdraw <proposalIdOrAlias>
/faction diplomacy <faction> reject <proposalIdOrAlias>
/faction diplomacy <root> hosting approve <joiningFaction> <destinationParent>
/faction diplomacy <root> hosting revoke <approvalAliasOrId>
```

Public `info` supports descendant references and identifies the governing faction. `proposals` is restricted to the independent faction's Leader/admin and includes current hosting approvals. Changes confer no new delegated rank permissions.

Proposal creation and `proposals` show the full ID and a short alias such as `p-a1b2c3d4e5f6`. Either reference works for acceptance, withdrawal and rejection. Use the full ID if an alias matches more than one proposal in the register. Hosting approvals display a `host-` alias and full ID. Use either with `hosting revoke` while the approval is unused and unexpired.

Alliance and peace proposals and their aliases expire after seven real days, including downtime. The sender may withdraw and the recipient may reject. Acceptance rechecks the current relationship, both Leaders, independence and recovery state. Leadership changes, dissolution, loss of independence or incompatible relationship changes invalidate pending consent. One current diplomatic proposal per unordered faction pair is permitted. Pending proposals have no diplomatic effect.

## Joining a hierarchy

Joining ends the joining faction's independent agreements, with retained evidence and an audit event. Admission must preserve every existing hostility through the receiving hierarchy's diplomacy or require mutual peace first. Neither neutral nor allied parent policy may erase hostility. These checks apply to administrator admission too. Ordinary membership, parent approval, rank-floor and traitor-tag restrictions remain in effect.

## Parcel interaction and establishment

Parcel and reusable template rules accept `diplomacy ally` and `diplomacy enemy`, for example:

```text
/parcel rules "Town Square" set visitors diplomacy ally use
/parcel rules "Town Square" set enemies diplomacy enemy none
/faction parcelpolicy "Root Faction" set "Communal" visitors diplomacy ally use
```

Rules resolve relative to the owning faction and recognize full direct membership sources in diplomatically related factions, including settlement descendants whose faction inherits that status. Initiates do not qualify through diplomacy. Rules are dormant on personal parcels. Ownership, exact ranks, minimum ranks, hierarchy and affiliation retain their higher priority. Ally/enemy share a tier above individual references; the most restrictive scope wins within a tier. Diplomatic rules grant interaction only, never management. Changes recalculate effective player grants without reapplying templates or requiring reconnects.

For faction-owned wilderness acquisition and expansion, an alliance qualifies for foreign establishment. Hostility blocks automatic eligibility, including affiliation and an open foreign-neutral policy. A hostile faction needs an exact single-use authorization issued by the governing hierarchy's topmost Leader or an administrator; an independent Association uses its own Leader/admin. The existing `/faction establishment <governor> grant ...` preview/confirm workflow records that exception. Local Leaders and delegated authorization rights cannot issue enemy exceptions. Ordinary grants issued before hostility do not become enemy exceptions. An exception remains bound to the governing root; a hierarchy change requires a fresh applicable exception. Authorized root Leaders can inspect/revoke their enemy exceptions through the existing grant commands.

Existing parcel ownership is retained. Player establishment policy and existing-parcel purchase/gift/administrative transfers keep their existing rules. Every other geometry, permission, fee and validation check still applies.

## Secession and traitor hosting

`ModConfig/factionframework-separation.json` adds two independent global switches, both false by default:

```json
{
  "ApplyTraitorTags": false,
  "TraitorDurationHours": 168,
  "BlockTaggedAdmission": true,
  "HostilityOnSecession": false,
  "HostilityForHostingTraitors": false
}
```

The existing administrator command accepts optional fourth and fifth arguments:

```text
/faction secessionpolicy <applyTags> <durationHours> <blockAdmission> [secessionHostility] [hostingHostility]
/faction secessionpolicy reload
```

Omitted hostility arguments retain their current settings. Enabled secession hostility is previewed and saved with unilateral separation, targeting the former hierarchy's current root. Friendly separation never applies it. Leaving an immediate parent with an active originating or inherited tag is exempt from both a new originating tag and automatic secession hostility. Existing originating tags retain their original expiry.

Hosting hostility applies only on new admission. It considers active originating tags throughout the incoming subtree and the current independent roots of surviving betrayed factions. It does not create self-hostility or target a dissolved faction. Existing hostility needs no additional diplomatic approval. New hostility needs a seven-day hosting approval from the receiving root's Leader/admin, identifying the joining faction, destination parent, current Leaders, tags and affected diplomacy. Changed circumstances invalidate it. Approval does not bypass tagged admission blocks or ordinary parent consent. Admission consumes approval, ends conflicting receiving alliances and establishes hostility in the same authoritative save. The receiving root does not itself receive a traitor tag.

Switch changes do not retroactively declare wars. Tag expiry, clearing, separation or disabling consequence switches do not erase established hostility; mutual peace is required.

## Persistence, auditing and verification

Diplomacy is saved with factions in the existing world register, using `DiplomacyVersion: 1`. A pre-feature register with no version marker starts with empty diplomacy. Once marked, missing/unsupported diplomacy fails loading while preserving stored bytes. There is no reconstructed historical diplomacy or separate migration service. Relationship, proposal and hosting changes are included in the existing global audit and faction-filtered history. Rejected known writes leave both diplomacy and hierarchy unchanged; uncertain persistence uses the existing recovery block.

New verification sources are `Factions/DiplomacyRulesTests.cs`, `Factions/DiplomacyScenarios.cs`, `Factions/DiplomacyRestartScenarios.cs` and `Influence/DiplomacyEstablishmentScenarios.cs` in the sibling test project. All 20 new cases passed, including the complete two-stage restart and rejected admission/relationship saves. Together with affected existing regressions, 54 distinct checks have passing latest outcomes; report details are recorded in FEATURE_STATUS.md. The final Release solution build has zero warnings/errors. Actual graphical-client interaction remains a beta check; Atlas exercises server commands and native protection projections.
