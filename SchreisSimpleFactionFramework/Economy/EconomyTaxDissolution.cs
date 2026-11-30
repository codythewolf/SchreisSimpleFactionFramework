using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public enum TaxReceivableDisposition { Forgive = 1, Treasury = 2 }

public sealed record TaxDissolutionBill(string CycleId, string ParcelId, long IssuanceOrder, string Currency, long Amount,
    long DueDay, string PayerKind, string PayerId);

public sealed record TaxReceivableResolution(string CreditorId, string Actor, TaxReceivableDisposition Disposition,
    TaxDissolutionBill[] Bills, double GameDay);

public sealed partial class EconomyWorldData
{
    public Dictionary<string, TaxReceivableResolution> TaxReceivableResolutions { get; set; } = new();

    private void ValidateTaxReceivableResolutions()
    {
        var bills = new HashSet<string>();
        if (TaxReceivableResolutions == null || TaxReceivableResolutions.Any(entry => !ValidTaxReceivableResolution(entry.Key, entry.Value, bills)))
            throw new InvalidOperationException("Invalid creditor dissolution tax evidence.");
    }

    internal static bool ValidTaxReceivableResolution(string creditor, TaxReceivableResolution? resolution, HashSet<string> bills)
        => resolution != null && ParcelTaxData.IsId(creditor) && creditor == resolution.CreditorId && Enum.IsDefined(resolution.Disposition)
            && double.IsFinite(resolution.GameDay) && resolution.GameDay >= 0 && !string.IsNullOrWhiteSpace(resolution.Actor)
            && resolution.Bills is { Length: > 0 } && resolution.Bills.All(b => b != null && ParcelTaxData.IsId(b.CycleId) && bills.Add(b.CycleId)
                && ParcelTaxData.IsId(b.ParcelId) && CurrencyCatalogue.IsId(b.Currency) && b.Amount is >= 1 and <= CurrencyMath.MaxValue
                && b.DueDay >= 1 && b.IssuanceOrder >= 1 && b.PayerKind is "player" or "faction" && !string.IsNullOrWhiteSpace(b.PayerId));
}

public sealed partial class EconomyService
{
    internal ParcelService? TaxParcels { get; set; }

    private TaxDissolutionBill[] ReadDissolutionBills(string factionId, TaxReceivableDisposition? disposition)
    {
        if (Data().TaxPayments.Any(p => p.Held && p.CreditorId == factionId))
            throw new InvalidOperationException("Deliver or resolve the faction's held tax payments before dissolution.");
        var bills = TaxParcels?.DissolutionTaxBills(factionId) ?? [];
        if (bills.Length != 0 && disposition == null)
            throw new InvalidOperationException("Choose what happens to unpaid taxes with /ledger dissolve <ledger> forgive|treasury.");
        foreach (var bill in bills) RequireTaxInventoryResolved(bill.CycleId);
        foreach (string bill in factions.UnpaidMembershipTaxIds(factionId)) RequireTaxInventoryResolved(bill);
        return bills;
    }

    private static string TaxDissolutionBasis(string basis, TaxReceivableDisposition? disposition, TaxDissolutionBill[] bills)
        => disposition == null ? basis : basis + "/" + ParcelTaxEligibilityReader.Hash(new { disposition, bills });

    private void ApplyTaxDissolution(EconomyWorldData data, string factionId, EconomyDissolution plan)
    {
        if (plan.TaxDisposition is not { } disposition) return;
        var bills = ReadDissolutionBills(factionId, disposition);
        if (bills.Length == 0) return;
        data.TaxReceivableResolutions.Add(factionId, new(factionId, plan.ApprovedBy, disposition, bills, api.World.Calendar.TotalDays));
    }
}

public sealed partial class ParcelTaxData
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyDictionary<string, TaxReceivableDisposition>? DissolvedBills { get; set; }

    internal static Dictionary<string, TaxReceivableDisposition> DissolvedBillIndex(IEnumerable<TaxReceivableResolution> resolutions)
        => resolutions.SelectMany(r => r.Bills.Select(b => (b.CycleId, r.Disposition))).ToDictionary(e => e.CycleId, e => e.Disposition);

    internal string CurrentCreditor(ParcelTaxCycle cycle, IReadOnlyDictionary<string, TaxReceivableDisposition>? resolutions = null)
        => (resolutions ?? DissolvedBills)?.GetValueOrDefault(cycle.Id) == TaxReceivableDisposition.Treasury ? "server" : cycle.CreditorId;
}

public sealed partial class ParcelService
{
    internal IReadOnlyDictionary<string, TaxReceivableDisposition>? ReadDissolvedTaxBills()
        => data.Taxes.Obligations.Count == 0 ? null : factions?.TaxReceivableDispositionSnapshot();

    internal void CheckDissolvedTaxEvidence(IEnumerable<TaxReceivableResolution> resolutions)
    {
        var bills = data.Taxes.Obligations.ToDictionary(b => b.CycleId);
        var cycles = data.Taxes.Cycles.ToDictionary(c => c.Id);
        foreach (var resolution in resolutions)
            foreach (var original in resolution.Bills)
                if (!bills.TryGetValue(original.CycleId, out var bill) || !cycles.TryGetValue(original.CycleId, out var cycle)
                    || cycle.CreditorId != resolution.CreditorId || cycle.ParcelId != original.ParcelId || cycle.DueDay != original.DueDay
                    || cycle.Terms.Currency != original.Currency || bill.IssuanceOrder != original.IssuanceOrder || original.Amount > bill.Amount)
                    throw new RecoveryRequiredException("Creditor dissolution evidence disagrees with the parcel register. Review consistent world backups.");
    }

    internal TaxDissolutionBill[] DissolutionTaxBills(string creditorId)
    {
        RequireTaxCollectionRegister();
        if (factions?.ParcelOwnerRecord(creditorId) is not { RemovalPending: true }
            && data.Taxes.HasDuePolicyCycle(creditorId, api.World.Calendar.TotalDays))
            throw new InvalidOperationException("Allow the tax scheduler to process the faction's due cycles before dissolution.");
        var cycles = data.Taxes.Cycles.Where(c => c.CreditorId == creditorId).ToDictionary(c => c.Id);
        var funded = ReadSettledTaxCycles();
        var bills = new List<TaxDissolutionBill>();
        foreach (var obligation in data.Taxes.Obligations)
        {
            if (!cycles.TryGetValue(obligation.CycleId, out var cycle)) continue;
            long amount = data.Taxes.OutstandingAmount(obligation, funded);
            if (amount == 0) continue;
            var parcel = data.Parcels.SingleOrDefault(p => p.Id == cycle.ParcelId);
            if (parcel?.OwnerId == null) throw new RecoveryRequiredException("An unpaid bill has no liable parcel owner.");
            bills.Add(new(cycle.Id, cycle.ParcelId, obligation.IssuanceOrder, cycle.Terms.Currency, amount, cycle.DueDay,
                parcel.OwnerKind, parcel.OwnerId));
        }
        return bills.ToArray();
    }
}
