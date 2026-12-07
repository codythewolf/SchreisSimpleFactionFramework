# Recurring charge adapter for the replacement economy

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

The replacement journal accepts recurring bills from a trusted domain adapter. The feature supplies the original and current terms by the bill's stable ID. The journal keeps the original terms and records revisions or waivers before collection. Parcel ownership can reassign liability, an area release can reduce unpaid amounts, and a surviving parcel receivable can be reassigned to the server treasury. Assessment, due dates and eligibility are owned by the existing feature rules.

Ledger collection deducts a full charge in a single journal commit using the same coin selection and change handling as ordinary payments. A separate credit uses those held funds. If the creditor is frozen or unavailable, the funds remain held under that bill's ID. A later attempt can deliver them without repeating the debit. An eligible creditor can receive a newly created ledger. A failed debit remains an unpaid charge with an audited attempt. The current server-treasury destination for parcel maintenance and SoI upkeep is preserved.

Explicit ledger payments use the selected funding ledger. The adapter checks current bill terms and the accepted currency catalogue against the quote, requires payment authority over the ledger, and delegates bill authority and collection priority to the feature. The journal records both the party named on the bill and the actual funding ledger.

The bounded replacement batch runner shares the existing phase transitions. It tries held credits, player charges in the prepared order, faction taxes with follow-up passes, then SoI upkeep in the prepared oldest-first order. Unpaid faction tax can block upkeep. A failed upkeep blocks later upkeep for that faction. Each attempt is derived from a stable run ID and its cursor position. A caller can wait for the batch's journal sequence to publish before saving its continuation separately. Replaying a published batch from the older cursor reuses its debit and credit receipts.

## Native calendar integration

The opt-in journal host can run the existing Vintage Story calendar scheduler with the real faction, parcel and SoI registers. The existing domain services still issue the bills and determine influence eligibility. The journal's funded-cycle lookup feeds those services so a paid bill is excluded from collection and suspension checks.

The journal manifest references a world-bound billing continuation containing the cutoff, run ID and cursor. It publishes with the same native save as the money entries. The host can continue bounded attempts while a save is pending and keeps the latest unpublished cursor. It applies SoI suspension or reactivation at the cutoff's effective game day after the required journal entries publish. A subsequent restart can repeat the assessment of SoI state without duplicating the payment or the resulting state change.

In an unfinished cutoff, the replacement host uses the affected payer/currency scopes to guard ordinary ledger spending and reservations. Calendar-triggered work stays outside the parcel save callback. The calendar stays on the existing economy at normal gameplay startup.

## Carried payments and held-fund resolution

A carried-payment preview binds the payer, bill, accepted catalogue, inventory slot changes and expiry. The journal authorizes and records the inventory intent before Vintage Story changes the slots. Recovery checks the native receipt before posting the debit. While the debit is unresolved, automatic ledger collection and changes to the obligation are blocked for that bill. The existing ownership, membership, and earlier-bill checks apply to carried parcel and membership payments. SoI upkeep uses the ledger.

An unfreeze queues held credits for that creditor. When a cutoff is already in progress, the held-credit phase resumes before later collection. If assessment has started but there is no collection cursor yet, the journal saves the queued credits with the cutoff. Startup can also recover held credits whose ledgers are already open. The existing daily retry remains available.

An administrator can confirm a reasoned resolution of a held payment. Treasury redirection credits the server ledger and retains the reason on the original bill. A refund reserves the original held funds and returns their value to the actual funding ledger or lets the original inventory payer claim it. An inventory refund awaiting claim is unavailable to the creditor. Both outcomes keep the original bill settled.

## Tax and billing commands in the opt-in host

The opt-in host can register the existing command syntax against the journal. The Atlas command scenario uses the native chat parser and normal handlers. Startup in the active mod still installs its current economy.

| Command | Behavior in the opt-in host |
| --- | --- |
| `/parcel taxbills <parcel>` and `/faction membertaxbills [faction]` | Show issued bills, including funded, held and resolved payments. |
| `/parcel taxpay <parcel> <billId> [inventory \| ledger <source>]` and `/faction membertaxpay <billId> [inventory \| ledger <source>]` | Preview a full payment from carried currency or an authorized ledger. Run the matching command with `confirm <token>` to post. |
| `/faction soi <faction> upkeep [info]` | List outstanding SoI upkeep bills. |
| `/faction soi <faction> upkeep pay <billId> [ledger <source>]` | Preview payment using the faction ledger by default. Use `upkeep confirm <token>` with the same faction. |
| `/ledger billing status\|pause\|resume` | Show cutoff progress. Pausing and resuming require server administrator authority. |
| `/ledger taxresolve list`, `info <billId>`, `<billId> treasury\|refund <reason>`, and `confirm <token>` | Let server administrators inspect and resolve held payments. |
| `/ledger taxrefund [billId]` | List or claim refunds for the original carried payment. |

The command scenario is `S04_ChatRoutesPaymentsUpkeepAndAdministrativeResolutionToTheJournal` in `JournalBillingCalendarScenarios`. It verifies quoted references, pause/resume, administrator authorization, carried membership dues held by a frozen destination, an administrator-approved inventory refund, and ledger payments for parcel maintenance and SoI upkeep.

## World-save timing

The isolated native profile measures funded monthly SoI cutoffs for 8 factions with 3 active SoIs and 16 factions with 6 active SoIs. Each size runs three consecutive cutoffs with immediate, 250 ms and 1,500 ms save requests. The test uses one currency, two connected Atlas players and batches of up to 16 attempts with no configured interval. The cutoff-to-barrier measurement includes the fixture's 20 ms synthetic calendar advance and calls to process all batches. The wait measurement starts after collection reaches the publication barrier and includes any deliberate delay, the native save call and the final scheduler continuation.

The profile checks that affected faction spending stays blocked before publication, that personal ledger payments outside the cutoff still succeed, and that every upkeep credit reaches the server treasury. The configured delay simulates waiting for a save. A production autosave interval or a mixed 16–24 player workload would need a separate measurement.

| Upkeep bills | Deliberate save delay | Cutoff to barrier | Native save | Barrier to cutoff completion |
| ---: | ---: | ---: | ---: | ---: |
| 24 | 0 ms | 308 ms | 478 ms | 492 ms |
| 24 | 250 ms | 340 ms | 277 ms | 583 ms |
| 24 | 1,500 ms | 262 ms | 244 ms | 1,810 ms |
| 96 | 0 ms | 495 ms | 403 ms | 418 ms |
| 96 | 250 ms | 1,404 ms | 230 ms | 536 ms |
| 96 | 1,500 ms | 1,903 ms | 256 ms | 1,851 ms |

The two scenarios settled 360 upkeep bills across six cutoffs. All 36 unrelated ledger payments during the wait succeeded. Their slowest journal payment call took 13.5 ms. The 96-bill cutoff took longer to reach the save barrier in the later samples. The clock trigger, successive billing history and test run order are part of these samples. [Raw timing results](Profiling/2026-11-24-journal-billing-publication.json)
