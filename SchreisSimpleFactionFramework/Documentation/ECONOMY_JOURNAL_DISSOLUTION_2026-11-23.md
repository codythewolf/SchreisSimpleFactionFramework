# Faction dissolution in the replacement economy

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

The replacement host stages treasury distribution, ledger closure, Coffer invalidation and the disposition of unpaid parcel taxes in one journal commit. Final removal waits for the native world database to confirm that commit. Retrying with the same pending faction reuses the recorded distribution.

The approved split uses the existing rank and effective-membership rules. Moving funds to the server treasury preserves their stored coin identities. Splitting distributes equivalent base-unit amounts. Destroying funds records a debit and a system sink. A frozen beneficiary blocks the entire distribution. An empty, unassigned ledger can close without a separate approval. Ledger closure leaves settlement history available to audit.

An approval is bound to the Leader, holdings and Coffer assignments, rank and membership state, finance checks, and the amount and payer of each affected parcel bill. The faction lifecycle checks that native cleanup has completed before posting. If prerequisites reject removal before the faction enters pending removal, the journal releases the approval and records the reason.

The opt-in host supports `/ledger disposal <faction-ledger> policy <Server|Destroy|Split>`, `share <rank> <percent>`, and `removeshare <rank>`. Use `/ledger dissolve <faction-ledger> [forgive|treasury]` and the confirmation command it returns. The choice is required for unpaid parcel taxes. Forgiveness ends collection. Treasury reassignment keeps the debt on the parcel and sends future payments to the server. Previously funded bills retain their payment history, and held payments must be delivered or resolved first. Existing membership-dues clearance still applies at final removal.

The journal stores the approved parcel bill disposition in the same posting as treasury distribution, ledger closure and Coffer invalidation. Parcel debt disclosure, collection, and creditor reporting read that disposition from the journal. The faction remains pending until the native database confirms the posting. Repeat the confirmation or `/faction remove` after the save to finish deleting it. The journal reuses the original posting on retry. Normal startup still uses the existing economy.

`JournalDissolutionScenarios` covers all three disposal policies, empty ledgers, frozen recipients and replay. `JournalDissolutionReceivableScenarios` uses the actual faction removal service and native group disband, interrupts removal after cleanup, and resumes after a native restart. It also checks stale approval rejection, forgiveness, reassignment, and collection by the treasury.
