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
    private sealed record Quote(string Id,string Buyer,string Parcel,string Snapshot,string Kind,string OwnerId,string Access,string Policy,string Catalogue,string TaxStamp,DateTimeOffset Expires,string? Source);
    private readonly ICoreServerAPI api;private readonly ParcelService parcels;private readonly FactionService factions;private readonly CurrencyService currency;private readonly CurrencyLedgerService ledger;private readonly ParcelTransferService transfers;private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<string,Quote> quotes=new();
    private readonly ParcelPaymentService payments;
    private readonly bool ledgerProceeds;
    public ParcelSaleService(ICoreServerAPI api,ParcelService parcels,FactionService factions,CurrencyService currency,CurrencyLedgerService ledger,Func<DateTimeOffset>? now=null,ParcelPaymentService? payments=null,bool legacyInventoryCredits=false)
    {this.api=api;this.parcels=parcels;this.factions=factions;this.currency=currency;this.ledger=ledger;transfers=new(parcels);this.now=now??(()=>DateTimeOffset.UtcNow);this.payments=payments??new(currency,parcels);ledgerProceeds=!legacyInventoryCredits;}
    public bool HandlesBuy(Caller caller, string[] p)
    {
        if(p.Length==2&&p[0]=="confirm")return quotes.ContainsKey(p[1]);
        try{return p.Length>0&&parcels.Find(caller, p[0]).SaleOffer!=null;}catch{return false;}
    }
    public string Describe(ParcelRecord parcel)
    {
        var listing=parcel.SaleOffer;if(listing==null)return "No sale listing.";
        string amount;try{amount=currency.FormatAmount(listing.Price.CurrencyId,listing.Price.BaseUnits);}catch{amount=$"{listing.Price.BaseUnits} {listing.Price.CurrencyId} base units";}
        return $"For sale: '{parcel.Name}' (ID={parcel.Id}) | Price: {amount} | Seller: {listing.SellerKind}:{listing.SellerUid} | Listing ID: {listing.Id}\nSeller receives proceeds in the owning player or faction ledger, including while offline. Ownership and access reset on confirmed purchase.";
    }
    public FactionOperationResult List(Caller caller,string[] p)
    {
        try
        {
            if(p.Length==0||p.Length==1&&p[0]=="list")return FactionOperationResult.Success(string.Join("\n",parcels.Snapshot().Parcels.Where(x=>x.SaleOffer!=null).Select(Describe)) is string text&&text.Length>0?text:"No player parcels listed for sale.");
            if(p.Length==2&&p[1]=="info")return FactionOperationResult.Success(Describe(parcels.Find(caller, p[0])));
            if(p.Length==2&&p[1]=="cancel")return parcels.SetSale(caller,p[0],null);
            if(p.Length!=3||!long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long price)||price<1||price>CurrencyMath.MaxValue)
                throw new InvalidOperationException("Use /parcel sale <parcel> <currencyTag> <positiveBaseUnits>; <parcel> info|cancel; or list.");
            currency.Resolve(p[1]);var owner=caller.Player??throw new InvalidOperationException("Listing requires the player owner.");
            var offered=parcels.Find(caller,p[0]);
            var result=parcels.SetSale(caller,p[0],new(){Id=Guid.NewGuid().ToString("N"),SellerUid=offered.OwnerId!,SellerKind=offered.OwnerKind,Price=new(){CurrencyId=p[1],BaseUnits=price}});
            return result.Succeeded?FactionOperationResult.Success(result.Message+"\n"+Describe(parcels.Find(caller, p[0]))):result;
        }
        catch(Exception ex){return FactionOperationResult.Error("Parcel sale rejected: "+ex.Message);}
    }
    private (string Kind,string Id,string Access) Recipient(Caller caller,string kind,string id)
    {
        var player=caller.Player??throw new InvalidOperationException("Purchase requires a player.");
        if(kind=="player"){if(id!=player.PlayerUID)throw new InvalidOperationException("Buy personal land for yourself.");return(kind,id,id);}
        var faction=factions.GetFactions().FirstOrDefault(f=>f.Id==id||f.Name.Equals(id,StringComparison.OrdinalIgnoreCase))??throw new InvalidOperationException("Unknown faction.");
        if(faction.RemovalPending||faction.OwnershipTransition!=null||faction.LeaderUid!=player.PlayerUID)throw new InvalidOperationException("Only the current faction Leader can buy for an available faction.");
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
            if(p.Length==2&&p[0]=="confirm")
            {
                if(!quotes.TryGetValue(p[1],out var quote)||quote.Buyer!=buyer.PlayerUID)throw new InvalidOperationException("Sale preview missing or belongs to another buyer.");quotes.Remove(p[1]);
                var parcel=parcels.Find(quote.Parcel);var target=Recipient(caller,quote.Kind,quote.OwnerId);
                if(quote.Expires<=now()||ParcelService.Fingerprint(parcel)!=quote.Snapshot||currency.Fingerprint!=quote.Catalogue||target.Access!=quote.Access||parcels.DefaultPolicyFingerprint(target.Kind,target.Id)!=quote.Policy)
                    throw new InvalidOperationException("Sale preview expired or parcel, listing, currency or recipient policy changed.");
                parcels.RequireTaxTransferDisclosure(parcel.Id,target.Kind,target.Id,quote.TaxStamp);
                payments.Source(caller,quote.Source,parcel.SaleOffer!.Price);var prepared=Prepare(buyer,parcel,quote.Source!=null);var listing=parcel.SaleOffer!;
                var credit=new CurrencyCredit{Delivery=ledgerProceeds||listing.SellerKind=="faction"?"ledger":"inventory",Id=quote.Id,ParcelId=parcel.Id,ListingId=listing.Id,BuyerUid=buyer.PlayerUID,RecipientUid=listing.SellerUid,RecipientKind=listing.SellerKind,
                    CurrencyTag=listing.Price.CurrencyId,BaseUnits=listing.Price.BaseUnits,CurrencySnapshot=JsonSerializer.Serialize(currency.Resolve(listing.Price.CurrencyId)),CreatedUtc=now().ToString("O")};
                var result=payments.Execute(caller,quote.Source,quote.Id,"parcelsale",parcel.Id,listing.Price,prepared.Plan,
                    ()=>transfers.Execute(parcel.Id,quote.Snapshot,target.Kind,target.Id,target.Access,buyer.PlayerUID,quote.TaxStamp,quote.Id,saleCredit:credit),credit:credit,recipientOwner:target.Kind+":"+target.Id);
                if(!result.Succeeded)return result;
                try{if(ledgerProceeds){ledger.ReconcileLedgerCredits();}else{var seller=api.Server.Players.FirstOrDefault(s=>s.PlayerUID==credit.RecipientUid&&s.ConnectionState==EnumClientState.Playing);if(seller!=null){var payout=ledger.Collect(seller,credit.Id);seller.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup,"Sale proceeds credit "+credit.Id+": "+payout.Message,payout.Succeeded?EnumChatType.Notification:EnumChatType.CommandError);}}}catch{/* Sale and seller credit are already committed; collection can be retried. */}
                return FactionOperationResult.Success(result.Message+"\nPrice: "+currency.FormatAmount(credit.CurrencyTag,credit.BaseUnits)+". Seller credit recorded; ledger delivery is retried if unavailable. Ledger ID: "+credit.Id);
            }
            var options=ParcelPaymentService.Options(p);p=options.Arguments;
            if(p.Length!=1&&!(p.Length==3&&p[1]=="faction"))throw new InvalidOperationException("Use /parcel buy <parcel> [faction <faction>] [inventory | ledger <ledger>], then /parcel buy confirm <token>.");
            var record=parcels.Find(caller, p[0]);var recipient=p.Length==1?Recipient(caller,"player",buyer.PlayerUID):Recipient(caller,"faction",p[2]);var source=payments.Source(caller,options.Source,record.SaleOffer?.Price);var ready=Prepare(buyer,record,source!=null);
            var taxes=parcels.PreviewTaxTransfer(record.Id,recipient.Kind,recipient.Id);
            foreach(var old in quotes.Values.Where(q=>q.Buyer==buyer.PlayerUID||q.Expires<=now()).ToArray())quotes.Remove(old.Id);
            string id=Guid.NewGuid().ToString("N");quotes[id]=new(id,buyer.PlayerUID,record.Id,ParcelService.Fingerprint(record),recipient.Kind,recipient.Id,recipient.Access,parcels.DefaultPolicyFingerprint(recipient.Kind,recipient.Id),currency.Fingerprint,taxes.Stamp,now().AddSeconds(60),source);
            return FactionOperationResult.Success(Describe(record)+$"\nArea: {record.Area} square blocks | Subplots: {record.Subplots.Count}\nRecipient: {parcels.OwnerDescription(new(){OwnerKind=recipient.Kind,OwnerId=recipient.Id})}\n"
                +$"Payment source: {payments.Describe(caller,source)} | Price: {currency.FormatAmount(record.SaleOffer!.Price.CurrencyId,record.SaleOffer.Price.BaseUnits)}\n"
                +(ready.Payment==null?"":$"Deduct value: {currency.FormatAmount(record.SaleOffer.Price.CurrencyId,ready.Payment.Paid)} | Change: {currency.FormatAmount(record.SaleOffer.Price.CurrencyId,ready.Payment.Change)}\n")
                +"Existing rights are cleared. New access: "+(parcels.DefaultPolicy(recipient.Kind,recipient.Id)?.Name is string name?"recipient faction default policy '"+name+"'":"owner only")
                +". Payment credits the seller, not a server fee.\n"+parcels.DescribeTaxTransfer(taxes)+"\nConfirm within 60 seconds:\n/parcel buy confirm "+id);
        }
        catch(Exception ex){return FactionOperationResult.Error("Parcel sale purchase rejected: "+ex.Message);}
    }
    public void Forget(string uid){foreach(var q in quotes.Values.Where(q=>q.Buyer==uid).ToArray())quotes.Remove(q.Id);}
    private void Disconnect(IServerPlayer p)=>Forget(p.PlayerUID);
    public void RegisterCommands()
    {
        api.ChatCommands.First(c=>c.Key=="parcel").Value.BeginSubCommand("sale").WithDescription("List or cancel a player or faction parcel sale (owner/Leader).").WithArgs(new FactionQuotedOptionsParser("sale operation"))
            .HandleWith(a=>{var r=List(a.Caller,(string[])a[0]);return r.Succeeded?TextCommandResult.Success(NativeChatText.Escape(r.Message)):TextCommandResult.Error(NativeChatText.Escape(r.Message));}).EndSubCommand();
        api.Event.PlayerDisconnect+=Disconnect;
    }
    public void Dispose(){api.Event.PlayerDisconnect-=Disconnect;quotes.Clear();}
}
