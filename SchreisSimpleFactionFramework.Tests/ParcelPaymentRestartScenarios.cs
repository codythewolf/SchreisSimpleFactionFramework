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
        File.Copy(Path.Combine(Path.GetDirectoryName(typeof(ParcelPaymentRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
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
    private static string buyerUid="",sellerUid="",saleId="",paymentId="",payoutId="",parcelId="";
    private EconomyWorldData Data=>Mod.Economy!.InspectRegister(Admin);
    private long Balance(string uid)=>Data.Ledgers.Single(l=>l.OwnerKind=="player"&&l.OwnerId==uid).Currencies.Single().Value;
    private void Seed(){foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string root=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(root,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(ParcelPaymentRestartSeed.SeedPath,part,Path.GetRelativePath(root,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveReservedPaymentAndDeliveredCreditBeforeTheirFinalMarkers()
    {
        var admin=await World.JoinPlayer("PayRestAdmin");var buyer=await Ordinary("PayRestBuyer");var seller=await Ordinary("PayRestSeller");buyerUid=buyer.Player.PlayerUID;sellerUid=seller.Player.PlayerUID;
        Good(Mod.Currencies!.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1},new(){Id="3",DisplayName="Gold",ItemCode="game:gear-temporal",BaseUnits=20}]}));
        buyer.Player.InventoryManager.ActiveHotbarSlot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")),2);buyer.Player.InventoryManager.ActiveHotbarSlot.MarkDirty();Good(Mod.Economy!.Deposit(As(buyer),"me","coins"));var before=Data.Ledgers.Single(l=>l.OwnerId==buyerUid).Currencies;
        parcelId=Guid.NewGuid().ToString("N");Good(Mod.Parcels!.Register(parcelId,"Ledger Restart Land",0,[ParcelSubplot.Between(100,100,101,101)],"admin"));var assign=new ParcelAdministratorTransferService(World.Api,Mod.Parcels,Mod.Factions!);Good(assign.Handle(Admin,["confirm",Token(assign.Handle(Admin,[parcelId,"player",sellerUid]),"owner")]));Good(Mod.Sales!.List(As(seller),[parcelId,"coins","6"]));
        saleId=paymentId=Token(Mod.Sales.Buy(As(buyer),[parcelId,"ledger","me"]),"buy");Good(Mod.Sales.Buy(As(buyer),["confirm",saleId]));Assert.Equal(34,Balance(buyerUid));Assert.Equal(6,Balance(sellerUid));payoutId=Assert.Single(Mod.Parcels.Credits()).PayoutId!;
        await Disconnect(admin,buyer,seller);await FlushNativeFiles();
        // Reproduce interruption after ownership/debit and seller ledger credit, before final world markers.
        var factions=JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata"))!;var intent=factions.Economy.ParcelPayments.Single();intent.State="pending";intent.Before=before;
        factions.Economy.Transactions.RemoveAll(t=>t.Operation=="parcel-payment-complete");World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata",JsonSerializer.SerializeToUtf8Bytes(factions));Mod.Factions!.Load();
        var parcels=Mod.Parcels.Snapshot();var credit=parcels.CurrencyCredits.Single();credit.PayoutState="pending";credit.PayoutId=null;credit.PaidUtc=null;parcels.CompletedPurchaseTransactionIds.Remove(payoutId);World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(parcels));Mod.Parcels.Load();Seed();NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_ReconcileOnceAndRetainOwnershipAndOfflineSellerBalance()
    {
        Good(Mod.ParcelPayments!.Recover());Mod.Ledger!.ReconcileLedgerCredits();Assert.Equal(34,Balance(buyerUid));Assert.Equal(6,Balance(sellerUid));Assert.Equal("complete",Data.ParcelPayments.Single(p=>p.Id==paymentId).State);var credit=Assert.Single(Mod.Parcels!.Credits());Assert.Equal("paid",credit.PayoutState);Assert.Equal(payoutId,credit.PayoutId);Assert.Equal(buyerUid,Mod.Parcels.Find(parcelId).OwnerId);
        Good(Mod.ParcelPayments.Recover());Mod.Ledger.ReconcileLedgerCredits();Assert.Equal(34,Balance(buyerUid));Assert.Equal(6,Balance(sellerUid));Assert.Single(Data.Transactions,t=>t.Operation=="parcel-sale-proceeds");var buyer=await Ordinary("PayRestBuyer");var seller=await Ordinary("PayRestSeller");Assert.True(seller.Player.InventoryManager.ActiveHotbarSlot.Empty);Good(Mod.Ledger.Collect(seller.Player));Assert.Equal(6,Balance(sellerUid));Assert.Equal(34,Balance(buyerUid));NoEngineErrors();
    }
}
