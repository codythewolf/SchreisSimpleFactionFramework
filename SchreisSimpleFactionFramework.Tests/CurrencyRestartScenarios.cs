using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencyRestartSeed : IDisposable
{
    public static string SeedPath { get; } = Path.Combine(Path.GetDirectoryName(typeof(CurrencyRestartSeed).Assembly.Location)!, "CurrencyRestartSeeds");
    public CurrencyRestartSeed()
    {
        Directory.CreateDirectory(SeedPath); Clear();
        Directory.CreateDirectory(Path.Combine(SeedPath, "ModConfig"));
        File.Copy(Path.Combine(Path.GetDirectoryName(typeof(CurrencyRestartSeed).Assembly.Location)!, "Fixtures", "ModConfig", "factionframework.json"),
            Path.Combine(SeedPath, "ModConfig", "factionframework.json"));
    }
    public void Dispose() => Clear();
    private static void Clear()
    {
        string root = Path.GetFullPath(SeedPath) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(SeedPath, "*", SearchOption.AllDirectories))
        {
            if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe fixture path.");
            File.Delete(file);
        }
    }
}

[AtlasDataFiles("CurrencyRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class CurrencyRestartScenarios : StabilityScenarioBase, IClassFixture<CurrencyRestartSeed>
{
    private CurrencyService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Currencies!;
    private IEnumerable<ItemSlot> Slots(ITestPlayer p) => new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
        .SelectMany(name => p.Player.InventoryManager.GetOwnInventory(name)).Where(s => s != null && s is not ItemSlotBackpack);
    private long Balance(ITestPlayer p) => Service.Resolve("coins").Items.Sum(d => Slots(p).Where(s => !s.Empty && CurrencyService.Matches(d, s.Itemstack)).Sum(s => (long)s.StackSize * d.BaseUnits!.Value));
    private async Task CaptureAndEnable(ITestPlayer admin, long value, string name)
    {
        await admin.Say("/currency capture coins");
        string id = Service.Snapshot().Currencies["coins"].Items.Last().Id;
        await admin.Say($"/currency name coins {id} {name}");
        await admin.Say($"/currency value coins {id} {value} confirm");
        await admin.Say($"/currency enableitem coins {id} true");
    }
    private async Task Pay(ITestPlayer a, ITestPlayer b, long amount)
    {
        int start = a.Client.ChatLines().Count();
        await a.Say($"/currency pay {b.Player.PlayerName} coins {amount}");
        string confirm = a.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n')).Single(s => s.StartsWith("/currency confirm "));
        await a.Say(confirm);
    }
    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveCataloguePaymentsFoundingAndReceipts()
    {
        var admin = await World.JoinPlayer("CoinRestAdmin");
        await admin.Say("/currency create coins Coins");
        void Hold(string code) { var slot = admin.Player.InventoryManager.ActiveHotbarSlot; slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation(code)), 1); slot.MarkDirty(); }
        Hold("game:gear-rusty"); await CaptureAndEnable(admin, 1, "Copper");
        Hold("game:gear-temporal"); await CaptureAndEnable(admin, 100, "Gold");
        await admin.Say("/currency enable coins true");
        await admin.Say("/currency cost town coins 12");
        await admin.Say("/factiontype requirement remove town game:gear-rusty");
        var alice = await Ordinary("CoinRestAlice"); var bob = await Ordinary("CoinRestBob");
        foreach (var p in new[] { alice, bob }) foreach (var s in Slots(p)) { s.Itemstack = null; s.MarkDirty(); }
        await alice.GiveItem("game:gear-temporal", 1); await Pay(alice, bob, 37);
        await alice.Say("/faction create town \"Currency Restart Town\"");
        await World.Until(() => Find("Currency Restart Town") != null);
        Assert.Equal(51, Balance(alice)); Assert.Equal(37, Balance(bob));
        Assert.Equal(2, Service.Journal.Transactions.Count);
        await Disconnect(admin, alice, bob); await FlushNativeFiles();
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(CurrencyRestartSeed.SeedPath, part, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination, true);
            }
        }
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartKeepsBalancesCatalogueAndDoesNotReplayCompletedTransactions()
    {
        var alice = await Ordinary("CoinRestAlice"); var bob = await Ordinary("CoinRestBob");
        Assert.Equal(51, Balance(alice)); Assert.Equal(37, Balance(bob));
        Assert.NotNull(Find("Currency Restart Town"));
        Assert.Equal(12, Service.FoundingCost("town")!.BaseUnits);
        Assert.Equal(2, Service.Journal.Transactions.Count);
        Assert.All(Service.Journal.Transactions, t => Assert.Equal("committed", t.State));
        await Pay(alice, bob, 11);
        Assert.Equal(40, Balance(alice)); Assert.Equal(48, Balance(bob));
        Assert.Equal(3, Service.Journal.Transactions.Count);
        NoEngineErrors();
    }
}
