using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
public sealed class ParcelWildernessScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private CurrencyService Currency=>Mod.Currencies!;
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack);
    private long Balance(ITestPlayer p)=>Currency.Resolve("coins").Items.Sum(d=>Slots(p).Where(s=>!s.Empty&&CurrencyService.Matches(d,s.Itemstack)).Sum(s=>(long)s.StackSize*d.BaseUnits!.Value));
    private void Wallet(ITestPlayer p,int gold=1,int copper=0,int tokens=1)
    {
        var slots=Slots(p).ToArray();foreach(var slot in slots){slot.Itemstack=null;slot.MarkDirty();}
        foreach(var row in new[]{("game:gear-temporal",gold),("game:gear-rusty",copper),("game:ingot-copper",tokens)}.Where(r=>r.Item2>0).Select((r,i)=>(Row:r,Index:i)))
        {slots[row.Index].Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(row.Row.Item1)),row.Row.Item2);slots[row.Index].MarkDirty();}
    }
    private async Task<ITestPlayer> Configure(long fixedFee=3,long perBlock=2,bool token=true)
    {
        var admin=await World.JoinPlayer("WildAdmin");
        var result=Currency.Edit(c=>c.Currencies["coins"]=new() {DisplayName="Crowns",Enabled=true,BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new(){Id="1",DisplayName="Copper Coin",PluralDisplayName="Copper Coins",ItemCode="game:gear-rusty",BaseUnits=1},
            new(){Id="3",DisplayName="Gold Coin",PluralDisplayName="Gold Coins",ItemCode="game:gear-temporal",BaseUnits=20}]});Assert.True(result.Succeeded,result.Message);
        await admin.Say($"/parcel wilderness fees coins {fixedFee} {perBlock}");
        if(token)await admin.Say("/parcel wilderness requirement game:ingot-copper 1 consume");
        await admin.Say("/parcel wilderness enable true");Assert.True(Mod.Wilderness!.Snapshot().Enabled);return admin;
    }
    private static void Move(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=x+0.5;p.Player.Entity.Pos.Z=z+0.5;}
    private async Task Add(ITestPlayer p,int x1=100,int z1=100,int x2=101,int z2=101)
    {Move(p,x1,z1);await p.Say("/parcel claim start");Move(p,x2,z2);await p.Say("/parcel claim end");await p.Say("/parcel claim add");}
    private async Task<string> Preview(ITestPlayer p)
    {
        int start=p.Client.ChatLines().Count();await p.Say("/parcel claim preview");var lines=p.Client.ChatLines().Skip(start).ToArray();
        string? command=lines.SelectMany(s=>s.Split('\n')).SingleOrDefault(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal));Assert.True(command!=null,string.Join("\n",lines));return command!;
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task SelectionDoesNotReserveLandAndAcquisitionChargesFixedItemsOncePlusTotalArea()
    {
        await Configure();var buyer=await Ordinary("WildBuyer");Wallet(buyer);await buyer.Say("/parcel claim new \"New Land\"");await Add(buyer);await Add(buyer,102,100,103,101);
        Assert.Empty(Parcels.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);Assert.Equal(20,Balance(buyer));
        string confirm=await Preview(buyer);Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("19 crowns"));await buyer.Say(confirm);
        var parcel=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(8,parcel.Area);Assert.Equal(2,parcel.Subplots.Count);Assert.Equal(buyer.Player.PlayerUID,parcel.OwnerId);Assert.Equal(1,Balance(buyer));
        Assert.DoesNotContain(Slots(buyer),s=>!s.Empty&&s.Itemstack.Item?.Code.ToString()=="game:ingot-copper");
        var txn=Assert.Single(Currency.Journal.Transactions);Assert.Equal("wilderness",txn.Kind);Assert.True(Parcels.HasCompletedPurchaseTransaction(txn.Id));Assert.Equal(txn.Id,parcel.OwnershipHistory[^1].TransactionId);
        Assert.Equal(2,parcel.OwnershipHistory.Count);Assert.Single(World.Api.World.Claims.All);await buyer.Say(confirm);Assert.Equal(1,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DisabledAcquisitionAndUnconfiguredFreeFeesCannotBeBypassed()
    {
        var admin=await World.JoinPlayer("WildSetup");var buyer=await Ordinary("WildDisabled");
        Assert.False(Mod.Wilderness!.Snapshot().Enabled);await buyer.Say("/parcel claim new Forbidden");Assert.Empty(Parcels.Snapshot().Parcels);
        await admin.Say("/parcel wilderness enable true");Assert.False(Mod.Wilderness.Snapshot().Enabled);
        await buyer.Say("/parcel wilderness free");Assert.False(Mod.Wilderness.Snapshot().PriceConfigured);
        await admin.Say("/parcel wilderness free");await admin.Say("/parcel wilderness enable true");await buyer.Say("/parcel claim new Free");await Add(buyer);await buyer.Say(await Preview(buyer));
        Assert.Equal(buyer.Player.PlayerUID,Assert.Single(Parcels.Snapshot().Parcels).OwnerId);Assert.Null(Assert.Single(Currency.Journal.Transactions).Cost);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ChangedPricesAndLateNativeConflictsDoNotChargeOrRegister()
    {
        var admin=await Configure(token:false);var buyer=await Ordinary("WildConflict");Wallet(buyer,tokens:0);await buyer.Say("/parcel claim new Conflict");await Add(buyer);string confirm=await Preview(buyer);
        await admin.Say("/parcel wilderness fees coins 4 2");await buyer.Say(confirm);Assert.Empty(Parcels.Snapshot().Parcels);Assert.Equal(20,Balance(buyer));
        confirm=await Preview(buyer);var native=LandClaim.CreateClaim("Foreign",1);native.Areas.Add(new Cuboidi(100,0,100,102,World.Api.WorldManager.MapSizeY,102));World.Api.World.Claims.Add(native);
        await buyer.Say(confirm);Assert.Empty(Parcels.Snapshot().Parcels);Assert.Equal(20,Balance(buyer));Assert.Empty(Currency.Journal.Transactions);World.Api.World.Claims.Remove(native);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RetainedCurrencyItemsCannotAlsoPayAndAreaLimitsRejectBeforeCharging()
    {
        var admin=await Configure(5,0,false);var buyer=await Ordinary("WildRetained");Wallet(buyer,gold:0,copper:5,tokens:0);
        await admin.Say("/parcel wilderness requirement game:gear-rusty 1 keep");await buyer.Say("/parcel claim new Retained");await Add(buyer);await buyer.Say("/parcel claim preview");Assert.Empty(Currency.Journal.Transactions);Assert.Equal(5,Balance(buyer));
        Wallet(buyer,gold:0,copper:6,tokens:0);string confirm=await Preview(buyer);await admin.Say("/parcel wilderness limits 5 10");await buyer.Say(confirm);await buyer.Say("/parcel claim preview");
        Assert.Empty(Parcels.Snapshot().Parcels);Assert.Equal(6,Balance(buyer));await admin.Say("/parcel wilderness limits 1 10");await buyer.Say(await Preview(buyer));Assert.Equal(1,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionAuthorityAndDefaultPolicyApplyAndCompetingSelectionsCannotBothAcquire()
    {
        await Configure(1,0,false);var owner=await Ordinary("WildLeader");var member=await Ordinary("WildMember");await Found(owner,"town","Wild Town");await Join(owner,member,"Wild Town");
        await owner.Say("/faction parcelpolicy \"Wild Town\" create Communal");await owner.Say("/faction parcelpolicy \"Wild Town\" set Communal citizens exactrank member use");await owner.Say("/faction parcelpolicy \"Wild Town\" default Communal");
        Wallet(owner,tokens:0);Wallet(member,tokens:0);await member.Say("/parcel claim new Invalid faction \"Wild Town\"");Assert.Empty(Parcels.Snapshot().Parcels);
        await owner.Say("/parcel claim new FactionLand faction \"Wild Town\"");await Add(owner);await member.Say("/parcel claim new PersonalLand");await Add(member);
        string a=await Preview(owner),b=await Preview(member);await owner.Say(a);await member.Say(b);
        var parcel=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(Find("Wild Town")!.Id,parcel.OwnerId);Assert.Equal(Find("Wild Town")!.DefaultParcelPolicyId,parcel.LastAppliedPolicyId);Assert.Equal(ParcelInteractionScope.Use,parcel.NativeInteractionAccess[member.Player.PlayerUID]);Assert.Equal(20,Balance(member));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task TemporaryStateDisconnectAndCurrencyReferencesRemainSafe()
    {
        var admin=await Configure(token:false);var player=await Ordinary("WildDisconnect");await player.Say("/parcel claim new");Move(player,100,100);await player.Say("/parcel claim start");await player.Say("/parcel claim preview");Assert.Empty(Parcels.Snapshot().Parcels);
        await admin.Say("/currency remove coins");Assert.True(Currency.Snapshot().Currencies.ContainsKey("coins"));
        await Disconnect(player);player=await Ordinary("WildDisconnect");await player.Say("/parcel claim info");Assert.Contains(player.Client.ChatLines(),s=>s.Contains("Begin with /parcel claim new"));Assert.Empty(Parcels.Snapshot().Parcels);NoEngineErrors();
    }
    private sealed class FailOnceClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailAfterAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos p)=>inner.Get(p);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);
        public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public bool Remove(LandClaim c)=>inner.Remove(c);
        public void Add(LandClaim c){inner.Add(c);if(FailAfterAdd){FailAfterAdd=false;throw new InvalidOperationException("Injected wilderness native failure");}}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeRegistrationFailureRestoresCurrencyAndTokenWithoutCreatingAParcel()
    {
        await Configure();var buyer=await Ordinary("WildFailure");Wallet(buyer);
        var wrapper=new FailOnceClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);
        var purchases=new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency);
        using var service=new ParcelWildernessService(World.Api,isolated,Currency,purchases);Assert.True(service.Load().Succeeded);
        var caller=new Caller{Player=buyer.Player,Type=EnumCallerType.Player};Assert.True(service.Claim(caller,["new","Failure Land"]).Succeeded);
        Move(buyer,100,100);Assert.True(service.Claim(caller,["start"]).Succeeded);Move(buyer,101,101);Assert.True(service.Claim(caller,["end"]).Succeeded);Assert.True(service.Claim(caller,["add"]).Succeeded);
        var preview=service.Claim(caller,["preview"]);Assert.True(preview.Succeeded,preview.Message);string token=preview.Message.Split('\n').Single(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal)).Split(' ')[3];
        wrapper.FailAfterAdd=true;Assert.False(service.Claim(caller,["confirm",token]).Succeeded);
        Assert.Empty(isolated.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);Assert.Equal(20,Balance(buyer));
        Assert.Contains(Slots(buyer),s=>!s.Empty&&s.Itemstack.Item?.Code.ToString()=="game:ingot-copper");Assert.Equal("rolledback",Assert.Single(Currency.Journal.Transactions).State);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ExpiredAcquisitionDoesNotChargeAndOrphanNativeGrantsCannotExposeUnregisteredLand()
    {
        await Configure();var buyer=await Ordinary("WildExpiry");Wallet(buyer);var clock=DateTimeOffset.UtcNow;
        using var service=new ParcelWildernessService(World.Api,Parcels,Currency,new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency),()=>clock);Assert.True(service.Load().Succeeded);
        var caller=new Caller{Player=buyer.Player,Type=EnumCallerType.Player};service.Claim(caller,["new","Expired"]);Move(buyer,100,100);service.Claim(caller,["start"]);Move(buyer,101,101);service.Claim(caller,["end"]);service.Claim(caller,["add"]);
        var preview=service.Claim(caller,["preview"]);Assert.True(preview.Succeeded,preview.Message);string token=preview.Message.Split('\n').Single(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal)).Split(' ')[3];
        clock=clock.AddSeconds(61);Assert.False(service.Claim(caller,["confirm",token]).Succeeded);Assert.Empty(Parcels.Snapshot().Parcels);Assert.Equal(20,Balance(buyer));Assert.Empty(Currency.Journal.Transactions);
        var orphan=LandClaim.CreateClaim("Unregistered projection",1);orphan.Description=ParcelNativeProtection.Marker(Guid.NewGuid().ToString("N"));orphan.Areas.Add(new Cuboidi(150,0,150,152,World.Api.WorldManager.MapSizeY,152));
        orphan.PermittedPlayerUids[buyer.Player.PlayerUID]=EnumBlockAccessFlags.BuildOrBreak|EnumBlockAccessFlags.Use|EnumBlockAccessFlags.Traverse;
        World.Api.World.Claims.Add(orphan);buyer.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(buyer.Player,new BlockPos(151,60,151,0),EnumBlockAccessFlags.BuildOrBreak));
        World.Api.World.Claims.Remove(orphan);NoEngineErrors();
    }

}
