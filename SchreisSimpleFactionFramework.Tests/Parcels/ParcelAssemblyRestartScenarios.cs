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
public sealed class ParcelAssemblyRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelAssemblyRestartSeed).Assembly.Location)!,"ParcelAssemblyRestartSeeds");
    public ParcelAssemblyRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelAssemblyRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelAssemblyRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelAssemblyRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelAssemblyRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private CurrencyService Currency=>Mod.Currencies!;
    private ParcelService Parcels=>Mod.Parcels!;
    private static string uid="",parcelId="",complete="",incomplete="",acquisition="",createdId="",subdivision="",mergedSnapshot="";
    private long Balance(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack&&!s.Empty)
        .Sum(s=>Currency.Resolve("coins").Items.Where(i=>CurrencyService.Matches(i,s.Itemstack!)).Sum(i=>(long)s.StackSize*i.BaseUnits!.Value));
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveAssembledParcelAndPreparedPaymentRecovery()
    {
        var admin=await World.JoinPlayer("MergeRestAdmin");var buyer=await Ordinary("MergeRestBuyer");uid=buyer.Player.PlayerUID;
        Assert.True(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Crowns",BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1},new(){Id="3",DisplayName="Gold",ItemCode="game:gear-temporal",BaseUnits=20}]}).Succeeded);
        await admin.Say("/parcel expansion fees coins 3 2");await admin.Say("/parcel expansion requirement game:ingot-copper 1 consume");await admin.Say("/parcel expansion enable true");
        var slots=buyer.Player.InventoryManager.GetOwnInventory(GlobalConstants.hotBarInvClassName)!;slots[0]!.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")),1);slots[0]!.MarkDirty();
        slots[1]!.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")),1);slots[1]!.MarkDirty();
        await admin.Say("/parcel wilderness fees coins 1 0");await admin.Say("/parcel wilderness enable true");
        await buyer.Say("/parcel claim new \"Boundary Restart\"");buyer.Player.Entity.Pos.X=100.5;buyer.Player.Entity.Pos.Z=100.5;await buyer.Say("/parcel claim start");buyer.Player.Entity.Pos.X=101.5;buyer.Player.Entity.Pos.Z=101.5;await buyer.Say("/parcel claim end");await buyer.Say("/parcel claim add");
        int start=buyer.Client.ChatLines().Count();await buyer.Say("/parcel claim preview");await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal)));parcelId=Assert.Single(Parcels.Snapshot().Parcels).Id;
        await buyer.Say($"/parcel expand select {parcelId}");buyer.Player.Entity.Pos.X=102.5;buyer.Player.Entity.Pos.Z=100.5;await buyer.Say("/parcel expand start");
        buyer.Player.Entity.Pos.X=103.5;buyer.Player.Entity.Pos.Z=101.5;await buyer.Say("/parcel expand end");await buyer.Say("/parcel expand add");start=buyer.Client.ChatLines().Count();await buyer.Say("/parcel expand preview");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel expand confirm ",StringComparison.Ordinal)));
        Assert.Equal(8,Balance(buyer));var parcel=Parcels.Find(parcelId);start=buyer.Client.ChatLines().Count();await buyer.Say($"/parcel subdivide {parcelId} Separated {parcel.Subplots[1].Id}");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel subdivide confirm ",StringComparison.Ordinal)));
        Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.Equal(2,World.Api.World.Claims.All.Count);var created=Parcels.Find("Separated");createdId=created.Id;subdivision=JsonSerializer.Serialize(created.SubdivisionHistory);
        await buyer.Say($"/parcel rules {parcelId} set oldadmin player MergeRestAdmin use");
        start=buyer.Client.ChatLines().Count();await buyer.Say($"/parcel assemble {createdId} {parcelId}");await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel assemble confirm ",StringComparison.Ordinal)));
        var merged=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(createdId,merged.Id);Assert.Equal(8,merged.Area);Assert.Empty(merged.PrivilegeRules);Assert.Single(merged.AssemblyHistory);Assert.Single(World.Api.World.Claims.All);mergedSnapshot=JsonSerializer.Serialize(merged);
        acquisition=Currency.Journal.Transactions.Single(t=>t.Kind=="wilderness").Id;var original=Currency.Journal.Transactions.Single(t=>t.Kind=="expansion");complete=original.Id;
        string directory=World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier))));
        var committed=JsonSerializer.Deserialize<CurrencyTransaction>(JsonSerializer.Serialize(original))!;committed.State="prepared";File.WriteAllText(Path.Combine(directory,complete+".json"),JsonSerializer.Serialize(committed));
        var plan=new CurrencyInventoryPlan(World.Api.World);Currency.Prepare(plan,buyer.Player,new(){CurrencyId="coins",BaseUnits=1});incomplete=Guid.NewGuid().ToString("N");
        var rolledback=new CurrencyTransaction {Id=incomplete,Sequence=original.Sequence+1,Kind="expansion",ActionId=incomplete,PayerUid=uid,State="prepared",Cost=new(){CurrencyId="coins",BaseUnits=1},CatalogueSnapshot=Currency.Fingerprint,
            CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),Slots=plan.Records(),PreviousReceipts=new(){[uid]=buyer.Player.Entity.Attributes.GetLong(CurrencyJournal.ReceiptKey)}};
        File.WriteAllText(Path.Combine(directory,incomplete+".json"),JsonSerializer.Serialize(rolledback));plan.Apply();plan.Notify(World.Api);Assert.Equal(7,Balance(buyer));
        await Disconnect(admin,buyer);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"})
        {
            string source=World.Api.GetOrCreateDataPath(part);
            foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories))
            {string target=Path.Combine(ParcelAssemblyRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}
        }
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRetainsSurvivorRightsAndAbsorbedPaymentEvidence()
    {
        var cfg=Mod.Boundaries!.Snapshot();Assert.True(cfg.Enabled);Assert.Equal(3,cfg.FixedCurrencyFee);Assert.Equal(2,cfg.CurrencyPerSquareBlock);Assert.Equal(1,Assert.Single(cfg.Requirements).Quantity);
        var merged=Assert.Single(Parcels.Snapshot().Parcels);Assert.Single(World.Api.World.Claims.All);Assert.Equal(createdId,merged.Id);Assert.Equal(uid,merged.OwnerId);Assert.Equal(8,merged.Area);Assert.Equal(mergedSnapshot,JsonSerializer.Serialize(merged));Assert.Throws<InvalidOperationException>(()=>Parcels.Find(parcelId));Assert.True(Parcels.HasCompletedPurchaseTransaction(acquisition));Assert.Equal("active (owner only)",Parcels.ProtectionStatus(createdId));
        var buyer=await Ordinary("MergeRestBuyer");Assert.Equal(uid,buyer.Player.PlayerUID);Assert.Equal(8,Balance(buyer));
        Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==complete).State);Assert.Equal("rolledback",Currency.Journal.Transactions.Single(t=>t.Id==incomplete).State);
        Assert.True(Parcels.HasCompletedPurchaseTransaction(complete));Assert.False(Parcels.HasCompletedPurchaseTransaction(incomplete));
        await buyer.Say("/parcel assemble confirm invalid");Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("Request an assembly preview"));
        int releaseStart=buyer.Client.ChatLines().Count();await buyer.Say($"/parcel releaseall {createdId}");await buyer.Say(buyer.Client.ChatLines().Skip(releaseStart).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel releaseall confirm ",StringComparison.Ordinal)));Parcels.Save();Parcels.Load();Assert.Empty(Parcels.Snapshot().Parcels);Assert.True(Parcels.HasCompletedPurchaseTransaction(complete));Assert.True(Parcels.HasCompletedPurchaseTransaction(acquisition));
        await buyer.Say("/parcel claim new \"Boundary Restart\"");buyer.Player.Entity.Pos.X=100.5;buyer.Player.Entity.Pos.Z=100.5;await buyer.Say("/parcel claim start");buyer.Player.Entity.Pos.X=101.5;buyer.Player.Entity.Pos.Z=101.5;await buyer.Say("/parcel claim end");await buyer.Say("/parcel claim add");int start=buyer.Client.ChatLines().Count();await buyer.Say("/parcel claim preview");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal)));Assert.NotEqual(parcelId,Parcels.Find("Boundary Restart").Id);Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(7,Balance(buyer));NoEngineErrors();
    }
}
