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
public sealed class InfluenceRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(InfluenceRestartSeed).Assembly.Location)!,"InfluenceRestartSeeds");
    public InfluenceRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(InfluenceRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("InfluenceRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class InfluenceRestartScenarios : StabilityScenarioBase,IClassFixture<InfluenceRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/faction soi ",StringComparison.Ordinal)).Split(' ')[^1];}
    private static string soiId="",operationId="";private static double age,foundDay;private static long sequence;
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(InfluenceRestartSeed.SeedPath,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    private long Balance()=>Mod.Economy!.InspectRegister(Admin).Ledgers.Single(l=>l.OwnerId==Find("Restart Town")!.Id).Currencies.Single().Value;
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveDisabledTerritoryConsumedGrantAndPaymentBeforeFinalJournalMarker()
    {
        using var selection=new InfluenceScenarios.SelectedMarker();var p=await Ordinary("SoiRestart");await Found(p,"town","Restart Town");
        Good(Mod.Currencies!.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Coin",BaseUnits=1}]}));
        var cfg=World.Api.LoadModConfig<FactionConfig>("factionframework.json");cfg.Types["town"].Influence=new(){Reach=8,Founding=[new(){Type=new(){Kind=InfluenceRuleKind.CurrencyCost,Reference="coins"},BaseValue=3},new(){Type=new(){Kind=InfluenceRuleKind.AdminAuthorization}}]};World.Api.StoreModConfig(cfg,"factionframework.json");Assert.True(Mod.FactionTypes!.Load());
        var slot=p.Player.InventoryManager.ActiveHotbarSlot;slot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")),10);slot.MarkDirty();Good(Mod.Economy!.Deposit(As(p),"faction:Restart Town","coins"));
        int x=(int)World.Api.World.DefaultSpawnPosition.X,z=(int)World.Api.World.DefaultSpawnPosition.Z;var support=new Vintagestory.API.MathTools.BlockPos(x,10,z);var marker=support.AddCopy(Vintagestory.API.MathTools.BlockFacing.UP);World.Api.World.BlockAccessor.SetBlock((World.Api.World.GetBlock(new AssetLocation("game:rock-granite"))??throw new InvalidOperationException("Native granite block missing")).BlockId,support);World.Api.World.BlockAccessor.SetBlock(0,marker);var sign=World.Api.World.GetBlock(new AssetLocation("game:sign-ground-north"))??throw new InvalidOperationException("Native sign block missing");p.Player.Entity.Pos.X=x+2.5;p.Player.Entity.Pos.Y=10;p.Player.Entity.Pos.Z=z+2.5;string error="";Assert.True(sign.TryPlaceBlock(World.Api.World,p.Player,new ItemStack(sign),new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,DidOffset=true,HitPosition=new(.5,.5,.5)},ref error),error);InfluenceScenarios.SelectedMarker.Selections[p.Player.PlayerUID]=new(){Position=marker,Face=Vintagestory.API.MathTools.BlockFacing.UP,Block=World.Api.World.BlockAccessor.GetBlock(marker),HitPosition=new(.5,.5,.5)};
        Good(Mod.Influence!.Handle(Admin,"Restart Town",["grant"]));operationId=Token(Mod.Influence.Handle(As(p),"Restart Town",["found","Home","ledger","faction:Restart Town"]));Good(Mod.Influence.Handle(As(p),"Restart Town",["confirm",operationId]));var record=Mod.Influence.Inspect(Admin).Records.Single();soiId=record.Id;foundDay=record.FoundedGameDays;sequence=record.FoundedSequence;age=Find("Restart Town")!.Age!.SinceGameDays;Good(Mod.Influence.Handle(As(p),"Restart Town",["confirm",Token(Mod.Influence.Handle(As(p),"Restart Town",["disable",soiId]))]));World.Api.World.BlockAccessor.SetBlock(0,marker);Assert.Equal(7,Balance());await Disconnect(p);await FlushNativeFiles();
        string journal=Directory.EnumerateFiles(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency"),operationId+".json",SearchOption.AllDirectories).Single();var tx=JsonSerializer.Deserialize<CurrencyTransaction>(File.ReadAllText(journal))!;tx.State="prepared";File.WriteAllText(journal,JsonSerializer.Serialize(tx));Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_ReloadProofOnceAndReactivateWithoutAnotherPaymentOrGrant()
    {
        var record=Assert.Single(Mod.Influence!.Inspect(Admin).Records);Assert.Equal(soiId,record.Id);Assert.False(record.Active);Assert.Equal(8,record.Reach);Assert.Equal(sequence,record.FoundedSequence);Assert.Equal(foundDay,record.FoundedGameDays);Assert.Equal(age,Find("Restart Town")!.Age!.SinceGameDays);Assert.Equal("consumed",Mod.Influence.Inspect(Admin).Grants.Single().State);Assert.Equal(7,Balance());var p=await Ordinary("SoiRestart");Mod.Currencies!.Journal.EnsureReady(p.Player);Assert.Equal("committed",Mod.Currencies!.Journal.Transactions.Single(t=>t.Id==operationId).State);Assert.Equal(7,Balance());
        Good(Mod.Influence.Handle(As(p),"Restart Town",["confirm",Token(Mod.Influence.Handle(As(p),"Restart Town",["activate",soiId]))]));Assert.True(Mod.Influence.Inspect(Admin).Records.Single().Active);Assert.Equal(7,Balance());Mod.Currencies!.Journal.EnsureReady(p.Player);Assert.Single(Mod.Influence.Inspect(Admin).Records);Assert.Equal("consumed",Mod.Influence.Inspect(Admin).Grants.Single().State);NoEngineErrors();
    }
}
