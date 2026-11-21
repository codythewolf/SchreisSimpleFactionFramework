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
public sealed class TerritoryRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(TerritoryRestartSeed).Assembly.Location)!,"TerritoryRestartSeeds");
    public TerritoryRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(TerritoryRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}

[AtlasDataFiles("TerritoryRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class TerritoryRestartScenarios : StabilityScenarioBase,IClassFixture<TerritoryRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string prefix){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}
    private static string first="",second="",unused="",firstTx="",secondTx="",soi="";
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(TerritoryRestartSeed.SeedPath,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    private void Move(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=(int)World.Api.World.DefaultSpawnPosition.X+x;p.Player.Entity.Pos.Z=(int)World.Api.World.DefaultSpawnPosition.Z+z;p.Player.Entity.Pos.Y=12;}
    private string Select(ITestPlayer p,int x){Move(p,x,2);var made=Mod.Wilderness!.Claim(As(p),["new","Restart Land "+x,"faction","Restart Foreign"]);Good(made);string id=made.Message.Split("(ID=")[1].Split(')')[0];Good(Mod.Wilderness.Claim(As(p),["start"]));Move(p,x+1,3);Good(Mod.Wilderness.Claim(As(p),["end"]));Good(Mod.Wilderness.Claim(As(p),["add"]));return id;}
    private void Grant(ITestPlayer g,string id){string token=Token(Mod.Authority!.HandleEstablishment(As(g),"Restart Governor",["grant","faction","Restart Foreign","acquire","selection:"+id]),"/faction establishment ");Good(Mod.Authority.HandleEstablishment(As(g),"Restart Governor",["confirm",token]));}
    private void Soi(ITestPlayer p,string op)=>Good(Mod.Influence!.Handle(As(p),"Restart Governor",["confirm",Token(Mod.Influence.Handle(As(p),"Restart Governor",[op,soi]),"/faction soi ")]));
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveGrantConsumptionAndUnreconciledSourceEvent()
    {
        using var selection=new InfluenceScenarios.SelectedMarker();var gov=await Ordinary("HistGov");var owner=await Ordinary("HistOwner");await Found(gov,"town","Restart Governor");await Found(owner,"town","Restart Foreign");var cfg=World.Api.LoadModConfig<FactionConfig>("factionframework.json");cfg.Types["town"].Influence=new(){Reach=16,Founding=[]};World.Api.StoreModConfig(cfg,"factionframework.json");Assert.True(Mod.FactionTypes!.Load());
        int x=(int)World.Api.World.DefaultSpawnPosition.X,z=(int)World.Api.World.DefaultSpawnPosition.Z;var support=new Vintagestory.API.MathTools.BlockPos(x,10,z);var marker=support.AddCopy(Vintagestory.API.MathTools.BlockFacing.UP);World.Api.World.BlockAccessor.SetBlock(World.Api.World.GetBlock(new AssetLocation("game:rock-granite"))!.BlockId,support);World.Api.World.BlockAccessor.SetBlock(0,marker);var sign=World.Api.World.GetBlock(new AssetLocation("game:sign-ground-north"))!;Move(gov,2,2);string error="";Assert.True(sign.TryPlaceBlock(World.Api.World,gov.Player,new ItemStack(sign),new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,DidOffset=true,HitPosition=new(.5,.5,.5)},ref error),error);InfluenceScenarios.SelectedMarker.Selections[gov.Player.PlayerUID]=new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,Block=sign,HitPosition=new(.5,.5,.5)};
        Good(Mod.Influence!.Handle(As(gov),"Restart Governor",["confirm",Token(Mod.Influence.Handle(As(gov),"Restart Governor",["found"]),"/faction soi ")]));soi=Mod.Influence.Inspect(Admin).Records.Single().Id;Good(Mod.Wilderness!.Configure(Admin,["free"]));Good(Mod.Wilderness.Configure(Admin,["enable","true"]));first=Select(owner,2);Grant(gov,first);firstTx=Token(Mod.Wilderness.Claim(As(owner),["preview"]),"/parcel claim confirm ");Good(Mod.Wilderness.Claim(As(owner),["confirm",firstTx]));string pending=Select(owner,4);Grant(gov,pending);unused=Mod.Authority!.Inspect(Admin).Authorizations.Single(g=>g.State=="unused").Id;
        byte[] before=World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:parceldata");Assert.NotNull(before);Soi(gov,"disable");await Disconnect(owner);await Disconnect(gov);await FlushNativeFiles();
        // Simulate a crash after durable SoI save but before the independent parcel authority cursor is advanced.
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:parceldata",before);Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_ReplayPendingSourceAndRebuildApprovedGeometryAfterDisconnect()
    {
        var data=Mod.Authority!.Inspect(Admin);Assert.Equal("ungoverned",ParcelAuthorityResolver.Resolve(data.Parcels[first],data.Source).Status);Assert.Equal("consumed",data.Authorizations.Single(g=>g.OutcomeId==firstTx).State);Assert.Equal("unused",data.Authorizations.Single(g=>g.Id==unused).State);Assert.False(Mod.Influence!.Inspect(Admin).Records.Single().Active);
        var gov=await Ordinary("HistGov");var owner=await Ordinary("HistOwner");Soi(gov,"activate");second=Select(owner,4);secondTx=Token(Mod.Wilderness!.Claim(As(owner),["preview"]),"/parcel claim confirm ");Good(Mod.Wilderness.Claim(As(owner),["confirm",secondTx]));Assert.Equal("consumed",Mod.Authority.Inspect(Admin).Authorizations.Single(g=>g.Id==unused).State);Assert.Equal(2,Mod.Parcels!.Snapshot().Parcels.Count);await Disconnect(owner);await Disconnect(gov);await FlushNativeFiles();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S03_RetainExactlyOnceOutcomesAndSpatialHistoryAcrossAnotherRestart()
    {
        var data=Mod.Authority!.Inspect(Admin);Assert.Equal(2,data.Authorizations.Count(g=>g.State=="consumed"));Assert.Equal(2,data.Events.Count(e=>e.Action=="authorization-consumed"));Assert.True(Mod.Parcels!.HasCompletedPurchaseTransaction(firstTx));Assert.True(Mod.Parcels.HasCompletedPurchaseTransaction(secondTx));Assert.Equal(2,data.Parcels.Count);var after=JsonSerializer.Serialize(data);Good(Mod.Authority.Reconcile());Assert.Equal(after,JsonSerializer.Serialize(Mod.Authority.Inspect(Admin)));NoEngineErrors();
    }
}
