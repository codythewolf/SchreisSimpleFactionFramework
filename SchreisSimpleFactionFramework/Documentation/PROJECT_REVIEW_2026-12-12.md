# Public beta code review, 2026-12-12

## Scope

The baseline was Git revision `2f1a4b7` and the published v0.1.0 ZIP. This review tested the changes before the [v0.1.1 version bump](../CHANGELOG.md), while the manifest still read `0.1.0`. The review covered the mod, packaged assets and configuration, both test projects, the Cake build and the operator and contributor documentation. The source inventory identified 255 production C# files and 239 test, prototype and build files. Automated scans covered all of them. Manual review concentrated on ownership, access, persistence, command handling, startup, recovery and shared code. The review used disposable data directories on Vintage Story 1.22.7 with .NET 10 and Atlas 0.16.1.

## Findings and fixes

| Finding | Resolution and evidence |
| --- | --- |
| Removing a faction could serialize another mod's namespace data into a gameplay audit file. | [Audit snapshots](../Factions/FactionAudit.cs) exclude those values when comparing and recording changes. A packaged integration test reproduced the disclosure, checks the audit on removal and checks that the owner can still read saved data after restarting. |
| Editing a faction type in game skipped change listeners that ran on reload. | [Configuration publication](../Factions/FactionTypeService.cs) notifies listeners after a successful edit. The integration test observes the published value and verifies silence on rejection. |
| Some paths with literal braces caused a translation error in ledger chat. Dynamic currency replies also applied markup escaping inconsistently. | [Command replies](../Commands/ModCommandHandlers.cs) pass text containing opening braces as a formatting argument and escape plain text once. The archive test exercises the actual path. A currency reply test checks braces, quotes and markup. |
| The exact-payment search used one call frame per denomination and repeatedly summed the remaining wallet. | [Coin selection](../Economy/Currency/CurrencyCatalogue.cs) uses an iterative search and precomputed totals. Exact-payment preference, catalogue tie order, the search budget and the overpayment fallback are preserved. Tests compare small wallets against exhaustive enumeration and exercise a 50,000-entry catalogue. |
| The build reported success with a 22-byte empty ZIP in a temporary path containing special characters. | [The package task](../../ZZCakeBuild/Program.cs) creates the ZIP from a literal directory and verifies the assembly, manifest, license and assets before publishing. Only the scratch copy was packaged. |
| Restart seeds and archive reports could resolve under the game installation. Several assertions and test mod manifests predated the public release. | Restart fixtures and profiling outputs resolve beside the test assembly. The custom-data fixture reads the current manifest version. Tests now exercise numeric catalogue IDs, required diplomacy data, and the distinction between player names in chat and UIDs in the saved history. |

**Operator note.** This change does not rewrite historical audit files. Before sharing old `FactionFrameworkAudit` records or backups from an installation using custom-data integrations, check them for namespace values. A server operator with filesystem access can still read world saves.

## Consolidation and performance

- Direct ledger payments and parcel reservations share one [coin-group selector](../Economy/Journal/JournalCurrencyPlanner.cs). It applies existing reservations, catalogue order and sorted group order. [Journal notification handling](../Economy/Journal/JournalLedgerPolicy.cs) observes the journal sequence after unbinding the caller, including partial operations that durably advanced the sequence.
- [Player reference lookup](../Shared/PlayerDisplayName.cs) centralizes UID-first and last-known-name lookup where commands already accepted both. Online-only payment targets retain their original checks.
- [Residential conflict checks](../Factions/FactionMembershipModel.cs) build membership and ancestry indexes per evaluation. [Diplomatic lookups](../Factions/FactionDiplomacy.cs) resolve both endpoints against one snapshot. Cycle and missing-parent checks remain in place.
- The remaining identical method bodies in the production scan were small command forwarding methods, preview clearing on different private selection types, and exception-to-result conversion. A common abstraction would save little code here.

### Direct comparisons with the baseline

A separate harness ran each build against the same deterministic inputs. The ordered results matched across 20,000 wallets and 1,000 randomized membership layouts. The measurements below count managed allocation on the calling thread per invocation after warm-up. They do not measure whole-server latency. The hierarchy used 64 players, three three-level settlement trees and four associations.

| Operation | Baseline bytes | Revised bytes |
| --- | ---: | ---: |
| Check residence conflicts | 114,480 | 31,696 |
| Resolve diplomacy between two endpoints | 3,344 | 1,544 |
| Select payment from six denominations | 288 | 112 |
| Select payment from 600 denominations | 5,040 | 9,696 |

The large catalogue pays for a second array to keep the search off the call stack and avoid repeatedly scanning the remaining denominations. The 600-entry example took about 12 microseconds versus 373 in one run. Concurrent server tests make timings approximate. The small-catalogue path uses at most 512 bytes of stack space for those totals.

## Compatibility and verification

The two assemblies exposed the same 267 public types and 4,873 compared declaration rows, including 247 in the integration API namespace. The comparison included public member signatures, parameter names, defaults and constants. The published and scratch ZIPs each contained 12 payload files. Only the DLL differed by SHA-256. The candidate excluded Atlas, symbols and developer diagnostics. The DLL in the staged tests matched the candidate ZIP byte for byte. The public version and save schemas are unchanged.

The standard Release builds of the solution, the mod in the working directory and the journal test project produced zero warnings and zero errors. The separate SDK recommended-analyzer pass reported 109 advisories, down from 129. The largest remaining groups were general exception types and suggestions to make methods static. Some affect public method contracts or engine callback lifetimes. No analyzer warnings were suppressed.

The initial baseline had 20 failures in 1,047 ordinary tests. Fourteen involved the five journal restart fixtures and their dependent stages. The other six involved an archive report path, literal braces in chat, a currency ID, the required diplomacy property, displayed player names and subplot labels. The missing diplomacy test still checks rejection, preservation of damaged bytes and restoration of the original alliance. The subplot test still checks absolute stored coordinates and relative display before and after changing the world spawn.

The final standard regression passed **1,051 of 1,051 cases**, including all 20 previous failures. Comparison by test name against discovery found zero missing, repeated or skipped cases. The additional runs below overlap some standard cases and are reported separately.

| Standard suite | Fast checks | Atlas server scenarios | Passed |
| --- | ---: | ---: | ---: |
| Main project with legacy economy | 302 | 422 | 724 |
| Journal project | 181 | 146 | 327 |
| Total | 483 | 568 | 1,051 |

| Additional verification | Result |
| --- | --- |
| Packaged startup, cleanup, commands, API, Blank Charter, parcel boundaries, ownership and maps | 24 of 25 passed in the combined run. Both stages of the 24-player startup and restart class passed on a separate run with the candidate DLL and again with the published DLL. |
| Three external test mods under each backend | 4 of 4 per backend. Namespace access, persistence, removal, API behavior and type-change notification passed. |
| Opt-in diagnostics | All 3 main and 8 journal cases passed. |
| Forced stops | All seven runner configurations passed. They cover inventory recovery, each split save, both players saved, withheld evidence and a second interruption during recovery. |
| Backup and restore | A standalone server stopped cleanly and a restored copy delivered a held payout once. A second rehearsal populated a 24-player world using the published DLL, backed it up and opened the detached copy with the candidate. The balances, Coffer, archived receipt and held payout survived a further restart. |

The first packaged restart hit a native entity initialization exception during player rejoin and timed out. Neither isolated comparison reproduced it. The root cause remains open. Retain the isolated restart check and investigate if it happens again. This review did not repeat the opt-in stress matrix or inspect client rendering.

## Documentation

The [contributor guide](CONTRIBUTING.md) separates the legacy suite, production journal tests, release checks and opt-in diagnostics. The [rank guide](FACTION-RANKS.md), [journal guide](../Prototypes/EconomyJournal/README.md), [command reference](COMMAND-REFERENCE.md), [manual checklist](COMMAND-TEST-CHECKLIST.md), [API guide](MOD_API.md) and [parcel guide](PARCELS.md) reflect the current implementation. Dated development reviews retain their historical scope.

All 108 distinct literal subcommand and alias names extracted from registration appear in the reference and checklist. This check covers text presence. Commands built dynamically, argument behavior and permissions also need the dispatch tests and client checklist. The local link check covered 544 targets across 75 Markdown files.

## Development priorities for discussion

These are suggestions for a later cycle. The [feature log](FEATURE_DEVELOPMENT_LOG.md) retains the original proposals.

| Priority | Existing feature to develop | Complementary addition |
| --- | --- | --- |
| 1 | Add the proposed optional faction-type description, with admin edit and clear, listing and an explicit `type.description` charter source. | Let an administrator preview the rendered charter for a selected type and see unresolved tags before issuing one. Decide separately how a reissued charter identifies its signer and original founder. |
| 2 | Start faction upgrades with a read-only eligibility check covering current type, membership, associations, ledger balances and parcel holdings. | Show the effects on existing ranks, hierarchy links, SoI capacity and bills before enabling a paid upgrade. Decide what happens to incompatible relationships first. |
| 3 | Improve billing and recovery messages with the affected account, next retry and any action the player can take. | Add an operator health report combining unposted work, held payments, protection problems and stale native groups. Keep it read-only and omit private mod values. |
| 4 | Explain overlapping map boundaries with the governing faction, coverage and reason for priority. | Link the map selection to a parcel inspector that can explain why the current player can or cannot interact. Reuse existing access checks and visibility rules. |

For performance work, measure concurrent viewport queries before introducing a geometry cache. For maintenance, turn the cross-version rehearsal used in this review into a standard release check with a pinned baseline package.
