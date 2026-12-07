using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

internal static class BillReference
{
    internal static string Alias(string id) => RecordAlias.Format(RecordAlias.Bill, id);

    internal static bool Matches(string id, string reference)
        => reference == id || string.Equals(reference, Alias(id), StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesResolution(string[] args, string token, string bill, TaxPaymentDisposition disposition)
        => args switch
        {
            ["confirm", var full] => full == token,
            ["confirm", var reference, var action, var code] => Matches(bill, reference)
                && action == (disposition == TaxPaymentDisposition.Treasury ? "treasury" : "refund")
                && PreviewConfirmation.MatchesCode(token, code),
            _ => false
        };

    internal static string Resolve(string reference, FactionService factions, ParcelService? parcels, IEnumerable<string>? recorded = null)
        => RecordAlias.Resolve(RecordAlias.Bill, reference, (parcels?.IssuedParcelBillIds ?? []).Concat(factions.IssuedFactionBillIds).Concat(recorded ?? []));
}

public sealed partial class ParcelTaxData
{
    [JsonIgnore] internal IReadOnlySet<string>? SettledCycles { get; set; }
}

public sealed partial class ParcelService
{
    internal double CurrentTaxGameDay => api.World.Calendar.TotalDays;
    internal long TaxIssuanceCount => data.Taxes.Obligations.Count;
    internal long TaxRevision => data.Taxes.Revision;
    internal IEnumerable<string> IssuedParcelBillIds => data.Taxes.Obligations.Select(bill => bill.CycleId);

    internal (ParcelTaxCycle Cycle, ParcelTaxObligation Bill)[] TaxBills(string parcelId)
    {
        RequireTaxCollectionRegister();
        var cycles = data.Taxes.Cycles.Where(c => c.ParcelId == parcelId).ToDictionary(c => c.Id);
        return data.Taxes.Obligations.Where(o => cycles.ContainsKey(o.CycleId)).Select(o => (cycles[o.CycleId], o)).ToArray();
    }

    internal bool HasScheduledTaxBills()
        => data.Taxes.Obligations.Count != 0 && data.Taxes.Cycles.Any(c => c.ScheduledPolicy != null);

    internal IReadOnlySet<string>? ReadSettledTaxCycles()
        => data.Taxes.Obligations.Count == 0 ? null : factions?.JournalBillFunded != null
            ? data.Taxes.Obligations.Where(b => factions.JournalBillSettled(b.CycleId)).Select(b => b.CycleId).ToHashSet()
            : factions?.TaxPaymentsSnapshot().Where(p => p.IsParcelCharge).Select(p => p.CycleId).ToHashSet();

    internal ParcelTaxCollectionBill[] PayableTaxes(long day, IReadOnlyList<EconomyTaxPayment> payments, bool includePendingCreditors = false)
    {
        RequireTaxCollectionRegister();
        var cycles = data.Taxes.Cycles.ToDictionary(c => c.Id);
        var obligations = data.Taxes.Obligations.ToDictionary(o => o.CycleId);
        var resolved = ReadDissolvedTaxBills();
        foreach (var payment in payments)
            if (!obligations.TryGetValue(payment.CycleId, out var obligation) || !cycles.TryGetValue(payment.CycleId, out var cycle)
                || payment.CreditorId != data.Taxes.CurrentCreditor(cycle, resolved) || payment.Currency != cycle.Terms.Currency
                || payment.Amount != data.Taxes.OutstandingAmount(obligation, resolved: resolved))
                throw new RecoveryRequiredException("Economy tax funding disagrees with the parcel register. Review consistent world backups.");

        return SelectPayableTaxes(day, payments.Select(p => p.CycleId).ToHashSet(), cycles, resolved, includePendingCreditors);
    }

    internal ParcelTaxCollectionBill[] PayableJournalTaxes(long day, bool includePendingCreditors = false)
    {
        RequireTaxCollectionRegister();
        return SelectPayableTaxes(day, ReadSettledTaxCycles(), data.Taxes.Cycles.ToDictionary(c => c.Id), ReadDissolvedTaxBills(), includePendingCreditors);
    }

    private ParcelTaxCollectionBill[] SelectPayableTaxes(long day, IReadOnlySet<string>? funded,
        IReadOnlyDictionary<string, ParcelTaxCycle> cycles, IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved, bool includePendingCreditors)
    {
        var parcels = data.Parcels.ToDictionary(p => p.Id);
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
        return CollectionBill(obligation, cycle, data.Parcels.SingleOrDefault(p => p.Id == cycle.ParcelId), day, ReadSettledTaxCycles(), ReadDissolvedTaxBills());
    }

    internal (ParcelRecord Parcel, ParcelTaxCollectionBill Bill) ReadJournalPaymentTarget(string id, long day)
    {
        var bill = CurrentTaxCollectionBill(id, day) ?? throw new InvalidOperationException("This parcel bill is no longer payable.");
        return (data.Parcels.Single(p => p.Id == data.Taxes.Cycles.Single(c => c.Id == id).ParcelId), bill);
    }

    private void ProtectJournalPendingTaxPayments(ParcelWorldData candidate)
    {
        if (factions?.JournalPendingBills?.Invoke() is not { Count: > 0 } pending || data.Taxes.Obligations.Count == 0) return;
        foreach (var bill in data.Taxes.Obligations.Where(b => pending.Contains(b.CycleId)))
        {
            var current = data.Taxes.Cycles.Single(c => c.Id == bill.CycleId);
            var before = data.Parcels.Single(p => p.Id == current.ParcelId);
            var after = candidate.Parcels.SingleOrDefault(p => p.Id == current.ParcelId);
            if (after == null || after.OwnerKind != before.OwnerKind || after.OwnerId != before.OwnerId
                || candidate.Taxes.OutstandingAmount(bill) != data.Taxes.OutstandingAmount(bill))
                throw new RecoveryRequiredException("Resolve the parcel bill's carried payment before changing ownership or the bill.");
        }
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
