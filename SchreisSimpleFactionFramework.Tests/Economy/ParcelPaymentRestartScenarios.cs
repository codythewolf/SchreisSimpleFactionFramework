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
public sealed class ParcelPaymentRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelPaymentRestartSeed).Assembly.Location)!,"ParcelPaymentRestartSeeds");
    public ParcelPaymentRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelPaymentRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelPaymentRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelPaymentRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelPaymentRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string command){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/parcel "+command+" confirm ",StringComparison.Ordinal)).Split(' ')[^1];}
    private static string buyerUid="",sellerUid="",saleId="",payoutId="",parcelId="",heldSaleId="",heldParcelId="";
    private EconomyWorldData Data=>Mod.Economy!.InspectRegister(Admin);
    private long Balance(string uid)=>Data.Ledgers.Single(l=>l.OwnerKind=="player"&&l.OwnerId==uid).Currencies.Single().Value;
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(ParcelPaymentRestartSeed.SeedPath,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveDeliveredSaleWithoutItsParcelReceipt()
    {
        var admin=await World.JoinPlayer("PayRestAdmin");var buyer=await Ordinary("PayRestBuyer");var seller=await Ordinary("PayRestSeller");buyerUid=buyer.Player.PlayerUID;sellerUid=seller.Player.PlayerUID;
        Good(Mod.Currencies!.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1},new(){Id="3",DisplayName="Gold",ItemCode="game:gear-temporal",BaseUnits=20}]}));
        buyer.Player.InventoryManager.ActiveHotbarSlot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")),2);buyer.Player.InventoryManager.ActiveHotbarSlot.MarkDirty();Good(Mod.Economy!.Deposit(As(buyer),"me","coins"));
        parcelId=Guid.NewGuid().ToString("N");Good(Mod.Parcels!.Register(parcelId,"Ledger Restart Land",0,[ParcelSubplot.Between(100,100,101,101)],"admin"));var assign=new ParcelAdministratorTransferService(World.Api,Mod.Parcels,Mod.Factions!);Good(assign.Handle(Admin,["confirm",Token(assign.Handle(Admin,[parcelId,"player",sellerUid]),"owner")]));Good(Mod.Sales!.List(As(seller),[parcelId,"coins","6"]));
        saleId=Token(Mod.Sales.Buy(As(buyer),[parcelId,"ledger","me"]),"buy");Good(Mod.Sales.Buy(As(buyer),["confirm",saleId]));Assert.Equal(34,Balance(buyerUid));Assert.Equal(6,Balance(sellerUid));payoutId=Assert.Single(Mod.Parcels.Credits()).PayoutId!;
        heldParcelId = Guid.NewGuid().ToString("N");
        Good(Mod.Parcels.Register(heldParcelId, "Held Proceeds Land", 0, [ParcelSubplot.Between(110, 100, 111, 101)], "admin"));
        Good(assign.Handle(Admin, ["confirm", Token(assign.Handle(Admin, [heldParcelId, "player", sellerUid]), "owner")]));
        Good(Mod.Sales.List(As(seller), [heldParcelId, "coins", "9"]));
        Good(Mod.Economy.Freeze(Admin, "player:" + sellerUid, true, "Verify held proceeds across restart"));
        heldSaleId = Token(Mod.Sales.Buy(As(buyer), [heldParcelId, "ledger", "me"]), "buy");
        Good(Mod.Sales.Buy(As(buyer), ["confirm", heldSaleId]));
        Assert.Equal(TransactionState.Held, Data.Transactions.Single(t => t.Id == heldSaleId).State);
        Assert.Equal(25, Balance(buyerUid));
        Assert.Equal(6, Balance(sellerUid));
        await Disconnect(admin,buyer,seller);await FlushNativeFiles();
        // Reproduce interruption after the seller credit committed and before its parcel receipt.
        var parcels=Mod.Parcels.Snapshot();var credit=parcels.CurrencyCredits.Single(c => c.Id == saleId);credit.PayoutState="pending";credit.PayoutId=null;credit.PaidUtc=null;parcels.CompletedPurchaseTransactionIds.Remove(payoutId);World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(parcels));Mod.Parcels.Load();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_ReconcileOnceAndRetainOwnershipAndOfflineSellerBalance()
    {
        Good(Mod.ParcelPayments!.Recover());
        Mod.Ledger!.ReconcileLedgerCredits();
        Assert.Equal(25, Balance(buyerUid));
        Assert.Equal(6, Balance(sellerUid));
        Assert.Equal("complete", Data.ParcelPayments.Single(p => p.Id == saleId).State);
        var credit = Mod.Parcels!.Credits().Single(c => c.Id == saleId);
        Assert.Equal("paid", credit.PayoutState);
        Assert.Equal(payoutId, credit.PayoutId);
        Assert.Equal(buyerUid, Mod.Parcels.Find(parcelId).OwnerId);
        Assert.Equal(buyerUid, Mod.Parcels.Find(heldParcelId).OwnerId);

        var held = Assert.Single(Data.Transactions, t => t.Id == heldSaleId);
        Assert.Equal(TransactionState.Held, held.State);
        Assert.Equal(9, held.Legs.Single(l => l.Endpoint == "escrow:" + heldSaleId).Delta);
        Assert.Contains("frozen", held.Outcome, StringComparison.OrdinalIgnoreCase);
        var buyer = await Ordinary("PayRestBuyer");
        Good(Mod.Sales!.Buy(As(buyer), ["confirm", heldSaleId]));
        Assert.Equal(25, Balance(buyerUid));

        Good(Mod.Economy!.Freeze(Admin, "player:" + sellerUid, false, "Restore seller access"));
        Mod.Ledger.ReconcileLedgerCredits();
        Mod.Ledger.ReconcileLedgerCredits();
        Assert.Equal(25, Balance(buyerUid));
        Assert.Equal(15, Balance(sellerUid));
        foreach (string id in new[] { saleId, heldSaleId })
        {
            var sale = Assert.Single(Data.Transactions, t => t.Id == id);
            Assert.Equal(TransactionState.Posted, sale.State);
            Assert.Equal(4, sale.Legs.Count);
            Assert.Equal(0, sale.Legs.Where(l => l.Endpoint == "escrow:" + id).Sum(l => l.Delta));
            Assert.Equal("paid", Mod.Parcels.Credits().Single(c => c.Id == id).PayoutState);
        }
        var seller = await Ordinary("PayRestSeller");
        Assert.True(seller.Player.InventoryManager.ActiveHotbarSlot.Empty);
        Mod.Ledger.ReconcileLedgerCredits();
        Assert.Equal(15, Balance(sellerUid));
        NoEngineErrors();
    }
}
