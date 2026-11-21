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
public sealed class ParcelBoundaryScenarios : StabilityScenarioBase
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
        var admin=await World.JoinPlayer("BoundAdmin");
        var result=Currency.Edit(c=>c.Currencies["coins"]=new() {DisplayName="Crowns",Enabled=true,BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new(){Id="1",DisplayName="Copper Coin",PluralDisplayName="Copper Coins",ItemCode="game:gear-rusty",BaseUnits=1},
            new(){Id="3",DisplayName="Gold Coin",PluralDisplayName="Gold Coins",ItemCode="game:gear-temporal",BaseUnits=20}]});Assert.True(result.Succeeded,result.Message);
        await admin.Say($"/parcel wilderness fees coins {fixedFee} {perBlock}");
        if(token)await admin.Say("/parcel wilderness requirement game:ingot-copper 1 consume");
        await admin.Say("/parcel wilderness enable true");Assert.True(Mod.Wilderness!.Snapshot().Enabled);return admin;
    }
    private static void Move(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=x+0.5;p.Player.Entity.Pos.Z=z+0.5;}
    private ParcelBoundaryService Boundaries=>Mod.Boundaries!;
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string prefix)
    {Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}
    private async Task<string> Owned(ITestPlayer admin,ITestPlayer owner,params ParcelSubplot[] plots)
    {
        string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,"Boundary Land",0,plots,"test-admin"));
        int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} player {owner.Player.PlayerName}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        Assert.Equal(owner.Player.PlayerUID,Parcels.Find(id).OwnerId);return id;
    }
    private void Add(ITestPlayer p,ParcelBoundaryService service,int x1,int z1,int x2,int z2)
    {var c=CallerFor(p);Move(p,x1,z1);Good(service.Expand(c,["start"]));Move(p,x2,z2);Good(service.Expand(c,["end"]));Good(service.Expand(c,["add"]));}
    private void Fees(ITestPlayer admin,long fixedFee=3,long perBlock=2,bool token=true)
    {var c=CallerFor(admin);Good(Boundaries.Configure(c,["fees","coins",fixedFee.ToString(),perBlock.ToString()]));if(token)Good(Boundaries.Configure(c,["requirement","game:ingot-copper","1","consume"]));Good(Boundaries.Configure(c,["enable","true"]));}

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task BatchExpansionChargesOnlyNewAreaOnceAndReleasePreservesIdentityAndProof()
    {
        var admin=await Configure(50,5,false);Fees(admin);var owner=await Ordinary("BoundOwner");Wallet(owner);
        string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101));var before=Parcels.Find(id);var c=CallerFor(owner);
        Good(Boundaries.Expand(c,["select",id]));Add(owner,Boundaries,102,100,103,101);Add(owner,Boundaries,104,100,105,101);
        Assert.Equal(4,Parcels.Find(id).Area);Assert.Equal(20,Balance(owner));
        var token=Token(Boundaries.Expand(c,["preview"]),"/parcel expand confirm ");Good(Boundaries.Expand(c,["confirm",token]));
        var after=Parcels.Find(id);Assert.Equal(12,after.Area);Assert.Equal(1,Balance(owner));Assert.Equal(before.Subplots[0].Id,after.Subplots[0].Id);
        Assert.Equal(before.OwnerId,after.OwnerId);Assert.Equal(before.CreatedGameTotalDays,after.CreatedGameTotalDays);Assert.Equal(JsonSerializer.Serialize(before.OwnershipHistory),JsonSerializer.Serialize(after.OwnershipHistory));
        Assert.DoesNotContain(Slots(owner),s=>!s.Empty&&s.Itemstack.Item?.Code.ToString()=="game:ingot-copper");
        var txn=Assert.Single(Currency.Journal.Transactions);Assert.Equal("expansion",txn.Kind);Assert.Equal("committed",txn.State);Assert.True(Parcels.HasCompletedPurchaseTransaction(token));
        Good(Boundaries.Expand(c,["confirm",token]));Assert.Equal(1,Balance(owner));
        string released=after.Subplots[^1].Id;token=Token(Boundaries.Release(c,[id,released]),"/parcel release confirm ");Good(Boundaries.Release(c,["confirm",token]));
        after=Parcels.Find(id);Assert.Equal(8,after.Area);Assert.Equal(1,Balance(owner));Assert.DoesNotContain(after.Subplots,s=>s.Id==released);Assert.Equal(2,after.BoundaryHistory.Count);
        Assert.True(Parcels.HasCompletedPurchaseTransaction(txn.Id));Assert.DoesNotContain(World.Api.World.Claims.Get(new BlockPos(105,60,100,0)),s=>s.Description==ParcelNativeProtection.Marker(id));
        Parcels.Save();Parcels.Load();Assert.Equal(8,Parcels.Find(id).Area);Assert.Equal(2,Parcels.Find(id).BoundaryHistory.Count);
        Assert.Equal(50,Mod.Wilderness!.Snapshot().FixedCurrencyFee);Assert.Equal(3,Boundaries.Snapshot().FixedCurrencyFee);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task BridgeAndFinalReleaseRejectAndLateConflictsOrChangedFeesNeverCharge()
    {
        var admin=await Configure(token:false);Fees(admin,1,0,false);var owner=await Ordinary("BoundChecks");Wallet(owner,tokens:0);
        string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101),ParcelSubplot.Between(104,100,105,101));var c=CallerFor(owner);var plots=Parcels.Find(id).Subplots;
        Assert.False(Boundaries.Release(c,[id,plots[1].Id]).Succeeded);Good(Boundaries.Expand(c,["select",id]));Add(owner,Boundaries,106,100,107,101);
        string token=Token(Boundaries.Expand(c,["preview"]),"/parcel expand confirm ");Fees(admin,2,0,false);Assert.False(Boundaries.Expand(c,["confirm",token]).Succeeded);
        token=Token(Boundaries.Expand(c,["preview"]),"/parcel expand confirm ");var native=LandClaim.CreateClaim("Foreign",1);native.Areas.Add(new Cuboidi(106,0,100,108,World.Api.WorldManager.MapSizeY,102));World.Api.World.Claims.Add(native);
        Assert.False(Boundaries.Expand(c,["confirm",token]).Succeeded);World.Api.World.Claims.Remove(native);Assert.Equal(20,Balance(owner));Assert.Empty(Currency.Journal.Transactions);
        foreach(var plot in new[]{plots[2],plots[1]}){token=Token(Boundaries.Release(c,[id,plot.Id]),"/parcel release confirm ");Good(Boundaries.Release(c,["confirm",token]));}
        Assert.False(Boundaries.Release(c,[id,plots[0].Id]).Succeeded);Assert.Equal(4,Parcels.Find(id).Area);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DelegationIsExplicitDirectAndSeparatelyRevocableBeforeConfirmation()
    {
        var admin=await Configure(token:false);Fees(admin,0,0,false);var leader=await Ordinary("BoundLeader");var member=await Ordinary("BoundMember");
        await Found(leader,"province","Bound Province");await Found(leader,"town","Bound Child","Bound Province");await Join(leader,member,"Bound Child");
        string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,"Delegated",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin"));
        await leader.Say("/faction parcelpolicy \"Bound Province\" create Managers");await leader.Say("/faction parcelpolicy \"Bound Province\" set Managers managers exactrank member unset ExpandParcel");await leader.Say("/faction parcelpolicy \"Bound Province\" default Managers");
        int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} faction \"Bound Province\"");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        var c=CallerFor(member);Assert.False(Boundaries.Expand(c,["select",id]).Succeeded);await Join(leader,member,"Bound Province");Good(Boundaries.Expand(c,["select",id]));Add(member,Boundaries,102,100,103,101);
        string token=Token(Boundaries.Expand(c,["preview"]),"/parcel expand confirm ");await leader.Say($"/parcel rules {id} remove managers");Assert.False(Boundaries.Expand(c,["confirm",token]).Succeeded);Assert.Equal(4,Parcels.Find(id).Area);
        await leader.Say($"/parcel policy {id} refresh");Good(Boundaries.Expand(c,["confirm",Token(Boundaries.Expand(c,["preview"]),"/parcel expand confirm ")]));
        Assert.False(Boundaries.Release(c,[id,Parcels.Find(id).Subplots[^1].Id]).Succeeded);
        await leader.Say($"/parcel rules {id} set releasers exactrank member unset ReleaseLand");Good(Boundaries.Release(c,["confirm",Token(Boundaries.Release(c,[id,Parcels.Find(id).Subplots[^1].Id]),"/parcel release confirm ")]));
        Assert.Equal(4,Parcels.Find(id).Area);NoEngineErrors();
    }
    private sealed class FailOnceClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailAfterAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos p)=>inner.Get(p);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);
        public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public bool Remove(LandClaim c)=>inner.Remove(c);
        public void Add(LandClaim c){inner.Add(c);if(FailAfterAdd){FailAfterAdd=false;throw new InvalidOperationException("Injected boundary native failure");}}
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeReplacementFailureRestoresGeometryFeesAndReleaseState()
    {
        var admin=await Configure();Fees(admin);var owner=await Ordinary("BoundFailure");Wallet(owner);string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101));
        var wrapper=new FailOnceClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);
        using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));Good(service.Load());var c=CallerFor(owner);
        string before=JsonSerializer.Serialize(isolated.Find(id));Good(service.Expand(c,["select",id]));Add(owner,service,104,100,105,101);string token=Token(service.Expand(c,["preview"]),"/parcel expand confirm ");
        wrapper.FailAfterAdd=true;Assert.False(service.Expand(c,["confirm",token]).Succeeded);Assert.Equal(before,JsonSerializer.Serialize(isolated.Find(id)));Assert.Equal(20,Balance(owner));Assert.Contains(Slots(owner),s=>!s.Empty&&s.Itemstack.Item?.Code.ToString()=="game:ingot-copper");
        Assert.Equal("rolledback",Assert.Single(Currency.Journal.Transactions).State);Assert.False(isolated.HasCompletedPurchaseTransaction(token));
        token=Token(service.Release(c,[id,isolated.Find(id).Subplots[^1].Id]),"/parcel release confirm ");wrapper.FailAfterAdd=true;Assert.False(service.Release(c,["confirm",token]).Succeeded);Assert.Equal(before,JsonSerializer.Serialize(isolated.Find(id)));Assert.Equal(2,Assert.Single(World.Api.World.Claims.All).Areas.Count);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DisabledDefaultsAndExpiredTokensCannotMutateLand()
    {
        var admin=await Configure(token:false);var owner=await Ordinary("BoundExpiry");Wallet(owner,tokens:0);string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101));
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelBoundaryService(World.Api,Parcels,Currency,new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency),()=>clock);Good(service.Load());var c=CallerFor(owner);
        Good(service.Expand(c,["select",id]));Add(owner,service,104,100,105,101);Assert.False(service.Expand(c,["preview"]).Succeeded);Good(service.Configure(CallerFor(admin),["free"]));Good(service.Configure(CallerFor(admin),["enable","true"]));
        string token=Token(service.Expand(c,["preview"]),"/parcel expand confirm ");string release=Token(service.Release(c,[id,Parcels.Find(id).Subplots[^1].Id]),"/parcel release confirm ");clock=clock.AddSeconds(61);
        Assert.False(service.Expand(c,["confirm",token]).Succeeded);Assert.False(service.Release(c,["confirm",release]).Succeeded);Assert.Equal(8,Parcels.Find(id).Area);Assert.Empty(Currency.Journal.Transactions);Assert.Equal(20,Balance(owner));NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AcquisitionAndExpansionKeepIndependentSelectionsAndRecheckCompetingLand()
    {
        var admin = await Configure(0, 0, false);
        Fees(admin, 0, 0, false);
        var owner = await Ordinary("SelectOwner");
        var other = await Ordinary("SelectOther");
        var caller = CallerFor(owner);
        var competitor = CallerFor(other);
        var wilderness = Mod.Wilderness!;
        string parcelId = await Owned(admin, owner, ParcelSubplot.Between(100, 100, 101, 101));
        string originalPlot = Parcels.Find(parcelId).Subplots.Single().Id;

        Good(wilderness.Claim(caller, ["new", "Independent Land"]));
        Move(owner, 200, 200); Good(wilderness.Claim(caller, ["start"]));
        Move(owner, 201, 201); Good(wilderness.Claim(caller, ["end"]));
        Good(wilderness.Claim(caller, ["add"]));
        var acquired = wilderness.ReadTerritorySelection(caller, "@selection")!;
        string acquiredPlot = acquired.Plots.Single().Id;

        Good(Boundaries.Expand(caller, ["select", parcelId]));
        Add(owner, Boundaries, 102, 100, 103, 101);
        var expanded = Boundaries.ReadTerritorySelection(caller, "@selection")!;
        Assert.NotEqual(acquired.Id, expanded.Id);
        string expansionToken = Token(Boundaries.Expand(caller, ["preview"]), "/parcel expand confirm ");
        Assert.False(Boundaries.Expand(competitor, ["confirm", expansionToken]).Succeeded);

        Good(wilderness.Claim(competitor, ["new", "Competing Land"]));
        Move(other, 200, 200); Good(wilderness.Claim(competitor, ["start"]));
        Move(other, 201, 201); Good(wilderness.Claim(competitor, ["end"]));
        Good(wilderness.Claim(competitor, ["add"]));
        string competingToken = Token(wilderness.Claim(competitor, ["preview"]), "/parcel claim confirm ");
        string staleToken = Token(wilderness.Claim(caller, ["preview"]), "/parcel claim confirm ");

        Move(owner, 200, 200); Good(wilderness.Claim(caller, ["start"]));
        Move(owner, 201, 201);
        Assert.False(wilderness.Claim(caller, ["end"]).Succeeded);
        var pendingInfo = wilderness.Claim(caller, ["info"]);
        Good(pendingInfo);
        Assert.Contains("Temporary subplot", pendingInfo.Message);
        Assert.False(wilderness.Claim(caller, ["add"]).Succeeded);
        Good(wilderness.Claim(caller, ["discard"]));
        Assert.False(wilderness.Claim(caller, ["confirm", staleToken]).Succeeded);
        Assert.Equal(acquiredPlot, wilderness.ReadTerritorySelection(caller, "@selection")!.Plots.Single().Id);
        Assert.Equal(expanded.Id, Boundaries.ReadTerritorySelection(caller, "@selection")!.Id);

        Good(Boundaries.Expand(caller, ["confirm", expansionToken]));
        string acquisitionToken = Token(wilderness.Claim(caller, ["preview"]), "/parcel claim confirm ");
        Good(wilderness.Claim(caller, ["confirm", acquisitionToken]));
        Assert.False(wilderness.Claim(competitor, ["confirm", competingToken]).Succeeded);
        Assert.Equal(8, Parcels.Find(parcelId).Area);
        Assert.Equal(originalPlot, Parcels.Find(parcelId).Subplots[0].Id);
        Assert.Equal(4, Parcels.Find(acquired.Id).Area);
        Assert.Equal(acquiredPlot, Parcels.Find(acquired.Id).Subplots.Single().Id);
        Assert.Equal(2, Parcels.Snapshot().Parcels.Count);
        Assert.Equal(2, Currency.Journal.Transactions.Count);
        NoEngineErrors();
    }
}
