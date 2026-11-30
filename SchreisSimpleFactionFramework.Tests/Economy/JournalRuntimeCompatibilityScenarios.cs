using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class JournalRuntimeCompatibilityScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void ActiveLegacyEconomyRefusesASecondWriterBeforeCreatingJournalData()
    {
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.NotNull(mod.Economy);
        using var host = new JournalRuntime(World.Api, () => mod.Currencies!.Snapshot(), _ => null,
            new(AllowFreshInitialization: true));
        host.Load();
        Assert.False(host.IsReady);
        Assert.Contains("legacy economy", host.LoadError!.Message);
        Assert.Null(World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
    }
}