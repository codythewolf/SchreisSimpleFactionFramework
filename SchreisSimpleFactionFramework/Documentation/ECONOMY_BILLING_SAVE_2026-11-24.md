# Native save requests after billing, November 24, 2026

The opt-in journal can request a Vintage Story autosave when a monthly cutoff finishes its financial work. It queues the request only after collection and charge synchronization. The next maintenance tick checks whether the needed journal sequence is already committed, waits for an in-progress native save or backup, and uses the native `autosavenow` path if necessary. That path resets the ordinary autosave timer. A save that fails to commit leaves the cutoff pending. Requests are paced at least 15 seconds apart. Daily debt and held-credit retries continue to use ordinary saves.

In the tested 1.22.7 engine, `GameWorldSave` supplies the image and an off-thread write commits the world metadata to SQLite. Both measured modes wait for that commit before billing proceeds to apply influence changes and release the account restrictions. The database hook observes the exact world's journal root. The experimental option is available to the Atlas host.

The matched scenarios use 64 known players, 24 online, three currencies, 43 factions, 326 parcels and 103 active SoIs. Each run processes 355 bills against 35,690 retained transfers with an active journal ceiling of 1,536 pages and 128 records per checkpoint step. Billing has a budget of 32 attempts with one second between batches. The save policy for the cutoff is the changed setting between the two runs.

| Measurement | Normal five-minute autosave | Save requested by the cutoff |
| --- | ---: | ---: |
| Observed account restriction | 297.2 s | 24.6 s |
| Financial-state phase after the cutoff trigger | 22.28 s | 22.27 s |
| Save callback after the cutoff trigger | 295.11 s | 23.39 s |
| Metadata commit after the cutoff trigger | 297.70 s | 25.25 s |
| Off-thread SQLite metadata write | 2.34 s | 1.71 s |
| Longest busy server pass during the cutoff | 2.86 s | 1.21 s |
| Billing save requests | 0 | 1 |

The restriction fell by 91.7%. The request itself took 62 ms on the server thread. In the requested run, the restriction cleared 0.50 seconds after the metadata commit. The peak busy server pass covers the entire observed cutoff and can include other server work. The timing comparison consists of one run per mode with the final SQLite hook.

Opening balances, closing balances and final SoI states matched. The native restarts checked the parcel sale receipt and influence state, reopened 24 Coffers, replayed nine payments without a second debit and delivered 16 held bills exactly once. All 22 focused regression tests passed. One test deliberately skipped the first metadata write, which kept the affected faction's currency restricted and its SoI active. Billing requested a second save and applied the tax suspension after that commit. Recovery verification used graceful native restarts and a simulated skipped write. [Machine-readable timing and verification](Profiling/2026-11-24-billing-native-save.json)

## Follow-up on the packaged save outlier, November 27, 2026

One packaged run took 18.42 seconds inside `StoreGameData` and restricted spending for 41.37 seconds. The other two runs spent 1.98 and 1.99 seconds inside the same native call. All three reached the financial phase within 22.1–22.3 seconds. The save callback preceded entry into `StoreGameData` by 0.13–0.16 seconds, and spending reopened 0.43–0.55 seconds after commit. The native engine serializes the world metadata before entering `StoreGameData`. The aggregate timer covers the native lock, the SQLite transaction and statement, and the commit.

Two instrumented reruns used the same 24-player workload, retained history, billing settings, and native save policy. All 18 observed metadata writes committed in 1.82–2.30 seconds. Each cutoff wrote about 242 MiB of serialized metadata. The two cutoff samples spent 0.84–0.85 seconds in the SQL statement and 1.21–1.37 seconds committing, with each lock and transaction-start sample below 0.06 ms. Spending restrictions lasted 25.14 and 25.33 seconds. The original spike lacked phase and disk measurements, so its underlying cause remains undetermined. [Phase probe procedure](../Prototypes/EconomyJournal/README.md#packaged-full-history-benchmark)

Keep the journal opt-in until repeated cutoffs on the intended server storage establish an acceptable spending restriction. Include the full-retention case and a world with normal archive processing, and capture the phase timings during routine storage activity. The save must still commit before billing applies the resulting SoI state and reopens spending.

## Repeated storage and native backup trials, November 27, 2026

Six packaged trials ran on the local Windows machine, each with 24 online Atlas players and a scratch copy of the same 35,690-transfer, 355-bill fixture. The archive cases used the normal automatic archival settings and had published a first batch of 256 transactions at the cutoff. The backup cases placed the native `genbackup` command immediately before the cutoff would otherwise have requested its save.

| Condition | Spending restriction | SQLite save | Observed backup wait |
| --- | ---: | ---: | ---: |
| Full retention | 25.24–25.25 s | 2.03–2.14 s | — |
| Normal archiving | 25.26–26.63 s | 2.17–3.94 s | — |
| Normal archiving with native backup | 31.00–42.87 s | 2.23–2.92 s | 5.04–17.51 s |

The two 516 MiB backups passed SQLite's integrity check. Billing deferred its save while each backup was active and reopened spending after the required commit. The 42.87-second case spent 17.51 seconds waiting for the backup and 2.23 seconds inside the subsequent SQLite metadata write. This delay occurred at a different stage from the earlier 18.42-second metadata write, which did not recur in these trials.

All six workload and restart pairs passed. Closing balances and SoI states matched the full-retention control, all 24 Coffers reopened in each world, and each restart delivered all 16 held payments exactly once. All four archive-enabled restarts read a transaction from the published archives. The archive sample covers the first automatic batch and leaves long-term save size and retirement throughput unmeasured. [Reproduction procedure](../Prototypes/EconomyJournal/README.md#packaged-full-history-benchmark)
