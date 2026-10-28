using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed class CurrencyCredit
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string ParcelId { get; set; } = "";
    [JsonRequired] public string ListingId { get; set; } = "";
    [JsonRequired] public string BuyerUid { get; set; } = "";
    [JsonRequired] public string RecipientUid { get; set; } = "";
    public string RecipientKind { get; set; } = "player";
    [JsonRequired] public string CurrencyTag { get; set; } = "";
    [JsonRequired] public long BaseUnits { get; set; }
    [JsonRequired] public string CurrencySnapshot { get; set; } = "";
    [JsonRequired] public string CreatedUtc { get; set; } = "";
    [JsonRequired] public string PayoutState { get; set; } = "pending";
    public string Delivery { get; set; } = "inventory";
    public string? PayoutId { get; set; }
    public string? PaidUtc { get; set; }
    public string LastMessage { get; set; } = "";
    public void Validate()
    {
        if (!Guid.TryParseExact(Id,"N",out _) || !Guid.TryParseExact(ParcelId,"N",out _) || !Guid.TryParseExact(ListingId,"N",out _)
            || string.IsNullOrWhiteSpace(BuyerUid) || string.IsNullOrWhiteSpace(RecipientUid) || BuyerUid==RecipientUid
            || RecipientKind is not ("player" or "faction") || RecipientKind=="faction" && !Guid.TryParseExact(RecipientUid,"N",out _) || RecipientKind=="faction" && Delivery!="ledger" || Delivery is not ("inventory" or "ledger") || !CurrencyCatalogue.IsId(CurrencyTag) || BaseUnits<1 || BaseUnits>CurrencyMath.MaxValue
            || !DateTimeOffset.TryParse(CreatedUtc,out _) || PayoutState is not ("pending" or "paid") || LastMessage==null
            || (PayoutState=="pending" ? PayoutId!=null || PaidUtc!=null : !Guid.TryParseExact(PayoutId,"N",out _) || !DateTimeOffset.TryParse(PaidUtc,out _) || PayoutId==Id))
            throw new InvalidOperationException("Invalid currency ledger credit.");
        var snapshot=JsonSerializer.Deserialize<CurrencyDefinition>(CurrencySnapshot) ?? throw new InvalidOperationException("Missing historical currency definition.");
        if (!snapshot.Enabled) throw new InvalidOperationException("Historical funding currency must be enabled.");
        new CurrencyCatalogue { Currencies = new() { [CurrencyTag] = snapshot } }.Validate();
    }
    public static void ValidateAll(List<CurrencyCredit> credits,List<string> completed)
    {
        if(credits==null)throw new InvalidOperationException("Missing currency ledger.");
        var ids=new HashSet<string>();
        foreach(var c in credits)
        {
            if(c==null)throw new InvalidOperationException("Null currency credit.");c.Validate();
            if(!ids.Add(c.Id) || !completed.Contains(c.Id) || (c.PayoutId!=null && (!ids.Add(c.PayoutId)||!completed.Contains(c.PayoutId))))
                throw new InvalidOperationException("Duplicate ledger IDs or missing financial completion evidence.");
        }
    }
}
public sealed class ParcelSaleOffer
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string SellerUid { get; set; } = "";
    public string SellerKind { get; set; } = "player";
    [JsonRequired] public CurrencyCost Price { get; set; } = new();
    public void Validate()
    {
        if(!Guid.TryParseExact(Id,"N",out _) || string.IsNullOrWhiteSpace(SellerUid) || SellerKind is not ("player" or "faction") || SellerKind=="faction" && !Guid.TryParseExact(SellerUid,"N",out _) || Price==null || !CurrencyCatalogue.IsId(Price.CurrencyId)
            || Price.BaseUnits<1 || Price.BaseUnits>CurrencyMath.MaxValue)throw new InvalidOperationException("Invalid player parcel sale listing.");
    }
}
public sealed partial class ParcelService
{
    public bool HasCompletedLedgerAction(string kind,string id,string? reference)
    {
        RequireLoaded();
        if(data.CompletedPurchaseTransactionIds.Contains(id))
        {
            bool found=kind=="parcelsale"?data.CurrencyCredits.Any(c=>c.Id==id&&c.ParcelId==reference)
                :kind=="creditpayout"&&data.CurrencyCredits.Any(c=>c.Id==reference&&c.PayoutId==id&&c.PayoutState=="paid");
            if(!found)throw new InvalidOperationException("Financial action marker lacks matching ledger evidence; review world and journal backups together.");
            return true;
        }
        EnsurePurchaseReady();return false;
    }
    public List<CurrencyCredit> Credits() { RequireLoaded(); return Copy(data.CurrencyCredits); }
    internal void CreditMessage(string id,string message)
    {
        EnsurePurchaseReady();var candidate=Copy(data);candidate.CurrencyCredits.Single(c=>c.Id==id).LastMessage=message;CommitLedger(candidate);
    }
    private void CommitLedger(ParcelWorldData candidate)
    {
        RequireLoaded();
        Validate(candidate);Store(candidate);data=candidate;
    }
    internal FactionOperationResult SettleCredit(string id,string recipientUid,string payoutId)
    {
        try
        {
            EnsurePurchaseReady();if(!Guid.TryParseExact(payoutId,"N",out _)||HasCompletedPurchaseTransaction(payoutId))throw new InvalidOperationException("Invalid or completed payout ID.");
            var candidate=Copy(data);var credit=candidate.CurrencyCredits.Single(c=>c.Id==id);
            if(credit.RecipientUid!=recipientUid || credit.PayoutState!="pending")throw new InvalidOperationException("Credit is not pending for this player.");
            credit.PayoutState="paid";credit.PayoutId=payoutId;credit.PaidUtc=DateTimeOffset.UtcNow.ToString("O");credit.LastMessage=credit.Delivery=="ledger"?"Paid to "+credit.RecipientKind+" ledger.":"Paid to carried inventory.";
            candidate.CompletedPurchaseTransactionIds.Add(payoutId);CommitLedger(candidate);
            return FactionOperationResult.Success("Credit paid: "+id);
        }
        catch(Exception ex)
        {
            if(IsLoaded&&data.CompletedPurchaseTransactionIds.Contains(payoutId))return FactionOperationResult.Success("Credit payout committed; inspect diagnostics.");
            return MutationFailure("Credit payout rejected",ex);
        }
    }
    internal FactionOperationResult SetSale(Vintagestory.API.Common.Caller caller,string reference,ParcelSaleOffer? offer)
    {
        try
        {
            var previous=Find(caller,reference);RequireEditable(previous.Id);
            if(previous.IsDraft||previous.OwnerKind is not ("player" or "faction"))throw new InvalidOperationException("Only registered owned parcels can be listed for sale.");
            bool owner=caller.Player?.PlayerUID==(previous.OwnerKind=="player"?previous.OwnerId:ResolveOwnerAccess("faction",previous.OwnerId));
            if(offer!=null&&previous.OwnerKind=="faction"&&OwningFaction(previous).OwnershipTransition!=null)throw new InvalidOperationException("Resolve faction leadership recovery before listing its parcel.");
            if(!owner && !(offer==null&&caller.HasPrivilege(Vintagestory.API.Server.Privilege.controlserver)))throw new InvalidOperationException("Only the player owner can list a parcel; administrators may cancel listings.");
            if(offer!=null){offer.Validate();if(offer.SellerUid!=previous.OwnerId||offer.SellerKind!=previous.OwnerKind)throw new InvalidOperationException("Seller ownership changed.");}
            var candidate=Copy(data);candidate.Parcels.Single(p=>p.Id==previous.Id).SaleOffer=Copy(offer);CommitLedger(candidate);
            api.Logger.Notification($"[FactionFramework] Player parcel sale {(offer==null?"cancelled":"listed")}: parcel={previous.Id}; actor={caller.Player?.PlayerUID??"server"}.");
            return FactionOperationResult.Success(offer==null?"Sale listing cancelled.":"Parcel listed for sale.");
        }
        catch(Exception ex){return MutationFailure("Sale listing unchanged",ex);}
    }
}
