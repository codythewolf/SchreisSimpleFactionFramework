# Server configuration and first-run defaults

The shared initializer creates missing configuration after save-game data becomes available, before the owning services load their configuration. The target runtime is Vintage Story 1.22.7.

## Release and schema versions

The first public beta was **v0.1.0**. The [v0.1.1 patch](../CHANGELOG.md) keeps the same save and configuration formats. The mod manifest stores the numeric version as `0.1.1`. Releases use `a.b.c`.

| Component | Meaning |
| --- | --- |
| `a` | Major revision for significant changes to the mod's core function. A major revision may land in a single update or consolidate changes made across several minor releases. Major version `0` denotes the beta stage. |
| `b` | Minor revision for feature additions or changes that preserve the mod's overall core function. |
| `c` | Patch or hotfix for existing features. |

Save and configuration schema numbers are independent of the release number. Versioned mod data starts at schema `1`. The faction and parcel registers, economy journal manifest, faction-type configuration and currency catalogue carry the public format marker `"Format": "ssff-release"`.

When upgrading from **closed development**, start the public beta with a fresh world and its own Vintage Story data directory. The public mod rejects those development formats and preserves the original save and configuration files. Keep the corresponding development build and backups to reopen those worlds.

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

For missing settings on an existing server, restore the matching configuration backup, then use the feature's reload/reconciliation command or restart. In particular, replacing a missing currency catalogue with the example could change the meaning of saved funds, so it is never automatic. Explicit administrator edits and currency identity changes follow their normal validation and save rules.

Explicit faction-type, secession-policy, land-fee and currency-catalogue edits serialize first, flush a temporary sibling, then replace the target file. Ledger JSON audit exports and client map preferences use the same file-publication helper. Currency edits still coordinate publication with their durable catalogue intent and holdings reconciliation. Restore world, player and mod files together.

## Economy backend for development worlds

Fresh worlds start with the economy journal. On startup, a valid journal root selects the journal and existing legacy records select the legacy economy. Journal evidence alongside a missing or damaged root requires restoration from a matching backup.

Set `SSFF_ECONOMY_BACKEND=legacy` before the first launch to create a fresh world using the legacy economy. The optional `legacy` and `journal` settings must agree with saved ownership once a world has mod data. These settings select a backend only. [Rehearsal procedure](../Prototypes/EconomyJournal/README.md#packaged-journal-rehearsal)

If startup fails after the journal has registered commands, the framework removes its commands and save listeners and restores the native command handlers it changed. The log reports `Journal startup refused` with the cause. Correct the reported failure and restart the world. Atlas verified that a fresh world rejected after command registration can still initialize the journal on its next boot.

### Unexpected server stops

The journal requests an initial native save so inventory transactions have an on-disk recovery point. If a forced stop leaves an inventory-only deposit or withdrawal ahead of the last saved journal, the mod can roll it back on the player's next login. This includes Coffer movements that use those same operations. It verifies the original saved journal, the player receipts and exact slot images, then reverses the unpublished movements in order. The ledger keeps its last saved balance. The rollback adds no new ledger debit or credit.

Before a confirmed `/currency pay` changes either inventory, it saves a paired intent for the payer and recipient. If the journal still matches the preceding save and only one inventory change reached disk, recovery checks that the other player's saved row is unchanged. On login, the affected player gets their exact pre-payment slot contents back. This restores a saved debit to the payer or removes a saved credit from the recipient. The other player can stay offline. The journal cancels the original payment ID after the restored inventory and its rollback receipt are saved. Replaying a cancelled confirmation reports the recorded result.

If both inventory changes reached disk ahead of the journal, the paired intent and both applied receipts can prove the completed payment. Recovery records that payment under its original ID while the players are offline. The recovery writes the journal entry only, and confirmation replay reports completion.

If the player moved the affected items and the slot images no longer match, the mod preserves their inventory and blocks that login for administrator review. When the saved journal and provider files cannot establish a safe outcome, including unsupported operations, startup reports the receipt and requires a matching backup. Keep the world, affected player data, configurations, and journal recovery files together. [Offline backups](#optional-backup-during-a-dedicated-server-restart)

## Optional backup during a dedicated server restart

Add [Backup-StoppedServer.ps1](../Tools/Backup-StoppedServer.ps1) to an existing scheduled restart. Have the restart job send `/stop`, wait for the server process to exit, run the backup, then start the server. Use PowerShell 7.2 or later and pass the PID captured before stopping the server. Skip the script when this restart does not need a backup. The restart job must keep the data directory offline while the script runs.

```powershell
pwsh -NoProfile -File ./Tools/Backup-StoppedServer.ps1 `
    -DataDirectory 'D:/Vintage Story/ServerData' `
    -BackupDirectory 'E:/Vintage Story/Snapshots' `
    -StoppedServerPid $serverProcessId
```

The data directory is the server's `--dataPath`, with the active world save inside it. Pass `-LogPath` if the server writes `server-main.log` elsewhere. The script checks the latest server session for a clean final save and recognized framework storage faults, including journal-save errors earlier in the same session. It then copies the data directory to a new UTC-stamped snapshot. This includes the world, player and group data, `ModConfig`, journal inventory evidence, catalogue recovery files, and archive files. It skips the top-level `Cache`, `Backups` and `BackupSaves` directories. Use physical paths and include any separately managed mod files with your deployment.

A successful run prints the completed snapshot path. A failed run reports an error and may leave a `.partial` directory for inspection. Use a completed snapshot for restoration. [Storage and backup trials](ECONOMY_BILLING_SAVE_2026-11-24.md#repeated-storage-and-native-backup-trials-november-27-2026)

### Verify a restore in a separate server directory

1. Copy the complete snapshot into an empty, isolated data directory. Use the game and mod versions that produced the snapshot. Keep the world save, player and group data, `ModConfig`, journal evidence, and archives together.
2. In the copied `serverconfig.json`, set `WorldConfig.SaveFileLocation` to the restored database under that directory's `Saves` folder. Update any absolute `ModPaths` entries that point to the original server directory. Use the restored directory for the server's `--dataPath`.
3. Start the copy with `SSFF_ECONOMY_BACKEND` unset so the world selects its saved backend. Check `server-main.log` for the restored save path and the journal startup message. A recovery error calls for review of the matching snapshot files.
4. Compare known balances with `/ledger info <ledger>`, open a known Coffer and check its assignment with `/coffer info`, and look up a known archived payment with `/ledger transaction <id>`. In a rehearsal with a payout held by a frozen ledger, unfreeze the destination on the copy, then restart and verify one credit in the balance and transaction history.

The Windows rehearsal on Vintage Story 1.22.7 used the standalone server's clean shutdown and the backup script above. The standalone server reopened the relocated snapshot. Atlas verified 24 player ledger balances, a working bound Coffer, an archived payment, and one delivery of a held three-gear payout after a further restart. [Rehearsal runner](../Prototypes/EconomyJournal/README.md#backup-and-restore-rehearsal)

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

## Developer diagnostics

Source builds include the diagnostic commands and fault switches only when built with `EnableDeveloperDiagnostics=true`. Use a disposable test world with this build. A build exposes `/factiongroupdebug`, `/fgd`, and `/fgdebug` only when diagnostics are enabled.

```powershell
dotnet build SchreisSimpleFactionFramework.csproj -c Debug -p:EnableDeveloperDiagnostics=true
```

Use `bin/Debug/DeveloperDiagnostics/Mods` as the game’s mod path for that build. The normal Visual Studio launch profiles load the ordinary mod folder. The package runner builds with diagnostics disabled, checks the DLL, and keeps symbol files with potentially embedded source out of the release archive. Direct publishing with the diagnostic option enabled is rejected.

Genuine administrator membership recovery uses `/faction recovermembership <groupId>`. Use the account that started the removal.

## Implementation and tests

Economy configuration also includes the trial `BillingBatchAttempts` (32) and `BillingBatchIntervalMilliseconds` (1000) settings. See [billing controls and their operational limits](BATCHED_BILLING.md). These limits do not guarantee a maximum server tick duration.

`Configuration/ConfigurationInitialization.cs` owns missing-file checks, safe creation, explicit configuration publication and shared reading. `Configuration/ConfigurationDefaults.cs` maps resources to their owning models and structural validators. Feature services retain activation, live reference/asset checks and explicit edit/reload commands.

No new player commands are required. Tests cover every resource, idempotence, malformed/null files, unavailable/corrupt save state, retained evidence, concurrent-file protection, partial custom configuration, native first-run gameplay and actual restart/restoration of settings and funds. The existing test fixture profile explicitly defines its settings, including an empty currency catalogue; it is independent of the shipped starter examples. Restart fixture staging copies the complete profile before the first stage and preserves live settings afterward.

Verification results are recorded in [FEATURE_STATUS.md](FEATURE_STATUS.md). The separately deferred billing-schedule/restart work remains deferred.
