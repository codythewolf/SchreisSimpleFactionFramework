using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed record ParcelTaxForgiveness(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string Actor,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] long Amount,
    [property: JsonRequired] double GameDay);

public sealed partial class ParcelTaxData
{
    public Dictionary<string, ParcelTaxForgiveness> Forgiveness { get; set; } = new();

    private void ValidateForgiveness()
    {
        if (Forgiveness == null) throw new InvalidOperationException("Missing parcel tax forgiveness register.");
        if (Forgiveness.Count == 0) return;
        var bills = Obligations.ToDictionary(b => b.CycleId);
        var ids = new HashSet<string>();
        foreach (var (billId, entry) in Forgiveness)
            if (entry == null || !bills.TryGetValue(billId, out var bill) || !IsId(entry.Id) || !ids.Add(entry.Id)
                || string.IsNullOrWhiteSpace(entry.Actor) || !ValidForgivenessReason(entry.Reason)
                || !double.IsFinite(entry.GameDay) || entry.GameDay < 0
                || entry.Amount <= 0 || entry.Amount != AmountAfterReleases(bill) || ClearedByUnassignment(billId))
                throw new InvalidOperationException("Invalid parcel tax forgiveness evidence.");
    }

    internal static bool ValidForgivenessReason(string? reason)
        => !string.IsNullOrWhiteSpace(reason) && reason.Length <= 1000 && !reason.Any(char.IsControl);
}

public sealed partial class ParcelService
{
    internal ParcelTaxCollectionBill ReadBillForForgiveness(string billId)
    {
        EnsureProtection();
        return CurrentTaxCollectionBill(billId, (long)Math.Floor(api.World.Calendar.TotalDays))
            ?? throw new InvalidOperationException("No unpaid parcel tax bill with that ID is available for forgiveness.");
    }

    internal void ForgiveTaxBill(ParcelTaxCollectionBill expected, string operationId, string actor, string reason)
    {
        // The command synchronizes the calendar and verifies the inventory journal before committing.
        double day = api.World.Calendar.TotalDays;
        if (CurrentTaxCollectionBill(expected.CycleId, (long)Math.Floor(day)) != expected)
            throw new InvalidOperationException("The tax bill's balance or payer changed. Request a fresh preview.");
        var candidate = Copy(data);
        candidate.Taxes.Forgiveness.Add(expected.CycleId, new(operationId, actor, reason, expected.Amount, day));
        Store(candidate, taxWrite: true);
        data = candidate;
    }
}

internal sealed partial class ParcelTaxCreditorLog
{
    private sealed record ForgivenessPreview(string Token, ParcelTaxCollectionBill Bill, string Reason, DateTimeOffset Expires);
    private readonly Dictionary<string, ForgivenessPreview> forgivenessPreviews = new();

    internal FactionOperationResult Forgive(Caller caller, string[] args, EconomyService economy)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            string actor = EconomyService.Actor(caller);
            foreach (var expired in forgivenessPreviews.Where(p => p.Value.Expires <= now).ToArray()) forgivenessPreviews.Remove(expired.Key);
            if (args is ["confirm", var token])
            {
                if (!forgivenessPreviews.TryGetValue(actor, out var preview) || preview.Token != token)
                    throw new InvalidOperationException("Request a fresh forgiveness preview.");
                forgivenessPreviews.Remove(actor);
                var bill = ReadTaxForForgiveness(preview.Bill.CycleId);
                RequireForgivenessPermission(caller, bill.CreditorId, actor);
                if (bill != preview.Bill) throw new InvalidOperationException("The tax bill's balance or payer changed. Request a fresh preview.");
                economy.RequireTaxInventoryResolved(bill.CycleId);
                if (bill.Membership) factions.ForgiveMembershipTaxBill(bill, actor, preview.Reason);
                else parcels.ForgiveTaxBill(bill, token, actor, preview.Reason);
                return FactionOperationResult.Success($"Forgave {Amount(bill.Currency, bill.Amount)} on bill {bill.CycleId}.");
            }
            if (args is not [var billId, var reason] || !ParcelTaxData.IsId(billId) || !ParcelTaxData.ValidForgivenessReason(reason))
                throw new InvalidOperationException("Use /faction taxforgive <billId> <reason> or /faction taxforgive confirm <token>. Quote reasons containing spaces.");
            var unpaid = ReadTaxForForgiveness(billId);
            RequireForgivenessPermission(caller, unpaid.CreditorId, actor);
            economy.RequireTaxInventoryResolved(unpaid.CycleId);
            string confirmation = Guid.NewGuid().ToString("N");
            forgivenessPreviews[actor] = new(confirmation, unpaid, reason, now.AddSeconds(60));
            string creditor = unpaid.CreditorId == "server" ? "Server treasury" : factions.ParcelOwnerRecord(unpaid.CreditorId)?.Name ?? unpaid.CreditorId;
            string payer = parcels.OwnerDescription(new() { OwnerKind = unpaid.PayerKind, OwnerId = unpaid.PayerId });
            return FactionOperationResult.Success($"Forgive bill {billId} | Creditor: {creditor} | Current payer: {payer}\n"
                + $"Outstanding amount: {Amount(unpaid.Currency, unpaid.Amount)} | Reason: {reason}\n"
                + $"Confirm within 60 seconds.\n/faction taxforgive confirm {confirmation}");
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex)
                ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    private ParcelTaxCollectionBill ReadTaxForForgiveness(string billId)
    {
        parcels.TaxScheduler?.Synchronize();
        return factions.CurrentMembershipTaxBill(billId, (long)Math.Floor(api.World.Calendar.TotalDays))
            ?? parcels.ReadBillForForgiveness(billId);
    }

    private void RequireForgivenessPermission(Caller caller, string creditor, string actor)
    {
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        if (factions.ParcelOwnerRecord(creditor) is { RemovalPending: false, OwnershipTransition: null } faction
            && FactionRanks.Has(faction, actor, FactionPermission.ForgiveParcelTaxes)) return;
        throw new InvalidOperationException("Your direct rank in the creditor faction cannot forgive this bill.");
    }
}
