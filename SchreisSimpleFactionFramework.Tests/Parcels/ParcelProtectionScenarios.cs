using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ParcelProtectionScenarios : StabilityScenarioBase
{
    private ParcelService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private LandClaim Native(string id) => Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
    private string Register(string name, params ParcelSubplot[] plots)
    {
        string id=Guid.NewGuid().ToString("N");
        var result=Service.Register(id,name,0,plots,"test-admin"); Assert.True(result.Succeeded,result.Message); return id;
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UnloadedWildernessClaimLookupsPreserveAccessWithAndWithoutLoadedParcelData()
    {
        var visitor=await Ordinary("WildernessProbe");
        Register("Remote protection",ParcelSubplot.Between(100,100,101,101));
        var at=new BlockPos(World.Api.WorldManager.MapSizeX-10,100,World.Api.WorldManager.MapSizeZ-10,0);
        Assert.Null(World.Api.World.Claims.Get(at)); // Native WorldMap can return null for this wilderness coordinate.
        var selection=new BlockSelection{Position=at};string claimant="unchanged";
        foreach(var service in new[]{Service,new ParcelService(World.Api,factions:World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Factions)})
        {
            Assert.Equal(EnumWorldAccessResponse.Granted,service.CheckOwnerAccess(visitor.Player,selection,EnumBlockAccessFlags.Use,ref claimant,null!,EnumWorldAccessResponse.Granted));
            Assert.Equal(EnumWorldAccessResponse.LandClaimed,service.CheckOwnerAccess(visitor.Player,selection,EnumBlockAccessFlags.Use,ref claimant,null!,EnumWorldAccessResponse.LandClaimed));
        }
        Assert.Equal("unchanged",claimant);NoEngineErrors();
    }
    private sealed class FailOnceClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailAfterAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos pos)=>inner.Get(pos);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TestAccess(p,pos,flags);
        public bool TryAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TryAccess(p,pos,flags);
        public bool Remove(LandClaim claim)=>inner.Remove(claim);
        public void Add(LandClaim claim)
        {
            inner.Add(claim);
            if(FailAfterAdd) { FailAfterAdd=false; throw new InvalidOperationException("Injected native failure after insertion"); }
        }
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FullHeightNativeProjectionAllowsTraversalDeniesUseAndBuildAndPreservesHoles()
    {
        var visitor=await Ordinary("ParcelVisitor");
        visitor.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        int height=World.Api.WorldManager.MapSizeY;
        string id=Register("Protected Ring",ParcelSubplot.Between(100,100,104,100),ParcelSubplot.Between(100,104,104,104),
            ParcelSubplot.Between(100,101,100,103),ParcelSubplot.Between(104,101,104,103));
        var claim=Native(id); Assert.Equal(4,claim.Areas.Count);
        Assert.All(claim.Areas,a=> {Assert.Equal(0,a.MinY);Assert.Equal(height,a.MaxY);});
        Assert.True(claim.AllowTraverseEveryone); Assert.False(claim.AllowUseEveryone);
        Assert.Equal(EnumPlayerAccessResult.Denied,claim.TestPlayerAccess(visitor.Player,EnumBlockAccessFlags.BuildOrBreak));
        Assert.Null(claim.OwnedByPlayerUid); Assert.Equal(0u,claim.OwnedByPlayerGroupUid);
        foreach(int y in new[]{0,height/2,height-1})
        {
            var inside=new BlockPos(100,y,102,0);
            Assert.Contains(claim,World.Api.World.Claims.Get(inside));
            // The public TestAccess wrapper accepts Use/Build; the native traversal check is exposed on WorldMap.
            Assert.Null(((Vintagestory.Common.WorldMap)World.Api.World.Claims).GetBlockingLandClaimant(visitor.Player,inside,EnumBlockAccessFlags.Traverse));
            Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(visitor.Player,inside,EnumBlockAccessFlags.BuildOrBreak));
            Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(visitor.Player,inside,EnumBlockAccessFlags.Use));
        }
        Assert.DoesNotContain(claim,World.Api.World.Claims.Get(new BlockPos(102,height/2,102,0)));
        Assert.DoesNotContain(claim,World.Api.World.Claims.Get(new BlockPos(105,height/2,102,0)));
        Assert.Contains(claim,World.Api.World.Claims.Get(new BlockPos(104,height/2,102,0))); // Inclusive parcel maximum is protected.
        string inset=Register("Hole Inset",ParcelSubplot.Between(101,101,103,103));
        Assert.Equal(9,Service.Find(inset).Area); Assert.Equal(2,World.Api.World.Claims.All.Count(c=>ParcelNativeProtection.IsManaged(c)));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeConflictIsCheckedAtEndAndAgainAtConfirmationAndOrdinaryNativeClaimsRemainEditable()
    {
        var admin=await World.JoinPlayer("ClaimConflict");
        var pos=admin.Player.Entity.Pos.AsBlockPos; int x=pos.X,z=pos.Z;
        await admin.Say("/parcel create Protected");
        await admin.Say("/parcel addsubplot start"); await admin.Say("/parcel addsubplot end");
        var unmanaged=LandClaim.CreateClaim(admin.Player,1); unmanaged.Description="Existing personal land";
        unmanaged.Areas.Add(new Cuboidi(x,0,z,x+1,World.Api.WorldManager.MapSizeY,z+1)); World.Api.World.Claims.Add(unmanaged);
        await admin.Say("/parcel addsubplot confirm"); Assert.True(Service.Find("Protected").IsDraft);
        await admin.Say("/parcel addsubplot end");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("overlaps native claim") && s.Contains("Existing personal land"));
        await admin.Say("/land adminfreehere"); Assert.DoesNotContain(unmanaged,World.Api.World.Claims.All);
        await admin.Say("/parcel addsubplot end"); await admin.Say("/parcel addsubplot confirm");
        var record=Service.Find("Protected"); Assert.False(record.IsDraft);
        var protectedClaim=Native(record.Id);
        await admin.Say("/land adminfreehere"); Assert.Contains(protectedClaim,World.Api.World.Claims.All);
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("direct native changes are blocked"));
        // Guards also stop native saves prepared before a parcel acquired protection.
        // A reserved marker cannot be introduced through a native claim description.
        int markerStart=admin.Client.ChatLines().Count();
        await admin.Say("/land claim new"); await admin.Say("/land claim save FactionFramework.Parcel/forged");
        Assert.Contains(admin.Client.ChatLines().Skip(markerStart),s=>s.Contains("direct native changes are blocked"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeSavePreparedBeforeParcelProtectionCannotIntroduceAnOverlap()
    {
        var admin=await World.JoinPlayer("ClaimSaveRace");
        var pos=admin.Player.Entity.Pos.AsBlockPos; int x=pos.X,y=pos.Y,z=pos.Z;
        await admin.Say("/land claim new"); await admin.Say("/land claim start");
        admin.Player.Entity.Pos.X=x+10.5; admin.Player.Entity.Pos.Y=y+10.5; admin.Player.Entity.Pos.Z=z+10.5;
        await admin.Say("/land claim end"); await admin.Say("/land claim add");
        Assert.Contains(admin.Client.ChatLines(),line=>line.Contains("Land claim area added"));
        Assert.Empty(World.Api.World.Claims.All);
        string id=Register("Late Protection",ParcelSubplot.Between(x+1,z+1,x+2,z+2));
        int start=admin.Client.ChatLines().Count();
        await admin.Say("/land claim save OldNativeDraft");
        Assert.Contains(admin.Client.ChatLines().Skip(start),line=>line.Contains("direct native changes are blocked"));
        Assert.Single(World.Api.World.Claims.All); Native(id);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeWriteFailureRestoresTheOriginalClaimAndParcelGeometry()
    {
        string id=Register("Rollback Parcel",ParcelSubplot.Between(100,100,101,101));
        var original=Native(id); byte[] stored=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var failing=new FailOnceClaims(World.Api.World.Claims);
        var isolated=new ParcelService(World.Api,failing,World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Factions); isolated.Load();using var isolatedAuthority=AttachAuthority(isolated); isolated.Snapshot();
        failing.FailAfterAdd=true;
        var result=isolated.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin");
        Assert.False(result.Succeeded); Assert.Equal(4,isolated.Find(id).Area);
        Assert.Same(original,Native(id)); Assert.Equal(stored,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));
        Assert.True(original.AllowTraverseEveryone); Assert.Equal("active (unowned: traverse only)",isolated.ProtectionStatus(id));
        Assert.Single(World.Api.World.Claims.Get(new BlockPos(100,1,100,0)));
        Assert.Empty(World.Api.World.Claims.Get(new BlockPos(102,1,100,0)));
        Assert.True(isolated.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin").Succeeded);
        Assert.Equal(8,isolated.Find(id).Area); Assert.Equal(2,Native(id).Areas.Count);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MissingDuplicateOrAlteredLinksBlockEditsWithoutOverwritingNativeState()
    {
        string id=Register("Review Parcel",ParcelSubplot.Between(100,100,101,101));
        var original=Native(id); original.AllowUseEveryone=true;
        Assert.False(Service.ReconcileProtection().Succeeded); Assert.Contains("blocked:",Service.ProtectionStatus(id));
        Assert.False(Service.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin").Succeeded);
        Assert.True(original.AllowUseEveryone); Assert.Equal(4,Service.Find(id).Area);
        original.AllowUseEveryone=false; Assert.True(Service.ReconcileProtection().Succeeded);
        var duplicate=original.Clone(); duplicate.AllowTraverseEveryone=true; World.Api.World.Claims.Add(duplicate);
        Assert.False(Service.ReconcileProtection().Succeeded); Assert.Equal(2,World.Api.World.Claims.All.Count(c=>c.Description==original.Description));
        World.Api.World.Claims.Remove(duplicate); World.Api.World.Claims.Remove(original);
        Assert.False(Service.ReconcileProtection().Succeeded); Assert.Empty(World.Api.World.Claims.All);
        Assert.False(Service.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin").Succeeded);
        World.Api.World.Claims.Add(original); Assert.True(Service.ReconcileProtection().Succeeded);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ConflictingUnmanagedNativeClaimBlocksLegacyMigrationUntilTheConflictIsResolved()
    {
        string id=Register("Blocked Legacy",ParcelSubplot.Between(100,100,101,101));
        var managed=Native(id); World.Api.World.Claims.Remove(managed);
        var legacy=Service.Snapshot(); legacy.Parcels.Single().NativeProtectionLinked=false;
        var foreign=LandClaim.CreateClaim("Existing Native Owner",1); foreign.Description="Existing native parcel";
        foreign.Areas.Add(new Cuboidi(100,0,100,102,World.Api.WorldManager.MapSizeY,102)); World.Api.World.Claims.Add(foreign);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(legacy)); Service.Load();
        var result=Service.ReconcileProtection(); Assert.False(result.Succeeded); Assert.Contains("Existing Native Owner",result.Message);
        Assert.False(Service.Find(id).NativeProtectionLinked); Assert.Same(foreign,Assert.Single(World.Api.World.Claims.All));
        Assert.False(Service.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin").Succeeded);
        World.Api.World.Claims.Remove(foreign); Assert.True(Service.ReconcileProtection().Succeeded);
        Assert.True(Service.Find(id).NativeProtectionLinked); Native(id); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task LegacyParcelsMigrateOnlyWithoutConflictsAndOrphanClaimsAreReported()
    {
        string id=Register("Legacy Parcel",ParcelSubplot.Between(100,100,101,101));
        var initial=Native(id); World.Api.World.Claims.Remove(initial);
        var legacy=Service.Snapshot(); legacy.Parcels.Single().NativeProtectionLinked=false;
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(legacy)); Service.Load();
        Assert.True(Service.ReconcileProtection().Succeeded); Assert.True(Service.Find(id).NativeProtectionLinked); Native(id);
        var orphan=LandClaim.CreateClaim("Unknown parcel",1); orphan.Description=ParcelNativeProtection.Marker(Guid.NewGuid().ToString("N"));
        orphan.AllowTraverseEveryone=true; orphan.Areas.Add(new Cuboidi(200,0,200,201,World.Api.WorldManager.MapSizeY,201)); World.Api.World.Claims.Add(orphan);
        var result=Service.ReconcileProtection(); Assert.False(result.Succeeded); Assert.Contains("Orphan managed native claim",result.Message);
        Assert.Contains(orphan,World.Api.World.Claims.All);
        NoEngineErrors();
    }
}
