# Matched economy benchmark, November 24, 2026

The Atlas benchmark runs the current economy and the replacement journal on separate disposable Vintage Story 1.22.7 worlds. Each run uses the same world seed, opening coin quantities, currency catalogues, named players and deterministic assignment of memberships, parcels, and SoIs. The largest layout contains 64 known players, 24 online players, 43 factions, 326 parcels, and 103 SoIs. The benchmark compares opening and closing base-unit balances per ledger and currency.

## Workload and timing

- The legacy fixture seeds balanced transfer records directly, using the same method as the existing stress fixture. The journal fixture applies the same alternating one-unit transfers through its reducer and writes their audit pages with a single opening checkpoint. History construction and ledger funding are outside the measured workload. Payments in the measured workload use the production ledger adapters and publication paths.
- In each window, ordinary player accounts make ledger payments with the same denominations and amounts. All online players have open Coffers. Each window moves one coin to the native cursor and back and requests a world save. One sale transfers a real parcel and credits the seller's ledger. Both preview and confirmation are included in its time.
- Each monthly cutoff issues 165 membership bills, 87 parcel bills and 103 SoI upkeep bills in the largest layout. A frozen faction creditor creates a held payment. A ledger payment in a different currency runs while the cutoff is pending.
- Billing continuations run through Atlas's native server task queue with the same configured budget of 32 attempts and one-second pacing on each backend. The engine's independent autosave can publish the journal during this window. The reports distinguish the first observed restriction, cutoff completion, native save callback, main-thread body time and the longest observed busy server pass.
- The restart stages verify the saved world ID, parcel ownership receipt, ledger balances, Coffer assignments, payment replay and held-fund delivery. The player-facing payment samples exercise the services using ordinary callers, while native Coffer view packets are captured on the server. Measurements cover headless server behavior in a fresh world. Connected-client rendering, real network latency, archived-history comparisons and long-duration memory retention have separate test needs.

## Controlled-save pilot

Six ledger payments and four Coffer actions per backend were sampled at 1,000 retained transfers. The closing balances matched across all ledgers and currencies. Each cutoff held 16 base units for the frozen creditor. The journal received one explicit native save request at its publication barrier.

| Measurement | Current economy | Replacement journal |
| --- | ---: | ---: |
| Ledger payment median | 111.4 ms | 15.4 ms |
| Ledger payment maximum | 125.0 ms | 18.2 ms |
| Median allocated per ledger payment on the main thread | 46.4 MiB | 5.9 MiB |
| Coffer inventory action median | 133.9 ms | 32.9 ms |
| Parcel sale, one sample | 905.4 ms | 691.9 ms |
| Billing cutoff completion | 15.0 s | 24.7 s |
| Maximum observed busy server pass during cutoff | 748 ms | 822 ms |

The pilot exercised the same workload that the longer benchmark uses. Small sample counts limit conclusions about latency variation. The initial restart checks restored the saved balances, Coffer links and sale receipt. The restart fixture was then updated to wait for the complete held-delivery run before checking settlement.

## Full retained-history run

Each backend ran with 35,690 retained transfers, three currencies, 24 open Coffers, six workload windows, and the game's 300-second autosave configuration. The runs used the same opening and closing balance hashes and each held 16 base units for the frozen creditor. These are observations from one full matched pair on the same machine.

| Measurement | Current economy | Replacement journal |
| --- | ---: | ---: |
| Ledger payment median, 60 per backend | 1,726 ms | 13.5 ms |
| Ledger payment p95 | 2,038 ms | 29.4 ms |
| Ledger payment maximum | 2,083 ms | 37.5 ms |
| Median allocation per ledger payment on the main thread | 599.9 MiB | 7.2 MiB |
| Coffer withdrawal median, six per backend | 1,774 ms | 53.2 ms |
| Coffer deposit median, six per backend | 1,787 ms | 50.3 ms |
| Parcel sale, one sample | 4,971 ms | 980 ms |
| Unrelated-currency payment during billing, one sample | 1,754 ms | 9.9 ms |
| Requested world-save median, six per backend | 697 ms | 3,674 ms |
| Cutoff completion from trigger | 32.7 s | 297.9 s |
| Observed restriction duration | 26.9 s | 296.8 s |
| First native autosave callback after cutoff trigger | 277.4 s | 296.9 s |
| Maximum observed busy server pass during cutoff | 5.64 s | 3.09 s |

The journal reduced ordinary payment and Coffer action time substantially. Its requested saves took 1.88–1.99 seconds before the cutoff and 5.36–7.31 seconds afterward. The journal's affected accounts stayed restricted until the world save published its billing entries. Collection also deferred while a checkpoint caught up. One payment in an unrelated currency completed during the restriction window.

Each restart recovered the same saved balances and parcel ownership, reopened all 24 Coffers and replayed nine payments without moving funds. The journal restart verified and delivered all 16 held bills. The earlier current-economy restart explicitly checked one held bill and drained the recovery run. [Machine-readable results](Profiling/2026-11-24-matched-economy.json)

## Follow-ups with 16 online players

Each case used 64 known players, 1,000 retained transfers, six timed ledger payments per backend, and an explicit journal save at the publication barrier. These three assignments exercise the three faction layouts and the three currency profiles.

| Layout and currency fixture | Bills per cutoff | Current payment median | Journal payment median | Current cutoff | Journal cutoff |
| --- | ---: | ---: | ---: | ---: | ---: |
| Three settlement trees, three currencies | 355 | 119.3 ms | 4.9 ms | 14.9 s | 22.0 s |
| Independent settlements and associations, one currency item | 412 | 74.0 ms | 4.2 ms | 15.3 s | 20.6 s |
| One wide settlement hierarchy, three denominations | 199 | 75.3 ms | 3.4 ms | 8.3 s | 10.7 s |

All 12 workload and restart stages passed. Each pair produced matching balances, and both backends reopened all 16 Coffers and replayed payments with no new debit. Each pair recovered all its held bills, including 16, 14 and 4 bills in the respective layouts.

## Full journal repeat with a save at the publication barrier

The 24-player journal run repeated the same 35,690-transfer workload. Its 60 ledger payments had a median of 19.3 ms, a p95 of 35.4 ms, and a maximum of 40.7 ms. The scheduled-save run had a median of 13.5 ms and a maximum of 37.5 ms. Opening and closing balances matched both runs, and the repeat passed its native restart.

Requesting a save at the publication barrier reduced cutoff completion from 297.9 seconds to 141.2 seconds. Affected accounts remained restricted for 140.1 seconds. The repeat again hit checkpoint capacity during collection. It reached the requested save at 138.4 seconds and finished 2.8 seconds later. Those measurements separate the ordinary autosave delay from the collection and checkpoint work that precedes publication.
