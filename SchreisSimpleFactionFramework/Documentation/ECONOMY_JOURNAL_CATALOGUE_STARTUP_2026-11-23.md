# Startup currency catalogue changes

> Development milestone. This report preserves the activation state and measurements from its date. For the current default journal and operator procedures, see [backend selection](CONFIGURATION.md#economy-backend-for-development-worlds).

With the replacement host's internal catalogue adapter enabled, startup validates a changed currency JSON and submits one catalogue transaction. The transaction records the before and after definitions and any ledger postings caused by revaluation. An unchanged configuration produces no transaction.

Stored entries keep their group ID when their definition changes. An identity change rebuilds the item template from the new definition. An entry removed from a still configured currency is converted at its previous base-unit value using the remaining denominations and existing change rules.

The host checks references from holdings, active Coffer assignments, the parcel service and configured feature readers before removing a currency. Pending funding and unsettled native evidence keep the accepted catalogue in use while recovery proceeds. The host retries the new catalogue after settlement. Existing frozen holding safeguards still apply.

Each checkpoint retains prior accepted catalogue definitions by hash. Native debit and credit receipts resolve and validate against the definitions in force at the time of their operation. Preparing a new native mutation requires the current catalogue.

This stage implements automatic startup application inside the replacement host. In-session currency editing and its external JSON write belong to the later integration of the currency commands.
