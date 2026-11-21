using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelBoundaryRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelBoundaryRestartSeed).Assembly.Location)!,"ParcelBoundaryRestartSeeds");
    public ParcelBoundaryRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelBoundaryRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelBoundaryRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelBoundaryRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelBoundaryRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private CurrencyService Currency=>Mod.Currencies!;
    private ParcelService Parcels=>Mod.Parcels!;
    private static string uid="",parcelId="",complete="",incomplete="",history="";
    private long Balance(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack&&!s.Empty)
        .Sum(s=>Currency.Resolve("coins").Items.Where(i=>CurrencyService.Matches(i,s.Itemstack!)).Sum(i=>(long)s.StackSize*i.BaseUnits!.Value));
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveExpansionAndReleaseAndPreparedRecoveryStates()
    {
        var admin=await World.JoinPlayer("BoundRestAdmin");var buyer=await Ordinary("BoundRestBuyer");uid=buyer.Player.PlayerUID;
        Assert.True(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Crowns",BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1},new(){Id="3",DisplayName="Gold",ItemCode="game:gear-temporal",BaseUnits=20}]}).Succeeded);
        await admin.Say("/parcel expansion fees coins 3 2");await admin.Say("/parcel expansion requirement game:ingot-copper 1 consume");await admin.Say("/parcel expansion enable true");
        var slots=buyer.Player.InventoryManager.GetOwnInventory(GlobalConstants.hotBarInvClassName)!;slots[0]!.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")),1);slots[0]!.MarkDirty();
        slots[1]!.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")),1);slots[1]!.MarkDirty();
        parcelId=Guid.NewGuid().ToString("N");Assert.True(Parcels.Register(parcelId,"Boundary Restart",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin").Succeeded);
        int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {parcelId} player BoundRestBuyer");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        await buyer.Say($"/parcel expand select {parcelId}");buyer.Player.Entity.Pos.X=102.5;buyer.Player.Entity.Pos.Z=100.5;await buyer.Say("/parcel expand start");
        buyer.Player.Entity.Pos.X=103.5;buyer.Player.Entity.Pos.Z=101.5;await buyer.Say("/parcel expand end");await buyer.Say("/parcel expand add");start=buyer.Client.ChatLines().Count();await buyer.Say("/parcel expand preview");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel expand confirm ",StringComparison.Ordinal)));
        Assert.Equal(9,Balance(buyer));var parcel=Parcels.Find(parcelId);var added=parcel.Subplots[^1].Id;start=buyer.Client.ChatLines().Count();await buyer.Say($"/parcel release {parcelId} {added}");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel release confirm ",StringComparison.Ordinal)));
        parcel=Parcels.Find(parcelId);Assert.Equal(4,parcel.Area);Assert.Equal(2,parcel.BoundaryHistory.Count);history=JsonSerializer.Serialize(parcel.BoundaryHistory);var original=Assert.Single(Currency.Journal.Transactions);complete=original.Id;
        string directory=World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier))));
        var committed=JsonSerializer.Deserialize<CurrencyTransaction>(JsonSerializer.Serialize(original))!;committed.State="prepared";File.WriteAllText(Path.Combine(directory,complete+".json"),JsonSerializer.Serialize(committed));
        var plan=new CurrencyInventoryPlan(World.Api.World);Currency.Prepare(plan,buyer.Player,new(){CurrencyId="coins",BaseUnits=1});incomplete=Guid.NewGuid().ToString("N");
        var rolledback=new CurrencyTransaction {Id=incomplete,Sequence=original.Sequence+1,Kind="expansion",ActionId=incomplete,PayerUid=uid,State="prepared",Cost=new(){CurrencyId="coins",BaseUnits=1},CatalogueSnapshot=Currency.Fingerprint,
            CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),Slots=plan.Records(),PreviousReceipts=new(){[uid]=buyer.Player.Entity.Attributes.GetLong(CurrencyJournal.ReceiptKey)}};
        File.WriteAllText(Path.Combine(directory,incomplete+".json"),JsonSerializer.Serialize(rolledback));plan.Apply();plan.Notify(World.Api);Assert.Equal(8,Balance(buyer));
        await buyer.Say($"/parcel expand select {parcelId}");await Disconnect(admin,buyer);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"})
        {
            string source=World.Api.GetOrCreateDataPath(part);
            foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories))
            {string target=Path.Combine(ParcelBoundaryRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}
        }
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRetainsConfigurationAndChargesOnlyCompletedExpansion()
    {
        var cfg=Mod.Boundaries!.Snapshot();Assert.True(cfg.Enabled);Assert.Equal(3,cfg.FixedCurrencyFee);Assert.Equal(2,cfg.CurrencyPerSquareBlock);Assert.Equal(1,Assert.Single(cfg.Requirements).Quantity);
        var parcel=Parcels.Find(parcelId);Assert.Equal(uid,parcel.OwnerId);Assert.Equal(4,parcel.Area);Assert.Equal(history,JsonSerializer.Serialize(parcel.BoundaryHistory));Assert.Equal("active (owner only)",Parcels.ProtectionStatus(parcelId));
        var buyer=await Ordinary("BoundRestBuyer");Assert.Equal(uid,buyer.Player.PlayerUID);Assert.Equal(9,Balance(buyer));
        Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==complete).State);Assert.Equal("rolledback",Currency.Journal.Transactions.Single(t=>t.Id==incomplete).State);
        Assert.True(Parcels.HasCompletedPurchaseTransaction(complete));Assert.False(Parcels.HasCompletedPurchaseTransaction(incomplete));
        await buyer.Say("/parcel expand info");Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("Select an owned parcel"));Assert.Single(Parcels.Snapshot().Parcels);NoEngineErrors();
    }
}
