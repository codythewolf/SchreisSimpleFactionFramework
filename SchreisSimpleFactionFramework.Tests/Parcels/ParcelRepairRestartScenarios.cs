using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelRepairRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelRepairRestartSeed).Assembly.Location)!,"ParcelRepairRestartSeeds");
    public ParcelRepairRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelRepairRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelRepairRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelRepairRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelRepairRestartSeed>
{
    private ParcelService Parcels=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static string id="",repairId="",before="";
    [AtlasScenario(TimeoutMs=120000)]
    public Task S01_RepairAndSaveNativeProtectionWithAudit()
    {
        id=Guid.NewGuid().ToString("N");Assert.True(Parcels.Register(id,"Repair Restart",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin").Succeeded);
        before=JsonSerializer.Serialize(Parcels.Find(id));World.Api.World.Claims.Remove(Assert.Single(World.Api.World.Claims.All));
        var service=new ParcelProtectionRepairService(World.Api,Parcels);var preview=service.Handle(Admin,[id]);Assert.True(preview.Succeeded,preview.Message);
        repairId=preview.Message.Split('\n').Single(s=>s.StartsWith("/parcel repair confirm ",StringComparison.Ordinal)).Split(' ')[^1];
        var result=service.Handle(Admin,["confirm",repairId]);Assert.True(result.Succeeded,result.Message);Parcels.Save();
        string config=World.Api.GetOrCreateDataPath("ModConfig");
        foreach(string file in Directory.EnumerateFiles(config,"*.json",SearchOption.AllDirectories))
        {string target=Path.Combine(ParcelRepairRestartSeed.SeedPath,"ModConfig",Path.GetRelativePath(config,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}
        NoEngineErrors();return Task.CompletedTask;
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=120000)]
    public async Task S02_RestartRetainsProtectionAndReleaseKeepsOnlyAuditIdentity()
    {
        Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));Assert.Equal("active (unowned: traverse only)",Parcels.ProtectionStatus(id));
        Assert.Equal(ParcelNativeProtection.Marker(id),Assert.Single(World.Api.World.Claims.All).Description);
        var audit=Assert.Single(Parcels.ProtectionRepairHistory(Admin,id));Assert.Equal(repairId,audit.Id);Assert.Equal(64,audit.ParcelFingerprint.Length);
        var admin=await World.JoinPlayer("RepairRestAdmin");int start=admin.Client.ChatLines().Count();await admin.Say("/parcel releaseall "+id);
        string confirm=admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel releaseall confirm ",StringComparison.Ordinal));await admin.Say(confirm);
        Assert.Empty(Parcels.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);Parcels.Save();Parcels.Load();
        Assert.Equal(repairId,Assert.Single(Parcels.ProtectionRepairHistory(Admin,id)).Id);Assert.Empty(Parcels.Snapshot().CompletedPurchaseTransactionIds);NoEngineErrors();
    }
}


