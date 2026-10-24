# Association affiliations

Affiliations are organisational links between an Association and one or more Residence factions. They grant no membership, inherited membership, leadership authority, roster visibility, or shared chat access. Residential parents and children remain a separate system.

## Workflow

```text
/faction approveaffiliation "Test Guild" "Test Province"
/faction affiliate "Test Guild" "Test Province"
/faction unaffiliate "Test Guild" "Test Province"
/faction revokeaffiliation "Test Guild" "Test Province"
```

The residence leader runs `approveaffiliation`; the association leader then runs `affiliate`. Approval is specific to that association, residence, and their current leaders. A successful affiliation consumes only its matching approval. One association can hold approvals and links to multiple residences independently.

A player leading both factions can run `affiliate` directly. Administrators can establish or end a link regardless of membership or pending approval. Ordinary members and leaders of ancestors or descendants have no authority over the link unless they lead one of its actual endpoints.

Either faction's leader can run `unaffiliate` without the other leader's consent. Either can also withdraw or decline a pending approval using `revokeaffiliation`; this does not end an established link.

Approval defaults to 60 minutes, controlled by the residence type's optional `AffiliationApprovalLifetimeMinutes` property. Its allowed range is 1–10080. For example:

```text
/factiontype set province AffiliationApprovalLifetimeMinutes 30
```

Changing either leader cancels pending approvals involving that faction. Established affiliations belong to the factions and survive leadership changes. Both types must be enabled and both factions available when granting approval or establishing a link. Existing links can still be ended when a type is disabled. Clear active affiliations before dissolving either endpoint; pending approvals do not prevent dissolution and are cleaned up when an endpoint is deleted.

`/faction info` lists affiliated residences on an association and affiliated associations on a residence, plus pending approvals and their expiry status. Existing info-access rules apply. Affiliation itself does not grant access to the other endpoint's info or member roster. Trees and effective-member sources continue to follow residential parent links only.

## Creating an association type

The existing town and province types remain residences. An administrator can create a separate association type:

```text
/factiontype create guild
/factiontype set guild Category Association
/factiontype set guild DisplayName Guild
/factiontype requirement set guild game:gear-rusty 1 consume
```

An ordinary player can then found a guild with `/faction create "guild" "Test Guild"`, meeting its rusty-gear founding requirement as usual. Association types do not need residential parent permissions for affiliations.

The new approval list and lifetime setting have defaults for older saves and configs. Save schema version 2 is retained; existing affiliation IDs remain valid. No edits to live game saves or configuration are required to install the feature.
