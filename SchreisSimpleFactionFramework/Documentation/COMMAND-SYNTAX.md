# Faction command arguments

For the full command catalogue, use the [command reference](COMMAND-REFERENCE.md). For an in-game review of replies and results, use the [manual command testing checklist](COMMAND-TEST-CHECKLIST.md).

## Diplomacy

`/faction diplomacy <faction> info [otherFaction]` inspects effective diplomacy and the governing root. Address independent factions explicitly when proposing an alliance or peace, ending an alliance, or declaring hostility. `proposals` lists current proposals by `p-` alias and full ID, along with any hosting approvals. Use the alias or full proposal ID with `alliance accept`, `peace accept`, `withdraw` and `reject`. Only the independent Leader or a server administrator changes diplomacy.

`hosting approve <joiningFaction> <destinationParent>` and `hosting revoke <approvalAliasOrId>` record/revoke receiving-root consent for configured traitor-hosting hostility. Existing parent approval and tagged-admission restrictions still apply. Quote each reference containing spaces. See [FACTION-DIPLOMACY.md](FACTION-DIPLOMACY.md) for lifecycle, parcel rules and global switches.

## Quoted arguments

All `/faction` commands now use space-separated arguments. Enclose **each individual value containing spaces** in straight double quotes (`"`). Single-word values may be quoted or unquoted. Apostrophes are ordinary characters, so `"Captain's Guard"` is one name.

```text
/faction create province "New Province"
/faction createchild town "New Town" "New Province"
/faction info "New Town"
/faction invite PlayerOne "New Town"
/faction accept "New Town"
/faction rank "New Town" create "Guard Captain" 500
/faction setrank "New Town" PlayerOne "Guard Captain"
/faction config "New Town" description "A settlement beside the river"
```

Quotes group one value, not the entire argument list. `"New Town PlayerOne Guard Captain"` is one argument, not three. Quotes must start at the beginning of an argument and be followed by whitespace or the end of the command when closed.

Quoted descriptions and charter text retain the whitespace received from the game rather than being trimmed by the mod. The installed game's `CmdArgs` tokenizer collapses repeated spaces before custom parsers run, including spaces inside quotes. The mod does not patch that global behavior. Padding around faction/rank identifiers is trimmed before configuration or lookup; faction names also collapse repeated ordinary spaces, matching founding and lookup rules.

Inside a quoted value, `\"` represents a literal double quote and `\\` represents one backslash. Other backslashes are retained literally. Empty quotes represent an empty value; each command still validates whether an empty value is appropriate. Smart/curly quotation marks and single quotes are not grouping delimiters.

```text
/faction config "New Town" description "Our \"common\" hall | trading post"
```

The pipe character is now ordinary text **inside quotes**. An unquoted pipe is rejected with a migration message; the old pipe-separated command syntax is not supported. Unclosed quotes, characters attached after closing quotes, missing required arguments and extra arguments are rejected before the command changes state.

## Relationships

```text
/faction parent "New Town" "New Province"
/faction approveparent "New Town" "New Province"
/faction revokeparent "New Town" "New Province"
/faction separate "New Town"
/faction separate "New Town" leaveparents
/faction approveseparation "New Town"
/faction revokeseparation "New Town"
/faction secede "New Town"
/faction traitor "New Province"
/faction cleartraitor "New Province"
/faction secessionpolicy true 168 true
/faction nominateleader PlayerOne "New Town" leave
/faction approvechild PlayerOne town "New Province"
/faction revokechildapproval PlayerOne town "New Province"
/faction approveaffiliation "Trade Guild" "New Town"
/faction affiliate "Trade Guild" "New Town"
/faction unaffiliate "Trade Guild" "New Town"
/faction revokeaffiliation "Trade Guild" "New Town"
```

`separate` now requires immediate-parent approval and preview confirmation. `secede` previews unilateral membership resolution, Mutiny and configured traitor consequences. Both print a short-code confirmation command and the full-token form. Use the same child and keep `leaveparents` if it was used in the preview. A faction must separate before acquiring another parent. See `FACTION-SEPARATION.md` for the membership rules and global policy.

## Rank and policy options

Player admission uses `/faction admission <faction> info|mode|applicationlifetime|kickblock`, `/faction join <faction>`, `/faction apply <faction>` and `/faction application <faction> status|withdraw|list|approve|reject`. Explicit restrictions use `/faction block <faction> <player> [reason]`, `/faction unblock <faction> <player> [all|manual|kick]` and `/faction blocks <faction> [page]`. See [admission policies](FACTION-ADMISSION.md) for complete argument forms, permissions, real-time expiry and the narrow Mutiny exception. Existing `invite`, `accept`, `kick` and `kickdown` keep their original argument order.

```text
/faction ranks "New Town"
/faction rank "New Town" rename "Guard Captain" "Watch Commander"
/faction rank "New Town" permission "Watch Commander" Invite true
/faction rank "New Town" assignable officer "member,initiate,Watch Commander"
/faction rank "New Town" previewdelete "Watch Commander" member
/faction access "New Town" PlayerOne
/faction audit "New Town" 2
/faction childleader "New Province" preview officer
/faction approvechildleader "New Town"
/faction revokechildleader "New Town"
/faction promotion "New Town" membershipminutes 60
/faction promotion "New Town" item game:gear-rusty 2 consume
/faction promotion "New Town" enabled true
/faction submitpromotion "New Town"
```

Deletion and child-leader policy previews show a confirmation with rank names and a short code, followed by the full-token form. Commas inside the single `assignable` list argument still separate rank references; quoting preserves spaces within those rank names.

## Inspection and default targets

```text
/faction members "New Town" 2
/faction tree "New Province" 2
/faction members
/faction members "" 2
```

The final example uses the ordinary default-faction selection and asks for page 2. It still requires an unambiguous default target. A single numeric argument is interpreted as a faction name, so numeric faction names remain usable without ambiguity. Use the empty quoted first argument when requesting another page for a default target.

## API integration

The installed Vintage Story 1.22.7 `CmdArgs.PopWord`/`WordArgParser` split on spaces without grouping double quotes. The API's `All` parser consumes the remaining text rather than parsing individual quoted values. The mod therefore supplies `ArgumentParserBase` implementations through the normal `.WithArgs(...)` registration mechanism: one parser per declared fixed argument, and a shared options parser for variable rank/policy actions. Lexical parsing and reply formatting share `FactionCommandArguments`.

This uses the game's command dispatch and help infrastructure. No native command, global tokenizer, world-save schema or faction record is patched. The native-parser baseline is checked against the installed assembly in `CommandArgumentTests`; quoted handlers and copied reply commands are exercised through Atlas.

References: [official argument parser source](https://github.com/anegostudios/vsapi/blob/master/Common/API/ChatCommand/CommandArgumentParsers.cs), [official CmdArgs source](https://github.com/anegostudios/vsapi/blob/master/Common/API/ChatCommand/CmdArgs.cs).

## SoI foundation

`/faction soi <faction> <operation>` uses the same quoted argument parser. For example, `/faction soi "Test Town" found "Town Centre" ledger "faction:Test Town"` previews registration at the selected native sign/plaque's supporting block. Copy its returned confirmation command to commit. `list`, `info`, `config` and separately authorized `history [page]` provide inspection; relocation/state changes, grants and administrator corrections are documented in `SOI_FOUNDATION.md`. See [SoI maintenance](SOI_MAINTENANCE.md) for automatic membership enforcement and private inspection.

## Territorial authority and establishment

`/parcel authority`, `/parcel claim authority`, `/parcel expand authority` and `/faction establishment` use the same quote-aware parser. See [SOI_AUTHORITY.md](SOI_AUTHORITY.md) for argument order, confirmation commands and private grant inspection. No authorization-request command is provided.

## Parcel taxation

```text
/faction tax "New Town" draft coins 50 0.25 1 first
/faction tax "New Town" enable
/faction tax "New Town" estimate "North Field"
/parcel taxnotice 3
/parcel taxbills "North Field"
/parcel taxpay "North Field" BILL-ID ledger me
/parcel taxpay confirm BILL-ALIAS QUOTE-CODE
/faction taxlog "New Town" incoming 2
/faction taxnotebook "New Town" full
/parcel taxnotebook 2
/faction taxforgive BILL-ID "Duplicate assessment"
/ledger taxresolve list
/ledger taxresolve BILL-ID refund "Creditor ledger unavailable"
/ledger taxrefund BILL-ID
/ledger dissolve "faction:New Town" treasury
/faction taxlog server incoming
```

Replace `BILL-ID` with the full ID or the `b-` alias from the bill list. The same alias works for payment, forgiveness, held-payment resolution and inventory refund collection where the bill is eligible. Payment, forgiveness, held-payment resolution and dissolution previews print short-code and full-token confirmation commands. Held-payment resolution also asks you to repeat the quoted disposition. Use `forgive` in place of `treasury` to forgive unpaid receivables during dissolution. See the [parcel taxation guide](TAX_OBLIGATION_SPECIFICATION.md) for all arguments and permissions.

`/ledger info` lists each stored coin group's full ID and a `g-` alias. `/ledger withdraw` and `/ledger adjust … remove` accept either reference within the specified ledger and currency. If two records share an alias, use their full IDs.

## Membership taxes

```text
/faction membertax "New Town" info
/faction membertax "New Town" draft coins 10 1 first
/faction membertax "New Town" rank "Guard Captain" 5
/faction membertax "New Town" rank leader 0
/faction membertax "New Town" rank "Guard Captain" default
/faction membertax "New Town" enable
/faction membertax "New Town" disable
/faction membertaxbills "New Town"
/faction membertaxpay BILL-ID ledger me
/faction membertaxpay confirm BILL-ALIAS QUOTE-CODE
/faction membertaxpay confirm TOKEN
/faction taxlog "New Town" both incoming 2
/faction taxnotebook "New Town" membership full
```

`membertaxbills` without a faction lists all your membership bills. `membertaxpay` uses carried currency by default and accepts an authorized ledger. Confirm with the printed bill alias and quote code or the full token within 60 seconds. Membership bills also use `/faction taxforgive`, and held membership payments use `/ledger taxresolve`. Log and notebook scope defaults to `parcel` when omitted.

## Global parcel maintenance

```text
/parcel maintenance info
/parcel maintenance draft coins 10 0.25 1 first
/parcel maintenance enable
/parcel maintenance disable
/parcel taxbills "North Field"
/faction taxlog server incoming
```

Server administrators configure the world policy. Draft arguments are `<currency> <fixed> <perBlock> [<months> <first|last|day>]`. With the optional arguments omitted, the schedule is monthly on the first day. Run `enable` to apply the draft. Owners use the existing `/parcel taxpay` command to pay a selected maintenance bill. Administrators can forgive a specific maintenance bill with `/faction taxforgive`.

## Economy history archival

Administrator `/ledger archive info` and `/ledger archive preview` report eligibility without removing history. `/ledger archive run` archives one eligible batch. `/ledger history <ledger> [page]`, `/ledger transaction <aliasOrId>`, `/ledger export <aliasOrId>` and currency history inspection can resolve archived detail under their existing permissions. See [archive settings, recovery and backup requirements](ECONOMY_HISTORY_ARCHIVE.md).

## Billing progress and control

`/ledger billing status` displays progress without exposing private balances. Server administrators may use `/ledger billing pause` and `/ledger billing resume`. Pause state persists across restart; affected spending remains restricted while paused. The batch attempt limit and real-time interval are administrator economy settings, reloaded with `/ledger reload`. See [batched billing and temporary restrictions](BATCHED_BILLING.md).

## Command source

`Commands/ModCommandRegistration.cs` registers mod chat commands, aliases, argument parsers and API privileges. `Commands/ModCommandHandlers.cs` contains the handler class in a single file, with methods alphabetized within sections for each service or feature. Feature services own gameplay operations. Native command guards and network callbacks live with their respective services.

`Shared/PreviewStore.cs` supplies transient preview storage, token generation, caller matching, expiration checks and cleanup. Each operation retains its preview scope, lifetime, world-state revalidation and consumption timing. Separation retains its five-minute confirmation after a rejected save. Other previews use their existing durations and cancellation rules. Confirmations for completed payments consult their authoritative transaction records.
