using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed partial class InfluenceScenarios
{
    private void Currencies()=>Good(Mod.Currencies!.Edit(c=>{c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Coin",BaseUnits=1}]};c.Currencies["credits"]=new(){Enabled=true,DisplayName="Credits",Items=[new(){Id="1",ItemCode="game:ingot-tin",DisplayName="Credit",BaseUnits=1}]};}));
    private static InfluenceRule Rule(InfluenceRuleKind kind,decimal amount=0,string? reference=null)=>new(){Type=new(){Kind=kind,Reference=reference},BaseValue=amount};
    private long Ledger(string faction,string tag)=>Mod.Economy!.InspectRegister(Admin).Ledgers.Single(l=>l.OwnerKind=="faction"&&l.OwnerId==Find(faction)!.Id).Currencies.Single(c=>c.Tag==tag).Value;
    private void Deposit(Atlas.Api.ITestPlayer p,string faction,string code,string tag,int quantity){Hold(p,code,quantity);Good(Mod.Economy!.Deposit(As(p),"faction:"+faction,tag));}
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MultiCurrencyLedgerPaymentUsesPrePaymentBalanceAndNeverSubstitutesARevokedGrant()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiPayLeader");await Found(p,"town","Fund Town");Currencies();Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.LedgerBalance,8,"coins"),Rule(InfluenceRuleKind.CurrencyCost,6,"coins"),Rule(InfluenceRuleKind.CurrencyCost,4,"credits"),Rule(InfluenceRuleKind.ItemCost,1,"game:ingot-iron"),Rule(InfluenceRuleKind.AdminAuthorization)]});Deposit(p,"Fund Town","game:gear-rusty","coins",10);Deposit(p,"Fund Town","game:ingot-tin","credits",5);Hold(p,"game:ingot-iron",1);Place(p);
        Good(Soi.Handle(Admin,"Fund Town",["grant"]));Good(Soi.Handle(Admin,"Fund Town",["grant","2h"]));Good(Soi.Handle(Admin,"Fund Town",["grant","1h"]));var earliest=Data.Grants.OrderBy(g=>g.ExpiresUtc??DateTimeOffset.MaxValue).First();var preview=Soi.Handle(As(p),"Fund Town",["found","Financed","ledger","faction:Fund Town"]);Assert.Contains(earliest.Id,preview.Message);string token=Token(preview);Good(Soi.Handle(Admin,"Fund Town",["revokegrant",earliest.Id]));Assert.False(Soi.Handle(As(p),"Fund Town",["confirm",token]).Succeeded);Assert.Equal(10,Ledger("Fund Town","coins"));Assert.Equal(5,Ledger("Fund Town","credits"));Assert.Equal(1,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Empty(Data.Records);
        Commit(p,"Fund Town",Preview(p,"Fund Town","found","Financed","ledger","faction:Fund Town"));Assert.Equal(4,Ledger("Fund Town","coins"));Assert.Equal(1,Ledger("Fund Town","credits"));Assert.True(p.Player.InventoryManager.ActiveHotbarSlot.Empty);Assert.Single(Data.Grants,g=>g.State=="consumed");var journal=Mod.Currencies!.Journal.Transactions.Last(t=>t.Kind=="influence");Assert.Equal(2,journal.Costs!.Count);Assert.NotNull(journal.PaymentLedgerId);Assert.Equal("committed",journal.State);
        Assert.True(journal.EvidenceOnly);
        var fee = Assert.Single(Mod.Economy!.InspectRegister(Admin).Transactions, t => t.Id == journal.Id);
        Assert.Equal(TransactionState.Posted, fee.State);
        Assert.Equal(2, fee.Fee!.Costs.Count);
        Assert.Contains(new TransactionLeg("system:fee", "coins", 6), fee.Legs);
        Assert.Contains(new TransactionLeg("system:fee", "credits", 4), fee.Legs);
        Good(Soi.Handle(As(p), "Fund Town", ["confirm", journal.Id]));
        Assert.Equal(4, Ledger("Fund Town", "coins"));
        Assert.Equal(1, Ledger("Fund Town", "credits"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UnaffordableMultiCurrencyBundleNeverPartiallyChargesAndLostTargetRejects()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiBundle");await Found(p,"town","Bundle Town");Currencies();Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.CurrencyCost,6,"coins"),Rule(InfluenceRuleKind.CurrencyCost,4,"credits")]});Deposit(p,"Bundle Town","game:gear-rusty","coins",10);Deposit(p,"Bundle Town","game:ingot-tin","credits",3);Place(p);Assert.False(Soi.Handle(As(p),"Bundle Town",["found","ledger","faction:Bundle Town"]).Succeeded);Assert.Equal(10,Ledger("Bundle Town","coins"));Assert.Equal(3,Ledger("Bundle Town","credits"));Assert.Empty(Data.Records);
        Hold(p,"game:gear-rusty",10);var hotbar=p.Player.InventoryManager.GetOwnInventory("hotbar")!;hotbar[1]!.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-tin")),4);hotbar[1]!.MarkDirty();var marker=Place(p);string token=Preview(p,"Bundle Town","found");World.Api.World.BlockAccessor.SetBlock(0,new(marker.MarkerX,marker.MarkerY,marker.MarkerZ));Assert.False(Soi.Handle(As(p),"Bundle Town",["confirm",token]).Succeeded);Assert.Equal(10,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(4,hotbar[1]!.StackSize);Assert.Empty(Data.Records);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MaintenanceCountsFullInheritedSourcesOnceAndActivationDoesNotRepeatFoundingCosts()
    {
        using var selection=new SelectedMarker();var lead=await Ordinary("SoiCapLead");var member=await Ordinary("SoiCapMember");await Found(lead,"province","Cap Province");await Found(lead,"town","Cap Town","Cap Province");await Join(lead,member,"Cap Town");Configure(new(){Reach=8,MaximumOwned=2,Founding=[Rule(InfluenceRuleKind.ItemCost,1,"game:gear-rusty")],Maintenance=[new(){Type=new(){Kind=InfluenceRuleKind.EffectiveMembers},BaseValue=1,Increment="1",MinimumActiveCount=1}]},"province");Hold(lead,"game:gear-rusty",10);Place(lead);Commit(lead,"Cap Province",Preview(lead,"Cap Province","found","One"));Place(lead,110);Commit(lead,"Cap Province",Preview(lead,"Cap Province","found","Two"));string id=Data.Records.First().Id;Assert.Equal(8,lead.Player.InventoryManager.ActiveHotbarSlot.StackSize);Commit(lead,"Cap Province",Preview(lead,"Cap Province","disable",id));Place(lead,120);Assert.False(Soi.Handle(As(lead),"Cap Province",["found"]).Succeeded);Commit(lead,"Cap Province",Preview(lead,"Cap Province","activate",id));Assert.Equal(8,lead.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(2,Data.Records.Count(r=>r.Active));NoEngineErrors();
    }
    private sealed class InfluenceStoreFault : IDisposable
    {
        private readonly RegisterWriteFault fault;private static int stage;private static bool before,uncertain;
        public InfluenceStoreFault(bool beforeWrite = false, bool unknown = false) { stage = 0; before = beforeWrite; uncertain = unknown; fault = new RegisterWriteFault(Before, After); }
        public static void Before(string __0,byte[] __1){if(__0!="schreissimplefactions:factiondata")return;if(stage==1&&uncertain)throw new IOException("Injected SoI restoration failure");if(stage==0&&before&&JsonSerializer.Deserialize<FactionWorldData>(__1)!.Influence.Operations.Any(o=>o.Kind=="found")){stage=1;throw new IOException("Injected SoI before-write failure");}}
        public static void After(string __0,byte[] __1){if(__0=="schreissimplefactions:factiondata"&&stage==0&&!before&&JsonSerializer.Deserialize<FactionWorldData>(__1)!.Influence.Operations.Any(o=>o.Kind=="found")){stage=1;throw new IOException("Injected SoI accepted-write failure");}}
        public void Dispose(){stage=2;fault.Dispose();}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task KnownRegisterFailuresRestoreItemsBothCurrenciesAndGrantWhileUnknownOutcomeKeepsEvidence()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiFailure");var admin=await World.JoinPlayer("SoiRecoverAdmin");await Found(p,"town","Failure Town");Currencies();Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.CurrencyCost,2,"coins"),Rule(InfluenceRuleKind.CurrencyCost,2,"credits"),Rule(InfluenceRuleKind.ItemCost,1,"game:ingot-iron"),Rule(InfluenceRuleKind.AdminAuthorization)]});Deposit(p,"Failure Town","game:gear-rusty","coins",10);Deposit(p,"Failure Town","game:ingot-tin","credits",10);Hold(p,"game:ingot-iron",1);Place(p);Good(Soi.Handle(Admin,"Failure Town",["grant"]));
        foreach(bool before in new[]{true,false}){string t=Preview(p,"Failure Town","found","ledger","faction:Failure Town");using(new InfluenceStoreFault(beforeWrite:before)){var result=Soi.Handle(As(p),"Failure Town",["confirm",t]);Assert.False(result.Succeeded);Assert.False(result.RequiresRecovery,result.Message);}Assert.Empty(Data.Records);Assert.Equal("unused",Data.Grants.Single().State);Assert.Equal(10,Ledger("Failure Town","coins"));Assert.Equal(10,Ledger("Failure Town","credits"));Assert.Equal(1,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);}
        string token=Preview(p,"Failure Town","found","ledger","faction:Failure Town");using(new InfluenceStoreFault(unknown:true)){Assert.True(Soi.Handle(As(p),"Failure Town",["confirm",token]).RequiresRecovery);}Assert.False(Mod.Factions!.IsLoaded);Assert.True(p.Player.InventoryManager.ActiveHotbarSlot.Empty);var accepted=JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata"))!;Assert.Single(accepted.Influence.Records);Assert.Equal("consumed",accepted.Influence.Grants.Single().State);
        Mod.Factions.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);Mod.Currencies!.Journal.Load();await admin.Say("/ledger recover "+token+" \"Verified influence world evidence\"");Assert.Equal("committed",Mod.Currencies.Journal.Transactions.Single(t=>t.Id==token).State);Assert.Equal(8,Ledger("Failure Town","coins"));Assert.Equal(8,Ledger("Failure Town","credits"));Assert.True(p.Player.InventoryManager.ActiveHotbarSlot.Empty);Assert.Single(Data.Records);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RemovalPreviewsActiveDisabledRecordsAndLeavesPhysicalBlocksAndAudit()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiDissolve");await Found(p,"town","Dissolve Town");string factionId=Find("Dissolve Town")!.Id;Hold(p,"game:gear-rusty",10);var marker=Place(p);Commit(p,"Dissolve Town",Preview(p,"Dissolve Town","found","Home"));Commit(p,"Dissolve Town",Preview(p,"Dissolve Town","disable",Data.Records.Single().Id));Good(Soi.Handle(Admin,"Dissolve Town",["grant"]));int start=p.Client.ChatLines().Count();await p.Say("/faction remove \"Dissolve Town\"");Assert.NotNull(Find("Dissolve Town"));string confirmation=p.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/faction soi ",StringComparison.Ordinal));Assert.Contains(p.Client.ChatLines().Skip(start),s=>s.Contains("disabled"));await p.Say(confirmation);await World.Until(()=>Find("Dissolve Town")==null,timeoutTicks:2400);Assert.Empty(Data.Records);Assert.Equal("revoked",Data.Grants.Single().State);Assert.Contains(Data.Operations,o=>o.Kind=="dissolve");Assert.Contains("dissolve",Soi.Handle(Admin,factionId,["history"]).Message);Assert.False(Soi.Handle(As(p),factionId,["history"]).Succeeded);Assert.NotEqual(0,World.Api.World.BlockAccessor.GetBlock(new BlockPos(marker.MarkerX,marker.MarkerY,marker.MarkerZ)).BlockId);NoEngineErrors();
    }
}
