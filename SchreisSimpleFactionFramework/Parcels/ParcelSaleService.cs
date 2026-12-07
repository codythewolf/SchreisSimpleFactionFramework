using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelSaleService : IDisposable
{
    private readonly ICoreServerAPI api;private readonly ParcelService parcels;private readonly FactionService factions;private readonly CurrencyService currency;private readonly CurrencyLedgerService ledger;private readonly ParcelTransferService transfers;private readonly Func<DateTimeOffset> now;
    private PreviewStore<LegacyParcelPurchaseQuote> Quotes => payments.BuyPreviews;
    private readonly ParcelPaymentService payments;
    public ParcelSaleService(ICoreServerAPI api,ParcelService parcels,FactionService factions,CurrencyService currency,CurrencyLedgerService ledger,Func<DateTimeOffset>? now=null,ParcelPaymentService? payments=null)
    {this.api=api;this.parcels=parcels;this.factions=factions;this.currency=currency;this.ledger=ledger;transfers=new(parcels);this.now=now??(()=>DateTimeOffset.UtcNow);this.payments=payments??new(currency,parcels,ledger.Economy);}
    public bool HandlesBuy(Caller caller, string[] p)
    {
        if (p is ["confirm", _, _])
            return caller.Player != null && Quotes.Find(q => q.Buyer == caller.Player.PlayerUID)?.ListedSale == true;
        if(p.Length==2&&p[0]=="confirm")
        {
            if (Quotes.TryGetValue(p[1], out var quote)) return quote.ListedSale;
            try { return caller.Player != null && payments.RecordedSale(p[1], caller.Player.PlayerUID) != null; }
            catch { return false; }
        }
        try{return p.Length>0&&parcels.Find(caller, p[0]).SaleOffer!=null;}catch{return false;}
    }
    public string Describe(ParcelRecord parcel)
        => Describe(parcel, currency.FormatAmount, parcels);

    internal static string Describe(ParcelRecord parcel, System.Func<string, long, string> formatAmount, ParcelService parcels)
    {
        var listing=parcel.SaleOffer;if(listing==null)return "No sale listing.";
        string amount;try{amount=formatAmount(listing.Price.CurrencyId,listing.Price.BaseUnits);}catch{amount=$"{listing.Price.BaseUnits} {listing.Price.CurrencyId} base units";}
        return $"For sale: '{parcel.Name}' (ID={parcel.Id}) | Price: {amount} | Seller: {parcels.OwnerDescription(listing.SellerKind, listing.SellerUid)} | Listing ID: {listing.Id}\nSeller receives proceeds in the owning player or faction ledger, including while offline. Ownership and access reset on confirmed purchase.";
    }
    public FactionOperationResult List(Caller caller,string[] p)
        => List(parcels, ParcelCurrencyAccess.From(currency), caller, p);

    internal static FactionOperationResult List(ParcelService parcels, ParcelCurrencyAccess currency, Caller caller, string[] p)
    {
        try
        {
            if(p.Length==0||p.Length==1&&p[0]=="list")return FactionOperationResult.Success(string.Join("\n",parcels.Snapshot().Parcels.Where(x=>x.SaleOffer!=null).Select(x=>Describe(x,currency.FormatAmount,parcels))) is string text&&text.Length>0?text:"No player parcels listed for sale.");
            if(p.Length==2&&p[1]=="info")return FactionOperationResult.Success(Describe(parcels.Find(caller, p[0]),currency.FormatAmount,parcels));
            if(p.Length==2&&p[1]=="cancel")return parcels.SetSale(caller,p[0],null);
            if(p.Length!=3||!long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long price)||price<1||price>CurrencyMath.MaxValue)
                throw new InvalidOperationException("Use /parcel sale <parcel> <currencyTag> <positiveBaseUnits>; <parcel> info|cancel; or list.");
            currency.RequireEnabled(p[1]);var owner=caller.Player??throw new InvalidOperationException("Listing requires the player owner.");
            var offered=parcels.Find(caller,p[0]);
            var result=parcels.SetSale(caller,p[0],new(){Id=Guid.NewGuid().ToString("N"),SellerUid=offered.OwnerId!,SellerKind=offered.OwnerKind,Price=new(){CurrencyId=p[1],BaseUnits=price}});
            return result.Succeeded?FactionOperationResult.Success(result.Message+"\n"+Describe(parcels.Find(caller, p[0]),currency.FormatAmount,parcels)):result;
        }
        catch(Exception ex){return FactionOperationResult.Error("Parcel sale rejected: "+ex.Message);}
    }
    private (string Kind,string Id,string Access) Recipient(Caller caller,string kind,string id)
    {
        var player=caller.Player??throw new InvalidOperationException("Purchase requires a player.");
        if(kind=="player"){if(id!=player.PlayerUID)throw new InvalidOperationException("Buy personal land for yourself.");return(kind,id,id);}
        var faction=factions.GetFactions().FirstOrDefault(f=>f.Id==id||f.Name.Equals(id,StringComparison.OrdinalIgnoreCase))??throw new InvalidOperationException("Unknown faction.");
        FactionAuthorization.RequireAvailable(faction);
        if(faction.LeaderUid!=player.PlayerUID)throw new InvalidOperationException("Only the current faction Leader can buy for an available faction.");
        return("faction",faction.Id,faction.LeaderUid);
    }
    private (CurrencyInventoryPlan Plan,CurrencySelection? Payment) Prepare(IPlayer buyer,ParcelRecord parcel,bool ledgerSource=false)
    {
        parcels.EnsurePurchaseReady();var listing=parcel.SaleOffer??throw new InvalidOperationException("No active player sale listing.");
        if(parcel.IsDraft||listing.SellerKind!=parcel.OwnerKind||listing.SellerUid!=parcel.OwnerId||listing.SellerKind=="player"&&listing.SellerUid==buyer.PlayerUID)throw new InvalidOperationException("Listing ownership changed or you are the seller.");
        if(parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:",StringComparison.Ordinal))throw new InvalidOperationException("Native protection requires review.");
        var plan=new CurrencyInventoryPlan(api.World);plan.Include(buyer);var payment=ledgerSource?null:currency.Prepare(plan,buyer,listing.Price);return(plan,payment);
    }
    public FactionOperationResult Buy(Caller caller,string[] p)
    {
        try
        {
            var buyer=caller.Player??throw new InvalidOperationException("Purchase requires a player inventory.");
            var utc = now();
            Quotes.Prune(utc);
            if (p is ["confirm", _] or ["confirm", _, _])
            {
                var active = p.Length == 3 ? Quotes.Find(q => q.Buyer == buyer.PlayerUID && q.ListedSale) : null;
                string token = p.Length == 2 ? p[1] : ParcelBuyConfirmation.Match(p[1], p[2], active?.Name, active?.Id);
                if (!Quotes.TryGetValue(token, out var quote) || !quote.ListedSale)
                    return payments.RecordedSale(token, buyer.PlayerUID) ?? FactionOperationResult.Error("Sale preview missing, expired or belongs to another buyer.");
                if (quote.Buyer != buyer.PlayerUID) throw new InvalidOperationException("Sale preview belongs to another buyer.");
                Quotes.Remove(token);
                var parcel=parcels.Find(quote.Parcel);var target=Recipient(caller,quote.Kind,quote.OwnerId);
                if(ParcelService.Fingerprint(parcel)!=quote.Snapshot||currency.Fingerprint!=quote.Catalogue||target.Access!=quote.Access||parcels.DefaultPolicyFingerprint(target.Kind,target.Id)!=quote.Policy)
                    throw new InvalidOperationException("Sale preview expired or parcel, listing, currency or recipient policy changed.");
                parcels.RequireTaxTransferDisclosure(parcel.Id,target.Kind,target.Id,quote.TaxStamp);
                payments.Source(caller,quote.Source,parcel.SaleOffer!.Price);var prepared=Prepare(buyer,parcel,quote.Source!=null);var listing=parcel.SaleOffer!;
                ParcelBuyConfirmation.RequireSameTender(quote.Tender, prepared.Payment);
                var credit=new CurrencyCredit{Id=quote.Id,ParcelId=parcel.Id,ListingId=listing.Id,BuyerUid=buyer.PlayerUID,RecipientUid=listing.SellerUid,RecipientKind=listing.SellerKind,
                    CurrencyTag=listing.Price.CurrencyId,BaseUnits=listing.Price.BaseUnits,CurrencySnapshot=JsonSerializer.Serialize(currency.Resolve(listing.Price.CurrencyId)),CreatedUtc=now().ToString("O")};
                var result=payments.Execute(caller,quote.Source,quote.Id,"parcelsale",parcel.Id,listing.Price,prepared.Plan,
                    ()=>transfers.Execute(parcel.Id,quote.Snapshot,target.Kind,target.Id,target.Access,buyer.PlayerUID,quote.TaxStamp,quote.Id,saleCredit:credit),credit:credit,recipientOwner:target.Kind+":"+target.Id);
                if(!result.Succeeded)return result;
                try { ledger.ReconcileLedgerCredits(); }
                catch { /* The committed sale can reconcile on the next retry. */ }
                return FactionOperationResult.Success(result.Message+"\nPrice: "+currency.FormatAmount(credit.CurrencyTag,credit.BaseUnits)+". Seller credit recorded; ledger delivery is retried if unavailable. Ledger ID: "+credit.Id);
            }
            var options=ParcelPaymentService.Options(p);p=options.Arguments;
            if(p.Length!=1&&!(p.Length==3&&p[1]=="faction"))throw new InvalidOperationException("Use /parcel buy <parcel> [faction <faction>] [inventory | ledger <ledger>], then follow the printed confirmation.");
            var record=parcels.Find(caller, p[0]);var recipient=p.Length==1?Recipient(caller,"player",buyer.PlayerUID):Recipient(caller,"faction",p[2]);var source=payments.Source(caller,options.Source,record.SaleOffer?.Price);var ready=Prepare(buyer,record,source!=null);
            var taxes=parcels.PreviewTaxTransfer(record.Id,recipient.Kind,recipient.Id);
            Quotes.RemoveWhere(q => q.Buyer == buyer.PlayerUID);
            string id = parcels.NewAliasedId(RecordAlias.ParcelBuy);
            Quotes[id] = new(id, buyer.PlayerUID, true, record.Id, record.Name, ParcelService.Fingerprint(record), recipient.Kind, recipient.Id,
                recipient.Access, parcels.DefaultPolicyFingerprint(recipient.Kind, recipient.Id), currency.Fingerprint, taxes.Stamp,
                now().AddSeconds(60), source, ready.Payment);
            return FactionOperationResult.Success(Describe(record)+$"\nArea: {record.Area} square blocks | Subplots: {record.Subplots.Count}\nRecipient: {parcels.OwnerDescription(new(){OwnerKind=recipient.Kind,OwnerId=recipient.Id})}\n"
                +$"Payment source: {payments.Describe(caller,source)} | Price: {currency.FormatAmount(record.SaleOffer!.Price.CurrencyId,record.SaleOffer.Price.BaseUnits)}\n"
                +(ready.Payment==null?"":$"Deduct value: {currency.FormatAmount(record.SaleOffer.Price.CurrencyId,ready.Payment.Paid)} | Change: {currency.FormatAmount(record.SaleOffer.Price.CurrencyId,ready.Payment.Change)}\n")
                +"Existing rights are cleared. New access: "+(parcels.DefaultPolicy(recipient.Kind,recipient.Id)?.Name is string name?"recipient faction default policy '"+name+"'":"owner only")
                +". Payment credits the seller, not a server fee.\n"+parcels.DescribeTaxTransfer(taxes)+ParcelBuyConfirmation.Prompt(record.Name,id));
        }
        catch(Exception ex){return FactionOperationResult.Error("Parcel sale purchase rejected: "+ex.Message);}
    }
    public void Forget(string uid) => Quotes.RemoveWhere(q => q.Buyer == uid && q.ListedSale);
    private void Disconnect(IServerPlayer p)=>Forget(p.PlayerUID);
    internal void StartCommandSessions()
    {
        api.Event.PlayerDisconnect+=Disconnect;
    }

    public void Dispose(){api.Event.PlayerDisconnect-=Disconnect;Quotes.RemoveWhere(q => q.ListedSale);}
}
