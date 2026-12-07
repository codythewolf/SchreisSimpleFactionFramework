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
    private readonly PreviewStore<ForgivenessPreview> forgivenessPreviews = new(q => q.Expires, q => q.Token);

    internal FactionOperationResult Forgive(Caller caller, string[] args, EconomyService? economy = null)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            string actor = EconomyService.Actor(caller);
            forgivenessPreviews.Prune(now);
            if (args is ["confirm", _] or ["confirm", _, _])
            {
                string token = args[1];
                if (args.Length == 2 && journal?.Billing!.RecordedForgiveness(caller, token, out string? recordedBill) is { } recorded)
                    return FactionOperationResult.Success($"Forgiveness already recorded for bill {recordedBill}. Receipt ID={recorded.Id}.");
                if (!forgivenessPreviews.TryGetValue(actor, out var preview)
                    || (args.Length == 2 ? preview.Token != token
                        : !BillReference.Matches(preview.Bill.CycleId, args[1]) || !PreviewConfirmation.MatchesCode(preview.Token, args[2])))
                    throw new InvalidOperationException("Confirmation must match your current bill and quote. Request a fresh forgiveness preview.");
                token = preview.Token;
                if (journal == null) forgivenessPreviews.Remove(actor);
                var bill = ReadTaxForForgiveness(preview.Bill.CycleId);
                factions.RequireForgivenessPermission(caller, bill.CreditorId);
                if (bill != preview.Bill) throw new InvalidOperationException("The tax bill's balance or payer changed. Request a fresh preview.");
                if (journal != null) journal.Billing!.Forgive(caller, token, bill, preview.Reason, now);
                else
                {
                    economy!.RequireTaxInventoryResolved(bill.CycleId);
                    if (bill.Membership) factions.ForgiveMembershipTaxBill(bill, actor, preview.Reason);
                    else parcels.ForgiveTaxBill(bill, token, actor, preview.Reason);
                }
                if (journal != null) forgivenessPreviews.Remove(actor);
                return FactionOperationResult.Success($"Forgave {Amount(bill.Currency, bill.Amount)} on bill {bill.CycleId}.");
            }
            string? billId = args.Length == 2 ? BillReference.Resolve(args[0], factions, parcels) : null;
            if (billId == null || !ParcelTaxData.IsId(billId) || !ParcelTaxData.ValidForgivenessReason(args[1]))
                throw new InvalidOperationException("Use /faction taxforgive <billIdOrAlias> <reason> or /faction taxforgive confirm <billAliasOrId> <quoteCode> or <token>. Quote reasons containing spaces.");
            string reason = args[1];
            var unpaid = ReadTaxForForgiveness(billId);
            factions.RequireForgivenessPermission(caller, unpaid.CreditorId);
            if (journal != null) journal.Billing!.RequireForgivable(unpaid.CycleId);
            else economy!.RequireTaxInventoryResolved(unpaid.CycleId);
            string confirmation = PreviewConfirmation.NewToken();
            forgivenessPreviews[actor] = new(confirmation, unpaid, reason, now.AddSeconds(60));
            string creditor = unpaid.CreditorId == "server" ? "Server treasury" : factions.ParcelOwnerRecord(unpaid.CreditorId)?.Name ?? unpaid.CreditorId;
            string payer = parcels.OwnerDescription(new() { OwnerKind = unpaid.PayerKind, OwnerId = unpaid.PayerId });
            return FactionOperationResult.Success($"Forgive bill {billId} | Creditor: {creditor} | Current payer: {payer} | Alias: {BillReference.Alias(billId)}\n"
                + $"Outstanding amount: {Amount(unpaid.Currency, unpaid.Amount)} | Reason: {reason}\n"
                + PreviewConfirmation.Prompt("/faction taxforgive confirm ", confirmation, BillReference.Alias(billId)));
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex)
                ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    private ParcelTaxCollectionBill ReadTaxForForgiveness(string billId)
    {
        if (journal != null) journal.RequireBillingReady("forgiving a bill");
        else parcels.TaxScheduler?.Synchronize();
        return factions.CurrentMembershipTaxBill(billId, (long)Math.Floor(api.World.Calendar.TotalDays))
            ?? parcels.ReadBillForForgiveness(billId);
    }
}

public sealed partial class FactionService
{
    internal void RequireForgivenessPermission(Caller caller, string creditor)
    {
        if (ParcelOwnerRecord(creditor) is { } faction)
        {
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.ForgiveParcelTaxes);
            return;
        }
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        throw new InvalidOperationException("Your direct rank in the creditor faction cannot forgive this bill.");
    }
}
