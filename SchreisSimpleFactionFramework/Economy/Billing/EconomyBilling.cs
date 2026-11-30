using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class EconomyService
{
    private long billingNotBefore;
    private bool advancingBilling;
    internal BillingProgress? PendingBilling => factions.PendingBilling;
    internal bool BillingMayAdvance => PendingCutoff?.Paused != true && PendingBilling?.Paused != true && Stopwatch.GetTimestamp() >= billingNotBefore;

    internal bool ProcessTaxCollections(ParcelService parcels, long day, bool forceFactionTax = false, double? effectiveDay = null,
        bool deferFinancialState = false)
    {
        Ready();
        if (advancingBilling || !BillingMayAdvance) return false;
        advancingBilling = true;
        bool attemptedBatch = false;
        try
        {
            if (PendingBilling == null) SynchronizeTaxCharges(parcels, day);
            var previous = Data();
            var next = previous.Copy();
            if (next.Billing == null)
            {
                next.Billing = PrepareBilling(parcels, day, forceFactionTax, effectiveDay ?? day, next);
                if (next.Billing == null) return true;
            }
            var run = next.Billing;
            if (run.Phase == BillingPhase.FinancialState)
            {
                if (!deferFinancialState) FinishBilling(parcels, effectiveDay ?? day);
                return true;
            }
            int attempts = 0;
            while (attempts < config.BillingBatchAttempts && run.Phase != BillingPhase.FinancialState)
            {
                if (AdvanceBillingPhase(parcels, next, run)) continue;
                attempts++;
                attemptedBatch = true;
                run.Attempts = checked(run.Attempts + 1);
                if (run.Phase == BillingPhase.HeldCredits)
                    StageHeldCredit(next, run, run.Held[run.Cursor++]);
                else
                {
                    var bill = run.CurrentBills[run.Cursor++];
                    if (next.TaxPayments.Any(p => p.CycleId == bill.CycleId)) continue;
                    var scope = Scope(bill);
                    if (run.Blocked.Contains(scope) || bill.Upkeep && run.UpkeepBlocked.Contains(bill.PayerId)) continue;
                    if (!CurrentBillingTerms(parcels, run.Day, bill))
                        throw new RecoveryRequiredException("A queued bill changed during billing. Administrator review required: " + bill.CycleId);
                    var outcome = StageBill(next, bill);
                    if (outcome is TaxRetryOutcome failed)
                    {
                        run.Blocked.Add(scope);
                        if (bill.Upkeep) run.UpkeepBlocked.Add(bill.PayerId);
                        run.Retries.RemoveAll(r => r.Cycle == bill.CycleId);
                        run.Retries.Add(new(bill.CycleId, bill.CreditorId, failed));
                    }
                    else run.PassProgressed = true;
                }
            }
            // Finishing a phase takes no additional money attempts. In particular a 32nd/final
            // bill may complete this cutoff without an otherwise empty extra batch.
            while (run.Phase != BillingPhase.FinancialState && AdvanceBillingPhase(parcels, next, run)) { }
            if (run.Phase == BillingPhase.FinancialState)
            {
                var funded = next.TaxPayments.Select(p => p.CycleId).ToHashSet();
                var held = next.TaxPayments.Where(p => p.Held).Select(p => p.CycleId).ToHashSet();
                next.RecordTaxRetries(run.Retries.Where(r => held.Contains(r.Cycle) || !funded.Contains(r.Cycle))
                    .Select(r => (r.Cycle, r.Creditor, r.Outcome)), run.Day);
                if (!run.DeliveryOnly)
                {
                    next.TaxCollectionThroughOrder = Math.Max(run.ParcelIssuance, next.TaxCollectionThroughOrder);
                    next.MembershipTaxCollectionThroughOrder = Math.Max(run.MembershipIssuance, next.MembershipTaxCollectionThroughOrder);
                    next.LastTaxCollectionDay = Math.Max(run.Day, next.LastTaxCollectionDay ?? run.Day);
                }
            }
            Require(transactions.CommitBilling(next, previous));
            Notify();
            if (run.Phase == BillingPhase.FinancialState && !deferFinancialState) FinishBilling(parcels, effectiveDay ?? day);
            return run.Phase == BillingPhase.FinancialState;
        }
        finally
        {
            // Start the interval after the batch, including a rejected save, rather than before
            // its potentially expensive validation/serialization. Never sleep on the server thread.
            if (attemptedBatch) billingNotBefore = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * (config.BillingBatchIntervalMilliseconds / 1000d));
            advancingBilling = false;
        }
    }

    private BillingProgress? PrepareBilling(ParcelService parcels, long day, bool force, double effectiveDay, EconomyWorldData data)
    {
        bool daily = data.LastTaxCollectionDay == null || day > data.LastTaxCollectionDay;
        long issued = parcels.TaxIssuanceCount, membership = factions.MembershipTaxIssuance;
        bool collect = daily || force || issued > data.TaxCollectionThroughOrder || membership > data.MembershipTaxCollectionThroughOrder;
        if (!collect) return null;
        if (data.TaxReceivableResolutions.Count != 0) parcels.CheckDissolvedTaxEvidence(data.TaxReceivableResolutions.Values);
        var bills = factions.PayableMembershipTaxes(day)
            .Concat(parcels.PayableTaxes(day, data.TaxPayments.Where(p => p.IsParcelCharge).ToArray()))
            .OrderByDescending(b => b.Membership).ThenBy(b => b.IssuanceOrder).ToArray();
        var newGroups = bills.Where(b => b.IssuanceOrder > (b.Membership ? data.MembershipTaxCollectionThroughOrder : data.TaxCollectionThroughOrder))
            .Select(Scope).ToHashSet();
        var fees = factions.OutstandingUpkeep().Where(b => b.DueDay <= day
            && factions.ParcelOwnerRecord(b.FactionId) is { RemovalPending: false }).Select(UpkeepBill).ToList();
        var players = bills.Where(b => b.PayerKind != "faction" && (daily || force || newGroups.Contains(Scope(b)))).ToList();
        var factionBills = bills.Where(b => b.PayerKind == "faction").ToList();
        var held = daily || force ? data.TaxPayments.Where(p => p.Held).Select(p => p.CycleId).ToList() : [];
        if (players.Count == 0 && factionBills.Count == 0 && fees.Count == 0 && held.Count == 0
            && issued <= data.TaxCollectionThroughOrder && membership <= data.MembershipTaxCollectionThroughOrder) return null;
        return new()
        {
            Day = day, EffectiveDay = effectiveDay, ParcelIssuance = issued, MembershipIssuance = membership,
            Held = held,
            Players = players, Factions = factionBills, Upkeep = fees,
            Scopes = players.Concat(factionBills).Concat(fees).Select(Scope).Distinct().ToList(),
            ParcelIds = parcels.BillingParcelIds(bills.Select(b => b.CycleId)),
            FactionIds = factions.BillingFactionIds(bills.Concat(fees))
        };
    }

    private bool AdvanceBillingPhase(ParcelService parcels, EconomyWorldData data, BillingProgress run)
        => run.AdvancePhase(id => data.TaxPayments.Any(p => p.CycleId == id),
            () => parcels.PayableTaxes(run.Day, data.TaxPayments.Where(p => p.IsParcelCharge).ToArray(), includePendingCreditors: true)
                .Where(b => b.PayerKind == "faction").Select(b => b.PayerId).Distinct().ToList());

    private bool CurrentBillingTerms(ParcelService parcels, long day, ParcelTaxCollectionBill bill)
        => bill.Upkeep ? factions.OutstandingUpkeep().Where(b => b.DueDay <= day).Select(UpkeepBill).Contains(bill)
            : (bill.Membership ? factions.CurrentMembershipTaxBill(bill.CycleId, day) : parcels.CurrentTaxCollectionBill(bill.CycleId, day)) == bill;

    private static BillingScope Scope(ParcelTaxCollectionBill bill) => new(bill.PayerKind, bill.PayerId, bill.Currency);

    private TaxRetryOutcome? StageBill(EconomyWorldData data, ParcelTaxCollectionBill bill)
    {
        if (PendingTaxInventory(bill.CycleId)) return TaxRetryOutcome.InventoryRecoveryPending;
        var payer = data.Ledgers.SingleOrDefault(l => l.OwnerKind == bill.PayerKind && l.OwnerId == bill.PayerId);
        if (payer == null) return TaxRetryOutcome.PayerLedgerMissing;
        if ((payer.Currencies.SingleOrDefault(c => c.Tag == bill.Currency)?.Value ?? 0) < bill.Amount) return TaxRetryOutcome.InsufficientFunds;
        // Save only the affected ledger before-images for this bill, not the entire register.
        var before = new EconomyWorldData { Ledgers = data.Ledgers.Where(l => l.Id == payer.Id
            || l.OwnerId == bill.CreditorId && l.OwnerKind == (bill.CreditorId == "server" ? "server" : "faction")).Select(Copy).ToList() };
        var changedPayer = Copy(payer);
        try { Movable(changedPayer); TakeValue(changedPayer, bill.Currency, bill.Amount); }
        catch (InvalidOperationException) { return TaxRetryOutcome.PayerLedgerUnavailable; }
        data.Ledgers[data.Ledgers.IndexOf(payer)] = changedPayer;
        var payment = new EconomyTaxPayment(bill.CycleId, payer.Id, bill.CreditorId, bill.Currency, bill.Amount) { Membership = bill.Membership, Upkeep = bill.Upkeep };
        if (TryCreditTax(data, payment) is string destination)
            payment = payment with { DestinationLedgerId = destination, DeliveryTransactionId = payment.FundingId };
        data.TaxPayments.Add(payment);
        var after = new EconomyWorldData { Transactions = data.Transactions,
            Ledgers = data.Ledgers.Where(l => l.Id == payer.Id || l.Id == payment.DestinationLedgerId).ToList() };
        TransactionService.StageTaxFunding(before, after, payment, "server", DescribeTaxPayment(payment));
        return null;
    }

    private void StageHeldCredit(EconomyWorldData data, BillingProgress run, string bill)
    {
        int index = data.TaxPayments.FindIndex(p => p.CycleId == bill && p.Held);
        if (index < 0) return;
        var payment = data.TaxPayments[index];
        try { RequireTaxFundingVerified(payment); }
        catch (InvalidOperationException) { run.Retries.Add(new(bill, payment.CreditorId, TaxRetryOutcome.InventoryRecoveryPending)); return; }
        var before = new EconomyWorldData { Ledgers = data.Ledgers.Where(l => l.OwnerId == payment.CreditorId
            && l.OwnerKind == (payment.CreditorId == "server" ? "server" : "faction")).Select(Copy).ToList() };
        if (TryCreditTax(data, payment) is not string destination)
        { run.Retries.Add(new(bill, payment.CreditorId, TaxRetryOutcome.CreditorLedgerUnavailable)); return; }
        var after = new EconomyWorldData { Transactions = data.Transactions, Ledgers = data.Ledgers.Where(l => l.Id == destination).ToList() };
        TransactionService.StageTaxDelivery(before, after, payment, destination);
        data.TaxPayments[index] = payment with { DestinationLedgerId = destination, DeliveryTransactionId = payment.FundingId };
    }

    internal void FinishBilling(ParcelService parcels, double effectiveDay)
    {
        if (PendingBilling is { Phase: not BillingPhase.FinancialState }) throw new InvalidOperationException("Billing collection is unfinished.");
        var run = PendingBilling;
        factions.ApplyInfluenceFinancialState(OutstandingFactionTaxes(parcels, run?.Day ?? (long)Math.Floor(effectiveDay)), run?.EffectiveDay ?? effectiveDay);
        if (run == null) return;
        var previous = Data(); var next = previous.Copy(); next.Billing = null;
        Require(transactions.CommitBilling(next, previous));
        Notify();
    }

    private BillingProgress? BillingPriorityRun() => PendingBilling ?? (PendingCutoff is { } cutoff && TaxParcels != null
        ? PrepareBilling(TaxParcels, cutoff.Day, true, cutoff.Day, Data()) : null);

    private void RequireBillingBillPriority(ParcelTaxCollectionBill bill, EconomyLedger? source = null)
    {
        if (BillingPriorityRun() is not { } run) return;
        var paid = factions.TaxPaymentsSnapshot().Select(p => p.CycleId).ToHashSet();
        var candidates = run.Players.Concat(run.Factions).Concat(run.Upkeep).Where(b => !paid.Contains(b.CycleId) && b.CycleId != bill.CycleId);
        bool Earlier(ParcelTaxCollectionBill b) => b.Upkeep != bill.Upkeep ? !b.Upkeep
            : b.Membership != bill.Membership ? b.Membership : b.IssuanceOrder < bill.IssuanceOrder;
        if (candidates.Any(b => b.PayerKind == bill.PayerKind && b.PayerId == bill.PayerId
            && (bill.Upkeep || b.Currency == bill.Currency) && Earlier(b))
            || source != null && (source.OwnerKind != bill.PayerKind || source.OwnerId != bill.PayerId)
                && candidates.Any(b => b.PayerKind == source.OwnerKind && b.PayerId == source.OwnerId && b.Currency == bill.Currency))
            throw new InvalidOperationException(TransactionService.BillingMessage(run) + " Earlier obligations must be settled first.");
    }

    public FactionOperationResult BillingControl(Caller caller, string action)
    {
        try
        {
            Ready();
            if (action == "status") return FactionOperationResult.Success(PendingBilling is { } run
                ? TransactionService.BillingMessage(run) : PendingCutoff is { } cutoff
                    ? $"Billing day {cutoff.Day}: preparing the next batch" + (cutoff.Paused ? " (administrator paused)." : ". Retry after billing completes.")
                    : "No billing batch is pending.");
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
            if (action is not ("pause" or "resume")) throw new InvalidOperationException("Use /ledger billing status|pause|resume.");
            var next = Data();
            if (next.Billing == null && next.TaxCutoff == null) return FactionOperationResult.Success("No billing batch is pending.");
            if (next.Billing != null) next.Billing.Paused = action == "pause";
            if (next.TaxCutoff != null) next.TaxCutoff = next.TaxCutoff with { Paused = action == "pause" };
            var result = Commit(next, "billing-" + action, Actor(caller), [], "Administrator billing control.");
            if (result.Succeeded && action == "resume") billingNotBefore = 0;
            return result;
        }
        catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
    }
}
