using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed class ParcelItemRequirement
{
    [JsonRequired] public string ItemCode { get; set; } = "";
    [JsonRequired] public int Quantity { get; set; } = 1;
    [JsonRequired] public bool Consume { get; set; } = true;
}

public sealed class ParcelPurchaseOffer
{
    [JsonRequired] public bool Enabled { get; set; }
    [JsonRequired] public bool PriceConfigured { get; set; }
    [JsonRequired] public CurrencyCost? Cost { get; set; }
    [JsonRequired] public List<ParcelItemRequirement> Requirements { get; set; } = new();
    public void Validate()
    {
        if (Requirements == null || Requirements.Count > 64 || Requirements.Any(r => r == null || r.Quantity < 1
            || !Regex.IsMatch(r.ItemCode ?? "", @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z"))
            || Requirements.Select(r => r.ItemCode).Distinct().Count() != Requirements.Count || (Enabled && !PriceConfigured)
            || (!PriceConfigured && Cost != null) || (Cost != null && (!CurrencyCatalogue.IsId(Cost.CurrencyId) || Cost.BaseUnits < 1 || Cost.BaseUnits > CurrencyMath.MaxValue)))
            throw new InvalidOperationException("Invalid parcel offer, price or item requirements. Explicitly set a price or free before enabling.");
    }
}

public sealed partial class ParcelService
{
    public bool HasCompletedPurchaseTransaction(string id)
    {
        RequireLoaded();
        if (data.CompletedPurchaseTransactionIds.Contains(id)) return true;
        EnsurePurchaseReady(); return false;
    }
    public void EnsurePurchaseReady()
    {
        RequireLoaded();
        if (rollbackFaults.Count != 0) throw new RecoveryRequiredException("Parcel rollback requires administrator review before further purchases.");
    }
    public bool IsCurrencyReferenced(string tag)
    {
        RequireLoaded(); return data.Parcels.Any(p => p.PurchaseOffer?.Cost?.CurrencyId == tag || p.SaleOffer?.Price.CurrencyId == tag)
            || data.CurrencyCredits.Any(c => c.CurrencyTag == tag && c.PayoutState != "paid")
            || data.Taxes.UsesCurrency(tag, ReadSettledTaxCycles(), ReadDissolvedTaxBills());
    }
    internal FactionOperationResult EditPurchaseOffer(string reference, Action<ParcelPurchaseOffer> edit, bool clear = false)
    {
        try
        {
            var previous = Find(reference); RequireEditable(previous.Id);
            if (previous.OwnerKind != "unowned" || previous.IsDraft) throw new InvalidOperationException("Offers require a registered unowned parcel.");
            var candidate = Copy(data); var next = candidate.Parcels.Single(p => p.Id == previous.Id);
            if (clear) next.PurchaseOffer = null;
            else { next.PurchaseOffer ??= new(); edit(next.PurchaseOffer); }
            Validate(candidate); Store(candidate); data = candidate;
            return FactionOperationResult.Success("Parcel offer saved. Existing purchase previews must be requested again if the offer changed.");
        }
        catch (Exception ex) { return MutationFailure("Parcel offer unchanged", ex); }
    }
}
