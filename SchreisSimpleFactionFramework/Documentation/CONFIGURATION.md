# Server configuration and first-run defaults

The shared initializer creates missing configuration after save-game data becomes available, before the owning services load their configuration. The target runtime is Vintage Story 1.22.7.

## Initialization and preservation

| Condition | Behavior |
|---|---|
| File exists | Preserve it byte for byte during initialization. Its service loads and validates it. |
| File is missing; no mod world/recovery evidence exists | Validate the bundled example and create the missing file. |
| File is missing; a faction/parcel register or retained currency/audit evidence exists | Report the filename and require restoration. Do not invent replacement settings. |
| Existing file contains null, malformed JSON or invalid settings | Preserve it and reject its load. Retain an already active valid configuration where supported. |
| Save data cannot yet be inspected | Do not assume first run or generate defaults. |

Stored register and economy journal root bytes count as evidence even when corrupt. Retained inventory journal, audit or economy archive files from other worlds also prevent silently regenerating server-wide settings. The seven settings files affect the shared faction/parcel state; the missing-file check conservatively protects that state as a whole. The initializer does not scan other world databases or reconstruct historical settings. See [economy history archival](ECONOMY_HISTORY_ARCHIVE.md) for archive retention settings and backup requirements.

Each new file is written completely to a temporary sibling and moved into place without replacement. An operator file created concurrently wins. Unrelated files, existing definitions and saved world records are not rewritten. A failed faction-type reload now retains the active in-memory definitions without writing over the edited or missing file.

For missing settings on an existing server, restore the matching configuration backup, then use the feature's reload/reconciliation command or restart. In particular, replacing a missing currency catalogue with the example could change the meaning of saved funds, so it is never automatic. Successful schema/identity migrations and explicit administrator configuration edits retain their own established behavior.

Explicit faction-type, secession-policy, land-fee and currency-catalogue edits use the same shared file writer: serialize first, flush a temporary sibling, then replace the target file. Rejected serialization or replacement retains the existing file and active settings. Currency edits still coordinate that publication with their durable catalogue intent and holdings reconciliation. This is file-level publication, not a guarantee of atomicity across independent world, player and filesystem backups.

## Economy backend for development worlds

The server defaults to the existing economy. For a fresh development world, set the server process environment variable `SSFF_ECONOMY_BACKEND` to `journal` before launch. Keep the same setting on restart. Worlds stay with the economy backend that created them. The packaged rehearsal uses a separate Atlas world. [Rehearsal procedure](../Prototypes/EconomyJournal/README.md#packaged-journal-rehearsal)

## Bundled JSON files

The canonical examples are the seven JSON files in [Configuration/Defaults](../Configuration/Defaults). They are embedded in the mod assembly, so installed servers do not require a loose template directory. `ConfigurationDefaults` reads and validates those resources; it contains no second copy of their values.

| File in the server's `ModConfig` directory | Starter behavior |
|---|---|
| `factionframework.json` | Configurable `region`, `settlement` and `association` example types. Founding consumes one rusty gear. |
| `factionframework-currencies.json` | Enabled `gears` currency: one `game:gear-rusty` item equals one base unit, named gear/gears. Catalogue item ID `1`, next ID `2`. |
| `factionframework-economy.json` | Existing server-transfer/destroy/split dissolution choices; Coffer acquisition has no additional configured cost. |
| `factionframework-wilderness.json` | Enabled acquisition; one rusty gear consumed per confirmed acquisition, 1–10,000 square blocks, no additional currency fee. |
| `factionframework-expansion.json` | Independently enabled expansion with the same starter item requirement and per-operation area bounds. |
| `factionframework-separation.json` | New traitor tags and automatic hostility disabled; seven-day tag duration when enabled; tagged admission restricted. |
| `factionframework-audit.json` | Ninety-day retention and 5 MiB file rollover threshold. |

The land-operation cost is an **item requirement**, allowing those examples to work with an existing custom currency catalogue that has no `gears` tag. Configurable fixed/per-area currency fees remain available. These are functional examples, not final gameplay balancing or fixed faction types.

### Faction examples

`settlement` can join `region`; both are Residence category (`Category: 0`). `association` uses Association category (`Category: 1`) and can establish direct affiliations. All three remain editable examples. The runtime has no rules keyed to these names.

The example region explicitly has SoI reach 64; the others have reach 32. Maximum ownership is four SoIs. The existing default founding rule costs one rusty gear plus one per already-owned SoI, relocation is free, membership maintenance requires one effective full member, and the shortage grace is seven real days. Recurring upkeep is not enabled.

Omitting `Influence` now gives the same reach-32 fallback for every type. The former special treatment of the literal `province` name is removed. Existing SoI records retain their saved boundaries; configure `Influence.Reach` explicitly for the size wanted on new or relocated SoIs.

Unspecified admission settings retain invitation-only admission, a seven-real-day application lifetime and a 24-real-hour post-kick restriction. Ordinary entry rank remains the faction record's Initiate default. Mandatory ranks, custom rank permissions, parcel policies and tax policies belong to faction/parcel world records; they are configured with the existing commands rather than invented JSON fields in the faction-type file. Optional taxes, global parcel maintenance and recurring SoI fees remain unconfigured.

### Gear currency and Coinage

The example currency works with vanilla items and needs no other mod. Existing configured currencies are not replaced or supplemented with `gears` when their file already exists. Edit or remove the example through the normal catalogue services when preparing a custom server; stored holdings and references keep their existing validation/recovery rules.

For optional Coinage support, add this selection inside the catalogue's `CapturePresets` object and reload the catalogue:

```json
{
  "coinage": {
    "coin-*": {
      "RequiredAttributes": ["coinType", "coinShape"]
    }
  }
}
```

Create a separate currency, hold each actual minted coin, and use `/currency capture <currencyTag>`. Review the captured entry, set its name/value and enable it through the existing commands. Coinage designs/attribute values are not fabricated in the default files, and this preset does not install a Coinage dependency. See [the currency guide](CURRENCY.md).

## Implementation and tests

Economy configuration also includes the trial `BillingBatchAttempts` (32) and `BillingBatchIntervalMilliseconds` (1000) settings. See [billing controls and their operational limits](BATCHED_BILLING.md). These limits do not guarantee a maximum server tick duration.

`Configuration/ConfigurationInitialization.cs` owns missing-file checks, safe creation, explicit configuration publication and shared reading. `Configuration/ConfigurationDefaults.cs` maps resources to their owning models and structural validators. Feature services retain activation, live reference/asset checks and explicit edit/reload commands.

No new player commands are required. Tests cover every resource, idempotence, malformed/null files, unavailable/corrupt save state, retained evidence, concurrent-file protection, partial custom configuration, native first-run gameplay and actual restart/restoration of settings and funds. The existing test fixture profile explicitly defines its settings, including an empty currency catalogue; it is independent of the shipped starter examples. Restart fixture staging copies the complete profile before the first stage and preserves live settings afterward.

Verification results are recorded in [FEATURE_STATUS.md](FEATURE_STATUS.md). The separately deferred billing-schedule/restart work remains deferred.
