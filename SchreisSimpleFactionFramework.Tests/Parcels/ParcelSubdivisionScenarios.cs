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
public sealed class ParcelSubdivisionScenarios : StabilityScenarioBase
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



    private async Task Assign(ITestPlayer admin,string id,string target)
    {int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));}
    private string Preview(ITestPlayer p,string id,string ids,string name="New Land",ParcelBoundaryService? service=null)=>Token((service??Boundaries).Subdivide(CallerFor(p),[id,name,ids]),"/parcel subdivide confirm ");
    private static ParcelSubplot[] Chain()=>Enumerable.Range(0,4).Select(i=>ParcelSubplot.Between(100+2*i,100,101+2*i,101)).ToArray();
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task WholeSubplotsMoveWithStableIdsAndIndependentAccessRulesAndLinkedHistory()
    {
        var admin=await Configure();var owner=await Ordinary("SplitOwner");var guest=await Ordinary("SplitGuest");Wallet(owner);var plots=Chain();string id=await Owned(admin,owner,plots);
        await owner.Say($"/parcel rules {id} set guest player SplitGuest use");var before=Parcels.Find(id);int start=owner.Client.ChatLines().Count();
        await owner.Say($"/parcel subdivide \"Boundary Land\" \"New Land\" {plots[2].Id},{plots[3].Id}");string command=owner.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel subdivide confirm ",StringComparison.Ordinal));
        Assert.Single(Parcels.Snapshot().Parcels);Assert.Single(World.Api.World.Claims.All);await owner.Say(command);
        var remaining=Parcels.Find(id);var created=Parcels.Find("New Land");Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.NotEqual(id,created.Id);Assert.Equal(8,remaining.Area);Assert.Equal(8,created.Area);Assert.Equal(before.Area,remaining.Area+created.Area);
        Assert.Equal(plots.Take(2).Select(p=>p.Id),remaining.Subplots.Select(p=>p.Id));Assert.Equal(plots.Skip(2).Select(p=>p.Id),created.Subplots.Select(p=>p.Id));
        Assert.Equal(before.OwnerId,created.OwnerId);Assert.Equal(before.CreatedGameTotalDays,remaining.CreatedGameTotalDays);Assert.Equal(JsonSerializer.Serialize(before.OwnershipHistory),JsonSerializer.Serialize(remaining.OwnershipHistory));Assert.Equal(2,created.OwnershipHistory.Count);
        Assert.Equal(JsonSerializer.Serialize(remaining.PrivilegeRules),JsonSerializer.Serialize(created.PrivilegeRules));Assert.Equal(JsonSerializer.Serialize(Assert.Single(remaining.SubdivisionHistory)),JsonSerializer.Serialize(Assert.Single(created.SubdivisionHistory)));
        Assert.Equal(2,World.Api.World.Claims.All.Count);guest.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        foreach(int x in new[]{100,106})Assert.Equal(EnumWorldAccessResponse.Granted,World.Api.World.Claims.TestAccess(guest.Player,new BlockPos(x,60,100,0),EnumBlockAccessFlags.Use));
        await owner.Say($"/parcel rules {created.Id} set guest player SplitGuest none");Assert.Equal(ParcelInteractionScope.Use,Assert.Single(Parcels.Find(id).PrivilegeRules).Interaction);Assert.Equal(ParcelInteractionScope.None,Assert.Single(Parcels.Find(created.Id).PrivilegeRules).Interaction);
        await owner.Say(command);Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.Equal(20,Balance(owner));Assert.Empty(Currency.Journal.Transactions);
        await owner.Say($"/parcel changes {created.Id}");Assert.Contains(owner.Client.ChatLines(),s=>s.Contains("source="+id)&&s.Contains("created="+created.Id));
        Good(Boundaries.ReleaseAll(CallerFor(owner),["confirm",Token(Boundaries.ReleaseAll(CallerFor(owner),[id]),"/parcel releaseall confirm ")]));Parcels.Save();Parcels.Load();Assert.Single(Parcels.Snapshot().Parcels);Assert.Single(Parcels.Find(created.Id).SubdivisionHistory);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DisconnectedResultsInvalidSelectionsAndDuplicateNamesAreRejected()
    {
        var admin=await Configure();var owner=await Ordinary("SplitGeometry");var plots=Chain();string id=await Owned(admin,owner,plots);var c=CallerFor(owner);string before=JsonSerializer.Serialize(Parcels.Snapshot());
        foreach(string ids in new[]{"",plots[0].Id+","+plots[3].Id,plots[1].Id,string.Join(',',plots.Select(p=>p.Id)),plots[0].Id+","+plots[0].Id,Guid.NewGuid().ToString("N"),plots[0].Id+","})
            Assert.False(Boundaries.Subdivide(c,[id,"New Land",ids]).Succeeded);
        Assert.False(Boundaries.Subdivide(c,[id,"Boundary Land",plots[3].Id]).Succeeded);Assert.Equal(before,JsonSerializer.Serialize(Parcels.Snapshot()));Assert.Single(World.Api.World.Claims.All);Assert.Empty(Currency.Journal.Transactions);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AdminCanSplitUnownedLandWithHolesAndOffersAreCleared()
    {
        var admin=await Configure();var buyer=await Ordinary("SplitBuyer");Wallet(buyer);var plots=new[]{ParcelSubplot.Between(100,100,104,100),ParcelSubplot.Between(100,101,100,103),ParcelSubplot.Between(104,101,104,103),ParcelSubplot.Between(100,104,104,104),ParcelSubplot.Between(105,104,106,104)};
        string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,"Ring",0,plots,"test-admin"));await admin.Say($"/parcel offer {id} price coins 1");await admin.Say($"/parcel offer {id} enable true");
        var purchases=new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency);string buy=Token(purchases.Buy(CallerFor(buyer),[id]),"/parcel buy confirm ");
        Assert.False(Boundaries.Subdivide(CallerFor(buyer),[id,"Illegal",plots[4].Id]).Succeeded);Good(Boundaries.Subdivide(CallerFor(admin),["confirm",Preview(admin,id,plots[4].Id)]));
        Assert.Null(Parcels.Find(id).PurchaseOffer);var created=Parcels.Find("New Land");Assert.Null(created.PurchaseOffer);Assert.Equal("unowned",created.OwnerKind);Assert.Equal(16,Parcels.Find(id).Area);Assert.Equal(2,created.Area);Assert.Empty(World.Api.World.Claims.Get(new BlockPos(102,60,102,0)));
        Assert.False(purchases.Buy(CallerFor(buyer),["confirm",buy]).Succeeded);Assert.Equal(20,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task OnlyExplicitDirectMemberDelegationWorksAndAppliedPolicyCopiesAreIndependent()
    {
        var admin=await Configure();var leader=await Ordinary("SplitLeader");var member=await Ordinary("SplitMember");await Found(leader,"province","Split Province");await Found(leader,"town","Split Child","Split Province");await Join(leader,member,"Split Child");
        var plots=Chain();string id=await Owned(admin,leader,plots);await leader.Say("/faction parcelpolicy \"Split Province\" create Managers");await leader.Say("/faction parcelpolicy \"Split Province\" set Managers splitters exactrank member unset SubdivideParcel");await leader.Say("/faction parcelpolicy \"Split Province\" default Managers");await Assign(admin,id,"faction \"Split Province\"");
        var c=CallerFor(member);Assert.False(Boundaries.Subdivide(c,[id,"New Land",plots[3].Id]).Succeeded);await Join(leader,member,"Split Province");string token=Preview(member,id,plots[3].Id);
        await leader.Say($"/parcel rules {id} remove splitters");Assert.False(Boundaries.Subdivide(c,["confirm",token]).Succeeded);await leader.Say($"/parcel rules {id} set other exactrank member unset ExpandParcel,ReleaseLand,ReleaseParcel");Assert.False(Boundaries.Subdivide(c,[id,"New Land",plots[3].Id]).Succeeded);
        await leader.Say($"/parcel policy {id} refresh");Good(Boundaries.Subdivide(c,["confirm",Preview(member,id,plots[3].Id)]));var created=Parcels.Find("New Land");Assert.Equal(Parcels.Find(id).OwnerId,created.OwnerId);Assert.Equal(Parcels.Find(id).LastAppliedPolicyId,created.LastAppliedPolicyId);
        await leader.Say($"/parcel rules {id} remove splitters");Assert.Contains(Parcels.Find(created.Id).PrivilegeRules,r=>r.Management.Contains(ParcelManagementPermission.SubdivideParcel));Assert.Empty(Parcels.Find(id).PrivilegeRules);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task StaleExpiredDisconnectedAndCompetingPreviewsCannotCommit()
    {
        var admin=await Configure();var owner=await Ordinary("SplitStale");var other=await Ordinary("SplitOther");var plots=Chain();string id=await Owned(admin,owner,plots);var c=CallerFor(owner);
        string token=Preview(owner,id,plots[3].Id);Assert.False(Boundaries.Subdivide(CallerFor(other),["confirm",token]).Succeeded);await owner.Say($"/parcel rename {id} Changed");Assert.False(Boundaries.Subdivide(c,["confirm",token]).Succeeded);
        token=Preview(owner,id,plots[3].Id);Good(Parcels.Register(Guid.NewGuid().ToString("N"),"New Land",0,[ParcelSubplot.Between(200,100,201,101)],"test-admin"));Assert.False(Boundaries.Subdivide(c,["confirm",token]).Succeeded);
        token=Preview(owner,id,plots[3].Id,"Other Land");await Assign(admin,id,"player SplitOther");Assert.False(Boundaries.Subdivide(c,["confirm",token]).Succeeded);
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelBoundaryService(World.Api,Parcels,Currency,new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency),()=>clock);token=Preview(other,id,plots[3].Id,"Expired",service);clock=clock.AddSeconds(61);Assert.False(service.Subdivide(CallerFor(other),["confirm",token]).Succeeded);
        token=Preview(other,id,plots[3].Id,"Disconnected");await Disconnect(other);other=await Ordinary("SplitOther");Assert.False(Boundaries.Subdivide(CallerFor(other),["confirm",token]).Succeeded);Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.Equal(16,Parcels.Find(id).Area);NoEngineErrors();
    }
    private sealed class AdditionFaults(ILandClaimAPI inner,string originalMarker) : ILandClaimAPI
    {
        public int AddCalls,FailAt;public bool FailCleanup,Failed,SilentCleanup;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos p)=>inner.Get(p);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);
        public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public bool Remove(LandClaim c){if(Failed&&FailCleanup&&c.Description!=originalMarker){if(SilentCleanup)return false;throw new InvalidOperationException("Injected new projection rollback failure");}return inner.Remove(c);}
        public void Add(LandClaim c){inner.Add(c);if(++AddCalls==FailAt){Failed=true;throw new InvalidOperationException("Injected split native failure");}}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FailureOfEitherProjectionOrFinalPersistenceRestoresCompleteOriginal()
    {
        var admin=await Configure();var owner=await Ordinary("SplitFailure");var plots=Chain();string id=await Owned(admin,owner,plots);var original=Assert.Single(World.Api.World.Claims.All);var bytes=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var wrapper=new AdditionFaults(World.Api.World.Claims,ParcelNativeProtection.Marker(id));var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));
        foreach(int failAt in new[]{1,2})
        {
            wrapper.AddCalls=0;wrapper.FailAt=failAt;string token=Preview(owner,id,plots[3].Id,"New Land",service);Assert.False(service.Subdivide(CallerFor(owner),["confirm",token]).Succeeded);
            Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Single(isolated.Snapshot().Parcels);Assert.Empty(isolated.Find(id).SubdivisionHistory);Assert.Same(original,Assert.Single(World.Api.World.Claims.All));
            foreach(int x in new[]{100,106})Assert.Same(original,Assert.Single(World.Api.World.Claims.Get(new BlockPos(x,60,100,0))));
        }
        var previous=Parcels.Find(id);var remaining=JsonSerializer.Deserialize<ParcelRecord>(JsonSerializer.Serialize(previous))!;remaining.Subplots=remaining.Subplots.Take(3).ToList();var created=JsonSerializer.Deserialize<ParcelRecord>(JsonSerializer.Serialize(previous))!;created.Id=Guid.NewGuid().ToString("N");created.Name="Temporary";created.Subplots=created.Subplots.Skip(3).ToList();
        var native=new ParcelNativeProtection(World.Api,World.Api.World.Claims);Assert.Throws<InvalidOperationException>(()=>native.Apply(previous,remaining,()=>native.Apply(null,created,()=>throw new InvalidOperationException("Injected final persistence failure"))));Assert.Same(original,Assert.Single(World.Api.World.Claims.All));Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UncertainDualRollbackQuarantinesSourceAndNewProjection()
    {
        var admin=await Configure();var owner=await Ordinary("SplitUncertain");var plots=Chain();string id=await Owned(admin,owner,plots);var original=Assert.Single(World.Api.World.Claims.All);
        foreach(bool silent in new[]{false,true})
        {
            var wrapper=new AdditionFaults(World.Api.World.Claims,ParcelNativeProtection.Marker(id)){FailAt=2,FailCleanup=true,SilentCleanup=silent};
            var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));string token=Preview(owner,id,plots[3].Id,"New Land",service);Assert.False(service.Subdivide(CallerFor(owner),["confirm",token]).Succeeded);
            Assert.Single(isolated.Snapshot().Parcels);Assert.Throws<RecoveryRequiredException>(()=>isolated.EnsurePurchaseReady());Assert.False(service.Subdivide(CallerFor(owner),[id,"Again",plots[3].Id]).Succeeded);owner.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
            foreach(int x in new[]{100,106}){string claimant="";Assert.Equal(EnumWorldAccessResponse.LandClaimed,isolated.CheckOwnerAccess(owner.Player,new BlockSelection{Position=new BlockPos(x,60,100,0)},EnumBlockAccessFlags.BuildOrBreak,ref claimant,null!,EnumWorldAccessResponse.Granted));}
            foreach(var claim in World.Api.World.Claims.All.Where(c=>!ReferenceEquals(c,original)).ToArray())World.Api.World.Claims.Remove(claim);if(!World.Api.World.Claims.All.Contains(original))World.Api.World.Claims.Add(original);Good(Parcels.ReconcileProtection());
        }
        NoEngineErrors();
    }
}
