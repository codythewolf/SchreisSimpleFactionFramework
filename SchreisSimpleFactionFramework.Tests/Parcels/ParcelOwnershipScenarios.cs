using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ParcelOwnershipScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Service => Mod.Parcels!;
    private LandClaim Native(string id) => Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
    private string Register(string name="Owned Parcel")
    {
        string id=Guid.NewGuid().ToString("N");
        var result=Service.Register(id,name,0,[ParcelSubplot.Between(100,100,102,102)],"test-admin");
        Assert.True(result.Succeeded,result.Message); return id;
    }
    private static string Confirmation(IEnumerable<string> lines) => lines.SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal));
    private async Task<string> Preview(ITestPlayer admin,string id,string destination)
    {
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {destination}");
        return Confirmation(admin.Client.ChatLines().Skip(start));
    }
    private async Task Assign(ITestPlayer admin,string id,string destination) => await admin.Say(await Preview(admin,id,destination));
    private void Access(ITestPlayer player,string id,bool allowed)
    {
        player.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        var pos=new BlockPos(101,World.Api.WorldManager.MapSizeY/2,101,0);
        foreach(var flag in new[]{EnumBlockAccessFlags.BuildOrBreak,EnumBlockAccessFlags.Use})
            Assert.Equal(allowed?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(player.Player,pos,flag));
        Assert.Equal(allowed,Native(id).TestPlayerAccess(player.Player,EnumBlockAccessFlags.Traverse)!=EnumPlayerAccessResult.Denied);
        Assert.Equal(allowed,((Vintagestory.Common.WorldMap)World.Api.World.Claims).GetBlockingLandClaimant(player.Player,pos,EnumBlockAccessFlags.Traverse)==null);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PlayerTransfersRequireAdministratorConfirmationResetAccessAndRecordHistory()
    {
        var admin=await World.JoinPlayer("OwnerAdmin"); var alice=await Ordinary("OwnerAlice"); var bob=await Ordinary("OwnerBob");
        string id=Register(); var initial=Service.Find(id);
        await alice.Say($"/parcel owner {id} player OwnerAlice"); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        string confirm=await Preview(admin,id,"player OwnerAlice"); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        await alice.Say(confirm); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        await admin.Say(confirm); Access(alice,id,true); Access(bob,id,false);
        var owned=Service.Find(id); Assert.Equal(alice.Player.PlayerUID,owned.OwnerId); Assert.Equal("player",owned.OwnerKind);
        Assert.Equal(initial.Id,owned.Id); Assert.Equal(initial.Subplots[0].Id,owned.Subplots[0].Id); Assert.Equal(initial.Area,owned.Area);
        Assert.Equal(admin.Player.PlayerUID,owned.OwnershipHistory[1].ActorUid); Assert.Equal(2,owned.OwnershipHistory.Count);
        Assert.Null(Native(id).OwnedByPlayerUid); Assert.Equal(0u,Native(id).OwnedByPlayerGroupUid); Assert.False(Native(id).AllowTraverseEveryone);
        await admin.Say(confirm); Assert.Equal(2,Service.Find(id).OwnershipHistory.Count);
        await Assign(admin,id,"player OwnerBob"); Access(alice,id,false); Access(bob,id,true);
        Assert.Equal(bob.Player.PlayerUID,Assert.Single(Native(id).PermittedPlayerUids).Key);
        await Assign(admin,id,"unowned"); Assert.True(Native(id).AllowTraverseEveryone); Assert.Empty(Native(id).PermittedPlayerUids);
        Assert.Equal(4,Service.Find(id).OwnershipHistory.Count); Assert.Null(Service.Find(id).OwnerId);
        var history = Service.Find(id).OwnershipHistory;
        Assert.Equal(new string?[] { null, alice.Player.PlayerUID, bob.Player.PlayerUID, null }, history.Select(entry => entry.OwnerId));
        await bob.Say($"/parcel history {id}");
        Assert.Contains(bob.Client.ChatLines(), line => line.Contains($"Owner: player: {alice.Player.PlayerName}")
            && line.Contains($"Owner: player: {bob.Player.PlayerName}"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PreviewRejectsStaleGeometryTamperingUnknownRecipientsAndPrivilegeLoss()
    {
        var admin=await World.JoinPlayer("PreviewAdmin"); var other=await World.JoinPlayer("PreviewOther");
        string id=Register(); string preview=await Preview(admin,id,"player PreviewOther");
        await other.Say(preview); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        Assert.True(Service.AddSubplot(id,ParcelSubplot.Between(103,100,103,102),"test-admin").Succeeded);
        await admin.Say(preview); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        preview=await Preview(admin,id,"player PreviewOther"); Native(id).AllowUseEveryone=true;
        await admin.Say(preview); Assert.Equal("unowned",Service.Find(id).OwnerKind); Native(id).AllowUseEveryone=false;
        await admin.Say($"/parcel owner {id} player MissingPerson"); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        preview=await Preview(admin,id,"player PreviewOther");
        World.Api.Permissions.RevokePrivilege(admin.Player.PlayerUID,Privilege.controlserver,false);
        World.Api.Permissions.DenyPrivilege(admin.Player.PlayerUID,Privilege.controlserver);
        await admin.Say(preview); Assert.Equal("unowned",Service.Find(id).OwnerKind); Assert.Single(Service.Find(id).OwnershipHistory);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ExpiredPreviewsRejectAndKnownOfflinePlayersCanReceiveOwnership()
    {
        var admin=await World.JoinPlayer("ExpiryAdmin"); var recipient=await Ordinary("OfflineOwner"); string uid=recipient.Player.PlayerUID;
        string id=Register(); var clock=DateTimeOffset.UtcNow;
        var handler=new ParcelAdministratorTransferService(World.Api,Service,Mod.Factions!,()=>clock);
        var caller=new Caller {Player=admin.Player,Type=EnumCallerType.Player};
        var result=handler.Handle(caller,[id,"player","OfflineOwner"]); Assert.True(result.Succeeded,result.Message);
        string token=Confirmation([result.Message]).Split(' ')[3]; clock=clock.AddSeconds(61);
        Assert.False(handler.Handle(caller,["confirm",token]).Succeeded); Assert.Equal("unowned",Service.Find(id).OwnerKind);
        await Disconnect(recipient);
        await Assign(admin,id,"player "+uid); Assert.Equal(uid,Service.Find(id).OwnerId);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionLeadershipRefreshesOwnerAccessWithoutTransferringParcelAndDissolutionIsBlocked()
    {
        var admin=await World.JoinPlayer("FactionOwnAdmin"); var alice=await Ordinary("FactionOwnAlice"); var bob=await Ordinary("FactionOwnBob");
        await Found(alice,"town","Parcel Town"); await Join(alice,bob,"Parcel Town"); string factionId=Find("Parcel Town")!.Id;
        string id=Register(); await Assign(admin,id,"faction \"Parcel Town\"");
        Access(alice,id,true); Access(bob,id,false);
        string history=JsonSerializer.Serialize(Service.Find(id).OwnershipHistory);
        await alice.Say("/faction remove \"Parcel Town\""); Assert.NotNull(Find("Parcel Town")); Assert.False(Find("Parcel Town")!.RemovalPending);
        Assert.True(World.Api.Groups.PlayerGroupsById.ContainsKey(Group("Parcel Town")));
        await alice.Say("/faction nominateleader FactionOwnBob \"Parcel Town\""); await bob.Say("/faction acceptleader \"Parcel Town\"");
        await World.Until(()=>Find("Parcel Town")!.LeaderUid==bob.Player.PlayerUID && Find("Parcel Town")!.OwnershipTransition==null,timeoutTicks:2400);
        Assert.Equal(factionId,Service.Find(id).OwnerId); Assert.Equal(history,JsonSerializer.Serialize(Service.Find(id).OwnershipHistory));
        Assert.Equal(bob.Player.PlayerUID,Service.Find(id).NativeOwnerAccessUid); Access(alice,id,false); Access(bob,id,true);
        Assert.Equal("active (owner only)",Service.ProtectionStatus(id)); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task InterruptedLeadershipProjectionDeniesFormerOwnerAndSyncRestoresCurrentLeader()
    {
        var admin=await World.JoinPlayer("StaleOwnAdmin"); var alice=await Ordinary("StaleOwnAlice"); var bob=await Ordinary("StaleOwnBob");
        await Found(alice,"town","Stale Town"); await Join(alice,bob,"Stale Town");
        string id=Register(); await Assign(admin,id,"faction \"Stale Town\"");
        var previousData=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey); var previousNative=Native(id);
        string history=JsonSerializer.Serialize(Service.Find(id).OwnershipHistory);
        await alice.Say("/faction nominateleader StaleOwnBob \"Stale Town\""); await bob.Say("/faction acceptleader \"Stale Town\"");
        await World.Until(()=>Find("Stale Town")!.LeaderUid==bob.Player.PlayerUID && Find("Stale Town")!.OwnershipTransition==null,timeoutTicks:2400);
        // Recreate the save state where faction ownership committed but parcel projection did not.
        World.Api.World.Claims.Remove(Native(id)); World.Api.World.Claims.Add(previousNative);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,previousData); Service.Load();
        alice.Player.WorldData.CurrentGameMode=EnumGameMode.Survival; bob.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        var pos=new BlockPos(101,World.Api.WorldManager.MapSizeY/2,101,0);
        Assert.NotEqual(EnumPlayerAccessResult.Denied,previousNative.TestPlayerAccess(alice.Player,EnumBlockAccessFlags.BuildOrBreak));
        Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(alice.Player,pos,EnumBlockAccessFlags.BuildOrBreak));
        Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(alice.Player,pos,EnumBlockAccessFlags.Use));
        Assert.True(Service.ReconcileProtection().Succeeded); Access(alice,id,false); Access(bob,id,true);
        Assert.Equal(history,JsonSerializer.Serialize(Service.Find(id).OwnershipHistory)); NoEngineErrors();
    }
    private sealed class FailOnceClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailAfterAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos pos)=>inner.Get(pos);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TestAccess(p,pos,flags);
        public bool TryAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TryAccess(p,pos,flags);
        public bool Remove(LandClaim claim)=>inner.Remove(claim);
        public void Add(LandClaim claim) {inner.Add(claim); if(FailAfterAdd) {FailAfterAdd=false;throw new InvalidOperationException("Injected transfer failure");}}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FailedNativeTransferRestoresOwnershipHistoryAndOriginalProtection()
    {
        var admin=await World.JoinPlayer("RollbackAdmin"); var target=await Ordinary("RollbackOwner"); string id=Register();
        var wrapper=new FailOnceClaims(World.Api.World.Claims);
        var isolated=new ParcelService(World.Api,wrapper,Mod.Factions); isolated.Load();using var isolatedAuthority=AttachAuthority(isolated); isolated.Snapshot();
        var handler=new ParcelAdministratorTransferService(World.Api,isolated,Mod.Factions!);
        var caller=new Caller {Player=admin.Player,Type=EnumCallerType.Player};
        var result=handler.Handle(caller,[id,"player",target.Player.PlayerUID]); Assert.True(result.Succeeded,result.Message);
        string token=Confirmation([result.Message]).Split(' ')[3]; var before=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey); var native=Native(id);
        wrapper.FailAfterAdd=true; result=handler.Handle(caller,["confirm",token]); Assert.False(result.Succeeded);
        Assert.Equal(before,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey)); Assert.Same(native,Native(id));
        Assert.Equal("unowned",isolated.Find(id).OwnerKind); Assert.Single(isolated.Find(id).OwnershipHistory);
        Assert.True(native.AllowTraverseEveryone); Assert.Empty(native.PermittedPlayerUids); NoEngineErrors();
    }
}
