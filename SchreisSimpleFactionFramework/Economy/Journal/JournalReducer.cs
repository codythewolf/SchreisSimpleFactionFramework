using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal static class JournalReducer
{
    internal static JournalState Apply(JournalState state, JournalCommit commit, Action<JournalState, JournalEvent>? verify = null)
    {
        Commit(commit); Require(!state.Requests.ContainsKey(commit.Receipt.Id), "Request was already applied.");
        Require(commit.Receipt.FirstSequence == checked(state.Sequence + 1), "Journal commit is out of sequence.");
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in commit.Events)
        {
            Require(entry.Sequence == checked(state.Sequence + 1), "Event is out of sequence.");
            verify?.Invoke(state, entry);
            state = ApplyEvent(state, entry, changed) with { Sequence = entry.Sequence };
        }
        state = state with { Requests = state.Requests.Add(commit.Receipt.Id, commit.Receipt) };
        foreach (string id in changed)
        {
            var transaction = state.Transactions[id]; Summary(transaction, state.Sequence);
            foreach (var proof in transaction.Evidence.Concat(transaction.Operation?.Evidence is { } domain ? [domain] : []))
                Require(state.Requests.TryGetValue(proof.RequestId, out var request) && request.TransactionId == transaction.Id,
                    "Evidence refers to an uncommitted request or another transaction.");
        }
        return state;
    }

    private static JournalState ApplyEvent(JournalState state, JournalEvent entry, HashSet<string> changed)
    {
        if (entry.Payload is TransactionOpened opened)
        {
            Require(!state.Transactions.ContainsKey(entry.TransactionId), "Transaction already exists.");
            var amounts = opened.Terms.Amounts.ToImmutableSortedDictionary(p => p.Key,
                p => new CurrencyProgress(p.Value, 0, 0, 0, 0, 0, 0, 0), StringComparer.Ordinal);
            var created = new TransactionSummary(entry.TransactionId, null, opened.Terms, 1, entry.Sequence, amounts,
                null, null, null, [], false, null, false, null, null);
            if (created.Terms.Kind == JournalTransactionKind.Refund) state = ChangeRefundClaim(state, created, entry.Sequence, entry.Utc, true, false, changed);
            changed.Add(created.Id); return state.Put(created);
        }
        Require(state.Transactions.TryGetValue(entry.TransactionId, out var transaction) && transaction.Terms.Kind == entry.Kind,
            "Transaction is missing or changed kind.");
        Require(!transaction.Cancelled || entry.Payload is AttemptRejected or ReviewRequired or ReviewResolved,
            "Cancelled transaction cannot move funds.");
        var next = transaction with { Revision = checked(transaction.Revision + 1), LastSequence = entry.Sequence, FinalizedUtc = null };
        switch (entry.Payload)
        {
            case ChargeRevised revision:
                Require(transaction.Terms.Kind == JournalTransactionKind.Charge && !Funded(transaction) && transaction.Reservation == null
                    && !transaction.NeedsReview && revision.Terms.Origin == transaction.Terms.Origin, "Only an unfunded, unreserved charge may be revised.");
                next = next with { OriginalChargeTerms = transaction.OriginalTerms, Terms = revision.Terms,
                    Currencies = revision.Terms.Amounts.ToImmutableSortedDictionary(p => p.Key, p => new CurrencyProgress(p.Value, 0, 0, 0, 0, 0, 0, 0), StringComparer.Ordinal), FundingSource = null };
                break;
            case ChargeWaived waived:
                if (waived.Forgiveness != null)
                    Require(transaction.Reservation == null && !JournalRecurringCharges.HasPendingInventory(transaction),
                        "Resolve pending funding before forgiving a charge.");
                return Cancel(state, next with { Forgiveness = waived.Forgiveness }, waived.Reason, entry, changed);
            case TransactionCancelled cancelled: return Cancel(state, next, cancelled.Reason, entry, changed);
            case FundingReserved reserved:
                Require(!Funded(transaction) && transaction.Reservation == null && !transaction.NeedsReview, "Transaction cannot reserve funding.");
                var ledger = reserved.Reservation.Coins[0].LedgerId;
                Require(reserved.Reservation.Coins.All(c => c.LedgerId == ledger), "One funding source must cover the reservation.");
                Require(state.Ledgers.TryGetValue(ledger, out var source) && !source.Frozen && !source.Closed, "Funding ledger is unavailable.");
                if (transaction.Terms.Kind is not (JournalTransactionKind.Charge or JournalTransactionKind.ConditionalPayment))
                    Require(source.Owner == transaction.Terms.Payer, "Reservation source belongs to another party.");
                var ledgerDebit = JournalConditionalDebits.Ledger(transaction.Terms);
                Require(transaction.Terms.Debits == null || ledgerDebit?.Source == new Endpoint(EndpointKind.Ledger, ledger) && ledgerDebit.Owner == source.Owner,
                    "Reservation must belong to the declared ledger debit.");
                var reservedAmounts = ledgerDebit?.Amounts ?? transaction.Terms.Amounts;
                var totals = reserved.Reservation.Coins.GroupBy(c => c.Currency).ToDictionary(g => g.Key, g => g.Sum(c => checked(c.Quantity * c.UnitValue)));
                Require(totals.Count == reservedAmounts.Count && totals.All(p => reservedAmounts.ContainsKey(p.Key) && checked(reservedAmounts.GetValueOrDefault(p.Key)
                    + (reserved.Reservation.Change?.GetValueOrDefault(p.Key) ?? 0)) == p.Value), "Reservation differs from assessment/change.");
                var index = state.Reserved;
                foreach (var coin in reserved.Reservation.Coins)
                {
                    Require(state.Accounts.TryGetValue(new(ledger, coin.Currency), out var account) && account.Revision == coin.AccountRevision,
                        "Reservation account version changed.");
                    Require(account.Coins.TryGetValue(coin.GroupId, out var current) && current.UnitValue == coin.UnitValue
                        && JournalPersistence.Hash(current.Template) == coin.TemplateHash, "Reserved group changed.");
                    var key = new GroupKey(ledger, coin.Currency, coin.GroupId); long quantity = checked(index.GetValueOrDefault(key) + coin.Quantity);
                    Require(quantity <= current.Quantity, "Insufficient unreserved coins."); index = index.SetItem(key, quantity);
                }
                state = state with { Reserved = index };
                next = next with { FundingSource = transaction.Terms.Debits == null ? new(EndpointKind.Ledger, ledger) : null, Reservation = reserved.Reservation,
                    Currencies = next.Currencies.ToImmutableSortedDictionary(p => p.Key, p => p.Value with { Reserved = reservedAmounts.GetValueOrDefault(p.Key) }, StringComparer.Ordinal) };
                break;
            case ReservationReleased release:
                Require(transaction.Reservation?.Id == release.ReservationId && SafeNotCompleted(transaction), "Reservation outcome requires reconciliation.");
                state = Unreserve(state, transaction);
                next = next with { Reservation = null, Currencies = Map(next, p => p with { Reserved = 0 }) }; break;
            case ExternalPrepared prepared:
                Require(transaction.Operation == null && !transaction.NeedsReview && !Funded(transaction), "Domain action already started or funding is uncertain.");
                next = next with { Operation = new(prepared.OperationId, OperationOutcome.Prepared, null) }; break;
            case ExternalObserved observed:
                Require(transaction.Operation != null && observed.Evidence.Origin == transaction.Terms.Origin,
                    "Domain evidence does not match the prepared action.");
                Require(observed.Evidence.Outcome != OperationOutcome.Prepared && (transaction.Operation.Outcome is OperationOutcome.Prepared or OperationOutcome.Uncertain
                    || transaction.Operation.Outcome == observed.Evidence.Outcome), "Contradictory domain outcomes require review.");
                next = next with { Operation = transaction.Operation with { Outcome = observed.Evidence.Outcome, Evidence = observed.Evidence },
                    Evidence = Merge(next.Evidence, [observed.Evidence]), NeedsReview = transaction.NeedsReview || observed.Evidence.Outcome == OperationOutcome.Uncertain }; break;
            case FundingCommitted funded:
                Require(transaction.Terms.Debits == null, "Use the declared conditional debit.");
                Require(!Funded(transaction) && !transaction.NeedsReview && transaction.Terms.Amounts.Count > 0, "Transaction cannot be funded again or while under review.");
                var debits = funded.Movement.Postings.Where(p => p.Delta < 0).ToArray();
                var credits = funded.Movement.Postings.Where(p => p.Delta > 0).ToArray();
                Require(debits.Select(p => p.Endpoint).Distinct().Count() == 1 && credits.Select(p => p.Endpoint).Distinct().Count() == 1,
                    "Ordinary funding requires one source and destination.");
                var from = debits[0].Endpoint; var to = credits[0].Endpoint;
                Require(Matches(debits, transaction.Terms.Amounts, -1) && Matches(credits, transaction.Terms.Amounts, 1), "Funding differs from assessed amounts.");
                if (from.Kind == EndpointKind.Held)
                    Require(transaction.Terms.Kind == JournalTransactionKind.Refund && transaction.Terms.RefundSource == RefundSource.HeldFunds
                        && from.Id == transaction.Terms.OriginalTransactionId, "Funding cannot consume unrelated held funds.");
                else
                {
                    Require(from.Kind is EndpointKind.Ledger or EndpointKind.Inventory, "Ordinary funding cannot create currency.");
                    if (transaction.Terms.Kind is not (JournalTransactionKind.Charge or JournalTransactionKind.ConditionalPayment))
                        Require(state.Owner(from) == transaction.Terms.Payer, "Funding source belongs to another party.");
                }
                if (!funded.HoldCredit) Require(state.Owner(to) == transaction.Terms.Payee && to.Kind != EndpointKind.Held, "Credit destination differs from the payee.");
                if (transaction.Terms.Kind == JournalTransactionKind.ConditionalPayment)
                {
                    Require(transaction.Operation != null, "Conditional action has no prepared operation.");
                    if (from.Kind == EndpointKind.Ledger)
                        Require(transaction.Operation.Outcome == OperationOutcome.Completed && transaction.Reservation != null,
                            "Conditional ledger funding requires reservation and completed ownership/action evidence.");
                    if (!funded.HoldCredit) Require(transaction.Operation.Outcome == OperationOutcome.Completed, "Unresolved conditional funds must remain held.");
                }
                if (transaction.Reservation != null)
                {
                    Require(funded.ReservationId == transaction.Reservation.Id && transaction.FundingSource == from, "Funding reservation differs from source.");
                    state = Unreserve(state, transaction);
                }
                else Require(funded.ReservationId == null, "Unknown funding reservation.");
                if (transaction.Terms.Kind == JournalTransactionKind.Refund) state = ChangeRefundClaim(state, transaction, entry.Sequence, entry.Utc, false, true, changed);
                state = Movement(state, funded.Movement, entry.Kind);
                next = next with { FundingSource = from, Reservation = null, Evidence = Merge(next.Evidence, funded.Movement.Evidence),
                    Currencies = Map(next, p => p with { Collected = p.Assessed, Reserved = 0, Delivered = funded.HoldCredit ? 0 : p.Assessed }) }; break;
            case HeldDelivered:
            case BillingTreasuryResolved:
                var redirect = entry.Payload as BillingTreasuryResolved;
                var delivered = redirect?.Movement ?? ((HeldDelivered)entry.Payload).Movement;
                Require(Funded(transaction) && !transaction.NeedsReview && (transaction.Terms.Kind != JournalTransactionKind.ConditionalPayment
                    || transaction.Operation?.Outcome == OperationOutcome.Completed), "Held funds cannot be delivered yet.");
                if (redirect != null)
                    Require(transaction.Terms.Origin.Service == "billing" && transaction.TreasuryResolutionReason == null,
                        "Only a held recurring charge may redirect its creditor payment.");
                Require(transaction.Terms.Debits?.All(d => JournalConditionalDebits.Posted(transaction, d)) != false, "All declared debits must post before payment delivery.");
                var outgoing = delivered.Postings.Where(p => p.Delta < 0).ToArray();
                var beneficiary = redirect == null ? transaction.Terms.Payee : new Party(PartyKind.Server, "server");
                foreach (var posting in delivered.Postings.Where(p => p.Delta > 0))
                    Require(state.Owner(posting.Endpoint) == beneficiary, "Held delivery targets another party.");
                foreach (var debit in outgoing)
                    Require(transaction.Currencies.TryGetValue(debit.Currency, out var p) && -debit.Delta <= p.AvailableHeld
                        && (redirect == null || -debit.Delta == p.AvailableHeld), "Insufficient or mismatched uncommitted held funds.");
                state = Movement(state, delivered, entry.Kind);
                next = next with { TreasuryResolutionReason = redirect?.Reason ?? next.TreasuryResolutionReason,
                    Evidence = Merge(next.Evidence, delivered.Evidence), Currencies = next.Currencies.SetItems(outgoing.Select(p =>
                    KeyValuePair.Create(p.Currency, next.Currencies[p.Currency] with { Delivered = checked(next.Currencies[p.Currency].Delivered - p.Delta) }))) }; break;
            case AdjustmentCommitted adjustment:
                Require(!transaction.AdministrativeEffectCommitted && !Funded(transaction) && !transaction.NeedsReview, "Adjustment already posted or needs review.");
                state = Movement(state, adjustment.Movement, entry.Kind);
                next = CompleteAdministrative(next) with { Evidence = Merge(next.Evidence, adjustment.Movement.Evidence) }; break;
            case CatalogueCommitted catalogue:
                Require(!transaction.AdministrativeEffectCommitted && !Funded(transaction) && !transaction.NeedsReview
                    && state.PinnedTransactions - (JournalState.Pinned(transaction) ? 1 : 0) == 0 && state.CatalogueHash == catalogue.BeforeHash,
                    "Catalogue has unresolved financial work or changed while prepared.");
                Require(!state.Accounts.Any(a => state.Ledgers[a.Key.Ledger].Frozen && state.Balances[a.Key] > 0), "Resolve frozen holdings before catalogue changes.");
                state = Movement(state, catalogue.Movement, entry.Kind) with
                {
                    CatalogueJson = catalogue.AfterJson, CatalogueHash = catalogue.AfterHash,
                    CatalogueHistory = state.CatalogueHistory.SetItem(catalogue.BeforeHash, catalogue.BeforeJson).Remove(catalogue.AfterHash)
                };
                next = CompleteAdministrative(next) with { Evidence = Merge(next.Evidence, catalogue.Movement.Evidence) }; break;
            case DistributionCommitted distribution:
                Require(!transaction.AdministrativeEffectCommitted && !Funded(transaction) && !transaction.NeedsReview, "Distribution already posted or needs review.");
                var distributionDebits = distribution.Movement.Postings.Where(p => p.Delta < 0).ToArray();
                Require(distributionDebits.Length > 0 && distributionDebits.All(p => p.Endpoint.Kind == EndpointKind.Ledger && state.Owner(p.Endpoint) == transaction.Terms.Payer)
                    && Matches(distributionDebits, transaction.Terms.Amounts, -1), "Distribution debit differs from its approved source and amounts.");
                state = Movement(state, distribution.Movement, entry.Kind);
                next = CompleteAdministrative(next) with { Evidence = Merge(next.Evidence, distribution.Movement.Evidence) }; break;
            case LedgerRegistered registered:
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Amounts.Count == 0 && transaction.Terms.Origin.RecordId == registered.Ledger.Id
                    && registered.Ledger.DissolutionApproval == null
                    && !state.Ledgers.ContainsKey(registered.Ledger.Id) && !state.Owners.ContainsKey(registered.Ledger.Owner), "Ledger identity/owner already exists or differs from request.");
                state = state with { Ledgers = state.Ledgers.Add(registered.Ledger.Id, registered.Ledger), Owners = state.Owners.Add(registered.Ledger.Owner, registered.Ledger.Id) };
                next = next with { AdministrativeEffectCommitted = true }; break;
            case CofferChanged changedCoffer:
                var change = changedCoffer.Change; var after = change.After; var before = state.Coffers.GetValueOrDefault(after.Id);
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Amounts.Count == 0 && transaction.Terms.Origin == new FeatureReference("coffer", after.Id)
                    && before == change.Before && (before == null ? after.Revision == 0 && !after.Invalidated : !before.Invalidated && after.Revision == before.Revision + 1
                        && after.Id == before.Id && after.Ledger == before.Ledger && after.Currency == before.Currency), "Coffer basis changed or reservation cannot be reactivated.");
                var updated = state.Coffers.SetItem(after.Id, after); JournalCofferValidation.All(updated.Values, state.Ledgers.ContainsKey);
                state = state with { Coffers = updated }; next = next with { AdministrativeEffectCommitted = true }; break;
            case LedgerStatusChanged status:
                Require(state.Ledgers.TryGetValue(status.LedgerId, out var old), "Unknown ledger.");
                Require(!transaction.AdministrativeEffectCommitted && old.Revision == status.ExpectedRevision
                    && transaction.Terms.Origin.RecordId == status.LedgerId && transaction.Terms.Amounts.Count == 0, "Ledger status version changed.");
                Require(!old.Closed || status.Closed, "Closed ledger cannot be reopened.");
                if (status.Closed) Require(!state.Balances.Any(p => p.Key.Ledger == status.LedgerId && p.Value > 0)
                    && !state.Reserved.Keys.Any(k => k.Ledger == status.LedgerId), "Ledger still holds funds or reservations.");
                state = state with { Ledgers = state.Ledgers.SetItem(old.Id, old with { Frozen = status.Frozen, Closed = status.Closed, Revision = checked(old.Revision + 1) }) };
                next = next with { AdministrativeEffectCommitted = true }; break;
            case LedgerRecoveryRequested recovery:
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Amounts.Count == 0
                    && transaction.Terms.Origin == new FeatureReference("ledger-recovery", recovery.Target)
                    && state.Transactions.ContainsKey(recovery.Target), "Invalid recovery audit reference.");
                next = next with { AdministrativeEffectCommitted = true }; break;
            case EvidenceRecorded recorded:
                next = next with { Evidence = Merge(next.Evidence, [recorded.Evidence]), NeedsReview = transaction.NeedsReview || recorded.Evidence.Outcome == OperationOutcome.Uncertain }; break;
            case InventoryIntentRecorded planned:
                Require(!transaction.NeedsReview && !(transaction.InventoryPlans?.ContainsKey(entry.RequestId) ?? false), "Inventory intent already exists or needs review.");
                var plans = transaction.InventoryPlans ?? ImmutableSortedDictionary<string, JournalInventoryIntent>.Empty.WithComparers(StringComparer.Ordinal);
                next = next with { InventoryPlans = plans.Add(entry.RequestId, new(entry.RequestId, entry.Actor, planned.Input, false)) }; break;
            case InventoryIntentCancelled cancelled:
                var oldPlan = transaction.InventoryPlans?.GetValueOrDefault(cancelled.OperationId);
                Require(oldPlan != null && !oldPlan.Cancelled
                    && !transaction.Evidence.Any(e => e.Id == cancelled.OperationId && e.Outcome == OperationOutcome.Completed), "Inventory intent cannot be cancelled.");
                Require(oldPlan.Input.DebitId != null || transaction.Currencies.Values.All(p => oldPlan.Input.Kind == EvidenceKind.InventoryFunding ? p.Collected == 0 : p.Delivered == 0), "Inventory movement was already settled.");
                next = next with { InventoryPlans = transaction.InventoryPlans!.SetItem(oldPlan.Id, oldPlan with { Cancelled = true }) }; break;
            case ReviewRequired: next = next with { NeedsReview = true }; break;
            case ReviewResolved resolution:
                next = next with { Evidence = Merge(next.Evidence, [resolution.Evidence]), NeedsReview = false };
                Require(next.Evidence.All(p => p.Outcome != OperationOutcome.Uncertain) && next.Operation?.Outcome != OperationOutcome.Uncertain,
                    "Uncertain provider outcomes must be established before clearing review."); break;
            case AttemptRejected: break;
            case DissolutionSettingsChanged settings:
                var configured = state.Ledgers.GetValueOrDefault(settings.Ledger);
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Origin == new FeatureReference("dissolution-settings", settings.Ledger)
                    && configured is { Closed: false, Frozen: false, DissolutionApproval: null } && configured.Revision == settings.ExpectedRevision
                    && configured.Owner.Kind == PartyKind.Faction && configured.Owner == transaction.Terms.Payer,
                    "Dissolution settings do not match the available faction ledger.");
                state = state with { Ledgers = state.Ledgers.SetItem(configured.Id, configured with
                    { DisposalSettings = settings.Settings, Revision = checked(configured.Revision + 1) }) };
                next = CompleteAdministrative(next);
                break;
            case DissolutionApproved approval:
                var approved = state.Ledgers.GetValueOrDefault(approval.Ledger);
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Origin == new FeatureReference("dissolution-approval", approval.Ledger)
                    && approved is { Closed: false, Frozen: false } && approved.Owner.Kind == PartyKind.Faction && approved.Owner == transaction.Terms.Payer,
                    "Dissolution approval does not match an available ledger.");
                state = state with { Ledgers = state.Ledgers.SetItem(approved.Id, approved with
                    { DissolutionApproval = transaction.Id, Revision = checked(approved.Revision + 1) }) };
                next = CompleteAdministrative(next);
                break;
            case DissolutionApprovalReleased release:
                var reopened = state.Ledgers.GetValueOrDefault(release.Ledger);
                Require(!transaction.AdministrativeEffectCommitted && transaction.Terms.Origin == new FeatureReference("dissolution-release", release.Ledger)
                    && reopened is { Closed: false } && reopened.Owner == transaction.Terms.Payer && reopened.DissolutionApproval == release.Approval,
                    "Dissolution release does not match the current approval.");
                state = state with { Ledgers = state.Ledgers.SetItem(reopened.Id, reopened with
                    { DissolutionApproval = null, Revision = checked(reopened.Revision + 1) }) };
                next = CompleteAdministrative(next);
                break;
            case DissolutionPosted disposal:
                state = PostDissolution(state, transaction, disposal);
                next = CompleteAdministrative(next);
                if (JournalDissolutionAdapter.PostedTaxResolution(next) is { } taxResolution)
                    state = state.AddTaxReceivableResolution(taxResolution);
                break;
            case ConditionalDebitPosted debit:
                (state, next) = ApplyConditionalDebit(state, next, debit.DebitId, debit.Movement, debit.Proof, returning: false);
                break;
            case ConditionalDebitReturned returned:
                (state, next) = ApplyConditionalDebit(state, next, returned.DebitId, returned.Movement, returned.Proof, returning: true);
                break;
            default: throw new InvalidOperationException("Unsupported state event.");
        }
        next = Finalize(next, entry.Utc); changed.Add(next.Id); return state.Put(next);
    }

    private static JournalState PostDissolution(JournalState state, TransactionSummary transaction, DissolutionPosted disposal)
    {
        var ledger = state.Ledgers.GetValueOrDefault(disposal.Ledger);
        Require(!transaction.AdministrativeEffectCommitted && !transaction.NeedsReview && ledger is { Closed: false, Frozen: false }
            && ledger.Owner.Kind == PartyKind.Faction && transaction.Terms.Payer == ledger.Owner
            && transaction.Terms.Origin == new FeatureReference("dissolution", ledger.Owner.Id)
            && ledger.DissolutionApproval == disposal.Approval && !state.Reserved.Keys.Any(k => k.Ledger == ledger.Id),
            "Dissolution posting lacks current approval or the ledger still has reservations.");
        if (disposal.Approval == null)
            Require(!state.Coffers.Values.Any(c => c.Ledger == ledger.Id && !c.Invalidated), "Ledger with active assignments requires dissolution approval.");
        foreach (var target in disposal.NewLedgers)
        {
            Require(!state.Ledgers.ContainsKey(target.Id) && !state.Owners.ContainsKey(target.Owner), "Dissolution recipient ledger already exists.");
            state = state with { Ledgers = state.Ledgers.Add(target.Id, target), Owners = state.Owners.Add(target.Owner, target.Id) };
        }
        Require((disposal.Movement == null) == (transaction.Terms.Amounts.Count == 0), "Dissolution movements differ from the approved assessment.");
        if (disposal.Movement is { } movement)
        {
            var outgoing = movement.Postings.Where(p => p.Delta < 0).ToArray();
            Require(outgoing.All(p => p.Endpoint == new Endpoint(EndpointKind.Ledger, ledger.Id))
                && Matches(outgoing, transaction.Terms.Amounts, -1), "Dissolution must distribute the approved source funds.");
            state = Movement(state, movement, transaction.Terms.Kind);
        }
        Require(!state.Balances.Any(p => p.Key.Ledger == ledger.Id && p.Value > 0), "Dissolution would close a funded ledger.");
        var coffers = state.Coffers;
        foreach (var link in coffers.Values.Where(c => c.Ledger == ledger.Id && !c.Invalidated).ToArray())
            coffers = coffers.SetItem(link.Id, link with { Invalidated = true, Location = null, Revision = checked(link.Revision + 1) });
        return state with
        {
            Coffers = coffers,
            Ledgers = state.Ledgers.SetItem(ledger.Id, ledger with { Closed = true, Revision = checked(ledger.Revision + 1) })
        };
    }

    private static (JournalState State, TransactionSummary Transaction) ApplyConditionalDebit(JournalState state,
        TransactionSummary transaction, string id, MoneyMovement? movement, OperationEvidence? proof, bool returning)
    {
        var debit = JournalConditionalDebits.Debit(transaction, id);
        var states = transaction.DebitStates ?? ImmutableSortedDictionary<string, ConditionalDebitState>.Empty.WithComparers(StringComparer.Ordinal);
        var previous = states.GetValueOrDefault(id);
        Require(!transaction.NeedsReview && transaction.Operation != null, "Conditional action is unavailable.");
        if (returning)
            Require(previous is { Returned: null } && debit.Source.Kind == EndpointKind.Inventory
                && transaction.Operation.Outcome == OperationOutcome.NotCompleted, "Return requires a posted debit and a failed action.");
        else Require(previous == null, "Conditional debit already posted.");

        if (debit.Source.Kind == EndpointKind.Ledger)
        {
            Require(proof == null && transaction.Reservation != null && transaction.Reservation.Coins.All(c => c.LedgerId == debit.Source.Id)
                && state.Owner(debit.Source) == debit.Owner && transaction.Operation.Outcome == OperationOutcome.Completed, "Ledger debit lacks its reservation or ownership proof.");
            state = Unreserve(state, transaction);
            transaction = transaction with { Reservation = null, Currencies = Map(transaction, p => p with { Reserved = 0 }) };
        }
        else
        {
            Require(returning || transaction.Operation.Outcome == OperationOutcome.Prepared, "Inventory must be debited before ownership changes.");
            Require(proof != null, "Inventory debit/return lacks provider evidence.");
            transaction = transaction with { Evidence = Merge(transaction.Evidence, [proof]) };
            JournalConditionalDebits.CheckProof(transaction, id, proof, returning ? EvidenceKind.InventoryDelivery : EvidenceKind.InventoryFunding);
        }

        Require((movement == null) == (debit.Amounts.Count == 0), "Movement must match declared debit values.");
        if (movement != null)
        {
            var held = new Endpoint(EndpointKind.Held, transaction.Id);
            var from = returning ? held : debit.Source;
            var to = returning ? debit.Source : held;
            Require((proof == null ? movement.Evidence.IsEmpty : movement.Evidence.Length == 1 && movement.Evidence[0] == proof)
                && Matches(movement.Postings.Where(p => p.Endpoint == from).ToArray(), debit.Amounts, -1)
                && Matches(movement.Postings.Where(p => p.Endpoint == to).ToArray(), debit.Amounts, 1)
                && movement.Postings.Length == debit.Amounts.Count * 2, "Postings differ from the declared source or amount.");
            state = Movement(state, movement, transaction.Terms.Kind);
        }
        var progress = transaction.Currencies;
        foreach (var amount in debit.Amounts)
        {
            var current = progress[amount.Key];
            if (returning)
            {
                Require(current.AvailableHeld >= amount.Value, "Return exceeds funds held.");
                current = current with { Refunded = checked(current.Refunded + amount.Value), RefundedFromHeld = checked(current.RefundedFromHeld + amount.Value) };
            }
            else current = current with { Collected = checked(current.Collected + amount.Value) };
            progress = progress.SetItem(amount.Key, current);
        }
        return (state, transaction with { Currencies = progress, DebitStates = states.SetItem(id,
            returning ? previous! with { Returned = proof } : new(proof, null)) });
    }

    private static JournalState Movement(JournalState state, MoneyMovement movement, JournalTransactionKind kind)
    {
        Require(movement.CatalogueHash == state.CatalogueHash, "Currency catalogue changed while the movement was prepared.");
        foreach (var expected in movement.ExpectedAccounts)
        {
            Require(state.Ledgers.TryGetValue(expected.LedgerId, out var ledger) && ledger.Revision == expected.LedgerRevision && !ledger.Closed,
                "Ledger version changed or is closed.");
            Require(kind == JournalTransactionKind.Adjustment ? ledger.Frozen : !ledger.Frozen,
                kind == JournalTransactionKind.Adjustment ? "Freeze the ledger before explicit correction." : "Ledger is frozen.");
            var key = new AccountKey(expected.LedgerId, expected.Currency);
            var account = state.Accounts.GetValueOrDefault(key) ?? new(expected.LedgerId, expected.Currency, 0, ImmutableSortedDictionary<string, CoinState>.Empty.WithComparers(StringComparer.Ordinal));
            Require(account.Revision == expected.CurrencyRevision, "Currency account version changed.");
            var coins = account.Coins; long value = state.Balances.GetValueOrDefault(key); var groups = state.Groups;
            foreach (var change in movement.Coins.Where(c => c.LedgerId == expected.LedgerId && c.Currency == expected.Currency))
            {
                Require(coins.GetValueOrDefault(change.GroupId) == change.Before, "Coin before-image changed.");
                long reserved = state.Reserved.GetValueOrDefault(new(expected.LedgerId, expected.Currency, change.GroupId));
                Require((change.After?.Quantity ?? 0) >= reserved, "Movement would consume another reservation.");
                if (reserved > 0) Require(change.Before != null && change.After != null && change.Before.UnitValue == change.After.UnitValue
                    && change.Before.Template == change.After.Template && change.Before.EntryId == change.After.EntryId, "Reserved identity cannot be changed.");
                if (change.After == null) { coins = coins.Remove(change.GroupId); groups = groups.Remove((expected.LedgerId, change.GroupId)); }
                else
                {
                    Require(!groups.TryGetValue((expected.LedgerId, change.GroupId), out var existingCurrency) || existingCurrency == expected.Currency,
                        "Coin group ID already belongs to another currency.");
                    coins = coins.SetItem(change.GroupId, change.After); groups = groups.SetItem((expected.LedgerId, change.GroupId), expected.Currency);
                }
                value = checked(value - (change.Before == null ? 0 : checked(change.Before.Quantity * change.Before.UnitValue))
                    + (change.After == null ? 0 : checked(change.After.Quantity * change.After.UnitValue)));
            }
            Require(value is >= 0 and <= CurrencyMath.MaxValue, "Account value exceeds its safeguard.");
            state = state with { Accounts = state.Accounts.SetItem(key, account with { Revision = checked(account.Revision + 1), Coins = coins }),
                Balances = state.Balances.SetItem(key, value), Groups = groups };
        }
        return state;
    }

    private static JournalState Cancel(JournalState state, TransactionSummary transaction, string reason, JournalEvent entry, HashSet<string> changed)
    {
        Require(!Funded(transaction) && transaction.DebitStates?.Count is null or 0 && !transaction.AdministrativeEffectCommitted && !transaction.NeedsReview && SafeNotCompleted(transaction),
            "Committed or uncertain action cannot be cancelled/waived; use an explicit correction.");
        if (entry.Payload is ChargeWaived) Require(transaction.Terms.Kind == JournalTransactionKind.Charge, "Only charges may be waived.");
        if (transaction.Reservation != null) state = Unreserve(state, transaction);
        if (transaction.Terms.Kind == JournalTransactionKind.Refund) state = ChangeRefundClaim(state, transaction, entry.Sequence, entry.Utc, false, false, changed);
        var next = transaction with { Reservation = null, Currencies = Map(transaction, p => p with { Reserved = 0 }), Cancelled = true,
            CancellationReason = reason, FinalizedUtc = entry.Utc };
        changed.Add(next.Id); return state.Put(next);
    }
    private static JournalState Unreserve(JournalState state, TransactionSummary transaction)
    {
        var index = state.Reserved;
        foreach (var coin in transaction.Reservation!.Coins)
        {
            var key = new GroupKey(coin.LedgerId, coin.Currency, coin.GroupId); long remaining = checked(index[key] - coin.Quantity);
            Require(remaining >= 0, "Reservation index is inconsistent."); index = remaining == 0 ? index.Remove(key) : index.SetItem(key, remaining);
        }
        return state with { Reserved = index };
    }
    private static JournalState ChangeRefundClaim(JournalState state, TransactionSummary refund, long sequence, DateTimeOffset utc, bool opening, bool funding, HashSet<string> changed)
    {
        Require(state.Transactions.TryGetValue(refund.Terms.OriginalTransactionId!, out var original) && original.Id != refund.Id && original.FundingSource != null,
            "Original funded payment is missing.");
        if (opening || funding)
            Require(!original.NeedsReview && original.Evidence.All(e => e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)
                && (original.Operation == null || original.Operation.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted),
                "Original payment outcome must be established before refunding.");
        var fundingOwner = original.FundingSource.Kind == EndpointKind.Held ? original.Terms.Payer : state.Owner(original.FundingSource);
        Require(refund.Terms.Payer == original.Terms.Payee && refund.Terms.Payee == fundingOwner, "Refund must return to its actual funding party.");
        bool held = refund.Terms.RefundSource == RefundSource.HeldFunds; var amounts = original.Currencies;
        foreach (var assessment in refund.Terms.Amounts)
        {
            Require(amounts.TryGetValue(assessment.Key, out var p) && p.Collected > 0, "Original payment was not funded in this currency.");
            long amount = assessment.Value;
            if (opening)
            {
                Require(amount <= (held ? p.AvailableHeld : checked(p.Delivered - (p.Refunded - p.RefundedFromHeld) - p.PendingRecipientRefunds)), "Refund exceeds its remaining source budget.");
                p = held ? p with { PendingHeldRefunds = checked(p.PendingHeldRefunds + amount) } : p with { PendingRecipientRefunds = checked(p.PendingRecipientRefunds + amount) };
            }
            else
            {
                Require(amount <= (held ? p.PendingHeldRefunds : p.PendingRecipientRefunds), "Refund claim was not reserved.");
                p = held ? p with { PendingHeldRefunds = p.PendingHeldRefunds - amount } : p with { PendingRecipientRefunds = p.PendingRecipientRefunds - amount };
                if (funding) p = p with { Refunded = checked(p.Refunded + amount), RefundedFromHeld = checked(p.RefundedFromHeld + (held ? amount : 0)) };
            }
            amounts = amounts.SetItem(assessment.Key, p);
        }
        var next = original with { Currencies = amounts, Revision = checked(original.Revision + 1), LastSequence = sequence, FinalizedUtc = null };
        changed.Add(next.Id); return state.Put(Finalize(next, utc));
    }
    private static bool Funded(TransactionSummary transaction) => transaction.Currencies.Values.Any(p => p.Collected > 0);
    private static bool SafeNotCompleted(TransactionSummary transaction) => transaction.Operation == null || transaction.Operation.Outcome == OperationOutcome.NotCompleted;
    private static bool Matches(MoneyPosting[] postings, ImmutableSortedDictionary<string, long> amounts, int sign)
        => postings.Length == amounts.Count && postings.All(p => amounts.TryGetValue(p.Currency, out long amount) && p.Delta == checked(sign * amount));
    private static ImmutableSortedDictionary<string, CurrencyProgress> Map(TransactionSummary t, Func<CurrencyProgress, CurrencyProgress> change)
        => t.Currencies.ToImmutableSortedDictionary(p => p.Key, p => change(p.Value), StringComparer.Ordinal);
    private static ImmutableArray<OperationEvidence> Merge(ImmutableArray<OperationEvidence> current, ImmutableArray<OperationEvidence> incoming)
    {
        foreach (var evidence in incoming)
        {
            int index = -1; for (int i = 0; i < current.Length; i++) if (current[i].Id == evidence.Id) { index = i; break; }
            if (index < 0) current = current.Add(evidence);
            else { Require(current[index].Kind == evidence.Kind && current[index].Origin == evidence.Origin && current[index].RequestId == evidence.RequestId,
                "Evidence identity was reused for another operation.");
                Require(current[index].Outcome is OperationOutcome.Prepared or OperationOutcome.Uncertain || current[index] == evidence,
                    "Established provider evidence cannot be rewritten; use an explicit correction.");
                current = current.SetItem(index, evidence); }
        }
        return current;
    }
    private static TransactionSummary CompleteAdministrative(TransactionSummary t) => t with { AdministrativeEffectCommitted = true, Currencies = Map(t, p => p with { Collected = p.Assessed, Delivered = p.Assessed }) };
    private static TransactionSummary Finalize(TransactionSummary t, DateTimeOffset utc)
    {
        bool terminal = !t.NeedsReview && t.Reservation == null && t.Evidence.All(e => e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)
            && (t.InventoryPlans == null || t.InventoryPlans.Values.All(p => p.Cancelled || t.Evidence.Any(e => e.Id == p.Id && e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)))
            && (t.Terms.Debits != null ? JournalConditionalDebits.Terminal(t) : t.Currencies.Values.All(p => p.Collected == p.Assessed && p.AvailableHeld == 0 && p.PendingHeldRefunds == 0 && p.PendingRecipientRefunds == 0))
            && (t.Terms.Kind != JournalTransactionKind.ConditionalPayment || t.Operation?.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted);
        if (t.Terms.Kind is JournalTransactionKind.Adjustment or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution or JournalTransactionKind.LedgerAdministration)
            terminal &= t.AdministrativeEffectCommitted;
        return t with { FinalizedUtc = terminal ? utc : null };
    }
}
