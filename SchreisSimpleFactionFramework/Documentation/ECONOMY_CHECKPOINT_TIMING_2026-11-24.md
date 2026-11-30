# Billing checkpoint timing, November 24, 2026

The Atlas scenarios use Vintage Story 1.22.7, 64 known players, 24 online, three currencies, and 35,690 retained transfers. Each cutoff processes 355 bills and holds 16 payments for a frozen creditor. Billing uses the same budget of 32 attempts and one second between batches. Each scenario requests a save at the first observed financial-state phase, then checks the native restart, payment replay, Coffer reopening, parcel ownership, and held-fund delivery.

The timer measures elapsed time from the observed pending cutoff until the journal releases its spending restriction. Checkpoint measurements separate elapsed time, server-thread execution, and the longest single checkpoint step. The capacity wait starts at the first rejected request in a checkpoint and ends when that checkpoint completes. Billing can still have work after the checkpoint finishes.

## Starting before the cutoff

The matched pair had 145 seconds of lead time beginning one in-game day before the cutoff. Each run made seven ordinary ledger payments during the lead window. The early arm started a checkpoint at the beginning of that window and let the normal server listener finish it. The test checked that billing stayed inactive during that period.

| Measurement | Current checkpoint schedule | Checkpoint started early |
| --- | ---: | ---: |
| Checkpoints completed before cutoff | 0 | 1 |
| Peak busy server pass in the lead window | 64 ms | 43 ms |
| Time from cutoff trigger to first capacity rejection | 17.6 s | 22.7 s |
| Capacity wait during cutoff | 115.3 s | 116.8 s |
| Time from cutoff trigger to financial-state phase | 138.3 s | 142.0 s |
| Observed spending restriction | 140.4 s | 147.0 s |
| Peak busy server pass during cutoff | 1.13 s | 1.37 s |

The early checkpoint completed in 122.3 seconds. It used 3.82 seconds of server-thread work across 876 steps, with a maximum step of 20.8 ms. Both runs hit the 1,024 active-page ceiling and waited for a checkpoint that had started during collection. In the control, the checkpoint used 4.23 seconds of server-thread work across 880 steps while billing waited 115.3 seconds for room to resume.

The early checkpoint bought about five seconds before the first capacity rejection. The cutoff still needed more pages than the writer could keep active while its next checkpoint finished. Opening and closing balance hashes matched across the pair. Both native restarts reopened all 24 Coffers and delivered all 16 held payments.

## Page ceiling and records per checkpoint step

These two follow-ups used the original 24-player workload without the added lead window or its seven payments. The prior controlled-save benchmark with that workload measured a 140.1-second spending restriction with the default 1,024-page ceiling and 128 records per checkpoint step. Both follow-ups retained the same controlled save timing.

| Measurement | 1,536 pages, 128 records per step | 1,024 pages, 512 records per step |
| --- | ---: | ---: |
| Capacity rejections | 0 | 26 |
| Capacity wait during cutoff | 0 s | 29.8 s |
| Time from cutoff trigger to financial-state phase | 22.4 s | 51.7 s |
| Time from save callback to cutoff completion | 4.61 s | 2.79 s |
| Observed spending restriction | 25.9 s | 53.5 s |
| Peak busy server pass during cutoff | 1.23 s | 1.21 s |
| Longest checkpoint step observed in the workload | 31.2 ms | 66.4 ms |

The 1,536-page ceiling let all billing writes fit while the checkpoint ran in the background. The checkpoint was still in progress when the workload report was written. With 512 records per step, billing still reached the 1,024-page ceiling. Its checkpoint completed in 269 steps and 41.3 elapsed seconds, including 3.12 seconds of server-thread work. The longest step in that checkpoint was 32.4 ms. The 66.4 ms step occurred in the later checkpoint.

The two follow-ups matched the original controlled-save run's opening and closing balance hashes. Each native restart checked parcel ownership, reopened 24 Coffers, replayed nine payments without another debit and recovered the 16 held payments. The higher ceiling and step budget were tested as Atlas settings. The subsequent trial compared an automatic save request after financial settlement with ordinary autosave. [Timing data](Profiling/2026-11-24-billing-checkpoints.json) · [Automatic save trial](ECONOMY_BILLING_SAVE_2026-11-24.md)
