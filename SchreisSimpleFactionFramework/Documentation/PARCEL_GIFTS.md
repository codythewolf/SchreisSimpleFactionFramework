# Voluntary parcel gifts

Parcel gifts transfer an existing owned parcel after explicit recipient acceptance. They use the shared ownership-transfer executor and its native-protection rollback. There is no payment, refund or new currency transaction.

## Commands

```text
/parcel gift <parcelNameOrId> player <playerNameOrUid>
/parcel gift <parcelNameOrId> faction <factionNameOrId>
/parcel gift list
/parcel gift info <offerIdOrAlias>
/parcel gift accept <offerIdOrAlias>
/parcel gift decline <offerIdOrAlias>
/parcel gift cancel <offerIdOrAlias>
```

Quote names containing spaces. For example:

```text
/parcel gift "River Estate" player Alice
/parcel gift "River Estate" faction "Test Province"
```

Creation records the giver's consent and returns the offer terms, full ID and short alias, such as `gift-a1b2c3d4e5f6`. Either reference works with `info`, `accept`, `decline` and `cancel`. The recipient sees both references in the online notification and can inspect `info` before accepting. Review shows the owner and recipient, parcel ID, area, dimension, subplot IDs and spawn-relative bounds, the access reset, the recipient's captured default policy, and expiry. Detailed recipient-faction template settings are shown only to administrators or the faction's Leader/full direct members who can view the offer. Other givers see the access-reset/default-policy terms without private template details.

## Authority and consent

Only the player owner or current owning faction Leader can initiate a gift. Other members cannot give away land even if they hold every parcel management permission. Only the named recipient player or recipient faction's current Leader can accept or decline. Membership, delegated administration and server-administrator status alone cannot accept for another recipient.

Server administrators retain the existing `/parcel owner` preview/confirmation override. They can inspect/cancel gift offers but cannot use gift acceptance to impersonate the recipient. The giver or parcel's current owner/Leader can also cancel. Cancellation and decline leave ownership/access unchanged.

One person may explicitly give a personal parcel to a faction they lead (or the reverse); these are distinct owner identities and still require acceptance. A gift to the existing owner identity rejects. Unknown players must join the server before becoming recipients. Unknown factions, unowned parcels, drafts, and factions pending dissolution/leadership recovery cannot participate. Unowned land uses its separate purchase/acquisition workflows.

## Offer lifetime

Offers and their aliases expire after ten minutes of elapsed real time. Each parcel can have one outstanding offer. A new valid offer replaces its predecessor and receives a fresh alias. Givers, current owners and Leaders, and recipients can inspect relevant offers. Administrators can inspect all offers. Unrelated players cannot inspect, cancel or consume another player's offer. Unauthorized acceptance attempts do not consume it.

Disconnecting does not discard an offer. A giver may be offline when it is accepted; a recipient returning before expiry receives a pending-offer reminder. Unaccepted offers are temporary and disappear on server restart. Accepted ownership and audit history are saved normally. Expired offers are pruned when gift operations or player-join reminders run.

## Revalidation and access reset

Acceptance checks the exact parcel snapshot, current giver authority, current recipient identity/leadership, the recipient's default-policy snapshot and native projection state. Changes to ownership, either Leader, geometry, name, applied rules, native protection or the recipient's default policy reject stale offers. Leadership recovery must finish before a new offer can be created or accepted. An authorized stale/failed acceptance consumes the offer; the owner must issue a new offer after resolving the issue. Offers can be cancelled or declined without performing the transfer.

Successful acceptance retains the parcel ID, subplot IDs, boundaries, creation date and existing histories, then appends an ownership event. All previous interaction/management assignments and last-applied policy provenance are cleared. A player recipient starts owner-only. A faction recipient receives an independent copy of its current default parcel policy, or owner-only fallback. Later template changes do not propagate automatically. Previous owners retain only access independently granted by the recipient's new policy.

Existing ownership previews and boundary-operation confirmations become stale after the gift changes the record. Gifting does not archive or recreate the parcel. Subdivision, assembly and release continue to operate under the new owner.

## Audit and recovery

```text
/parcel history <parcel>
```

The ownership entry records the offer ID, giver UID, accepting actor UID, new owner and in-game date. Gift evidence is stored in the same register write as ownership and rights. Server logs also record offers, replacements, acceptance, cancellation, decline, expiry and transfer failures. Legacy ownership events without gift metadata remain valid; malformed or duplicate gift evidence rejects rather than being silently discarded.

Global acquisition/expansion payment markers and currency journals remain intact. A gift neither charges the recipient nor refunds the previous acquisition. Native/storage failures use the shared transfer rollback; uncertain rollback blocks parcel edits and further payments for review. Pending offers are not durable transfer decisions and are never automatically accepted on reconnect/restart.

Manual multiplayer and visual checks remain deferred to beta.

## Verification

Fourteen gift checks cover explicit consent, personal/faction transfers, owner-only and independent default-policy application, structural authority, stale parcel/policy/leadership changes, native recovery, cancellation/decline/replacement/expiry, private offer visibility, reconnect reminders, offline acceptance, subdivision/assembly/release after gifting, ordinary and uncertain transfer rollback, actual restart persistence versus pending-offer cleanup, paid-acquisition evidence, legacy history compatibility and malformed/duplicate metadata. The related 52-test regression suite passed. All 14 gift checks passed after preview policy-privacy corrections, and the final faction-gift scenario passed again after notification redaction. The production build completed with zero warnings or errors.

Player-owned parcel sales, offline seller ledger credits and persistent audit inspection are described in [PARCEL_SALES_LEDGER.md](PARCEL_SALES_LEDGER.md).
