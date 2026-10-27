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
    public CurrencyLedgerService(ICoreServerAPI api,ParcelService parcels,CurrencyService currency){this.api=api;this.parcels=parcels;this.currency=currency;}
    private static bool FundingMatches(CurrencyCredit credit,CurrencyTransaction? funding)=>funding!=null&&funding.Kind=="parcelsale"&&funding.ActionId==credit.Id&&funding.ReferenceId==credit.ParcelId&&funding.PayerUid==credit.BuyerUid&&funding.Cost?.CurrencyId==credit.CurrencyTag&&funding.Cost.BaseUnits==credit.BaseUnits&&(funding.CreditPlan==null||(funding.CreditPlan.RecipientUid==credit.RecipientUid&&funding.CreditPlan.ListingId==credit.ListingId));
    public bool IsCurrencyReferenced(string tag)
    {
        if(!currency.Journal.IsAvailable)throw new InvalidOperationException("Currency journal unavailable; cannot validate outstanding references.");
        return parcels.Credits().Any(c=>c.CurrencyTag==tag&&(c.PayoutState!="paid" || currency.Journal.Transactions.SingleOrDefault(t=>t.Id==c.PayoutId)?.State!="committed"))
            ||currency.Journal.Transactions.Any(t=>t.Cost?.CurrencyId==tag&&t.State is "prepared" or "review");
    }
    public string Describe(CurrencyCredit credit)
    {
        var definition=JsonSerializer.Deserialize<CurrencyDefinition>(credit.CurrencySnapshot)!;
        string amount=CurrencyAmountFormatter.BaseUnits(credit.CurrencyTag,definition,credit.BaseUnits);
        var funding=currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.Id);
        var delivery=currency.Journal.Transactions.LastOrDefault(t=>t.Kind=="creditpayout"&&t.ReferenceId==credit.Id&&t.State is "prepared" or "review");
        var finalPayout=credit.PayoutId==null?null:currency.Journal.Transactions.SingleOrDefault(t=>t.Id==credit.PayoutId);
        string state=!FundingMatches(credit,funding)||funding!.State is "review" or "rolledback"||(credit.PayoutState=="paid"&&(finalPayout==null||finalPayout.State is "review" or "rolledback"))?"needs review":delivery?.State=="review"?"needs review":delivery?.State=="prepared"?"delivering":credit.PayoutState;
        string transaction=funding?.State=="prepared"?"committed in world; journal recovery pending":funding?.State??"missing journal";
        return $"{credit.Id}: parcelsale | transaction={transaction} | payout={state}\nParcel: {credit.ParcelId} | Buyer: {credit.BuyerUid} | Recipient: {credit.RecipientUid}\nValue: {amount} (tag={credit.CurrencyTag}) | Created: {credit.CreatedUtc}\nPayout ID: {credit.PayoutId??"none"} | Paid: {credit.PaidUtc??"not yet"}\n{credit.LastMessage}";
    }
    public FactionOperationResult Collect(IPlayer player,string? creditId=null)
    {
        int paid=0;
        try
        {
            currency.Journal.EnsureReady(player);parcels.EnsurePurchaseReady();
            var entries=parcels.Credits().Where(c=>c.RecipientUid==player.PlayerUID&&(creditId==null||c.Id==creditId)).OrderBy(c=>c.CreatedUtc).ThenBy(c=>c.Id).ToArray();
            if(creditId!=null&&entries.Length==0)throw new InvalidOperationException("No credit with that ID belongs to you.");
            foreach(var credit in entries.Where(c=>c.PayoutState=="pending"))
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
            CurrencyCredit[] credits;string warning="";
            try{credits=parcels.Credits().Where(c=>admin||c.BuyerUid==uid||c.RecipientUid==uid).ToArray();}
            catch(Exception ex){credits=Array.Empty<CurrencyCredit>();warning="World credit register unavailable: "+ex.Message+"\n";}
            var journal=currency.Journal.Transactions.Where(t=>admin||t.PayerUid==uid||t.RecipientUid==uid||t.CreditPlan?.RecipientUid==uid||credits.Any(c=>c.Id==t.Id||c.Id==t.ReferenceId)).ToArray();
            if(p.Length==1 && p[0]!="list")
            {
                var credit=credits.FirstOrDefault(c=>c.Id==p[0]||c.PayoutId==p[0]);if(credit!=null)return FactionOperationResult.Success(Describe(credit));
                var txn=journal.SingleOrDefault(t=>t.Id==p[0])??throw new InvalidOperationException("Transaction not found or not available to you.");
                return FactionOperationResult.Success(warning+$"{txn.Id}: {txn.Kind} | {JournalState(txn)} | Reference: {txn.ReferenceId??txn.ActionId}\nInventory participant/payer: {txn.PayerUid} | Recipient: {txn.CreditPlan?.RecipientUid??txn.RecipientUid??"none"}\nCurrency value: {JournalAmount(txn)}\nCreated: {txn.CreatedUtc}\n{txn.Message}");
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
