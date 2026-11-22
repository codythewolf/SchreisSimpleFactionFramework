using System.Reflection;
using System.Text;
using FactionFramework;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public class ConfigurationApiProxy : DispatchProxy
{
    public System.Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    internal static T Make<T>(System.Func<MethodInfo, object?[]?, object?> call) where T : class
    { var instance = Create<T, ConfigurationApiProxy>(); ((ConfigurationApiProxy)(object)instance).Call = call; return instance; }
}

internal sealed class ConfigurationTestDirectory : IDisposable
{
    internal string Root { get; } = Path.Combine(Path.GetTempPath(), "FactionFramework-Configuration-" + Guid.NewGuid().ToString("N"));
    internal Dictionary<string, byte[]> WorldData { get; } = new();
    internal bool SaveReadable { get; set; } = true;
    internal ICoreServerAPI Api { get; }
    internal string Config(string name) => Path.Combine(Root, "ModConfig", name);
    internal ConfigurationTestDirectory()
    {
        Directory.CreateDirectory(Path.Combine(Root, "ModConfig"));
        var save = ConfigurationApiProxy.Make<ISaveGame>((method, args) => method.Name == "GetData"
            ? SaveReadable ? WorldData.GetValueOrDefault((string)args![0]!) : throw new InvalidOperationException("Saved state is not available yet.")
            : throw new NotSupportedException(method.Name));
        var manager = ConfigurationApiProxy.Make<IWorldManagerAPI>((method, _) => method.Name == "get_SaveGame" ? save : throw new NotSupportedException(method.Name));
        var logger = ConfigurationApiProxy.Make<ILogger>((_, _) => null);
        Api = ConfigurationApiProxy.Make<ICoreServerAPI>((method, args) =>
        {
            if (method.Name == "get_WorldManager") return manager;
            if (method.Name == "get_Logger") return logger;
            if (method.Name == "GetOrCreateDataPath") { string path = Path.Combine(Root, (string)args![0]!); Directory.CreateDirectory(path); return path; }
            if (method.Name == "LoadModConfig") return JsonConvert.DeserializeObject(File.ReadAllText(Config((string)args![0]!)), method.GetGenericArguments()[0]);
            throw new NotSupportedException(method.Name);
        });
    }
    public void Dispose()
    {
        string root = Path.GetFullPath(Root);
        if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()) + "FactionFramework-Configuration-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected test configuration directory.");
        Directory.Delete(root, recursive: true);
    }
}

public sealed class ConfigurationRulesTests
{
    [Theory]
    [InlineData("factionframework.json")]
    [InlineData("factionframework-currencies.json")]
    [InlineData("factionframework-economy.json")]
    [InlineData("factionframework-wilderness.json")]
    [InlineData("factionframework-expansion.json")]
    [InlineData("factionframework-separation.json")]
    [InlineData("factionframework-audit.json")]
    public void EveryBundledDefaultValidatesAndRoundTripsThroughNativeJsonFormat(string name)
    {
        var value = ConfigurationDefaults.Create(name); ConfigurationDefaults.Validate(value);
        var restored = JsonConvert.DeserializeObject(JsonConvert.SerializeObject(value), value.GetType())!;
        ConfigurationDefaults.Validate(restored);
    }
    [Fact]
    public void FreshInitializationCreatesAllFilesOnceAndKeepsIndependentModels()
    {
        using var fixture = new ConfigurationTestDirectory();
        var result = ConfigurationInitialization.Initialize(fixture.Api); Assert.True(result.Succeeded, result.Message);
        var before = ConfigurationDefaults.Files.ToDictionary(n => n, n => File.ReadAllBytes(fixture.Config(n)));
        Assert.True(ConfigurationInitialization.Initialize(fixture.Api).Succeeded);
        foreach (string name in ConfigurationDefaults.Files) Assert.Equal(before[name], File.ReadAllBytes(fixture.Config(name)));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.Root, "ModConfig"), "*.tmp"));
        var types = ConfigurationInitialization.Read<FactionConfig>(fixture.Api, ConfigurationDefaults.Factions);
        Assert.Equal(new[] { "association", "region", "settlement" }, types.Types.Keys.Order());
        Assert.Contains("region", types.Types["settlement"].AllowedParentTypeIds);
        Assert.Equal(FactionCategory.Association, types.Types["association"].Category);
        Assert.All(types.Types.Values, t => { Assert.Contains(t.Requirements, r => r.Consume && r.Quantity > 0); Assert.Null(t.Influence!.Upkeep); });
        types.Types["region"].Requirements.Clear();
        Assert.NotEmpty(((FactionConfig)ConfigurationDefaults.Create(ConfigurationDefaults.Factions)).Types["region"].Requirements);
    }
    [Fact]
    public void GearCurrencyIsEnabledNamedAndDoesNotRequireAnotherMod()
    {
        var catalogue = (CurrencyCatalogue)ConfigurationDefaults.Create(CurrencyService.ConfigName);
        var currency = Assert.Single(catalogue.Currencies).Value; Assert.True(currency.Enabled);
        Assert.Equal("gear", currency.BaseUnitName); Assert.Equal("gears", currency.BaseUnitPluralName);
        var item = Assert.Single(currency.Items); Assert.Equal("game:gear-rusty", item.ItemCode); Assert.Equal(1, item.BaseUnits);
        Assert.Equal("1", item.Id); Assert.Equal(2, currency.NextItemIndex); Assert.True(item.Enabled);
        Assert.Empty(catalogue.FoundingCosts); Assert.Empty(catalogue.CapturePresets);
        Assert.Equal(32, InfluenceSettings.Defaults("province").Reach); Assert.Equal(32, InfluenceSettings.Defaults("custom_region").Reach);
    }
    [Theory]
    [InlineData("schreissimplefactions:factiondata")]
    [InlineData("schreissimplefactions:parceldata")]
    public void AnyStoredBytesBlockMissingDefaultGenerationEvenWhenCorrupt(string key)
    {
        using var fixture = new ConfigurationTestDirectory(); fixture.WorldData[key] = Encoding.UTF8.GetBytes("{");
        var result = ConfigurationInitialization.Initialize(fixture.Api); Assert.False(result.Succeeded); Assert.Contains("Restore", result.Message);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Root, "ModConfig"))); Assert.Equal("{", Encoding.UTF8.GetString(fixture.WorldData[key]));
    }
    [Theory]
    [InlineData("FactionFrameworkCurrency", "pending.json")]
    [InlineData("FactionFrameworkAudit", "audit-retained.jsonl")]
    [InlineData("FactionFrameworkEconomyArchives", "retained.json")]
    public void RetainedEvidenceFromAnotherWorldBlocksDefaults(string directory, string filename)
    {
        using var fixture = new ConfigurationTestDirectory(); var path = Path.Combine(fixture.Root, directory, "another-world"); Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, filename), "retained");
        Assert.False(ConfigurationInitialization.Initialize(fixture.Api).Succeeded);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Root, "ModConfig"))); Assert.Equal("retained", File.ReadAllText(Path.Combine(path, filename)));
    }
    [Fact]
    public void UnavailableSaveStateIsNotTreatedAsFirstRun()
    {
        using var fixture = new ConfigurationTestDirectory(); fixture.SaveReadable = false;
        Assert.False(ConfigurationInitialization.Initialize(fixture.Api).Succeeded); Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Root, "ModConfig")));
    }
    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    public void ExistingInvalidFileIsPreservedAndRejectedByItsReader(string contents)
    {
        using var fixture = new ConfigurationTestDirectory(); File.WriteAllText(fixture.Config(ConfigurationDefaults.Factions), contents);
        ConfigurationInitialization.EnsureFile(fixture.Api, ConfigurationDefaults.Factions);
        Assert.ThrowsAny<Exception>(() => ConfigurationInitialization.Read<FactionConfig>(fixture.Api, ConfigurationDefaults.Factions, allowInitialize: true));
        Assert.Equal(contents, File.ReadAllText(fixture.Config(ConfigurationDefaults.Factions)));
    }
    [Fact]
    public void ActiveReloadCannotRegenerateADeletedFileEvenWithoutSavedData()
    {
        using var fixture = new ConfigurationTestDirectory();
        Assert.Throws<InvalidOperationException>(() => ConfigurationInitialization.Read<FactionConfig>(fixture.Api, ConfigurationDefaults.Factions));
        Assert.False(File.Exists(fixture.Config(ConfigurationDefaults.Factions)));
    }
    [Fact]
    public void AtomicCreationDoesNotReplaceAnExistingOperatorFileAndCleansStaging()
    {
        using var fixture = new ConfigurationTestDirectory(); string path = fixture.Config("race.json");
        File.WriteAllText(path, "operator"); ConfigurationInitialization.WriteNew(path, Encoding.UTF8.GetBytes("generated")); Assert.Equal("operator", File.ReadAllText(path));
        string fresh = fixture.Config("new.json"); ConfigurationInitialization.WriteNew(fresh, Encoding.UTF8.GetBytes("complete")); Assert.Equal("complete", File.ReadAllText(fresh));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.Root, "ModConfig"), "*.tmp"));
    }
    [Fact]
    public void ExplicitEditReplacesCompleteJsonAndRoundTripsThroughTheNativeReader()
    {
        using var fixture = new ConfigurationTestDirectory();
        string name = ConfigurationDefaults.Separation;
        File.WriteAllText(fixture.Config(name), "old operator settings");
        var policy = new FactionSeparationSettings { ApplyTraitorTags = true, TraitorDurationHours = 240 };
        ConfigurationInitialization.Store(fixture.Api, policy, name);
        var read = ConfigurationInitialization.Read<FactionSeparationSettings>(fixture.Api, name);
        Assert.True(read.ApplyTraitorTags); Assert.Equal(240, read.TraitorDurationHours);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.Root, "ModConfig"), "*.tmp"));
    }
    [Fact]
    public void RejectedReplacementKeepsOriginalBytesAndRemovesStagingFile()
    {
        using var fixture = new ConfigurationTestDirectory();
        string name = ConfigurationDefaults.Audit;
        byte[] original = Encoding.UTF8.GetBytes("exact operator contents\r\n");
        File.WriteAllBytes(fixture.Config(name), original);
        using (var locked = new FileStream(fixture.Config(name), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => ConfigurationInitialization.Store(fixture.Api, new FactionAuditSettings(), name));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "Replacement unexpectedly succeeded.");
        }
        Assert.Equal(original, File.ReadAllBytes(fixture.Config(name)));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.Root, "ModConfig"), "*.tmp"));
    }
    private sealed class UnserializableSettings
    {
        public string Value => throw new InvalidOperationException("serialization rejected");
    }
    [Fact]
    public void RejectedSerializationNeverTouchesExistingConfiguration()
    {
        using var fixture = new ConfigurationTestDirectory();
        string name = ConfigurationDefaults.Audit;
        File.WriteAllText(fixture.Config(name), "operator");
        Assert.ThrowsAny<JsonException>(() => ConfigurationInitialization.Store(fixture.Api, new UnserializableSettings(), name));
        Assert.Equal("operator", File.ReadAllText(fixture.Config(name)));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(fixture.Root, "ModConfig")));
    }
    [Fact]
    public void ExplicitEditRejectsAPathOutsideModConfig()
    {
        using var fixture = new ConfigurationTestDirectory();
        Assert.Throws<InvalidOperationException>(() => ConfigurationInitialization.Store(fixture.Api, new FactionAuditSettings(), "../escape.json"));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "escape.json")));
    }
}
