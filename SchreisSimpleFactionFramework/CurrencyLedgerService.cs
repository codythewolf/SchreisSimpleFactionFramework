using System;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencyLedgerService : IDisposable
{
    private readonly ICoreServerAPI api;private readonly ParcelService parcels;private readonly CurrencyService currency;
    private readonly EconomyService? economy;
    public CurrencyLedgerService(ICoreServerAPI api,ParcelService parcels,CurrencyService currency,EconomyService? economy=null){this.api=api;this.parcels=parcels;this.currency=currency;this.economy=economy;}
    public void ReconcileLedgerCredits()
    {
        if(economy==null || !currency.Journal.IsAvailable)return;
        CurrencyCredit[] credits;
        try{credits=parcels.Credits().Where(c=>c.Delivery=="ledger"&&c.PayoutState=="pending").ToArray();}
        catch{return; /* The unavailable register retains its existing recovery fault. */}
        foreach(var credit in credits)
        {
            try
            {
                var funding=currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.Id);
                if(!FundingMatches(credit,funding)||funding!.CreditPlan?.Delivery!="ledger")throw new RecoveryRequiredException("Seller credit and funding journal disagree.");
                if(funding.PaymentLedgerId!=null)
                {
                    var reservation=economy.Data().ParcelPayments.SingleOrDefault(p=>p.Id==credit.Id);
                    if(reservation==null||reservation.State=="cancelled"||reservation.LedgerId!=funding.PaymentLedgerId||reservation.Kind!="parcelsale"
                        ||reservation.Actor!=credit.BuyerUid||reservation.ParcelId!=credit.ParcelId||reservation.Cost.CurrencyId!=credit.CurrencyTag||reservation.Cost.BaseUnits!=credit.BaseUnits)
                        throw new RecoveryRequiredException("Seller proceeds lack matching ledger funding evidence.");
                }
                currency.Journal.ConfirmWorldCommit(credit.Id);
                string payout=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("parcel-ledger-proceeds/"+credit.Id)))[..32].ToLowerInvariant();
                economy.CreditParcelSeller(credit,payout);
                EconomyService.Require(parcels.SettleCredit(credit.Id,credit.RecipientUid,payout));
            }
            catch(Exception ex){try{if(credit.LastMessage!=ex.Message)parcels.CreditMessage(credit.Id,ex.Message);}catch{/* Preserve uncertain evidence for review. */}}
        }
    }
    private static bool FundingMatches(CurrencyCredit credit,CurrencyTransaction? funding)=>funding!=null&&funding.Kind=="parcelsale"&&funding.ActionId==credit.Id&&funding.ReferenceId==credit.ParcelId&&funding.PayerUid==credit.BuyerUid&&funding.Cost?.CurrencyId==credit.CurrencyTag&&funding.Cost.BaseUnits==credit.BaseUnits&&(funding.CreditPlan==null||(funding.CreditPlan.RecipientUid==credit.RecipientUid&&funding.CreditPlan.ListingId==credit.ListingId&&funding.CreditPlan.RecipientKind==credit.RecipientKind&&funding.CreditPlan.Delivery==credit.Delivery&&funding.CreditPlan.CurrencyTag==credit.CurrencyTag&&funding.CreditPlan.BaseUnits==credit.BaseUnits));
    public bool IsCurrencyReferenced(string tag)
    {
        if(!currency.Journal.IsAvailable)throw new InvalidOperationException("Currency journal unavailable; cannot validate outstanding references.");
        return parcels.Credits().Any(c=>c.CurrencyTag==tag&&(c.PayoutState!="paid" || (c.Delivery=="ledger"?c.PayoutId==null||economy?.HasCommitted(c.PayoutId)!=true:currency.Journal.Transactions.SingleOrDefault(t=>t.Id==c.PayoutId)?.State!="committed")))
            ||currency.Journal.Transactions.Any(t=>(t.Cost?.CurrencyId==tag||t.Costs?.Any(c=>c.CurrencyId==tag)==true)&&t.State is "prepared" or "review");
    }
    public string Describe(CurrencyCredit credit)
    {
        var definition=JsonSerializer.Deserialize<CurrencyDefinition>(credit.CurrencySnapshot)!;
        string amount=CurrencyAmountFormatter.BaseUnits(credit.CurrencyTag,definition,credit.BaseUnits);
        var funding=currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.Id);
        var delivery=currency.Journal.Transactions.LastOrDefault(t=>t.Kind=="creditpayout"&&t.ReferenceId==credit.Id&&t.State is "prepared" or "review");
        var finalPayout=credit.PayoutId==null?null:currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.PayoutId);
        bool payoutValid=credit.Delivery=="ledger"?credit.PayoutId!=null&&economy?.HasCommitted(credit.PayoutId)==true:finalPayout!=null&&finalPayout.State is not ("review" or "rolledback");
        string state=!FundingMatches(credit,funding)||funding!.State is "review" or "rolledback"||(credit.PayoutState=="paid"&&!payoutValid)?"needs review":delivery?.State=="review"?"needs review":delivery?.State=="prepared"?"delivering":credit.PayoutState;
        string transaction=funding?.State=="prepared"?"committed in world; journal recovery pending":funding?.State??"missing journal";
        return $"{credit.Id}: parcelsale | transaction={transaction} | payout={state}\nParcel: {credit.ParcelId} | Buyer: {credit.BuyerUid} | Recipient: {credit.RecipientKind}:{credit.RecipientUid} | Delivery: {credit.Delivery}\nValue: {amount} (tag={credit.CurrencyTag}) | Created: {credit.CreatedUtc}\nPayout ID: {credit.PayoutId??"none"} | Paid: {credit.PaidUtc??"not yet"}\n{credit.LastMessage}";
    }
    public FactionOperationResult Collect(IPlayer player,string? creditId=null)
    {
        int paid=0;
        try
        {
            currency.Journal.EnsureReady(player);parcels.EnsurePurchaseReady();ReconcileLedgerCredits();
            var entries=parcels.Credits().Where(c=>c.RecipientUid==player.PlayerUID&&(creditId==null||c.Id==creditId)).OrderBy(c=>c.CreatedUtc).ThenBy(c=>c.Id).ToArray();
            if(creditId!=null&&entries.Length==0)throw new InvalidOperationException("No credit with that ID belongs to you.");
            foreach(var credit in entries.Where(c=>c.PayoutState=="pending"&&c.Delivery=="inventory"))
            {
                try
                {
                    var funding=currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.Id);
                    if(!FundingMatches(credit,funding))
                        throw new InvalidOperationException("Funding journal and credit disagree; administrator review required.");
                    currency.Journal.ConfirmWorldCommit(credit.Id);
                    var plan=new CurrencyInventoryPlan(api.World);currency.PrepareCredit(plan,player,new(){CurrencyId=credit.CurrencyTag,BaseUnits=credit.BaseUnits});
                    string payout=Guid.NewGuid().ToString("N");
                    var result=currency.Journal.Execute(payout,"creditpayout",payout,player,null,new(){CurrencyId=credit.CurrencyTag,BaseUnits=credit.BaseUnits},plan,
                        ()=>parcels.SettleCredit(credit.Id,player.PlayerUID,payout),referenceId:credit.Id,creditPlan:credit);
                    if(!result.Succeeded)throw new InvalidOperationException(result.Message);paid++;
                }
                catch(Exception ex)
                {
                    try{parcels.CreditMessage(credit.Id,ex.Message);}catch{/* Preserve unresolved ledger state; recovery/financial guards remain authoritative. */}
                    return FactionOperationResult.Error($"Collected {paid} whole credit(s). Credit {credit.Id} remains pending or needs review: {ex.Message} Make room or resolve the issue, then retry /currency collect {credit.Id}.");
                }
            }
            return FactionOperationResult.Success(paid==0?"No pending currency credits to collect.":$"Collected {paid} whole currency credit(s). Completed entries remain in the ledger.");
        }
        catch(Exception ex){return FactionOperationResult.Error("Collection unavailable: "+ex.Message);}
    }
    public FactionOperationResult Inspect(Caller caller,string[] p)
    {
        try
        {
            bool admin=caller.HasPrivilege(Privilege.controlserver);string? uid=caller.Player?.PlayerUID;
            if(!admin&&string.IsNullOrWhiteSpace(uid))throw new InvalidOperationException("Ledger inspection requires an identified player or administrator privilege.");
            CurrencyCredit[] credits;string warning="";
            try{credits=parcels.Credits().Where(c=>admin||c.BuyerUid==uid||c.RecipientUid==uid).ToArray();}
            catch(Exception ex){credits=Array.Empty<CurrencyCredit>();warning="World credit register unavailable: "+ex.Message+"\n";}
            var journal=currency.Journal.Transactions.Where(t=>admin||t.PayerUid==uid||t.RecipientUid==uid||t.CreditPlan?.RecipientUid==uid||credits.Any(c=>c.Id==t.Id||c.Id==t.ReferenceId)).ToArray();
            if(p.Length==1 && p[0]!="list")
            {
                var credit=credits.FirstOrDefault(c=>c.Id==p[0]||c.PayoutId==p[0]);if(credit!=null)return FactionOperationResult.Success(Describe(credit));
                var txn=journal.SingleOrDefault(t=>t.Id==p[0])??throw new InvalidOperationException("Transaction not found or not available to you.");
                return FactionOperationResult.Success(warning+$"{txn.Id}: {txn.Kind} | {JournalState(txn)} | Reference: {txn.ReferenceId??txn.ActionId}\nInventory participant/payer: {txn.PayerUid} | Payment source: {txn.PaymentLedgerId??"carried inventory"} | Recipient: {txn.CreditPlan?.RecipientUid??txn.RecipientUid??"none"}\nCurrency value: {JournalAmount(txn)}\nCreated: {txn.CreatedUtc}\n{txn.Message}");
            }
            if(p.Length>1)throw new InvalidOperationException("Use /currency ledger [transactionId].");
            var lines=credits.Select(c=>(Date:c.CreatedUtc,Text:Describe(c))).Concat(journal.Where(t=>!credits.Any(c=>c.Id==t.Id)).Select(t=>(Date:t.CreatedUtc,Text:$"{t.Id}: {t.Kind} | {JournalState(t)} | {JournalAmount(t)} | Reference: {t.ReferenceId??t.ActionId}"))).OrderByDescending(r=>r.Date).Take(30).Select(r=>r.Text).ToArray();
            return FactionOperationResult.Success(warning+(lines.Length==0?"No ledger entries available.":"Transaction ledger (latest 30):\n"+string.Join("\n",lines)));
        }
        catch(Exception ex){return FactionOperationResult.Error("Ledger inspection rejected: "+ex.Message);}
    }
    private string JournalState(CurrencyTransaction t)
    {
        if(t.Kind is not ("parcelsale" or "creditpayout"))return t.State;
        try
        {
            bool committed=parcels.HasCompletedLedgerAction(t.Kind,t.ActionId,t.ReferenceId);
            if((t.State=="committed"&&!committed)||(t.State=="rolledback"&&committed))return "needs review (journal/world mismatch)";
            return t.State=="prepared"&&committed?"committed in world; journal recovery pending":t.State;
        }
        catch{return "needs review (world ledger evidence unavailable)";}
    }
    private static string JournalAmount(CurrencyTransaction t)
    {
        if(t.Costs!=null)
        {
            try { var c=JsonSerializer.Deserialize<CurrencyCatalogue>(t.CatalogueSnapshot)!;return t.Costs.Count==0?"no currency component":string.Join(", ",t.Costs.Select(cost=>CurrencyAmountFormatter.BaseUnits(cost.CurrencyId,c.Currencies[cost.CurrencyId],cost.BaseUnits))); }
            catch { return string.Join(", ",t.Costs.Select(cost=>$"{cost.BaseUnits} {cost.CurrencyId} base units")); }
        }
        if(t.Cost==null)return "no currency component";
        try{var catalogue=JsonSerializer.Deserialize<CurrencyCatalogue>(t.CatalogueSnapshot)!;return CurrencyAmountFormatter.BaseUnits(t.Cost.CurrencyId,catalogue.Currencies[t.Cost.CurrencyId],t.Cost.BaseUnits);}
        catch{return $"{t.Cost.BaseUnits} {t.Cost.CurrencyId} base units";}
    }
    private void OnPlayerNowPlaying(IServerPlayer player)
    {
        try
        {
            if(!parcels.Credits().Any(c=>c.RecipientUid==player.PlayerUID&&c.PayoutState=="pending"))return;
            var result=Collect(player);player.SendMessage(GlobalConstants.GeneralChatGroup,result.Message,result.Succeeded?EnumChatType.Notification:EnumChatType.CommandError);
        }
        catch(Exception ex){api.Logger.Warning("[FactionFramework] Automatic credit collection deferred: "+ex.Message);}
    }
    public void RegisterCommands()
    {
        var root=api.ChatCommands.First(c=>c.Key=="currency").Value;
        root.BeginSubCommand("ledger").WithDescription("Inspect your credits and transactions; administrators can inspect all.").WithArgs(new FactionQuotedOptionsParser("optional transaction ID"))
            .HandleWith(a=>{var r=Inspect(a.Caller,(string[])a[0]);return r.Succeeded?TextCommandResult.Success(r.Message):TextCommandResult.Error(r.Message);}).EndSubCommand();
        root.BeginSubCommand("collect").WithDescription("Collect whole pending credits into carried storage.").WithArgs(new FactionQuotedOptionsParser("optional credit ID"))
            .HandleWith(a=>{var p=(string[])a[0];var r=a.Caller.Player==null||p.Length>1?FactionOperationResult.Error("Use /currency collect [creditId] as a player."):Collect(a.Caller.Player,p.Length==0?null:p[0]);return r.Succeeded?TextCommandResult.Success(r.Message):TextCommandResult.Error(r.Message);}).EndSubCommand();
        api.Event.PlayerNowPlaying+=OnPlayerNowPlaying;
    }
    public void Dispose(){api.Event.PlayerNowPlaying-=OnPlayerNowPlaying;}
}
