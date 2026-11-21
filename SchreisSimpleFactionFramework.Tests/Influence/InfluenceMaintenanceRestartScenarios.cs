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
public sealed class InfluenceMaintenanceRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(InfluenceMaintenanceRestartSeed).Assembly.Location)!,"InfluenceMaintenanceRestartSeeds");
    public InfluenceMaintenanceRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(InfluenceMaintenanceRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("InfluenceMaintenanceRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class InfluenceMaintenanceRestartScenarios : StabilityScenarioBase,IClassFixture<InfluenceMaintenanceRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/faction soi ",StringComparison.Ordinal)).Split(' ')[^1];}
    private static DateTimeOffset provinceDeadline;private static string provinceEpisode="",townEpisode="",newestTown="";
    private static InfluenceSettings Settings(int grace)=>new(){Reach=8,Founding=[],MembershipGraceDaysRealTime=grace,Maintenance=[new(){Type=new(){Kind=InfluenceRuleKind.EffectiveMembers},BaseValue=1,Increment="1"}]};
    private void Marker(ITestPlayer p,int dx)
    {
        int x=(int)World.Api.World.DefaultSpawnPosition.X+dx,z=(int)World.Api.World.DefaultSpawnPosition.Z;var support=new Vintagestory.API.MathTools.BlockPos(x,10,z);var marker=support.AddCopy(Vintagestory.API.MathTools.BlockFacing.UP);World.Api.World.BlockAccessor.SetBlock((World.Api.World.GetBlock(new AssetLocation("game:rock-granite"))??throw new InvalidOperationException("Granite missing")).BlockId,support);World.Api.World.BlockAccessor.SetBlock(0,marker);var sign=World.Api.World.GetBlock(new AssetLocation("game:sign-ground-north"))??throw new InvalidOperationException("Sign missing");p.Player.Entity.Pos.X=x+2.5;p.Player.Entity.Pos.Y=10;p.Player.Entity.Pos.Z=z+2.5;string error="";Assert.True(sign.TryPlaceBlock(World.Api.World,p.Player,new ItemStack(sign),new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,DidOffset=true,HitPosition=new(.5,.5,.5)},ref error),error);InfluenceScenarios.SelectedMarker.Selections[p.Player.PlayerUID]=new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,Block=World.Api.World.BlockAccessor.GetBlock(marker),HitPosition=new(.5,.5,.5)};
    }
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string path=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(path,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(InfluenceMaintenanceRestartSeed.SeedPath,part,Path.GetRelativePath(path,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveOneUnexpiredAndOneOverdueContinuousShortage()
    {
        Mod.InfluenceMaintenance!.Dispose();using var selection=new InfluenceScenarios.SelectedMarker();var lead=await Ordinary("SoiGraceLead");var member=await Ordinary("SoiGraceMember");await Found(lead,"province","Restart Province");await Found(lead,"town","Restart Town","Restart Province");await Join(lead,member,"Restart Town");var cfg=World.Api.LoadModConfig<FactionConfig>("factionframework.json");cfg.Types["province"].Influence=Settings(14);cfg.Types["town"].Influence=Settings(7);World.Api.StoreModConfig(cfg,"factionframework.json");Assert.True(Mod.FactionTypes!.Load());
        int x=0;foreach(string faction in new[]{"Restart Province","Restart Town"})foreach(int n in new[]{1,2}){Marker(lead,x);x+=10;Good(Mod.Influence!.Handle(As(lead),faction,["confirm",Token(Mod.Influence.Handle(As(lead),faction,["found"]))]));}
        await member.Say("/faction leave \"Restart Town\"");DateTimeOffset oldClock=DateTimeOffset.UtcNow.AddDays(-8);using var maintenance=new InfluenceMaintenanceService(World.Api,Mod.Factions!,Mod.FactionTypes!,()=>oldClock);Good(maintenance.Reconcile());var data=Mod.Influence!.Inspect(Admin);Assert.Equal(2,data.Shortages.Count);var province=data.Shortages.Single(s=>s.FactionId==Find("Restart Province")!.Id);provinceDeadline=province.DeadlineUtc;provinceEpisode=province.Id;townEpisode=data.Shortages.Single(s=>s.FactionId==Find("Restart Town")!.Id).Id;newestTown=data.Records.Where(r=>r.FactionId==Find("Restart Town")!.Id).MaxBy(r=>r.FoundedSequence)!.Id;Assert.All(data.Records,r=>Assert.True(r.Active));await Disconnect(lead,member);await FlushNativeFiles();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_StartupKeepsUnexpiredDeadlineAndDisablesOverdueNewestWithoutDeletingRecords()
    {
        string town=Find("Restart Town")!.Id,province=Find("Restart Province")!.Id;await World.Until(()=>Mod.Influence!.Inspect(Admin).Shortages.Count==1);var data=Mod.Influence!.Inspect(Admin);Assert.Equal(4,data.Records.Count);var pending=Assert.Single(data.Shortages);Assert.Equal(provinceEpisode,pending.Id);Assert.Equal(provinceDeadline,pending.DeadlineUtc);Assert.Equal(2,data.Records.Count(r=>r.FactionId==province&&r.Active));Assert.Equal(1,data.Records.Count(r=>r.FactionId==town&&r.Active));Assert.False(data.Records.Single(r=>r.Id==newestTown).Active);Assert.Equal("membership shortage",data.Records.Single(r=>r.Id==newestTown).StateReason);var outcome=Assert.Single(data.Operations,o=>o.Kind=="shortage-disable");using var evidence=JsonDocument.Parse(outcome.Details);Assert.Equal(townEpisode,evidence.RootElement.GetProperty("Shortage").GetProperty("Id").GetString());Good(Mod.InfluenceMaintenance!.Reconcile());Assert.Single(Mod.Influence.Inspect(Admin).Operations,o=>o.Kind=="shortage-disable");var lead=await Ordinary("SoiGraceLead");await World.Until(()=>lead.Client.ChatLines().Any(s=>s.Contains("SoI membership warning:")));Assert.Contains("Deadline UTC",Mod.Influence.Handle(As(lead),"Restart Province",["maintenance"]).Message);NoEngineErrors();
    }
}
