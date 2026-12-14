# Feature development log

This log collects ideas, player feedback, and open questions raised in the project chat after the v0.1.0 public beta release. Entries start as **Captured**. During review, record the decision and why it was made. An entry can be accepted for development, deferred, or closed.

For a bug report, capture the affected version, expected and observed behavior, reproduction steps, and any logs or screenshots the reporter supplies. For a feature idea, capture the problem it would solve, the proposed behavior, and any questions to settle. Add follow-up feedback to the existing entry when it concerns the same issue.

## Entries

### Upgrade an established faction to a different faction type

- **Added** 2026-12-11
- **Source** Project idea
- **Status** Captured
- **Summary** Allow an established faction to upgrade to another configured faction type.
- **Proposed configuration**
  - Each faction type declares whether it is available through founding, upgrades, or both.
  - Each target type can define upgrade requirements separately from its founding item requirements. Possible requirements include:
    - A minimum member count.
    - A required current faction type. For example, a faction must be a City before it can upgrade to a Baronry.
    - A minimum balance in the faction's ledger for a specified currency.
    - A required relationship with a faction of a specified association or settlement type. For example, a Hamlet must have a Church-type faction affiliated with it before it can upgrade to a Village.
    - A minimum number of faction-owned parcels, a minimum total area across those parcels, or both.
- **Open questions** Who can authorize an upgrade? Should minimum membership count direct or effective members, and can a target type accept more than one current type? Should upgrades also have their own costs? How should an upgrade handle existing members, hierarchy links, parcels, and spheres of influence if the target type has different rules?

### Faction-type descriptions

- **Added** 2026-12-11
- **Source** Project idea
- **Status** Captured
- **Summary** Add an optional, configurable description to faction types. Make the stored description available for reuse and show it alongside the type in `/factiontype list` when present.
- **In-game editing** Allow server administrators to set, edit, or clear a faction type’s description with `/factiontype set`.

### API — Post and retrieve economy journal entries

- **Added** 2026-12-14
- **Source** Project idea
- **Status** Captured
- **Summary** Allow other mods to post entries to the framework's economy journal and retrieve entries through the API so they can track transactions and confirm their outcomes.
- **Open questions** Which transactions may a mod initiate, and whose authorization is required? Which entries may it read? How should a mod retry a request after a restart without charging twice?

### API — Custom faction attributes through add-on files

- **Added** 2026-12-14
- **Source** Project idea
- **Status** Captured
- **Summary** Allow other mods to define custom faction attributes in add-on files. This would complement the existing [custom faction data API](MOD_API.md#custom-faction-data), which lets mods read and write values in code.
- **Open questions** Should files define attributes for all factions, selected faction types, or individual factions? How should defaults interact with saved values and mod-managed access grants? What happens to those values when an add-on changes or is removed?

<!--
Entry template

### Short descriptive title

- **Added** YYYY-MM-DD
- **Source** Project idea or player feedback
- **Status** Captured
- **Summary** What was reported or proposed and why it matters
- **Details** Reproduction steps, examples, or links if supplied
- **Open questions** Decisions to discuss during review
- **Decision** Outcome and rationale once reviewed
-->
