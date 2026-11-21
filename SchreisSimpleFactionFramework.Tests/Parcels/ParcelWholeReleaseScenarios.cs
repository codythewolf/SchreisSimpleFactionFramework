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
public sealed class ParcelWholeReleaseScenarios : StabilityScenarioBase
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
    {
        int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
    }
    private string Preview(ITestPlayer p,ParcelBoundaryService? service=null,string? id=null)=>Token((service??Boundaries).ReleaseAll(CallerFor(p),[id??Assert.Single(Parcels.Snapshot().Parcels).Id]),"/parcel releaseall confirm ");
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ReleaseDeletesAllGeometryAndRulesWithoutRefundAndAllowsLandAndNameReuse()
    {
        var admin=await Configure();var owner=await Ordinary("AllOwner");var outsider=await Ordinary("AllOutsider");Wallet(owner);
        string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101));
        await owner.Say($"/parcel rules {id} set guest player AllOutsider use");Assert.Single(Parcels.Find(id).PrivilegeRules);
        Good(Boundaries.Expand(CallerFor(owner),["select",id]));Assert.False(Boundaries.ReleaseAll(CallerFor(outsider),[id]).Succeeded);
        int start=owner.Client.ChatLines().Count();await owner.Say("/parcel releaseall \"Boundary Land\"");
        string token=owner.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel releaseall confirm ",StringComparison.Ordinal)).Split(' ')[^1];Assert.Equal(8,Parcels.Find(id).Area);Assert.Single(World.Api.World.Claims.All);Assert.Equal(20,Balance(owner));
        await outsider.Say("/parcel releaseall confirm "+token);Assert.Single(Parcels.Snapshot().Parcels);
        await owner.Say("/parcel releaseall confirm "+token);Assert.Empty(Parcels.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);Assert.Equal(20,Balance(owner));
        Assert.False(Boundaries.ReleaseAll(CallerFor(owner),["confirm",token]).Succeeded);Assert.False(Boundaries.Expand(CallerFor(owner),["info"]).Succeeded);
        Assert.Throws<InvalidOperationException>(()=>Parcels.Find(id));Assert.Null(Parcels.At(0,100,100));
        Parcels.Save();Parcels.Load();Assert.Empty(Parcels.Snapshot().Parcels);
        string replacement=Guid.NewGuid().ToString("N");Good(Parcels.Register(replacement,"Boundary Land",0,[ParcelSubplot.Between(100,100,103,101)],"test-admin"));Assert.NotEqual(id,Parcels.Find("Boundary Land").Id);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task SingleSubplotUsesSeparateCommandAndAdministratorCanReleaseOwnedLand()
    {
        var admin=await Configure();var owner=await Ordinary("AllLast");string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101));
        Assert.False(Boundaries.Release(CallerFor(owner),[id,Parcels.Find(id).Subplots[0].Id]).Succeeded);
        Good(Boundaries.ReleaseAll(CallerFor(admin),["confirm",Preview(admin)]));Assert.Empty(Parcels.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);
        string unowned=Guid.NewGuid().ToString("N");Good(Parcels.Register(unowned,"Unowned",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin"));
        Assert.False(Boundaries.ReleaseAll(CallerFor(owner),[unowned]).Succeeded);Wallet(owner);
        await admin.Say($"/parcel offer {unowned} price coins 1");await admin.Say($"/parcel offer {unowned} enable true");
        var purchases=new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency);string purchase=Token(purchases.Buy(CallerFor(owner),[unowned]),"/parcel buy confirm ");
        Good(Boundaries.ReleaseAll(CallerFor(admin),["confirm",Preview(admin)]));Assert.Empty(Parcels.Snapshot().Parcels);
        Assert.False(purchases.Buy(CallerFor(owner),["confirm",purchase]).Succeeded);Assert.Equal(20,Balance(owner));Assert.Empty(Currency.Journal.Transactions);
        Good(Parcels.Create("Draft",0,admin.Player.PlayerUID,out var draft));Assert.False(Boundaries.ReleaseAll(CallerFor(admin),[draft!.Id]).Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionDelegationRequiresReleaseParcelAndFullDirectMembershipAndIsRechecked()
    {
        var admin=await Configure();var leader=await Ordinary("AllLeader");var member=await Ordinary("AllMember");
        await Found(leader,"province","All Province");await Found(leader,"town","All Child","All Province");await Join(leader,member,"All Child");
        string id=await Owned(admin,leader,ParcelSubplot.Between(100,100,101,101));await Assign(admin,id,"faction \"All Province\"");
        await leader.Say($"/parcel rules {id} set managers exactrank member unset ExpandParcel,ReleaseLand");var c=CallerFor(member);
        Assert.False(Boundaries.ReleaseAll(c,[id]).Succeeded);
        await leader.Say($"/parcel rules {id} set managers exactrank member unset ReleaseParcel");Assert.False(Boundaries.ReleaseAll(c,[id]).Succeeded);
        await Join(leader,member,"All Province");string token=Preview(member);await leader.Say($"/parcel rules {id} remove managers");Assert.False(Boundaries.ReleaseAll(c,["confirm",token]).Succeeded);
        await leader.Say($"/parcel rules {id} set managers minrank 100 unset ReleaseParcel");token=Preview(member);await member.Say("/faction leave \"All Province\"");Assert.False(Boundaries.ReleaseAll(c,["confirm",token]).Succeeded);
        await Join(leader,member,"All Province");Good(Boundaries.ReleaseAll(c,["confirm",Preview(member)]));Assert.Empty(Parcels.Snapshot().Parcels);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task StaleExpiredDisconnectedAndTransferredPreviewsCannotDeleteRecords()
    {
        var admin=await Configure();var owner=await Ordinary("AllStale");var other=await Ordinary("AllNewOwner");string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101));var c=CallerFor(owner);
        string token=Preview(owner);await owner.Say($"/parcel rename {id} Renamed");Assert.False(Boundaries.ReleaseAll(c,["confirm",token]).Succeeded);
        token=Preview(owner);await Assign(admin,id,"player AllNewOwner");Assert.False(Boundaries.ReleaseAll(c,["confirm",token]).Succeeded);Assert.Equal(other.Player.PlayerUID,Parcels.Find(id).OwnerId);
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelBoundaryService(World.Api,Parcels,Currency,new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency),()=>clock);
        token=Preview(other,service,id);clock=clock.AddSeconds(61);Assert.False(service.ReleaseAll(CallerFor(other),["confirm",token]).Succeeded);
        token=Preview(other);await Disconnect(other);other=await Ordinary("AllNewOwner");Assert.False(Boundaries.ReleaseAll(CallerFor(other),["confirm",token]).Succeeded);Assert.Single(Parcels.Snapshot().Parcels);NoEngineErrors();
    }
    private sealed class RemovalFaults(ILandClaimAPI inner) : ILandClaimAPI
    {
        public int Failure;public bool FailRestore;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos p)=>inner.Get(p);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);
        public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public void Add(LandClaim c){if(FailRestore)throw new InvalidOperationException("Injected rollback failure");inner.Add(c);}
        public bool Remove(LandClaim c)
        {
            int mode=Failure;Failure=0;
            if(mode==1)return false;
            if(mode==2)throw new InvalidOperationException("Injected failure before native removal");
            bool result=inner.Remove(c);
            if(mode==3)throw new InvalidOperationException("Injected failure after native removal");
            return result;
        }
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeRemovalAndPersistenceFailuresRestoreRecordAndSpatialProtection()
    {
        var admin=await Configure();var owner=await Ordinary("AllFailure");string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101));
        var original=Assert.Single(World.Api.World.Claims.All);var bytes=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var wrapper=new RemovalFaults(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);
        using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));
        foreach(int mode in new[]{1,2,3})
        {
            string token=Preview(owner,service,id);wrapper.Failure=mode;Assert.False(service.ReleaseAll(CallerFor(owner),["confirm",token]).Succeeded);
            Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Equal(id,Assert.Single(isolated.Snapshot().Parcels).Id);
            Assert.Same(original,Assert.Single(World.Api.World.Claims.Get(new BlockPos(100,60,100,0))));Assert.Same(original,Assert.Single(World.Api.World.Claims.All));
        }
        var native=new ParcelNativeProtection(World.Api,World.Api.World.Claims);
        Assert.Throws<InvalidOperationException>(()=>native.Remove(Parcels.Find(id),()=>throw new InvalidOperationException("Injected register write failure")));
        Assert.Same(original,Assert.Single(World.Api.World.Claims.Get(new BlockPos(100,60,100,0))));Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UncertainRollbackBlocksFurtherEditsAndOrdinaryInteraction()
    {
        var admin=await Configure();var owner=await Ordinary("AllUncertain");string id=await Owned(admin,owner,ParcelSubplot.Between(100,100,101,101));
        var wrapper=new RemovalFaults(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);
        using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));string token=Preview(owner,service,id);
        wrapper.Failure=3;wrapper.FailRestore=true;Assert.False(service.ReleaseAll(CallerFor(owner),["confirm",token]).Succeeded);
        Assert.Single(isolated.Snapshot().Parcels);Assert.Throws<RecoveryRequiredException>(()=>isolated.EnsurePurchaseReady());Assert.False(service.ReleaseAll(CallerFor(owner),[id]).Succeeded);
        owner.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;string claimant="";Assert.Equal(EnumWorldAccessResponse.LandClaimed,isolated.CheckOwnerAccess(owner.Player,new BlockSelection{Position=new BlockPos(100,60,100,0)},EnumBlockAccessFlags.BuildOrBreak,ref claimant,null!,EnumWorldAccessResponse.Granted));
        wrapper.FailRestore=false;World.Api.World.Claims.Add(new ParcelNativeProtection(World.Api,World.Api.World.Claims).Project(Parcels.Find(id)));Good(Parcels.ReconcileProtection());NoEngineErrors();
    }
}
