using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public sealed class ConfigurationRestartSeed : IDisposable
{
    private static string AssemblyDirectory => Path.GetDirectoryName(typeof(ConfigurationRestartSeed).Assembly.Location)!;
    public static string Root => Path.Combine(AssemblyDirectory, "ConfigurationRestartSeeds");
    public ConfigurationRestartSeed() { Directory.CreateDirectory(Path.Combine(Root, "ModConfig")); Clear(); }
    public void Dispose() => Clear();
    private static void Clear()
    {
        if (!Path.GetFullPath(Root).StartsWith(Path.GetFullPath(AssemblyDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected configuration restart seed directory.");
        foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.Delete(file);
    }
}

[AtlasDataFiles("ConfigurationRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class ConfigurationRestartScenarios : StabilityScenarioBase, IClassFixture<ConfigurationRestartSeed>
{
    private static string ownerUid = "";
    private static Dictionary<string, byte[]> savedFiles = new();
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static void Good(FactionOperationResult r) => Assert.True(r.Succeeded, r.Message);
    private long Balance => Mod.Factions!.EconomySnapshot().Ledgers.Single(l => l.OwnerId == ownerUid).Currencies.Single(c => c.Tag == "gears").Value;
    private void Seed()
    {
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(ConfigurationRestartSeed.Root, part, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
            }
        }
    }
    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveOperatorConfigurationAndLedgerThenStageAMissingCatalogue()
    {
        var owner = await Ordinary("ConfigRestart"); ownerUid = owner.Player.PlayerUID;
        await Found(owner, "settlement", "Saved Settlement");
        var typeConfig = World.Api.LoadModConfig<FactionConfig>("factionframework.json");
        typeConfig.Types["settlement"].MaxMembers = 37; typeConfig.Types["settlement"].Influence!.Reach = 11;
        World.Api.StoreModConfig(typeConfig, "factionframework.json"); Assert.True(Mod.FactionTypes!.Load());
        Good(Mod.Currencies!.Edit(c => c.Currencies["gears"].DisplayName = "Saved Gears"));
        var slot = owner.Player.InventoryManager.ActiveHotbarSlot; slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 5); slot.MarkDirty();
        Good(Mod.Economy!.Deposit(new() { Player = owner.Player, Type = EnumCallerType.Player }, "me", "gears", 5)); Assert.Equal(5, Balance);
        savedFiles = ConfigurationDefaults.Files.ToDictionary(n => n, n => File.ReadAllBytes(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), n)));
        await Disconnect(owner); await FlushNativeFiles(); Seed();
        File.Delete(Path.Combine(ConfigurationRestartSeed.Root, "ModConfig", CurrencyService.ConfigName));
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_MissingCatalogueOnColdStartBlocksEconomyAndPreservesSavedFunds()
    {
        Assert.NotEmpty(savedFiles); Assert.True(Mod.Factions!.IsLoaded, Mod.Factions.LoadError);
        Assert.False(Mod.Currencies!.IsLoaded); Assert.False(File.Exists(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), CurrencyService.ConfigName)));
        Assert.Equal(5, Balance); Assert.Contains("Saved Gears", Mod.Factions.EconomySnapshot().Catalogue);
        Assert.Equal(37, Mod.FactionTypes!.GetTypes()["settlement"].MaxMembers);
        Assert.False(ConfigurationInitialization.Initialize(World.Api).Succeeded);
        // Restoring the exact operator file is deliberate; startup must not invent this catalogue.
        string target = Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), CurrencyService.ConfigName);
        File.WriteAllBytes(target, savedFiles[CurrencyService.ConfigName]);
        await FlushNativeFiles(); Seed();
        // The expected unavailable-catalogue startup diagnostic is intentionally retained.
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S03_RestoredConfigurationLoadsExactlyAndRetainsBalancesAndExplicitSettings()
    {
        Assert.True(Mod.Currencies!.IsLoaded); Assert.True(Mod.Factions!.IsLoaded, Mod.Factions.LoadError);
        foreach (string name in ConfigurationDefaults.Files)
            Assert.Equal(savedFiles[name], File.ReadAllBytes(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), name)));
        Assert.Equal(5, Balance); Assert.Equal("Saved Gears", Mod.Currencies.Snapshot().Currencies["gears"].DisplayName);
        Assert.Equal(37, Mod.FactionTypes!.GetTypes()["settlement"].MaxMembers); Assert.Equal(11, Mod.FactionTypes.GetTypes()["settlement"].Influence!.Reach);
        var owner = await Ordinary("ConfigRestart"); Assert.Equal(ownerUid, owner.Player.PlayerUID);
        string group = Mod.Factions.EconomySnapshot().Ledgers.Single(l => l.OwnerId == ownerUid).Currencies.Single(c => c.Tag == "gears").Coins.Single().Id;
        Good(Mod.Economy!.Withdraw(new() { Player = owner.Player, Type = EnumCallerType.Player }, "me", "gears", group, 1)); Assert.Equal(4, Balance);
        NoEngineErrors();
    }
}
