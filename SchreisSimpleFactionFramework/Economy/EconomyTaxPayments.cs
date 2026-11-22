using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed partial record EconomyTaxPayment(string CycleId, string? PayerLedgerId, string CreditorId, string Currency, long Amount,
    string? DestinationLedgerId = null, string? DeliveryTransactionId = null)
{
    public bool Membership { get; init; }
    public bool Upkeep { get; init; }
    internal bool IsParcelCharge => !Membership && !Upkeep;
    public string? InventoryPayerUid { get; init; }
    public string? FundingTransactionId { get; init; }
    public string? ChargeTransactionId { get; init; }
    internal string FundingId => ChargeTransactionId ?? FundingTransactionId ?? CycleId;
    public TaxPaymentResolution? Resolution { get; init; }
    internal bool Held => DeliveryTransactionId == null && Resolution == null;
}

internal sealed record ParcelTaxCollectionBill(string CycleId, long IssuanceOrder, string PayerKind, string PayerId,
    string CreditorId, string Currency, long Amount, bool Membership = false, bool Upkeep = false);

public sealed partial class EconomyWorldData
{
    public List<EconomyTaxPayment> TaxPayments { get; set; } = new();
    public long? LastTaxCollectionDay { get; set; }
    public long TaxCollectionThroughOrder { get; set; }
    public long MembershipTaxCollectionThroughOrder { get; set; }

    private void ValidateTaxPayments()
    {
        ValidateTaxRetries();
        ValidateTaxReceivableResolutions();
        if (TaxPayments == null || LastTaxCollectionDay < 0 || TaxCollectionThroughOrder < 0 || MembershipTaxCollectionThroughOrder < 0
            || TaxCutoff is { } cutoff && (cutoff.Day < 0 || !double.IsFinite(cutoff.Through) || cutoff.Day > cutoff.Through))
            throw new InvalidOperationException("Invalid saved tax collection state.");
        if (TaxPayments.Count == 0)
        {
            if (TransactionEvidence.Any(t => t.Tax != null))
                throw new InvalidOperationException("A tax transaction is missing its bill payment record.");
            return;
        }
        var seen = new HashSet<string>();
        var fundingIds = new HashSet<string>();
        var deliveries = new HashSet<string>();
        var ledgers = Ledgers.ToDictionary(l => l.Id);
        var transactions = TransactionEvidence.ToDictionary(t => t.Id);
        foreach (var payment in TaxPayments)
        {
            if (payment == null || !ParcelTaxData.IsId(payment.CycleId) || !seen.Add(payment.CycleId)
                || payment.Upkeep && (payment.Membership || payment.CreditorId != "server" || payment.PayerLedgerId == null)
                || (payment.CreditorId != "server" && !ParcelTaxData.IsId(payment.CreditorId)) || !CurrencyCatalogue.IsId(payment.Currency)
                || payment.Amount is < 1 or > CurrencyMath.MaxValue || !ParcelTaxData.IsId(payment.FundingId) || !fundingIds.Add(payment.FundingId)
                || !transactions.TryGetValue(payment.FundingId, out var funding) || funding.Operation != "tax-collected"
                || (payment.DestinationLedgerId == null) != (payment.DeliveryTransactionId == null))
                throw new InvalidOperationException("Invalid parcel tax payment evidence.");

            bool immediate = payment.DeliveryTransactionId == payment.FundingId;
            if (funding.Tax != null)
                TransactionService.ValidateTaxFunding(funding, payment);
            if (payment.PayerLedgerId is string payerId)
            {
                long debit = immediate && payment.DestinationLedgerId == payerId ? 0 : -payment.Amount;
                if (payment.InventoryPayerUid != null || payment.FundingTransactionId != null || payment.ChargeTransactionId != null
                    || !ledgers.ContainsKey(payerId) || !funding.LedgerIds.Contains(payerId)
                    || TaxLedgerChange(funding, payerId, payment.Currency) != debit)
                    throw new InvalidOperationException("Tax funding does not match its ledger debit.");
            }
            else if (string.IsNullOrWhiteSpace(payment.InventoryPayerUid) || payment.InventoryPayerUid != funding.Actor
                || !ParcelTaxData.IsId(payment.FundingTransactionId) || payment.FundingTransactionId == payment.CycleId
                || payment.ChargeTransactionId != null && payment.ChargeTransactionId != payment.CycleId)
                throw new InvalidOperationException("Invalid inventory funding evidence for parcel tax.");
            if (payment.Resolution != null)
            {
                ValidateTaxResolution(payment, ledgers, transactions, deliveries);
                continue;
            }
            if (payment.Held) continue;

            if (!ParcelTaxData.IsId(payment.DeliveryTransactionId) || !deliveries.Add(payment.DeliveryTransactionId!)
                || !ParcelTaxData.IsId(payment.DestinationLedgerId) || !ledgers.TryGetValue(payment.DestinationLedgerId!, out var destination)
                || destination.OwnerKind != (payment.CreditorId == "server" ? "server" : "faction") || destination.OwnerId != payment.CreditorId
                || !transactions.TryGetValue(payment.DeliveryTransactionId!, out var delivery)
                || delivery.Operation != (immediate ? "tax-collected" : "tax-delivered") || !delivery.LedgerIds.Contains(destination.Id)
                || TaxLedgerChange(delivery, destination.Id, payment.Currency) != (immediate && destination.Id == payment.PayerLedgerId ? 0 : payment.Amount))
                throw new InvalidOperationException("Tax delivery does not match its creditor ledger credit.");
        }
        if (TransactionEvidence.Any(t => t.Tax != null && !fundingIds.Contains(t.Id) && !deliveries.Contains(t.Id)))
            throw new InvalidOperationException("A tax transaction is missing its bill payment record.");
    }

    private static long TaxLedgerChange(EconomyTransaction transaction, string ledger, string currency)
        => transaction.ArchivedDeltas != null
            ? transaction.ArchivedDeltas.Where(c => c.LedgerId == ledger && c.Currency == currency).Sum(c => c.Amount)
            : transaction.Changes.Where(c => c.LedgerId == ledger && c.Currency == currency)
                .Sum(c => checked(c.After * c.UnitValue - c.Before * c.BeforeUnitValue));
}

public sealed partial class EconomyService
{
    internal void ProcessTaxCollections(ParcelService parcels, long day, bool forceFactionTax = false)
    {
        Ready();
        SynchronizeTaxCharges(parcels, day);
        var initial = Data();
        bool daily = initial.LastTaxCollectionDay == null || day > initial.LastTaxCollectionDay;
        long issued = parcels.TaxIssuanceCount;
        long membershipIssued = factions.MembershipTaxIssuance;
        if (!daily && !forceFactionTax && issued <= initial.TaxCollectionThroughOrder
            && membershipIssued <= initial.MembershipTaxCollectionThroughOrder) return;
        if (initial.TaxReceivableResolutions.Count != 0)
            parcels.CheckDissolvedTaxEvidence(initial.TaxReceivableResolutions.Values);
        var bills = factions.PayableMembershipTaxes(day)
            .Concat(parcels.PayableTaxes(day, initial.TaxPayments.Where(p => p.IsParcelCharge).ToArray())).ToArray();
        bool held = initial.TaxPayments.Any(p => p.Held);
        if (bills.Length == 0 && !held && issued <= initial.TaxCollectionThroughOrder
            && membershipIssued <= initial.MembershipTaxCollectionThroughOrder) return;
        var attempts = (daily || forceFactionTax) && held ? DeliverHeldTaxPayments() : new();
        var newGroups = bills.Where(b => b.IssuanceOrder > (b.Membership ? initial.MembershipTaxCollectionThroughOrder : initial.TaxCollectionThroughOrder))
            .Select(PayerCurrency).ToHashSet();
        var ordered = bills.OrderByDescending(b => b.Membership).ThenBy(b => b.IssuanceOrder).ToArray();
        var payerBills = ordered.Where(b => b.PayerKind != "faction").ToArray();
        var factionBills = ordered.Where(b => b.PayerKind == "faction").ToArray();
        CollectPass(payerBills, daily, out _);
        // A faction's payment can fund its creditor's bill in this cutoff. Retry only while a pass settles a bill.
        while (CollectPass(factionBills, true, out var remaining)) factionBills = remaining;

        bool CollectPass(ParcelTaxCollectionBill[] pass, bool allGroups, out ParcelTaxCollectionBill[] remaining)
        {
            var blocked = new HashSet<(string Kind, string Owner, string Currency)>();
            var retry = new List<ParcelTaxCollectionBill>();
            bool progressed = false;
            foreach (var bill in pass)
            {
                var group = PayerCurrency(bill);
                if (blocked.Contains(group) || !allGroups && !newGroups.Contains(group))
                { retry.Add(bill); continue; }
                if ((bill.Membership ? factions.CurrentMembershipTaxBill(bill.CycleId, day) : parcels.CurrentTaxCollectionBill(bill.CycleId, day)) != bill)
                { blocked.Add(group); continue; }
                if (TryFundTax(bill) is TaxRetryOutcome outcome)
                {
                    blocked.Add(group);
                    retry.Add(bill);
                    if (!attempts.Contains((bill.CycleId, bill.CreditorId, outcome)))
                        attempts.Add((bill.CycleId, bill.CreditorId, outcome));
                }
                else progressed = true;
            }
            remaining = retry.ToArray();
            return progressed;
        }

        var next = Data();
        var funded = next.TaxPayments.Select(p => p.CycleId).ToHashSet();
        // Only retain collection deferrals that survive the entire payment pass.
        var heldCycles = next.TaxPayments.Where(p => p.Held).Select(p => p.CycleId).ToHashSet();
        next.RecordTaxRetries(attempts.Where(a => heldCycles.Contains(a.Cycle) || !funded.Contains(a.Cycle)), day);
        next.TaxCollectionThroughOrder = Math.Max(issued, next.TaxCollectionThroughOrder);
        next.MembershipTaxCollectionThroughOrder = Math.Max(membershipIssued, next.MembershipTaxCollectionThroughOrder);
        if (daily) next.LastTaxCollectionDay = day;
        Require(Commit(next, "tax-collection-checked", "server", Array.Empty<string>(), $"In-game day {day}, through issuance {issued}."));
    }

    private static (string Kind, string Owner, string Currency) PayerCurrency(ParcelTaxCollectionBill bill)
        => (bill.PayerKind, bill.PayerId, bill.Currency);

    private TaxRetryOutcome? TryFundTax(ParcelTaxCollectionBill bill)
    {
        var next = Data();
        if (next.TaxPayments.Any(p => p.CycleId == bill.CycleId)) return null;
        if (PendingTaxInventory(bill.CycleId)) return TaxRetryOutcome.InventoryRecoveryPending;
        var payer = next.Ledgers.SingleOrDefault(l => l.OwnerKind == bill.PayerKind && l.OwnerId == bill.PayerId);
        if (payer == null) return TaxRetryOutcome.PayerLedgerMissing;
        if ((payer.Currencies.SingleOrDefault(c => c.Tag == bill.Currency)?.Value ?? 0) < bill.Amount)
            return TaxRetryOutcome.InsufficientFunds;
        try
        {
            Movable(payer);
            TakeValue(payer, bill.Currency, bill.Amount);
        }
        catch (InvalidOperationException) { return TaxRetryOutcome.PayerLedgerUnavailable; }

        Require(FundTax(next, new(bill.CycleId, payer.Id, bill.CreditorId, bill.Currency, bill.Amount) { Membership = bill.Membership, Upkeep = bill.Upkeep }, "server"));
        return null;
    }

    private bool PendingTaxInventory(string billId)
        => !currency.Journal.IsAvailable || currency.Journal.Transactions.Any(t => t.Kind == "economy" && t.Cost != null
            && t.ReferenceId == billId && t.State is "prepared" or "review");

    internal void RequireTaxPaymentAvailable(string billId)
    {
        Ready();
        RequireTaxInventoryResolved(billId);
        if (TaxParcels != null) SynchronizeTaxCharges(TaxParcels, (long)Math.Floor(api.World.Calendar.TotalDays));
    }

    internal void RequireTaxInventoryResolved(string billId)
    {
        if (PendingTaxInventory(billId))
            throw new RecoveryRequiredException("Resolve the bill's inventory payment journal before changing its balance.");
    }

    internal FactionOperationResult PayTaxFromLedger(Vintagestory.API.Common.Caller caller, string ledgerId,
        ParcelTaxCollectionBill bill, Action revalidate)
    {
        RequireTaxPaymentAvailable(bill.CycleId);
        var ledger = Resolve(caller, ledgerId, EconomyRight.Pay);
        revalidate();
        var next = Data();
        if (next.TaxPayments.Any(p => p.CycleId == bill.CycleId)) throw new InvalidOperationException("This bill is already funded.");
        var payer = next.Ledgers.Single(l => l.Id == ledger.Id);
        RequireFactionAvailable(payer, EconomyRight.Pay, true);
        Authorize(caller, payer, EconomyRight.Pay);
        Movable(payer);
        TakeValue(payer, bill.Currency, bill.Amount);
        return FundTax(next, new(bill.CycleId, ledger.Id, bill.CreditorId, bill.Currency, bill.Amount) { Membership = bill.Membership, Upkeep = bill.Upkeep }, Actor(caller));
    }

    internal FactionOperationResult PayTaxFromInventory(ParcelTaxCollectionBill bill, string playerUid, string transactionId)
    {
        Ready();
        var journal = currency.Journal.Transactions.SingleOrDefault(t => t.Id == transactionId);
        if (journal == null || journal.Kind != "economy" || journal.ActionId != bill.CycleId || journal.State != "prepared"
            || journal.ReferenceId != bill.CycleId || journal.PayerUid != playerUid
            || journal.Cost?.CurrencyId != bill.Currency || journal.Cost.BaseUnits != bill.Amount)
            return FactionOperationResult.Error("Inventory payment does not match the prepared tax journal.");
        var next = Data();
        if (next.TaxPayments.Any(p => p.CycleId == bill.CycleId)) return FactionOperationResult.Error("This bill is already funded.");
        return FundTax(next, new(bill.CycleId, null, bill.CreditorId, bill.Currency, bill.Amount)
        {
            InventoryPayerUid = playerUid,
            Membership = bill.Membership,
            FundingTransactionId = transactionId,
            ChargeTransactionId = bill.CycleId
        }, playerUid);
    }

    internal bool HasTaxInventoryFunding(CurrencyTransaction receipt)
    {
        var data = Data();
        var payment = data.TaxPayments.SingleOrDefault(p => p.FundingTransactionId == receipt.Id);
        if (payment == null) return false;
        if (payment.FundingId != receipt.ActionId || payment.CycleId != receipt.ReferenceId
            || payment.InventoryPayerUid != receipt.PayerUid || payment.Currency != receipt.Cost?.CurrencyId
            || payment.Amount != receipt.Cost.BaseUnits)
            throw new RecoveryRequiredException("Tax funding disagrees with its inventory receipt.");
        return true;
    }

    private FactionOperationResult FundTax(EconomyWorldData next, EconomyTaxPayment payment, string actor)
    {
        if (TryCreditTax(next, payment) is string destination)
            payment = payment with { DestinationLedgerId = destination, DeliveryTransactionId = payment.FundingId };
        next.TaxPayments.Add(payment);
        var saved = transactions.FundTax(next, payment, actor, DescribeTaxPayment(payment));
        return saved.Succeeded ? FactionOperationResult.Success(payment.Held ? "Tax payment funded and held for delivery."
            : "Tax payment credited to the creditor ledger.") : saved;
    }

    private string? TryCreditTax(EconomyWorldData next, EconomyTaxPayment payment)
    {
        string kind = payment.CreditorId == "server" ? "server" : "faction";
        if (kind == "faction" && factions.ParcelOwnerRecord(payment.CreditorId) is not { RemovalPending: false }) return null;
        var previous = next.Ledgers.SingleOrDefault(l => l.OwnerKind == kind && l.OwnerId == payment.CreditorId);
        var target = previous == null ? new EconomyLedger { OwnerKind = kind, OwnerId = payment.CreditorId } : Copy(previous);
        try
        {
            Movable(target);
            GiveValue(target, payment.Currency, payment.Amount);
        }
        catch (InvalidOperationException) { return null; }
        if (previous == null) next.Ledgers.Add(target);
        else next.Ledgers[next.Ledgers.IndexOf(previous)] = target;
        return target.Id;
    }

    internal void RetryHeldTaxPayments(string creditorId)
    {
        var attempts = DeliverHeldTaxPayments(creditorId);
        if (attempts.Count == 0) return;
        var next = Data();
        next.RecordTaxRetries(attempts, (long)Math.Floor(api.World.Calendar.TotalDays));
        Require(Commit(next, "tax-delivery-checked", "server", Array.Empty<string>(), $"Creditor {creditorId}."));
    }

    private List<(string Cycle, string Creditor, TaxRetryOutcome Outcome)> DeliverHeldTaxPayments(string? creditorId = null)
    {
        var attempts = new List<(string Cycle, string Creditor, TaxRetryOutcome Outcome)>();
        var pending = Data().TaxPayments.Where(p => p.Held && (creditorId == null || p.CreditorId == creditorId)).ToArray();
        foreach (var payment in pending)
        {
            var next = Data();
            int index = next.TaxPayments.FindIndex(p => p.CycleId == payment.CycleId && p.Held);
            if (index < 0) continue;
            try { RequireTaxFundingVerified(payment); }
            catch (InvalidOperationException)
            {
                attempts.Add((payment.CycleId, payment.CreditorId, TaxRetryOutcome.InventoryRecoveryPending));
                continue;
            }
            if (TryCreditTax(next, payment) is not string destination)
            {
                attempts.Add((payment.CycleId, payment.CreditorId, TaxRetryOutcome.CreditorLedgerUnavailable));
                continue;
            }
            var delivered = payment with { DestinationLedgerId = destination, DeliveryTransactionId = payment.FundingId };
            next.TaxPayments[index] = delivered;
            transactions.DeliverTax(next, payment, destination);
        }
        return attempts;
    }

    private static string DescribeTaxPayment(EconomyTaxPayment payment)
        => $"Bill {payment.CycleId}, {payment.Amount} {payment.Currency}, creditor {payment.CreditorId}, {(payment.Held ? "held" : "delivered")}.";
}
