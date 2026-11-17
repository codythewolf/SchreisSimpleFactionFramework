using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath="ModConfig")]
public sealed partial class EconomyScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private EconomyService Eco=>Mod.Economy!;
    private CurrencyService Currency=>Mod.Currencies!;
    private static Caller As(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private EconomyWorldData Data=>Eco.InspectRegister(Admin);
    private EconomyLedger Ledger(string kind,string uid)=>Data.Ledgers.Single(l=>l.OwnerKind==kind&&l.OwnerId==uid);
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private void Coins()=>Good(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Crowns",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Copper",BaseUnits=1},new(){Id="2",ItemCode="game:ingot-copper",DisplayName="Silver",BaseUnits=10},new(){Id="3",ItemCode="game:gear-temporal",DisplayName="Gold",BaseUnits=20}]}));
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s is not ItemSlotBackpack);
    private void Hold(ITestPlayer p,string code,int qty,string? label=null)
    {var slot=p.Player.InventoryManager.ActiveHotbarSlot;slot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(code)),qty);if(label!=null)slot.Itemstack.Attributes.SetString("mint-note",label);slot.MarkDirty();}
    private long Value(ITestPlayer p)=>Ledger("player",p.Player.PlayerUID).Currencies.Single(c=>c.Tag=="coins").Value;
    private static string Token(FactionOperationResult r,string prefix){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DepositWithdrawPreserveCoinGroupsAndPaymentsNormalizeForOfflineRecipients()
    {
        Coins();var payer=await Ordinary("VaultPayer");var recipient=await Ordinary("VaultReceiver");
        Hold(payer,"game:ingot-copper",5,"original mint");Good(Eco.Deposit(As(payer),"me","coins",3));Assert.Equal(2,payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(30,Value(payer));
        string group=Assert.Single(Ledger("player",payer.Player.PlayerUID).Currencies.Single().Coins).Id;
        Good(Eco.Withdraw(As(payer),"me","coins",group,1));Assert.Equal("original mint",payer.Player.InventoryManager.ActiveHotbarSlot.Itemstack!.Attributes.GetString("mint-note"));Assert.Equal(3,payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(20,Value(payer));
        await Disconnect(recipient);Good(Eco.Pay(As(payer),"me","player:VaultReceiver","coins",13));Assert.Equal(7,Value(payer));Assert.Equal(13,Value(recipient));
        Assert.All(Ledger("player",recipient.Player.PlayerUID).Currencies.Single().Coins,g=>Assert.False(CurrencyInventoryPlan.Decode(g.Template,World.Api.World)!.Attributes.HasAttribute("mint-note")));
        Assert.False(Eco.Pay(As(payer),"me","player:no-such-player","coins",1).Succeeded);
        await payer.Say("/ledger info me");Assert.Contains(payer.Client.ChatLines(),s=>s.Contains("Ledger "));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FullInventoryRejectsWithdrawalAndDirectRankRightsAreIndependent()
    {
        Coins();var leader=await Ordinary("VaultLeader");var member=await Ordinary("VaultOfficer");var child=await Ordinary("VaultChild");
        await Found(leader,"province","Vault Province");await Found(leader,"town","Vault Town","Vault Province");await Join(leader,child,"Vault Town");await Join(leader,member,"Vault Province");
        Hold(member,"game:gear-rusty",5);Assert.False(Eco.Deposit(As(member),"faction:Vault Province","coins").Succeeded);
        await leader.Say("/faction setrank \"Vault Province\" VaultOfficer officer");await leader.Say("/faction rank \"Vault Province\" permission officer LedgerDeposit true");
        Good(Eco.Deposit(As(member),"faction:Vault Province","coins"));Assert.Throws<InvalidOperationException>(()=>Eco.Describe(As(member),"faction:Vault Province"));
        Assert.False(Eco.Pay(As(member),"faction:Vault Province","player:VaultChild","coins",1).Succeeded);Assert.Throws<InvalidOperationException>(()=>Eco.Describe(As(child),"faction:Vault Province"));
        var factionLedger=Ledger("faction",Find("Vault Province")!.Id);string group=Assert.Single(factionLedger.Currencies.Single().Coins).Id;
        foreach(var s in Slots(leader)){s.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")),64);s.MarkDirty();}
        Assert.False(Eco.Withdraw(As(leader),factionLedger.Id,"coins",group,5).Succeeded);Assert.Equal(5,Ledger("faction",Find("Vault Province")!.Id).Currencies.Single().Value);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CatalogueIdentityRemovalAndPriceChangesMigrateAllHoldingsWithoutValueLoss()
    {
        Coins();var player=await Ordinary("VaultMint");for(int i=0;i<3;i++){Hold(player,"game:gear-temporal",1,"old mint");Good(Eco.Deposit(As(player),"me","coins"));}
        Good(Currency.Edit(c=>{var g=c.Currencies["coins"].Items.Single(e=>e.Id=="3");g.ItemCode="game:ingot-tin";}));
        var group=Assert.Single(Ledger("player",player.Player.PlayerUID).Currencies.Single().Coins);Assert.Equal(3,group.Quantity);Assert.Equal("game:ingot-tin",CurrencyInventoryPlan.Decode(group.Template,World.Api.World)!.Item!.Code.ToString());Assert.False(CurrencyInventoryPlan.Decode(group.Template,World.Api.World)!.Attributes.HasAttribute("mint-note"));
        Good(Currency.Edit(c=>c.Currencies["coins"].Items.Single(e=>e.Id=="3").BaseUnits=25));Assert.Equal(75,Value(player));
        Good(Currency.Edit(c=>c.Currencies["coins"].Items.RemoveAll(e=>e.Id=="3")));Assert.Equal(75,Value(player));Assert.DoesNotContain(Ledger("player",player.Player.PlayerUID).Currencies.Single().Coins,g=>g.EntryId=="3");
        Assert.Equal(7,Ledger("player",player.Player.PlayerUID).Currencies.Single().Coins.Single(g=>g.EntryId=="2").Quantity);
        Good(Currency.Edit(c=>c.Currencies["coins"].Enabled=false));Assert.False(Eco.Pay(As(player),"me","server","coins",1).Succeeded);
        var copper=Ledger("player",player.Player.PlayerUID).Currencies.Single().Coins.Single(g=>g.EntryId=="1");Good(Eco.Withdraw(As(player),"me","coins",copper.Id,5));Assert.Equal(70,Value(player));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task SplitDissolutionUsesPersonalLedgersExcludesRankRecipientsAndRetainsAudit()
    {
        Coins();var lead=await Ordinary("PotLeader");var officer=await Ordinary("PotOfficer");var member=await Ordinary("PotMember");await Found(lead,"town","Pot Town");await Join(lead,officer,"Pot Town");await Join(lead,member,"Pot Town");await lead.Say("/faction setrank \"Pot Town\" PotOfficer officer");
        Hold(lead,"game:gear-rusty",63);Good(Eco.Deposit(As(lead),"faction:Pot Town","coins"));var l=Ledger("faction",Find("Pot Town")!.Id);
        Good(Eco.ConfigureDisposal(As(lead),l.Id,["policy","Split"]));Good(Eco.ConfigureDisposal(As(lead),l.Id,["share","leader","25"]));Good(Eco.ConfigureDisposal(As(lead),l.Id,["share","officer","25"]));
        int start=lead.Client.ChatLines().Count();await lead.Say("/ledger dissolve "+l.Id);var confirm=lead.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/ledger dissolve ",StringComparison.Ordinal));await lead.Say(confirm);await World.Until(()=>Find("Pot Town")==null,timeoutTicks:2400);
        Assert.True(Data.Ledgers.Single(x=>x.Id==l.Id).Closed);Assert.Equal(17,Value(lead));Assert.Equal(15,Value(officer));Assert.Equal(31,Value(member));
        var posting = Assert.Single(Data.Transactions, t => t.Operation == "faction-dissolved");
        Assert.Equal(TransactionState.Posted, posting.State);
        Assert.Equal(lead.Player.PlayerUID, posting.Actor);
        Assert.Equal(4, posting.Legs.Count);
        Assert.Contains(new TransactionLeg("ledger:" + l.Id, "coins", -63), posting.Legs);
        Assert.Contains(new TransactionLeg("ledger:" + Ledger("player", lead.Player.PlayerUID).Id, "coins", 17), posting.Legs);
        Assert.Contains(new TransactionLeg("ledger:" + Ledger("player", officer.Player.PlayerUID).Id, "coins", 15), posting.Legs);
        Assert.Contains(new TransactionLeg("ledger:" + Ledger("player", member.Player.PlayerUID).Id, "coins", 31), posting.Legs);
        var debit = Assert.Single(posting.Changes, c => c.LedgerId == l.Id);
        Assert.Equal(63, debit.Before);
        Assert.Equal(0, debit.After);
        Assert.Equal(4, posting.LedgerIds.Count);
        int historyStart=member.Client.ChatLines().Count();await member.Say("/ledger history me");string history=string.Join("\n",member.Client.ChatLines().Skip(historyStart));
        Assert.Contains("Faction dissolution credit: 31 coins base units",history);Assert.DoesNotContain(officer.Player.PlayerUID,history);Assert.DoesNotContain("Template",history);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CommandAcquisitionCreatesRealUnassignedBlockAndServerGuardsAllCofferActions()
    {
        Coins();var player=await Ordinary("CofferOwner");var stranger=await Ordinary("CofferStranger");Hold(player,"game:gear-rusty",10);Good(Eco.Deposit(As(player),"me","coins"));
        Good(Eco.AcquireCoffer(As(player)));var coffer=Assert.Single(Slots(player),s=>s.Itemstack?.Block?.Code.ToString()==EconomyService.CofferCode).Itemstack!;
        var pos=player.Player.Entity.Pos.AsBlockPos.AddCopy(2,1,0);var block=World.Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode))!;
        Assert.True(block.DoPlaceBlock(World.Api.World,player.Player,new(){Position=pos,Face=BlockFacing.UP},coffer));
        var be=Assert.IsType<BlockEntityEconomyCoffer>(World.Api.World.BlockAccessor.GetBlockEntity(pos));Good(Eco.BindCoffer(As(player),"me","coins",pos));Assert.NotEmpty(be.CofferId);
        var saved=Ledger("player",player.Player.PlayerUID).Currencies.Single().Value;
        be.OnReceivedClientPacket(stranger.Player,BlockEntityEconomyCoffer.ActionPacket,JsonSerializer.SerializeToUtf8Bytes(new CofferRequest{Action="open"}));Assert.Equal(saved,Value(player));Assert.Contains(stranger.Client.ChatLines(),s=>s.Contains("permission")||s.Contains("range"));
        be.OnReceivedClientPacket(player.Player,BlockEntityEconomyCoffer.ActionPacket,JsonSerializer.SerializeToUtf8Bytes(new CofferRequest{Action="open"}));Assert.DoesNotContain(player.Client.ChatLines(),s=>s.Contains("native range check is unavailable"));
        Assert.IsNotAssignableFrom<IBlockEntityContainer>(be);
        block.OnBlockBroken(World.Api.World,pos,stranger.Player);Assert.Same(be,World.Api.World.BlockAccessor.GetBlockEntity(pos));
        block.OnBlockBroken(World.Api.World,pos,player.Player);Assert.Null(World.Api.World.BlockAccessor.GetBlockEntity(pos));Assert.Equal(saved,Value(player));Assert.Null(Data.Coffers.Single(c=>c.Id==be.CofferId).X);NoEngineErrors();
    }
}
