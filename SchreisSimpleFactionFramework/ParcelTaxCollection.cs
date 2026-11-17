using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed partial class ParcelTaxData
{
    [JsonIgnore] internal IReadOnlySet<string>? FundedCycles { get; set; }
}

public sealed partial class ParcelService
{
    internal long TaxIssuanceCount => data.Taxes.Obligations.Count;
    internal long TaxRevision => data.Taxes.Revision;

    internal (ParcelTaxCycle Cycle, ParcelTaxObligation Bill)[] TaxBills(string parcelId)
    {
        RequireTaxCollectionRegister();
        var cycles = data.Taxes.Cycles.Where(c => c.ParcelId == parcelId).ToDictionary(c => c.Id);
        return data.Taxes.Obligations.Where(o => cycles.ContainsKey(o.CycleId)).Select(o => (cycles[o.CycleId], o)).ToArray();
    }

    internal bool HasScheduledTaxBills()
        => data.Taxes.Obligations.Count != 0 && data.Taxes.Cycles.Any(c => c.ScheduledPolicy != null);

    internal IReadOnlySet<string>? ReadFundedTaxCycles()
        => data.Taxes.Obligations.Count == 0 ? null : factions?.TaxPaymentsSnapshot().Where(p => p.IsParcelCharge).Select(p => p.CycleId).ToHashSet();

    internal ParcelTaxCollectionBill[] PayableTaxes(long day, IReadOnlyList<EconomyTaxPayment> payments, bool includePendingCreditors = false)
    {
        RequireTaxCollectionRegister();
        var cycles = data.Taxes.Cycles.ToDictionary(c => c.Id);
        var obligations = data.Taxes.Obligations.ToDictionary(o => o.CycleId);
        var parcels = data.Parcels.ToDictionary(p => p.Id);
        var resolved = ReadDissolvedTaxBills();
        foreach (var payment in payments)
            if (!obligations.TryGetValue(payment.CycleId, out var obligation) || !cycles.TryGetValue(payment.CycleId, out var cycle)
                || payment.CreditorId != data.Taxes.CurrentCreditor(cycle, resolved) || payment.Currency != cycle.Terms.Currency
                || payment.Amount != data.Taxes.OutstandingAmount(obligation, resolved: resolved))
                throw new RecoveryRequiredException("Economy tax funding disagrees with the parcel register. Review consistent world backups.");

        var funded = payments.Select(p => p.CycleId).ToHashSet();
        return data.Taxes.Obligations.OrderBy(o => o.IssuanceOrder).Select(o =>
        {
            var cycle = cycles[o.CycleId];
            return CollectionBill(o, cycle, parcels.GetValueOrDefault(cycle.ParcelId), day, funded, resolved, includePendingCreditors);
        }).OfType<ParcelTaxCollectionBill>().ToArray();
    }

    internal ParcelTaxCollectionBill? CurrentTaxCollectionBill(string cycleId, long day)
    {
        RequireTaxCollectionRegister();
        var obligation = data.Taxes.Obligations.SingleOrDefault(o => o.CycleId == cycleId);
        if (obligation == null) return null;
        var cycle = data.Taxes.Cycles.Single(c => c.Id == cycleId);
        return CollectionBill(obligation, cycle, data.Parcels.SingleOrDefault(p => p.Id == cycle.ParcelId), day, ReadFundedTaxCycles(), ReadDissolvedTaxBills());
    }

    private void RequireTaxCollectionRegister()
    {
        RequireLoaded();
        if (rollbackFaults.ContainsKey("world-register"))
            throw new RecoveryRequiredException("Parcel register outcome is uncertain. Resolve it before collecting taxes.");
    }

    private ParcelTaxCollectionBill? CollectionBill(ParcelTaxObligation obligation, ParcelTaxCycle cycle, ParcelRecord? parcel,
        long day, IReadOnlySet<string>? funded, IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved,
        bool includePendingCreditors = false)
    {
        if (cycle.DueDay > day || parcel?.OwnerId == null) return null;
        string creditor = data.Taxes.CurrentCreditor(cycle, resolved);
        if (!includePendingCreditors && factions?.ParcelOwnerRecord(creditor) is { RemovalPending: true }) return null;
        long amount = data.Taxes.OutstandingAmount(obligation, funded, resolved);
        return amount <= 0 ? null : new(cycle.Id, obligation.IssuanceOrder, parcel.OwnerKind, parcel.OwnerId,
            creditor, cycle.Terms.Currency, amount);
    }
}
