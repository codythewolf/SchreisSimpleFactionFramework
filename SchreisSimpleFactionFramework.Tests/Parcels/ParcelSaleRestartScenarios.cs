using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelSaleRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelSaleRestartSeed).Assembly.Location)!,"ParcelSaleRestartSeeds");
    public ParcelSaleRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelSaleRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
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
    private const string FactionKey = "schreissimplefactions:factiondata";
    private static string parcelId = "", saleId = "", sellerUid = "", buyerUid = "";
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels => Mod.Parcels!;
    private CurrencyService Currency => Mod.Currencies!;
    private EconomyService Economy => Mod.Economy!;
    private static Caller Admin => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private static Caller CallerFor(ITestPlayer player) => new() { Player = player.Player, Type = EnumCallerType.Player };
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    private static string Token(FactionOperationResult result, string prefix)
    {
        Good(result);
        return result.Message.Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal)).Split(' ')[^1];
    }

    private long Balance(ITestPlayer player) => new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
        .SelectMany(name => player.Player.InventoryManager.GetOwnInventory(name))
        .Where(slot => slot != null && slot is not ItemSlotBackpack && !slot.Empty)
        .Sum(slot => Currency.Resolve("coins").Items.Where(item => CurrencyService.Matches(item, slot.Itemstack!))
            .Sum(item => (long)slot.StackSize * item.BaseUnits!.Value));

    private long SellerBalance() => Economy.Data().Ledgers.Single(l => l.OwnerKind == "player" && l.OwnerId == sellerUid)
        .Currencies.SingleOrDefault(c => c.Tag == "coins")?.Value ?? 0;

    private void Seed()
    {
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency" })
        {
            string root = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(ParcelSaleRestartSeed.SeedPath, part, Path.GetRelativePath(root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
        }
    }

    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveOwnershipWhileSellerSettlementIsInterrupted()
    {
        var admin = await World.JoinPlayer("SaleRestAdmin");
        var seller = await Ordinary("LedgerRestSeller");
        var buyer = await Ordinary("LedgerRestBuyer");
        sellerUid = seller.Player.PlayerUID;
        buyerUid = buyer.Player.PlayerUID;
        Good(Currency.Edit(c => c.Currencies["coins"] = new()
        {
            Enabled = true, DisplayName = "Crowns", Items =
            [
                new() { Id = "1", DisplayName = "Copper", ItemCode = "game:gear-rusty", BaseUnits = 1 },
                new() { Id = "3", DisplayName = "Gold", ItemCode = "game:gear-temporal", BaseUnits = 20 }
            ]
        }));
        parcelId = Guid.NewGuid().ToString("N");
        Good(Parcels.Register(parcelId, "Sold Restart", 0, [ParcelSubplot.Between(100, 100, 101, 101)], "test-admin"));
        var assign = new ParcelAdministratorTransferService(World.Api, Parcels, Mod.Factions!);
        string owner = Token(assign.Handle(Admin, [parcelId, "player", sellerUid]), "/parcel owner confirm ");
        Good(assign.Handle(Admin, ["confirm", owner]));
        Good(Mod.Sales!.List(CallerFor(seller), [parcelId, "coins", "14"]));
        Good(Economy.Freeze(Admin, "player:" + sellerUid, true, "Hold seller proceeds during restart fixture"));
        await Disconnect(seller);
        await buyer.GiveItem("game:gear-temporal", 1);

        saleId = Token(Mod.Sales.Buy(CallerFor(buyer), [parcelId]), "/parcel buy confirm ");
        EconomyTransaction? pending = null;
        using (new RegisterWriteFault((_, _) => { }, (key, bytes) =>
        {
            if (key != FactionKey || pending != null) return;
            pending = JsonSerializer.Deserialize<FactionWorldData>(bytes)!.Economy.Transactions
                .SingleOrDefault(t => t.Id == saleId && t.State == TransactionState.Pending);
        }))
        {
            Good(Mod.Sales.Buy(CallerFor(buyer), ["confirm", saleId]));
        }
        Assert.NotNull(pending);
        Assert.Equal(TransactionState.Held, Economy.FindSale(saleId)!.State);
        Assert.Equal(6, Balance(buyer));
        Assert.Equal(0, SellerBalance());
        Assert.Equal(buyerUid, Parcels.Find(parcelId).OwnerId);
        string release = Token(Mod.Boundaries!.ReleaseAll(CallerFor(buyer), [parcelId]), "/parcel releaseall confirm ");
        Good(Mod.Boundaries.ReleaseAll(CallerFor(buyer), ["confirm", release]));
        Assert.True(Parcels.HasCompletedSale(saleId, parcelId));

        await Disconnect(admin, buyer);
        await FlushNativeFiles();
        Good(Economy.Freeze(Admin, "player:" + sellerUid, false, "Allow seller settlement on restart"));
        // Retain the committed parcel and buyer evidence, with the transaction at its pre-settlement checkpoint.
        var save = World.Api.WorldManager.SaveGame;
        var world = JsonSerializer.Deserialize<FactionWorldData>(save.GetData(FactionKey))!;
        world.Economy.Transactions[world.Economy.Transactions.FindIndex(t => t.Id == saleId)] = pending;
        save.StoreData(FactionKey, JsonSerializer.SerializeToUtf8Bytes(world));
        Mod.Factions!.Load();
        var receipt = Assert.Single(Currency.Journal.Transactions);
        receipt.State = "prepared";
        string folder = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(save.SavegameIdentifier)));
        File.WriteAllText(Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/" + folder), saleId + ".json"),
            JsonSerializer.Serialize(receipt));
        Seed();
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartCompletesPendingSaleWhileBothPlayersAreOffline()
    {
        Assert.Empty(World.Api.World.AllOnlinePlayers);
        Assert.Empty(Parcels.Snapshot().Parcels);
        Assert.Equal(TransactionState.Pending, Economy.FindSale(saleId)!.State);
        Assert.Equal(0, SellerBalance());
        Good(Mod.ParcelPayments!.Recover());
        Mod.Ledger!.ReconcileLedgerCredits();
        AssertPaidOnce();

        var buyer = await Ordinary("LedgerRestBuyer");
        Assert.Equal(buyerUid, buyer.Player.PlayerUID);
        Assert.Equal(6, Balance(buyer));
        Good(Mod.Sales!.Buy(CallerFor(buyer), ["confirm", saleId]));
        AssertPaidOnce();
        await Disconnect(buyer);
        await FlushNativeFiles();
        Seed();
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S03_SettledSaleDoesNotPayAgainAfterAnotherRestart()
    {
        var seller = await Ordinary("LedgerRestSeller");
        Assert.Equal(sellerUid, seller.Player.PlayerUID);
        Assert.Equal(0, Balance(seller));
        Mod.Ledger!.ReconcileLedgerCredits();
        AssertPaidOnce();
        Assert.Empty(Parcels.Snapshot().Parcels);
        Assert.Empty(World.Api.World.Claims.All);
        NoEngineErrors();
    }

    private void AssertPaidOnce()
    {
        Assert.Equal(14, SellerBalance());
        var credit = Assert.Single(Parcels.Credits());
        Assert.Equal("paid", credit.PayoutState);
        Assert.Equal(saleId, credit.Id);
        var sale = Assert.Single(Economy.Data().Transactions, t => t.Operation == "parcelsale");
        Assert.Equal(TransactionState.Posted, sale.State);
        Assert.Equal(4, sale.Legs.Count);
        Assert.Equal(0, sale.Legs.Sum(l => l.Delta));
        Assert.Equal("committed", Assert.Single(Currency.Journal.Transactions).State);
    }
}
