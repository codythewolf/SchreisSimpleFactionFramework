using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ParcelScenarios : StabilityScenarioBase
{
    private ParcelService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private static void Move(ITestPlayer player, int x, int z)
    { player.Player.Entity.Pos.X = x + 0.5; player.Player.Entity.Pos.Z = z + 0.5; }
    private async Task<string> Start(ITestPlayer player, int x, int z)
    {
        Move(player, x, z); int start = player.Client.ChatLines().Count();
        await player.Say("/parcel addsubplot start");
        return player.Client.ChatLines().Skip(start).Select(s => Regex.Match(s, "Temporary subplot ([a-f0-9]{32}) created"))
            .Single(m => m.Success).Groups[1].Value;
    }
    private async Task<string> Prepare(ITestPlayer player, int x1, int z1, int x2, int z2)
    {
        string id = await Start(player, x1, z1);
        Move(player, x2, z2); await player.Say("/parcel addsubplot end"); return id;
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CreateThenPrepareReviewAndConfirmOneSubplotAtATime()
    {
        var admin = await World.JoinPlayer("ParcelAdmin"); var reader = await Ordinary("ParcelReader");
        await reader.Say("/parcel create Unauthorized"); Assert.Empty(Service.Snapshot().Parcels);
        await admin.Say("/parcel create \"Test Parcel\"");
        var draft = Assert.Single(Service.Snapshot().Parcels);
        Assert.Equal("Test Parcel", draft.Name); Assert.True(draft.IsDraft); Assert.Equal(0, draft.Area);
        Assert.Equal(admin.Player.PlayerUID, Assert.Single(draft.OwnershipHistory).ActorUid);
        await reader.Say("/parcel select \"Test Parcel\""); await reader.Say("/parcel addsubplot start");
        Assert.Empty(Service.Find(draft.Id).Subplots);
        var origin = admin.Player.Entity.Pos.AsBlockPos; int x = origin.X, z = origin.Z;
        Assert.Null(Service.At(0,x,z));
        string first = await Start(admin, x + 2, z + 1);
        await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(), s => s.Contains("End: unset"));
        await admin.Say("/parcel addsubplot confirm"); Assert.True(Service.Find(draft.Id).IsDraft);
        Move(admin,x,z); await admin.Say("/parcel addsubplot end");
        Assert.True(Service.Find(draft.Id).IsDraft); // A valid temporary boundary still reserves no land.
        await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(), s => s.Contains("Area: 6 square blocks. Boundary is valid"));
        await admin.Say("/parcel addsubplot confirm");
        Assert.Equal(first, Assert.Single(Service.Find(draft.Id).Subplots).Id);
        await admin.Say("/parcel addsubplot confirm"); Assert.Single(Service.Find(draft.Id).Subplots);
        await Prepare(admin, x + 3, z, x + 4, z + 1);
        Assert.Single(Service.Find(draft.Id).Subplots);
        await admin.Say("/parcel addsubplot confirm");
        var parcel = Service.Find(draft.Id);
        Assert.Equal(10,parcel.Area); Assert.False(parcel.IsDraft); Assert.Equal("unowned",parcel.OwnerKind); Assert.Null(parcel.OwnerId);
        Assert.Equal(draft.CreatedGameTotalDays,parcel.CreatedGameTotalDays);
        Move(reader,x,z); await reader.Say("/parcel here"); await reader.Say("/parcel info \"Test Parcel\""); await reader.Say("/parcel list");
        Assert.Contains(reader.Client.ChatLines(), s => s.Contains(parcel.Id) && s.Contains("10 square blocks"));
        Assert.Contains(reader.Client.ChatLines(), s => s.Contains("Native protection: active"));
        parcel.Subplots[0].MinX=0; Assert.Equal(x,Service.Find(draft.Id).Subplots[0].MinX);
        Service.Save(); Service.Load(); Assert.Equal(10,Service.Find(draft.Id).Area);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OptionalNamesGenerateUniqueSavedDraftsAndSelectingAnotherParcelDiscardsTemporaryBounds()
    {
        var admin=await World.JoinPlayer("ParcelDefaults");
        await admin.Say("/parcel create"); Assert.True(Service.Find("Parcel 1").IsDraft);
        await admin.Say("/parcel create \"Parcel 2\"");
        await admin.Say("/parcel create"); Assert.True(Service.Find("Parcel 3").IsDraft);
        Assert.Empty(World.Api.World.Claims.All);
        await admin.Say("/parcel create \"PARCEL 2\""); Assert.Equal(3,Service.Snapshot().Parcels.Count);
        await admin.Say("/parcel info \"Parcel 1\"");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("draft (no confirmed boundaries)"));
        var pos=admin.Player.Entity.Pos.AsBlockPos;
        await admin.Say("/parcel select \"Parcel 1\""); await Prepare(admin,pos.X,pos.Z,pos.X+1,pos.Z+1);
        await admin.Say("/parcel select \"Parcel 3\""); await admin.Say("/parcel addsubplot confirm");
        Assert.All(Service.Snapshot().Parcels,p=>Assert.True(p.IsDraft));
        Service.Save(); Service.Load(); Assert.Equal(3,Service.Snapshot().Parcels.Count);
        await admin.Say("/parcel select \"Parcel 1\""); await Prepare(admin,pos.X,pos.Z,pos.X+1,pos.Z+1);
        await admin.Say("/parcel addsubplot confirm");
        Assert.Equal(4,Service.Find("Parcel 1").Area); Assert.True(Service.Find("Parcel 3").IsDraft);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ConfirmationRevalidatesConflictsAndInvalidBoundsRemainInspectableWithoutChangingTheParcel()
    {
        var admin=await World.JoinPlayer("ParcelRace");
        var pos=admin.Player.Entity.Pos.AsBlockPos; int x=pos.X,z=pos.Z;
        await admin.Say("/parcel create \"Losing Parcel\"");
        await Prepare(admin,x,z,x+1,z+1);
        Assert.True(Service.Register(Guid.NewGuid().ToString("N"),"Winning Parcel",0,[ParcelSubplot.Between(x,z,x+1,z+1)],admin.Player.PlayerUID).Succeeded);
        await admin.Say("/parcel addsubplot confirm");
        Assert.True(Service.Find("Losing Parcel").IsDraft);
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("overlaps registered parcel 'Winning Parcel'"));
        await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("Boundary is invalid:"));
        await Prepare(admin,x+5,z,x+6,z+1); await admin.Say("/parcel addsubplot confirm");
        Assert.Equal(4,Service.Find("Losing Parcel").Area);
        await Prepare(admin,x+7,z+2,x+8,z+3); // Diagonal only: invalid neighbour relationship.
        await admin.Say("/parcel addsubplot info"); await admin.Say("/parcel addsubplot confirm");
        Assert.Equal(4,Service.Find("Losing Parcel").Area);
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("corner contact alone does not connect land"));
        await admin.Say("/parcel addsubplot cancel"); await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("No temporary subplot"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DisconnectDiscardsTemporarySubplotButSavedParcelCanBeReselected()
    {
        var admin=await World.JoinPlayer("ParcelDisconnect");
        var pos=admin.Player.Entity.Pos.AsBlockPos; int x=pos.X,z=pos.Z;
        await admin.Say("/parcel create \"Disconnected Draft\"");
        string id=Service.Find("Disconnected Draft").Id;
        await Prepare(admin,x,z,x+1,z+1); await Disconnect(admin);
        admin=await World.JoinPlayer("ParcelDisconnect");
        await admin.Say("/parcel addsubplot confirm"); Assert.True(Service.Find(id).IsDraft);
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("Create a parcel with /parcel create or select one"));
        await admin.Say($"/parcel select {id}"); await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("No temporary subplot"));
        await Prepare(admin,x,z,x+1,z+1); await admin.Say("/parcel addsubplot confirm");
        Assert.Equal(4,Service.Find(id).Area); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CoordinateMessagesUseWorldSpawnOffsetsWithoutChangingStoredBoundaries()
    {
        var admin=await World.JoinPlayer("ParcelCoords");
        var origin=World.Api.World.DefaultSpawnPosition.AsBlockPos;
        int x=origin.X,z=origin.Z,y=origin.Y;
        // Headless Atlas worlds can use the map-middle fallback without an explicit spawn record.
        World.Api.WorldManager.SaveGame.DefaultSpawn ??= new Vintagestory.API.Common.PlayerSpawnPos { x=x, y=y, z=z };
        World.Api.WorldManager.SetDefaultSpawnPosition(x+10,y,z+20); await World.Ticks(2);
        await admin.Say("/parcel create \"Coordinate Parcel\"");
        string subplotId=await Start(admin,x+3,z+4);
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("Start: X -7, Z -16 (relative to world spawn)"));
        Move(admin,x+5,z+6); await admin.Say("/parcel addsubplot end");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("X -7..-5, Z -16..-14 (relative to world spawn)"));
        await admin.Say("/parcel addsubplot info");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("Start: X -7, Z -16, dimension 0"));
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("End: X -5, Z -14, dimension 0"));
        await admin.Say("/parcel addsubplot confirm");
        var parcel=Service.Find("Coordinate Parcel"); var plot=Assert.Single(parcel.Subplots);
        Assert.Equal(subplotId,plot.Id); Assert.Equal(x+3,plot.MinX); Assert.Equal(z+4,plot.MinZ);
        Assert.Equal(x+5,plot.MaxX); Assert.Equal(z+6,plot.MaxZ); Assert.Equal(9,parcel.Area);
        await admin.Say("/parcel info \"Coordinate Parcel\""); await admin.Say("/parcel here");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains($"s1 (ID={plot.Id}): Start: [X: -7, Z: -16] End: [X: -5, Z: -14] - 9 sq. blocks"));
        var stored=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        World.Api.WorldManager.SetDefaultSpawnPosition(x+30,y,z+40); await World.Ticks(2);
        await admin.Say("/parcel info \"Coordinate Parcel\"");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains($"s1 (ID={plot.Id}): Start: [X: -27, Z: -36] End: [X: -25, Z: -34] - 9 sq. blocks"));
        Assert.Equal(stored,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));
        Assert.Equal(parcel.Id,Service.At(0,x+3,z+4)!.Id); Assert.Equal(9,Service.Find(parcel.Id).Area);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LosingAdministratorPrivilegeCannotConfirmAnAlreadyPreparedSubplot()
    {
        var admin=await World.JoinPlayer("ParcelRevoked");
        var pos=admin.Player.Entity.Pos.AsBlockPos;
        await admin.Say("/parcel create \"Permission Draft\"");
        await Prepare(admin,pos.X,pos.Z,pos.X+1,pos.Z+1);
        World.Api.Permissions.DenyPrivilege(admin.Player.PlayerUID,Vintagestory.API.Server.Privilege.controlserver);
        Assert.False(admin.Player.HasPrivilege(Vintagestory.API.Server.Privilege.controlserver));
        await admin.Say("/parcel addsubplot confirm");
        Assert.True(Service.Find("Permission Draft").IsDraft);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvalidSavedRegisterFailsClosedAndCannotBeOverwrittenBySave()
    {
        byte[] valid=JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData());
        byte[] corrupt=Encoding.UTF8.GetBytes("{\"SchemaVersion\":99,\"Parcels\":[]}");
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,corrupt); Service.Load();
        Assert.False(Service.IsLoaded); Assert.Throws<InvalidOperationException>(()=>Service.Snapshot());
        Assert.False(Service.Create("Blocked",0,"test-admin",out _).Succeeded);
        Service.Save(); Assert.Equal(corrupt,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,valid); Service.Load();
        Assert.True(Service.IsLoaded); Assert.Empty(Service.Snapshot().Parcels);
    }
}

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelRestartScenarios : StabilityScenarioBase
{
    private ParcelService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private const string Id="0123456789abcdef0123456789abcdef";
    private static double created;
    private static string draftId="";
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveRingAndAnUnfinishedDraft()
    {
        Assert.True(Service.Register(Id,"Ring Parcel",0,[ParcelSubplot.Between(100,100,104,100),
            ParcelSubplot.Between(100,104,104,104),ParcelSubplot.Between(100,101,100,103),ParcelSubplot.Between(104,101,104,103)],"test-admin").Succeeded);
        created=Service.Find(Id).CreatedGameTotalDays;
        Assert.True(Service.Create("Unfinished Parcel",0,"test-admin",out var draft).Succeeded); draftId=draft!.Id;
        await World.SaveNow(); NoEngineErrors();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartPreservesCompletedGeometryAndResumableEmptyDraft()
    {
        Assert.Equal(2,Service.Snapshot().Parcels.Count);
        var parcel=Service.Find(Id);
        Assert.True(parcel.NativeProtectionLinked);
        Assert.Equal("active (unowned: traverse only)",Service.ProtectionStatus(Id));
        Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(Id));
        Assert.Equal(16,parcel.Area); Assert.Equal(created,parcel.CreatedGameTotalDays);
        Assert.Equal("test-admin",Assert.Single(parcel.OwnershipHistory).ActorUid);
        Assert.Null(Service.At(0,102,102)); Assert.Equal(Id,Service.At(0,100,102)!.Id);
        Assert.Equal(4,parcel.Subplots.Select(p=>p.Id).Distinct().Count()); Assert.Null(Service.At(1,100,102));
        Assert.True(Service.Find(draftId).IsDraft);
        var admin=await World.JoinPlayer("ParcelResumer"); await admin.Say($"/parcel select {draftId}");
        admin.Player.Entity.Pos.X=110.5; admin.Player.Entity.Pos.Z=110.5; await admin.Say("/parcel addsubplot start");
        admin.Player.Entity.Pos.X=111.5; admin.Player.Entity.Pos.Z=111.5; await admin.Say("/parcel addsubplot end");
        await admin.Say("/parcel addsubplot confirm"); Assert.Equal(4,Service.Find(draftId).Area);
        NoEngineErrors();
    }
}


