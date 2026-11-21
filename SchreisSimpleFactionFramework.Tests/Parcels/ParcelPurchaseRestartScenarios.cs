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

public sealed class ParcelPurchaseRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelPurchaseRestartSeed).Assembly.Location)!,"ParcelPurchaseRestartSeeds");
    public ParcelPurchaseRestartSeed()
    {
        Directory.CreateDirectory(SeedPath); Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelPurchaseRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {
            if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);
        }
    }
}
[AtlasDataFiles("ParcelPurchaseRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelPurchaseRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelPurchaseRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private CurrencyService Currency=>Mod.Currencies!;
    private const string Owned="6123456789abcdef0123456789abcdef",Offered="7123456789abcdef0123456789abcdef";
    private static string buyerUid="",completed="",incomplete="",reviewId="";
    private long Balance(ITestPlayer player)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>player.Player.InventoryManager.GetOwnInventory(n))
        .Where(s=>s!=null&&s is not ItemSlotBackpack&&!s.Empty).Sum(s=>Currency.Resolve("coins").Items.Where(i=>CurrencyService.Matches(i,s.Itemstack!)).Sum(i=>(long)s.StackSize*i.BaseUnits!.Value));
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveCompletedOwnershipAndTwoPreparedJournalOutcomes()
    {
        var admin=await World.JoinPlayer("BuyRestAdmin");var buyer=await Ordinary("BuyRestBuyer");buyerUid=buyer.Player.PlayerUID;
        var configured=Currency.Edit(c=>c.Currencies["coins"]=new() {Enabled=true,DisplayName="Crowns",BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new() {Id="1",DisplayName="Copper Coin",PluralDisplayName="Copper Coins",ItemCode="game:gear-rusty",BaseUnits=1},
            new() {Id="3",DisplayName="Gold Coin",PluralDisplayName="Gold Coins",ItemCode="game:gear-temporal",BaseUnits=20}]});Assert.True(configured.Succeeded,configured.Message);
        Assert.True(Parcels.Register(Owned,"Purchased",0,[ParcelSubplot.Between(100,100,102,102)],"test-admin").Succeeded);
        Assert.True(Parcels.Register(Offered,"Still Listed",0,[ParcelSubplot.Between(110,100,112,102)],"test-admin").Succeeded);
        await admin.Say($"/parcel offer {Owned} price coins 14");await admin.Say($"/parcel offer {Owned} enable true");await admin.Say($"/parcel offer {Offered} price coins 7");await admin.Say($"/parcel offer {Offered} enable true");
        await buyer.GiveItem("game:gear-temporal",1);int start=buyer.Client.ChatLines().Count();await buyer.Say($"/parcel buy {Owned}");
        await buyer.Say(buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel buy confirm ",StringComparison.Ordinal)));
        Assert.Equal(6,Balance(buyer));var original=Assert.Single(Currency.Journal.Transactions);completed=original.Id;
        string world=World.Api.WorldManager.SaveGame.SavegameIdentifier;
        string directory=World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(world))));
        var pendingCommit=JsonSerializer.Deserialize<CurrencyTransaction>(JsonSerializer.Serialize(original))!;pendingCommit.State="prepared";
        File.WriteAllText(Path.Combine(directory,completed+".json"),JsonSerializer.Serialize(pendingCommit));
        var plan=new CurrencyInventoryPlan(World.Api.World);Currency.Prepare(plan,buyer.Player,new() {CurrencyId="coins",BaseUnits=2});incomplete=Guid.NewGuid().ToString("N");
        var pendingRollback=new CurrencyTransaction {Id=incomplete,Sequence=original.Sequence+1,Kind="parcelpurchase",ActionId=incomplete,PayerUid=buyerUid,State="prepared",
            Cost=new() {CurrencyId="coins",BaseUnits=2},CatalogueSnapshot=Currency.Fingerprint,CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),Slots=plan.Records(),PreviousReceipts=new() {[buyerUid]=buyer.Player.Entity.Attributes.GetLong(CurrencyJournal.ReceiptKey)}};
        File.WriteAllText(Path.Combine(directory,incomplete+".json"),JsonSerializer.Serialize(pendingRollback));plan.Apply();plan.Notify(World.Api);Assert.Equal(4,Balance(buyer));
        var reviewPlayer=await Ordinary("BuyRestReview");await reviewPlayer.GiveItem("game:gear-temporal",1);
        var reviewPlan=new CurrencyInventoryPlan(World.Api.World);Currency.Prepare(reviewPlan,reviewPlayer.Player,new() {CurrencyId="coins",BaseUnits=14});reviewId=Guid.NewGuid().ToString("N");
        var inconsistent=new CurrencyTransaction {Id=reviewId,Sequence=original.Sequence+2,Kind="parcelpurchase",ActionId=reviewId,PayerUid=reviewPlayer.Player.PlayerUID,State="prepared",
            Cost=new() {CurrencyId="coins",BaseUnits=14},CatalogueSnapshot=Currency.Fingerprint,CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),Slots=reviewPlan.Records(),PreviousReceipts=new() {[reviewPlayer.Player.PlayerUID]=0}};
        File.WriteAllText(Path.Combine(directory,reviewId+".json"),JsonSerializer.Serialize(inconsistent));reviewPlan.Apply();reviewPlan.Notify(World.Api);
        reviewPlayer.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey,inconsistent.Sequence); // Simulate a newer player save paired with an older world save.
        await Disconnect(admin,buyer,reviewPlayer);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"})
        {
            string source=World.Api.GetOrCreateDataPath(part);
            foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories))
            {
                string destination=Path.Combine(ParcelPurchaseRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(file,destination,true);
            }
        }
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartCommitsOwnedPurchaseRefundsUnfinishedActionAndRetainsCompletionAfterTransfer()
    {
        Assert.Equal(buyerUid,Parcels.Find(Owned).OwnerId);Assert.True(Parcels.Find(Offered).PurchaseOffer!.Enabled);Assert.Equal(7,Parcels.Find(Offered).PurchaseOffer!.Cost!.BaseUnits);
        Assert.Equal("1 crown",Currency.FormatAmount("coins",1));var buyer=await Ordinary("BuyRestBuyer");Assert.Equal(buyerUid,buyer.Player.PlayerUID);
        Assert.Equal(6,Balance(buyer));Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==completed).State);Assert.Equal("rolledback",Currency.Journal.Transactions.Single(t=>t.Id==incomplete).State);
        Assert.True(Parcels.HasCompletedPurchaseTransaction(completed));Assert.False(Parcels.HasCompletedPurchaseTransaction(incomplete));
        var admin=await World.JoinPlayer("BuyRestAdmin");int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {Owned} unowned");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        Assert.True(Parcels.HasCompletedPurchaseTransaction(completed));Assert.Null(Parcels.Find(Owned).PurchaseOffer);
        Currency.Journal.Load();Currency.Journal.EnsureReady(buyer.Player);Assert.Equal(6,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(TimeoutMs=120000)]
    public async Task S03_AdvancedReceiptWithoutOwnershipEvidenceRequiresReview()
    {
        var player=await Ordinary("BuyRestReview");
        Assert.Equal("review",Currency.Journal.Transactions.Single(t=>t.Id==reviewId).State);
        Assert.Equal(6,Balance(player));Assert.Throws<InvalidOperationException>(()=>Currency.Journal.EnsureReady(player.Player));
        Assert.False(Parcels.HasCompletedPurchaseTransaction(reviewId));
        // Expected recovery error is intentionally logged; no automatic inventory rewrite is safe here.
    }

}
