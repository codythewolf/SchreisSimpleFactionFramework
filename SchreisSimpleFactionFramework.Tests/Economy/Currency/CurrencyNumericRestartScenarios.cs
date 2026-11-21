using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencyNumericSeed : IDisposable
{
    public static string PathRoot {get;}=Path.Combine(Path.GetDirectoryName(typeof(CurrencyNumericSeed).Assembly.Location)!,"CurrencyNumericSeeds");
    public CurrencyNumericSeed(){Directory.CreateDirectory(PathRoot);Clear();Directory.CreateDirectory(Path.Combine(PathRoot,"ModConfig"));FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(CurrencyNumericSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(PathRoot,"ModConfig","factionframework.json"));}
    public void Dispose()=>Clear();
    private static void Clear(){string root=Path.GetFullPath(PathRoot)+Path.DirectorySeparatorChar;foreach(string file in Directory.EnumerateFiles(PathRoot,"*",SearchOption.AllDirectories)){if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe fixture path.");File.Delete(file);}}
}
[AtlasDataFiles("CurrencyNumericSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class CurrencyNumericRestartScenarios : StabilityScenarioBase,IClassFixture<CurrencyNumericSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private CurrencyService Currency=>Mod.Currencies!;
    private EconomyService Eco=>Mod.Economy!;
    private static Caller As(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string groupId="",template="",cofferId="",journalId="",legacyJson="",factionId="",oldBasis="";
    private static BlockPos at=null!;
    private EconomyWorldData Data=>Eco.InspectRegister(Admin);
    private void Hold(ITestPlayer p,string code,int quantity,string? note=null){var s=p.Player.InventoryManager.ActiveHotbarSlot;s.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(code)),quantity);if(note!=null)s.Itemstack.Attributes.SetString("mint-note",note);s.MarkDirty();}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveLegacyIdsFrozenHoldingsCofferPendingJournalAndDissolution()
    {
        var p=await Ordinary("NumberOwner");await Found(p,"town","Numeric Town");factionId=Find("Numeric Town")!.Id;
        Good(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Copper",BaseUnits=1},new(){Id="2",ItemCode="game:ingot-copper",DisplayName="Silver",BaseUnits=10},new(){Id="3",ItemCode="game:gear-temporal",DisplayName="Gold",BaseUnits=20}]}));
        Hold(p,"game:ingot-copper",5,"original mint");Good(Eco.Deposit(As(p),"me","coins",3));journalId=Currency.Journal.Transactions.Last().Id;
        Hold(p,"game:gear-rusty",13);Good(Eco.Deposit(As(p),"faction:Numeric Town","coins"));Good(Eco.ConfigureDisposal(As(p),"faction:Numeric Town",["policy","Split"]));
        at=p.Player.Entity.Pos.AsBlockPos.AddCopy(2,1,0);var block=World.Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode))!;Assert.True(block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=at,Face=BlockFacing.UP},new ItemStack(block,1)));Good(Eco.BindCoffer(As(p),"me","coins",at));cofferId=((BlockEntityEconomyCoffer)World.Api.World.BlockAccessor.GetBlockEntity(at)!).CofferId;
        Good(Eco.Freeze(Admin,"player:NumberOwner",true,"preserve freeze through identifier migration"));
        var original=Currency.Snapshot();original.SchemaVersion=1;var mapping=new Dictionary<string,string>{{"1","game:gear-rusty_7"},{"2","game:ingot-copper_12"},{"3","0123456789abcdef0123456789abcdef"}};
        foreach(var i in original.Currencies["coins"].Items)i.Id=mapping[i.Id];original.Currencies["coins"].NextItemIndex=20;
        var oldNode=JsonNode.Parse(JsonSerializer.Serialize(original))!;foreach(var c in oldNode["Currencies"]!.AsObject())c.Value!.AsObject().Remove("LegacyItemIds");legacyJson=oldNode.ToJsonString();
        var world=JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata"))!;world.Economy.Catalogue=legacyJson;
        foreach(var l in world.Economy.Ledgers)foreach(var h in l.Currencies)foreach(var g in h.Coins)g.EntryId=mapping[g.EntryId];
        foreach(var t in world.Economy.Transactions)foreach(var c in t.Changes){c.EntryId=mapping.GetValueOrDefault(c.EntryId,c.EntryId);c.BeforeEntryId=null;}
        var owner=world.Economy.Ledgers.Single(l=>l.OwnerKind=="player");var group=Assert.Single(owner.Currencies.Single().Coins);groupId=group.Id;template=group.Template;
        var treasury=world.Economy.Ledgers.Single(l=>l.OwnerKind=="faction");
        // Create the same durable approval used by the real command, but do not delete the faction yet.
        var plan=(EconomyDissolution)typeof(EconomyService).GetMethod("PlanDissolution",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(Eco,[treasury])!;
        plan.ApprovedBy=p.Player.PlayerUID;plan.Basis=(string)typeof(EconomyService).GetMethod("DissolutionBasis",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(Eco,[treasury,legacyJson])!;oldBasis=plan.Basis;treasury.Dissolution=plan;
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata",JsonSerializer.SerializeToUtf8Bytes(world));Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded);
        File.WriteAllText(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"),CurrencyService.ConfigName),legacyJson);
        var journal=Currency.Journal.Transactions.Single(t=>t.Id==journalId);journal.State="prepared";journal.CatalogueSnapshot=legacyJson;
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier)));File.WriteAllText(Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+hash),journal.Id+".json"),JsonSerializer.Serialize(journal));
        await Disconnect(p);await FlushNativeFiles();foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(CurrencyNumericSeed.PathRoot,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRemapsReferencesWithoutConversionAndPreservesHistoryAndApproval()
    {
        var p=await Ordinary("NumberOwner");Assert.True(Mod.Factions!.IsLoaded);Assert.Equal(2,Currency.Snapshot().SchemaVersion);var d=Currency.Snapshot().Currencies["coins"];Assert.Equal(new[]{"7","12","20"},d.Items.Select(i=>i.Id));Assert.Equal(21,d.NextItemIndex);
        Assert.Equal(legacyJson,File.ReadAllText(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"),"factionframework-currencies.v1-backup.json")));
        var owner=Data.Ledgers.Single(l=>l.OwnerKind=="player");Assert.True(owner.Frozen);var g=Assert.Single(owner.Currencies.Single().Coins);Assert.Equal(groupId,g.Id);Assert.Equal(template,g.Template);Assert.Equal("12",g.EntryId);Assert.Equal(3,g.Quantity);Assert.Equal(30,owner.Currencies.Single().Value);
        Assert.Equal(cofferId,Data.Coffers.Single().Id);await World.Until(()=>World.Api.World.BlockAccessor.GetBlockEntity(at) is BlockEntityEconomyCoffer);Assert.Equal(cofferId,((BlockEntityEconomyCoffer)World.Api.World.BlockAccessor.GetBlockEntity(at)!).CofferId);
        var historic=Data.Transactions.Single(t=>t.Id==journalId);Assert.Equal("game:ingot-copper_12",Assert.Single(historic.Changes).EntryId);Assert.Contains(Data.Transactions,t=>t.Changes.Any(c=>c.BeforeEntryId=="game:ingot-copper_12"&&c.EntryId=="12"&&c.Before==c.After));
        Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==journalId).State);Assert.Equal(legacyJson,Currency.Journal.Transactions.Single(t=>t.Id==journalId).CatalogueSnapshot);
        Assert.NotEqual(oldBasis,Data.Ledgers.Single(l=>l.OwnerKind=="faction").Dissolution!.Basis);Good(Eco.Freeze(Admin,"player:NumberOwner",false,"migration verified"));await p.Say("/faction remove \"Numeric Town\"");await World.Until(()=>Find("Numeric Town")==null,timeoutTicks:2400);Assert.Equal(43,Data.Ledgers.Single(l=>l.OwnerKind=="player").Currencies.Single().Value);
        Hold(p,"game:ingot-tin",1);Good(Currency.Capture(p.Player,"coins"));Assert.Equal("21",Currency.Snapshot().Currencies["coins"].Items.Last().Id);Assert.Equal("12",Data.Ledgers.Single(l=>l.OwnerKind=="player").Currencies.Single().Coins.Single(c=>c.Id==groupId).EntryId);NoEngineErrors();
    }
}
