using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxRestartSeed : IDisposable
{
    private static string AssemblyDirectory { get; } = Path.GetDirectoryName(typeof(ParcelTaxRestartSeed).Assembly.Location)!;
    public static string PathName { get; } = Path.Combine(AssemblyDirectory, "ParcelTaxRestartSeeds");

    public ParcelTaxRestartSeed()
    {
        Directory.CreateDirectory(PathName);
        Clear();
        string config = Path.Combine(PathName, "ModConfig");
        Directory.CreateDirectory(config);
        FixtureConfiguration.CopyDefaults(Path.Combine(AssemblyDirectory, "Fixtures", "ModConfig", "factionframework.json"),
            Path.Combine(config, "factionframework.json"));
    }

    public void Dispose() => Clear();

    private static void Clear()
    {
        foreach (string file in Directory.EnumerateFiles(PathName, "*.json", SearchOption.AllDirectories))
            File.Delete(file);
    }
}

[AtlasDataFiles("ParcelTaxRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelTaxRestartScenarios : StabilityScenarioBase, IClassFixture<ParcelTaxRestartSeed>
{
    private const string PayerName = "TaxRestartPayer";
    private const string TownName = "Restart Tax Town";
    private static string parcelId = "", creditorId = "", payerId = "";
    private static string creditedId = "", heldId = "", unpaidId = "";
    private static long day;
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private EconomyService Economy => Mod.Economy!;
    private ParcelService Parcels => Mod.Parcels!;
    private static Caller Admin => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private string CreditorLedger => "faction:" + creditorId;
    private static Caller As(ITestPlayer player) => new() { Type = EnumCallerType.Player, Player = player.Player };
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveUnpaidHeldAndCreditedBills()
    {
        var leader = await Ordinary("TaxRestartLead");
        var payer = await Ordinary(PayerName);
        await Found(leader, "town", TownName);
        creditorId = Find(TownName)!.Id;
        payerId = payer.Player.PlayerUID;
        Good(Mod.Currencies!.Edit(c => c.Currencies["coins"] = new()
        {
            DisplayName = "Coins", Enabled = true,
            Items = [new() { Id = "1", ItemCode = "game:gear-rusty", DisplayName = "Coin", BaseUnits = 1 }]
        }));

        var wilderness = Mod.Wilderness!;
        Good(wilderness.Configure(Admin, ["free"]));
        Good(wilderness.Configure(Admin, ["enable", "true"]));
        var created = wilderness.Claim(As(payer), ["new", "Tax Restart Field"]);
        Good(created);
        parcelId = created.Message.Split("(ID=")[1].Split(')')[0];
        var position = payer.Player.Entity.Pos;
        position.X = (int)World.Api.World.DefaultSpawnPosition.X + 2;
        position.Z = (int)World.Api.World.DefaultSpawnPosition.Z + 2;
        Good(wilderness.Claim(As(payer), ["start"]));
        position.X++;
        position.Z++;
        Good(wilderness.Claim(As(payer), ["end"]));
        Good(wilderness.Claim(As(payer), ["add"]));
        var preview = wilderness.Claim(As(payer), ["preview"]);
        Good(preview);
        string token = preview.Message.Split('\n').Single(line => line.StartsWith("/parcel claim confirm ")).Split(' ')[^1];
        Good(wilderness.Claim(As(payer), ["confirm", token]));

        // Seed already-issued bills to isolate persistence and payment recovery from calendar issuance.
        day = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var data = Parcels.Snapshot();
        var parcel = data.Parcels.Single(p => p.Id == parcelId);
        string Issue(long amount, long opened)
        {
            var cycle = data.Taxes.StartCycle(parcel, creditorId, new("coins", amount, 0), opened, opened + 1);
            data.Taxes.Issue(cycle.Id, day);
            return cycle.Id;
        }
        creditedId = Issue(2, day - 3);
        heldId = Issue(3, day - 2);
        unpaidId = Issue(5, day - 1);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(data));
        Parcels.Load();

        var billing = World.Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName);
        billing.BillingBatchAttempts = 1; billing.BillingBatchIntervalMilliseconds = 0;
        World.Api.StoreModConfig(billing, EconomyService.ConfigName); Good(Economy.ReloadConfig(Admin));
        Deposit(payer, 2);
        Economy.ProcessTaxCollections(Parcels, day);
        Good(Economy.Freeze(Admin, CreditorLedger, true, "Hold delivery across restart"));
        Deposit(payer, 3);
        Economy.ProcessTaxCollections(Parcels, day + 1);
        CheckSavedState();
        Assert.Equal(2, Economy.PendingBilling!.Cursor);
        Good(Economy.BillingControl(Admin, "pause"));

        await Disconnect(leader, payer);
        await FlushNativeFiles();
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(ParcelTaxRestartSeed.PathName, part, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartDeliversAndCollectsExactlyOnce()
    {
        CheckSavedState();
        Assert.True(Economy.PendingBilling!.Paused);
        Assert.Equal(2, Economy.PendingBilling.Cursor);
        Good(Economy.BillingControl(Admin, "resume"));
        Good(Economy.Freeze(Admin, CreditorLedger, false, "Resume held delivery"));
        Assert.Equal(5, Balance("faction", creditorId));

        var payer = await Ordinary(PayerName);
        Assert.Equal(payerId, payer.Player.PlayerUID);
        Deposit(payer, 5);
        Economy.ProcessTaxCollections(Parcels, day + 2);
        Economy.ProcessTaxCollections(Parcels, day + 3);
        for (int i = 0; i < 12 && Economy.PendingBilling != null; i++) Economy.ProcessTaxCollections(Parcels, day + 3);
        Assert.Null(Economy.PendingBilling);
        Good(Economy.Freeze(Admin, CreditorLedger, false, "Repeat delivery trigger"));

        var register = Economy.InspectRegister(Admin);
        Assert.Equal(3, register.TaxPayments.Count);
        Assert.All(register.TaxPayments, payment => Assert.False(payment.Held));
        var delivery = Assert.Single(register.Transactions, transaction => transaction.Operation == "tax-collected"
            && transaction.Tax is { WasHeld: true, DeliveredUtc: not null });
        Assert.Equal(TransactionState.Posted, delivery.State);
        Assert.Equal(0, delivery.Legs.Where(leg => leg.Endpoint.StartsWith("escrow:", StringComparison.Ordinal)).Sum(leg => leg.Delta));
        Assert.Equal(3, register.Transactions.Count(transaction => transaction.Operation == "tax-collected"));
        Assert.Empty(Parcels.PreviewTaxTransfer(parcelId, "player", payerId).Bills);
        Assert.Equal(10, Balance("faction", creditorId));
        Assert.Equal(0, Balance("player", payerId));
        NoEngineErrors();
    }

    private void CheckSavedState()
    {
        var register = Economy.InspectRegister(Admin);
        Assert.Equal(2, register.TaxPayments.Count);
        Assert.False(Assert.Single(register.TaxPayments, payment => payment.CycleId == creditedId).Held);
        Assert.True(Assert.Single(register.TaxPayments, payment => payment.CycleId == heldId).Held);
        var unpaid = Assert.Single(Parcels.PreviewTaxTransfer(parcelId, "player", payerId).Bills);
        Assert.Equal(unpaidId, unpaid.CycleId);
        Assert.Equal(5, unpaid.Amount);
        Assert.Equal(2, Balance("faction", creditorId));
        Assert.Equal(0, Balance("player", payerId));
    }

    private void Deposit(ITestPlayer payer, int count)
    {
        var slot = payer.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), count);
        slot.MarkDirty();
        Good(Economy.Deposit(As(payer), "me", "coins"));
    }

    private long Balance(string ownerKind, string ownerId)
        => Economy.InspectRegister(Admin).Ledgers.Single(l => l.OwnerKind == ownerKind && l.OwnerId == ownerId)
            .Currencies.SingleOrDefault(c => c.Tag == "coins")?.Value ?? 0;
}
