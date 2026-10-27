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
    private sealed record Quote(string Id,string Buyer,string Parcel,string Snapshot,string Kind,string OwnerId,string Access,string Policy,string Catalogue,DateTimeOffset Expires);
    private readonly ICoreServerAPI api;private readonly ParcelService parcels;private readonly FactionService factions;private readonly CurrencyService currency;private readonly CurrencyLedgerService ledger;private readonly ParcelTransferService transfers;private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<string,Quote> quotes=new();
    public ParcelSaleService(ICoreServerAPI api,ParcelService parcels,FactionService factions,CurrencyService currency,CurrencyLedgerService ledger,Func<DateTimeOffset>? now=null)
    {this.api=api;this.parcels=parcels;this.factions=factions;this.currency=currency;this.ledger=ledger;transfers=new(parcels);this.now=now??(()=>DateTimeOffset.UtcNow);}
    public bool HandlesBuy(string[] p)
    {
        if(p.Length==2&&p[0]=="confirm")return quotes.ContainsKey(p[1]);
        try{return p.Length>0&&parcels.Find(p[0]).OwnerKind=="player";}catch{return false;}
    }
    public string Describe(ParcelRecord parcel)
    {
        var listing=parcel.SaleOffer;if(listing==null)return "No player sale listing.";
        string amount;try{amount=currency.FormatAmount(listing.Price.CurrencyId,listing.Price.BaseUnits);}catch{amount=$"{listing.Price.BaseUnits} {listing.Price.CurrencyId} base units";}
        return $"For sale: '{parcel.Name}' (ID={parcel.Id}) | Price: {amount} | Seller: {listing.SellerUid} | Listing ID: {listing.Id}\nSeller receives a durable credit, including while offline. Ownership and access reset on confirmed purchase.";
    }
    public FactionOperationResult List(Caller caller,string[] p)
    {
        try
        {
            if(p.Length==0||p.Length==1&&p[0]=="list")return FactionOperationResult.Success(string.Join("\n",parcels.Snapshot().Parcels.Where(x=>x.SaleOffer!=null).Select(Describe)) is string text&&text.Length>0?text:"No player parcels listed for sale.");
            if(p.Length==2&&p[1]=="info")return FactionOperationResult.Success(Describe(parcels.Find(p[0])));
            if(p.Length==2&&p[1]=="cancel")return parcels.SetSale(caller,p[0],null);
            if(p.Length!=3||!long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long price)||price<1||price>CurrencyMath.MaxValue)
                throw new InvalidOperationException("Use /parcel sale <parcel> <currencyTag> <positiveBaseUnits>; <parcel> info|cancel; or list.");
            currency.Resolve(p[1]);var owner=caller.Player??throw new InvalidOperationException("Listing requires the player owner.");
            var result=parcels.SetSale(caller,p[0],new(){Id=Guid.NewGuid().ToString("N"),SellerUid=owner.PlayerUID,Price=new(){CurrencyId=p[1],BaseUnits=price}});
            return result.Succeeded?FactionOperationResult.Success(result.Message+"\n"+Describe(parcels.Find(p[0]))):result;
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
    private (CurrencyInventoryPlan Plan,CurrencySelection Payment) Prepare(IPlayer buyer,ParcelRecord parcel)
    {
        parcels.EnsurePurchaseReady();var listing=parcel.SaleOffer??throw new InvalidOperationException("No active player sale listing.");
        if(parcel.IsDraft||parcel.OwnerKind!="player"||listing.SellerUid!=parcel.OwnerId||listing.SellerUid==buyer.PlayerUID)throw new InvalidOperationException("Listing ownership changed or you are the seller.");
        if(parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:",StringComparison.Ordinal))throw new InvalidOperationException("Native protection requires review.");
        var plan=new CurrencyInventoryPlan(api.World);var payment=currency.Prepare(plan,buyer,listing.Price);return(plan,payment);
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
                var prepared=Prepare(buyer,parcel);var listing=parcel.SaleOffer!;
                var credit=new CurrencyCredit{Id=quote.Id,ParcelId=parcel.Id,ListingId=listing.Id,BuyerUid=buyer.PlayerUID,RecipientUid=listing.SellerUid,
                    CurrencyTag=listing.Price.CurrencyId,BaseUnits=listing.Price.BaseUnits,CurrencySnapshot=JsonSerializer.Serialize(currency.Resolve(listing.Price.CurrencyId)),CreatedUtc=now().ToString("O")};
                var result=currency.Journal.Execute(quote.Id,"parcelsale",quote.Id,buyer,null,listing.Price,prepared.Plan,
                    ()=>transfers.Execute(parcel.Id,quote.Snapshot,target.Kind,target.Id,target.Access,buyer.PlayerUID,quote.Id,saleCredit:credit),referenceId:parcel.Id,creditPlan:credit);
                if(!result.Succeeded)return result;
                try{var seller=api.Server.Players.FirstOrDefault(s=>s.PlayerUID==credit.RecipientUid&&s.ConnectionState==EnumClientState.Playing);if(seller!=null){var payout=ledger.Collect(seller,credit.Id);seller.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup,"Sale proceeds credit "+credit.Id+": "+payout.Message,payout.Succeeded?EnumChatType.Notification:EnumChatType.CommandError);}}catch{/* Sale and seller credit are already committed; collection can be retried. */}
                return FactionOperationResult.Success(result.Message+"\nPrice: "+currency.FormatAmount(credit.CurrencyTag,credit.BaseUnits)+". Seller credit recorded; offline/full-inventory payouts remain pending. Ledger ID: "+credit.Id);
            }
            if(p.Length!=1&&!(p.Length==3&&p[1]=="faction"))throw new InvalidOperationException("Use /parcel buy <parcel> [faction <faction>], then /parcel buy confirm <token>.");
            var record=parcels.Find(p[0]);var recipient=p.Length==1?Recipient(caller,"player",buyer.PlayerUID):Recipient(caller,"faction",p[2]);var ready=Prepare(buyer,record);
            foreach(var old in quotes.Values.Where(q=>q.Buyer==buyer.PlayerUID||q.Expires<=now()).ToArray())quotes.Remove(old.Id);
            string id=Guid.NewGuid().ToString("N");quotes[id]=new(id,buyer.PlayerUID,record.Id,ParcelService.Fingerprint(record),recipient.Kind,recipient.Id,recipient.Access,parcels.DefaultPolicyFingerprint(recipient.Kind,recipient.Id),currency.Fingerprint,now().AddSeconds(60));
            return FactionOperationResult.Success(Describe(record)+$"\nArea: {record.Area} square blocks | Subplots: {record.Subplots.Count}\nRecipient: {parcels.OwnerDescription(new(){OwnerKind=recipient.Kind,OwnerId=recipient.Id})}\n"
                +$"Deduct value: {currency.FormatAmount(record.SaleOffer!.Price.CurrencyId,ready.Payment.Paid)} | Change: {currency.FormatAmount(record.SaleOffer.Price.CurrencyId,ready.Payment.Change)}\n"
                +"Existing rights are cleared. New access: "+(parcels.DefaultPolicy(recipient.Kind,recipient.Id)?.Name is string name?"recipient faction default policy '"+name+"'":"owner only")
                +". Payment credits the seller, not a server fee. Confirm within 60 seconds:\n/parcel buy confirm "+id);
        }
        catch(Exception ex){return FactionOperationResult.Error("Player parcel purchase rejected: "+ex.Message);}
    }
    private void Disconnect(IServerPlayer p){foreach(var q in quotes.Values.Where(q=>q.Buyer==p.PlayerUID).ToArray())quotes.Remove(q.Id);}
    public void RegisterCommands()
    {
        api.ChatCommands.First(c=>c.Key=="parcel").Value.BeginSubCommand("sale").WithDescription("List or cancel a player-owned parcel sale.").WithArgs(new FactionQuotedOptionsParser("sale operation"))
            .HandleWith(a=>{var r=List(a.Caller,(string[])a[0]);return r.Succeeded?TextCommandResult.Success(r.Message):TextCommandResult.Error(r.Message);}).EndSubCommand();
        api.Event.PlayerDisconnect+=Disconnect;
    }
    public void Dispose(){api.Event.PlayerDisconnect-=Disconnect;quotes.Clear();}
}
