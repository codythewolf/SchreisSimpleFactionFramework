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
public sealed class ParcelSaleRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelSaleRestartSeed).Assembly.Location)!,"ParcelSaleRestartSeeds");
    public ParcelSaleRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        File.Copy(Path.Combine(Path.GetDirectoryName(typeof(ParcelSaleRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelSaleRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelSaleRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelSaleRestartSeed>
{


    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();private ParcelService Parcels=>Mod.Parcels!;private CurrencyService Currency=>Mod.Currencies!;
    // Historical credits retain inventory delivery through actual server restarts.
    private ParcelSaleService? legacySales;private object? saleApi;
    private ParcelSaleService Sales {get{if(!ReferenceEquals(saleApi,World.Api)){saleApi=World.Api;legacySales=new(World.Api,Parcels,Mod.Factions!,Currency,Mod.Ledger!,legacyInventoryCredits:true);}return legacySales!;}}
    private static string parcelId="",saleId="",payoutId="",orphanId="",sellerUid="",buyerUid="";
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string prefix){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}
    private long Balance(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack&&!s.Empty).Sum(s=>Currency.Resolve("coins").Items.Where(i=>CurrencyService.Matches(i,s.Itemstack!)).Sum(i=>(long)s.StackSize*i.BaseUnits!.Value));
    private string JournalPath(string id)=>Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier)))),id+".json");
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(ParcelSaleRestartSeed.SeedPath,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_OfflineSaleCreditOutlivesReleasedParcelAndPreparedFundingJournal()
    {
        var admin=await World.JoinPlayer("SaleRestAdmin");var seller=await Ordinary("LedgerRestSeller");var buyer=await Ordinary("LedgerRestBuyer");sellerUid=seller.Player.PlayerUID;buyerUid=buyer.Player.PlayerUID;
        Good(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Crowns",BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1},new(){Id="3",DisplayName="Gold",ItemCode="game:gear-temporal",BaseUnits=20}]}));
        parcelId=Guid.NewGuid().ToString("N");Good(Parcels.Register(parcelId,"Sold Restart",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin"));int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {parcelId} player LedgerRestSeller");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));Good(Sales.List(CallerFor(seller),[parcelId,"coins","14"]));await Disconnect(seller);await buyer.GiveItem("game:gear-temporal",1);
        string quote=Token(Sales.Buy(CallerFor(buyer),[parcelId]),"/parcel buy confirm ");Good(Sales.Buy(CallerFor(buyer),["confirm",quote]));Assert.Equal(6,Balance(buyer));var credit=Assert.Single(Parcels.Credits());saleId=credit.Id;Assert.Equal("pending",credit.PayoutState);
        string release=Token(Mod.Boundaries!.ReleaseAll(CallerFor(buyer),[parcelId]),"/parcel releaseall confirm ");Good(Mod.Boundaries.ReleaseAll(CallerFor(buyer),["confirm",release]));Assert.Empty(Parcels.Snapshot().Parcels);Assert.True(Parcels.HasCompletedLedgerAction("parcelsale",saleId,parcelId));
        var prepared=JsonSerializer.Deserialize<CurrencyTransaction>(JsonSerializer.Serialize(Assert.Single(Currency.Journal.Transactions)))!;prepared.State="prepared";File.WriteAllText(JournalPath(saleId),JsonSerializer.Serialize(prepared));await Disconnect(admin,buyer);await FlushNativeFiles();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_SellerCollectsBeforeBuyerRejoinsThenSimulateInterruptedPayoutAndSale()
    {
        Assert.Empty(Parcels.Snapshot().Parcels);Assert.Equal("prepared",Assert.Single(Currency.Journal.Transactions).State);var seller=await Ordinary("LedgerRestSeller");Assert.Equal(sellerUid,seller.Player.PlayerUID);Assert.Equal(14,Balance(seller));var credit=Assert.Single(Parcels.Credits());Assert.Equal("paid",credit.PayoutState);payoutId=credit.PayoutId!;Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==saleId).State);
        var payout=Currency.Journal.Transactions.Single(t=>t.Id==payoutId);var staged=JsonSerializer.Deserialize<CurrencyTransaction>(JsonSerializer.Serialize(payout))!;staged.State="prepared";File.WriteAllText(JournalPath(payoutId),JsonSerializer.Serialize(staged));
        foreach(var slot in payout.Slots){var native=seller.Player.InventoryManager.GetOwnInventory(slot.Inventory)![slot.Index]!;native.Itemstack=CurrencyInventoryPlan.Decode(slot.Before,World.Api.World);native.MarkDirty();}seller.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey,payout.PreviousReceipts[sellerUid]);Assert.Equal(0,Balance(seller));
        var buyer=await Ordinary("LedgerRestBuyer");Assert.Equal(6,Balance(buyer));var plan=new CurrencyInventoryPlan(World.Api.World);Currency.Prepare(plan,buyer.Player,new(){CurrencyId="coins",BaseUnits=1});orphanId=Guid.NewGuid().ToString("N");var orphan=new CurrencyTransaction{Id=orphanId,ActionId=orphanId,ReferenceId=parcelId,Sequence=payout.Sequence+1,Kind="parcelsale",PayerUid=buyerUid,Cost=new(){CurrencyId="coins",BaseUnits=1},State="prepared",CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),CatalogueSnapshot=Currency.Fingerprint,Slots=plan.Records(),PreviousReceipts=new(){[buyerUid]=buyer.Player.Entity.Attributes.GetLong(CurrencyJournal.ReceiptKey)}};File.WriteAllText(JournalPath(orphanId),JsonSerializer.Serialize(orphan));plan.Apply();plan.Notify(World.Api);Assert.Equal(5,Balance(buyer));
        await Disconnect(seller,buyer);await FlushNativeFiles();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S03_PayoutReplaysOnceAndUncommittedSaleRefundsWithoutCreatingCredit()
    {
        var seller=await Ordinary("LedgerRestSeller");var buyer=await Ordinary("LedgerRestBuyer");Assert.Equal(14,Balance(seller));Assert.Equal(6,Balance(buyer));Assert.Equal("committed",Currency.Journal.Transactions.Single(t=>t.Id==payoutId).State);Assert.Equal("rolledback",Currency.Journal.Transactions.Single(t=>t.Id==orphanId).State);Assert.Equal("paid",Assert.Single(Parcels.Credits()).PayoutState);Assert.Equal(payoutId,Assert.Single(Parcels.Credits()).PayoutId);Good(Mod.Ledger!.Collect(seller.Player));Assert.Equal(14,Balance(seller));Assert.Equal(3,Currency.Journal.Transactions.Count);Assert.False(Parcels.HasCompletedPurchaseTransaction(orphanId));Assert.Empty(Parcels.Snapshot().Parcels);Assert.Empty(World.Api.World.Claims.All);NoEngineErrors();
    }
}
