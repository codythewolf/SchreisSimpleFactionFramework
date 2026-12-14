# SchreisSimpleFactionFramework changelog

## v0.1.1 — Public beta patch

Changes since v0.1.0 for Vintage Story 1.22.7.

### Players and server operators

- Fixed ledger replies that could fail to display when an archive path contained braces. Currency replies now display quotes and markup characters as plain text.
- Stopped the faction audit log from recording another mod's private faction data when a faction is removed. Mods can still save and read their data while the faction exists.
- Fixed in-game faction-type edits so systems that use the configuration receive the updated values immediately after a successful edit. Rejected edits leave those systems unchanged.
- Fixed missed ledger change notifications when the journal saved a change but a later step failed. An open Coffer can now refresh to show the saved balance in that case.

### Performance and consistency

- Improved payment selection for large currency catalogues. The search now avoids deep recursion and repeated counts of the remaining coins. It still prefers exact payment before making change.
- Unified coin selection for direct ledger payments and parcel reservations. Both paths account for coins already reserved and use the same ordering when several groups qualify.
- Reduced repeated lookups and temporary memory use when checking settlement membership conflicts and resolving diplomatic relationships across faction hierarchies.
- Standardized how commands that accept a player ID or name look up the player. They check the ID first and then the last known name. `/currency pay` still requires an online recipient.

### Upgrading from v0.1.0

- Existing public beta worlds and configuration files use the same data formats. No migration is required. Stop the server cleanly, back up the server data, replace the old ZIP with v0.1.1 and restart.
- **Before sharing older logs or backups**, check existing `FactionFrameworkAudit` files for private values if other mods stored custom faction data. This patch prevents new disclosures and leaves historical files intact.

### Contributors and mod authors

- Preserved the public mod API and added regression checks for custom-data privacy, configuration updates, payment selection and faction hierarchies.
- Fixed packaging in folders with special characters. The build now checks for the mod assembly, manifest, license and assets before replacing a release ZIP.
- Moved restart fixtures and profiling output into the test workspace. Updated the command reference, testing checklist, rank and parcel guides, API notes and contributor instructions.
