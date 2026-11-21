using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelOwnershipRestartScenarios : StabilityScenarioBase
{
    private ParcelService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private const string PlayerParcel="1123456789abcdef0123456789abcdef", FactionParcel="2123456789abcdef0123456789abcdef";
    private static string uid="",factionId="", playerHistory="",factionHistory="";
    private async Task Assign(ITestPlayer admin,string id,string target)
    {
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {target}");
        string confirm=admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal));
        await admin.Say(confirm);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task S01_SavePlayerAndFactionOwnedParcels()
    {
        var admin=await World.JoinPlayer("OwnRestartAdmin"); var owner=await Ordinary("OwnRestartOwner"); uid=owner.Player.PlayerUID;
        await Found(owner,"town","Restart Town"); factionId=Find("Restart Town")!.Id;
        Assert.True(Service.Register(PlayerParcel,"Player Restart",0,[ParcelSubplot.Between(100,100,102,102)],"test-admin").Succeeded);
        Assert.True(Service.Register(FactionParcel,"Faction Restart",0,[ParcelSubplot.Between(110,110,112,112)],"test-admin").Succeeded);
        await Assign(admin,PlayerParcel,"player OwnRestartOwner"); await Assign(admin,FactionParcel,"faction \"Restart Town\"");
        playerHistory=JsonSerializer.Serialize(Service.Find(PlayerParcel).OwnershipHistory); factionHistory=JsonSerializer.Serialize(Service.Find(FactionParcel).OwnershipHistory);
        await Disconnect(admin,owner); await FlushNativeFiles(); NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=120000)]
    public async Task S02_RestartRetainsOwnershipHistoryAndNativeGrants()
    {
        Assert.Equal("player",Service.Find(PlayerParcel).OwnerKind); Assert.Equal(uid,Service.Find(PlayerParcel).OwnerId);
        Assert.Equal("faction",Service.Find(FactionParcel).OwnerKind); Assert.Equal(factionId,Service.Find(FactionParcel).OwnerId);
        Assert.Equal(playerHistory,JsonSerializer.Serialize(Service.Find(PlayerParcel).OwnershipHistory));
        Assert.Equal(factionHistory,JsonSerializer.Serialize(Service.Find(FactionParcel).OwnershipHistory));
        foreach(string id in new[]{PlayerParcel,FactionParcel})
        {
            Assert.Equal("active (owner only)",Service.ProtectionStatus(id));
            var claim=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
            Assert.False(claim.AllowTraverseEveryone); Assert.Equal(uid,Assert.Single(claim.PermittedPlayerUids).Key);
            Assert.Equal(EnumBlockAccessFlags.BuildOrBreak|EnumBlockAccessFlags.Use|EnumBlockAccessFlags.Traverse,claim.PermittedPlayerUids[uid]);
        }
        var visitor=await Ordinary("OwnRestartOther"); visitor.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(visitor.Player,new BlockPos(101,60,101,0),EnumBlockAccessFlags.BuildOrBreak));
        NoEngineErrors();
    }
}
