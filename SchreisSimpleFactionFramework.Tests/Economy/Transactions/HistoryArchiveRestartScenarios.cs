using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class HistoryArchiveRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(HistoryArchiveRestartSeed).Assembly.Location)!,"HistoryArchiveRestartSeeds");
    public HistoryArchiveRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(HistoryArchiveRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {
            if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe archive restart fixture path.");
            File.Delete(file);
        }
    }
}

[AtlasDataFiles("HistoryArchiveRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class HistoryArchiveRestartScenarios : StabilityScenarioBase,IClassFixture<HistoryArchiveRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private EconomyService Eco=>Mod.Economy!;
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string payment="",original="",world="",payer="",recipient="";
    private EconomyWorldData Data=>Eco.InspectRegister(Admin);
    private long Value(string uid)=>Data.Ledgers.Single(l=>l.OwnerKind=="player"&&l.OwnerId==uid).Currencies.Single(c=>c.Tag=="coins").Value;

    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveNativeCheckpointAndNonemptyArchive()
    {
        var alice=await Ordinary("ArchRestartA");var bob=await Ordinary("ArchRestartB");
        payer=alice.Player.PlayerUID;recipient=bob.Player.PlayerUID;world=World.Api.WorldManager.SaveGame.SavegameIdentifier;
        Good(Mod.Currencies!.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Coin",BaseUnits=1}]}));
        var held=alice.Player.InventoryManager.ActiveHotbarSlot;
        held.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")),20);held.MarkDirty();
        Good(Eco.Deposit(As(alice),"me","coins"));payment=Guid.NewGuid().ToString("N");
        Good(Eco.Pay(As(alice),"me","player:ArchRestartB","coins",7,payment));
        original=JsonSerializer.Serialize(Eco.Transaction(payment));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==payment);
        await Disconnect(alice,bob);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency","FactionFrameworkEconomyArchives"})
        {
            string source=World.Api.GetOrCreateDataPath(part);
            foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories))
            {
                string target=Path.Combine(HistoryArchiveRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);
            }
        }
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRetainsArchiveAuditAndExactlyOncePayment()
    {
        Assert.Equal(world,World.Api.WorldManager.SaveGame.SavegameIdentifier);
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==payment);
        Assert.Equal(original,JsonSerializer.Serialize(Eco.Transaction(payment)));
        var alice=await Ordinary("ArchRestartA");var bob=await Ordinary("ArchRestartB");
        Assert.Equal(payer,alice.Player.PlayerUID);Assert.Equal(recipient,bob.Player.PlayerUID);
        Assert.Equal(13,Value(payer));Assert.Equal(7,Value(recipient));
        Good(Eco.Pay(As(alice),"me","player:ArchRestartB","coins",7,payment));
        Assert.False(Eco.Pay(As(alice),"me","player:ArchRestartB","coins",8,payment).Succeeded);
        Assert.Equal(13,Value(payer));Assert.Equal(7,Value(recipient));
        Data.Validate();NoEngineErrors();
    }
}
