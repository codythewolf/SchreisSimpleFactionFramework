using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

// Deliberately no ModConfig fixture: this class exercises the shipped first-run profile.
public sealed class ConfigurationScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller As(ITestPlayer p) => new() { Player = p.Player, Type = EnumCallerType.Player };
    private static void Good(FactionOperationResult r) => Assert.True(r.Succeeded, r.Message);
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FreshServerCreatesUsableExamplesAndAllowsGearStorageAndParcelAcquisition()
    {
        string directory = World.Api.GetOrCreateDataPath("ModConfig");
        Assert.All(ConfigurationDefaults.Files, name => Assert.True(File.Exists(Path.Combine(directory, name)), name));
        Assert.True(Mod.Factions!.IsLoaded, Mod.Factions.LoadError); Assert.True(Mod.Currencies!.IsLoaded);
        Assert.Equal(new[] { "association", "region", "settlement" }, Mod.FactionTypes!.GetTypes().Keys.Order());
        var player = await Ordinary("ConfigOwner");
        await Found(player, "region", "Example Parent"); await Found(player, "settlement", "Example Child", "Example Parent"); await Found(player, "association", "Example Guild");
        Assert.Equal(Find("Example Parent")!.Id, Find("Example Child")!.ParentResidenceId);
        Assert.Null(Find("Example Guild")!.ParentResidenceId);
        var slot = player.Player.InventoryManager.ActiveHotbarSlot; slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 7); slot.MarkDirty();
        Good(Mod.Economy!.Deposit(As(player), "me", "gears", 2)); Assert.Equal(5, slot.StackSize);
        Assert.Equal(2, Mod.Factions.EconomySnapshot().Ledgers.Single(l => l.OwnerId == player.Player.PlayerUID).Currencies.Single(c => c.Tag == "gears").Value);
        var spawn = World.Api.World.DefaultSpawnPosition; player.Player.Entity.Pos.X = (int)spawn.X + 8; player.Player.Entity.Pos.Z = (int)spawn.Z + 8; player.Player.Entity.Pos.Y = 12;
        var made = Mod.Wilderness!.Claim(As(player), ["new", "Starter Parcel"]); Good(made); string id = made.Message.Split("(ID=")[1].Split(')')[0];
        Good(Mod.Wilderness.Claim(As(player), ["start"])); player.Player.Entity.Pos.X++; player.Player.Entity.Pos.Z++;
        Good(Mod.Wilderness.Claim(As(player), ["end"])); Good(Mod.Wilderness.Claim(As(player), ["add"]));
        var preview = Mod.Wilderness.Claim(As(player), ["preview"]); Good(preview);
        string token = preview.Message.Split('\n').Single(s => s.StartsWith("/parcel claim confirm ", StringComparison.Ordinal)).Split(' ')[^1];
        Good(Mod.Wilderness.Claim(As(player), ["confirm", token])); Assert.Equal(4, slot.StackSize);
        Assert.Equal(player.Player.PlayerUID, Mod.Parcels!.Find(id).OwnerId); Assert.Equal(4, Mod.Parcels.Find(id).Area);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingFilesAfterWorldSaveAreNotRegeneratedAndExistingSettingsStayExact()
    {
        await World.SaveNow(); string directory = World.Api.GetOrCreateDataPath("ModConfig");
        var originals = ConfigurationDefaults.Files.ToDictionary(n => n, n => File.ReadAllBytes(Path.Combine(directory, n)));
        byte[] factionBytes = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey);
        foreach (string name in ConfigurationDefaults.Files)
        {
            string path = Path.Combine(directory, name), backup = path + ".configuration-test"; File.Move(path, backup);
            try
            {
                var result = ConfigurationInitialization.Initialize(World.Api); Assert.False(result.Succeeded); Assert.Contains("defaults were not generated", result.Message);
                Assert.False(File.Exists(path)); Assert.Throws<InvalidOperationException>(() => ConfigurationInitialization.Read<object>(World.Api, name, allowInitialize: true));
                foreach (string other in ConfigurationDefaults.Files.Where(n => n != name)) Assert.Equal(originals[other], File.ReadAllBytes(Path.Combine(directory, other)));
                Assert.Equal(factionBytes, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
            }
            finally { File.Move(backup, path); }
        }
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvalidNativeReloadKeepsActiveConfigurationAndPreservesOperatorEdits()
    {
        NoEngineErrors(); string root = World.Api.GetOrCreateDataPath("ModConfig");
        string path = Path.Combine(root, "factionframework.json"); byte[] original = File.ReadAllBytes(path);
        try
        {
            File.WriteAllText(path, "null"); Assert.False(Mod.FactionTypes!.Reload().Succeeded); Assert.True(Mod.FactionTypes.IsLoaded);
            Assert.Equal("null", File.ReadAllText(path)); Assert.Contains("settlement", Mod.FactionTypes.GetTypes().Keys);
            const string oldTypes = """{"SchemaVersion":2,"Types":{}}""";
            File.WriteAllText(path, oldTypes);
            Assert.False(Mod.FactionTypes.Reload().Succeeded);
            Assert.Equal(oldTypes, File.ReadAllText(path));
            Assert.Contains("settlement", Mod.FactionTypes.GetTypes().Keys);
        }
        finally { File.WriteAllBytes(path, original); Assert.True(Mod.FactionTypes!.Load()); }
        path = Path.Combine(root, CurrencyService.ConfigName); original = File.ReadAllBytes(path);
        try
        {
            File.WriteAllText(path, "{"); Assert.False(Mod.Currencies!.Load().Succeeded); Assert.True(Mod.Currencies.IsLoaded);
            Assert.Equal("{", File.ReadAllText(path)); Assert.True(Mod.Currencies.Resolve("gears").Enabled);
            const string oldCurrency = """{"SchemaVersion":1,"Currencies":{}}""";
            File.WriteAllText(path, oldCurrency);
            Assert.False(Mod.Currencies.Load().Succeeded);
            Assert.Equal(oldCurrency, File.ReadAllText(path));
            Assert.True(Mod.Currencies.Resolve("gears").Enabled);
        }
        finally { File.WriteAllBytes(path, original); Good(Mod.Currencies!.Load()); }
    }
}

public sealed class PartialConfigurationSeed : IDisposable
{
    public static string Root => Path.Combine(Path.GetDirectoryName(typeof(PartialConfigurationSeed).Assembly.Location)!, "PartialConfigurationSeeds");
    internal const string Types = "{\n  \"Format\":\"ssff-release\",\n  \"SchemaVersion\":1,\n  \"Types\":{\"custom\":{\"DisplayName\":\"Operator Type\",\"Requirements\":[{\"ItemCode\":\"game:gear-rusty\",\"Quantity\":1,\"Consume\":true}],\"Influence\":{\"Reach\":45}}}\n}";
    internal const string Currency = "{\n  \"Format\":\"ssff-release\",\n  \"SchemaVersion\":1,\n  \"Currencies\":{\"tokens\":{\"DisplayName\":\"Operator Tokens\",\"Enabled\":true,\"NextItemIndex\":2,\"Items\":[{\"Id\":\"1\",\"ItemCode\":\"game:gear-rusty\",\"DisplayName\":\"Token\",\"BaseUnits\":1}]}}\n}";
    public PartialConfigurationSeed()
    {
        Directory.CreateDirectory(Path.Combine(Root, "ModConfig"));
        File.WriteAllText(Path.Combine(Root, "ModConfig", "factionframework.json"), Types);
        File.WriteAllText(Path.Combine(Root, "ModConfig", CurrencyService.ConfigName), Currency);
    }
    public void Dispose()
    { foreach (string file in Directory.EnumerateFiles(Path.Combine(Root, "ModConfig"), "*.json")) File.Delete(file); }
}
[AtlasDataFiles("PartialConfigurationSeeds")]
public sealed class PartialConfigurationScenarios : StabilityScenarioBase, IClassFixture<PartialConfigurationSeed>
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PartialFirstRunPreservesOperatorFilesAndDoesNotRequireTheExampleCurrencyTag()
    {
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>(); string root = World.Api.GetOrCreateDataPath("ModConfig");
        Assert.Equal(PartialConfigurationSeed.Types, File.ReadAllText(Path.Combine(root, "factionframework.json")));
        Assert.Equal(PartialConfigurationSeed.Currency, File.ReadAllText(Path.Combine(root, CurrencyService.ConfigName)));
        Assert.Equal("custom", Assert.Single(mod.FactionTypes!.GetTypes()).Key); Assert.Equal("tokens", Assert.Single(mod.Currencies!.Snapshot().Currencies).Key);
        Assert.True(mod.Wilderness!.Load().Succeeded); Assert.True(mod.Boundaries!.Load().Succeeded);
        Assert.All(ConfigurationDefaults.Files, name => Assert.True(File.Exists(Path.Combine(root, name)), name));
        var owner = await Ordinary("ConfigCustom"); await Found(owner, "custom", "Custom Example"); Assert.Equal("custom", Find("Custom Example")!.TypeId);
        NoEngineErrors();
    }
}
