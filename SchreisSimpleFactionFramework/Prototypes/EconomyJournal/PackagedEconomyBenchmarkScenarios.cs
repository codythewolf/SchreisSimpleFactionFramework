using Atlas.XUnit;
using Microsoft.Data.Sqlite;

namespace EconomyJournalPrototype;

[AtlasWorld(ExcludeAssemblyMods = true)]
[Xunit.Trait("Category", "PackagedEconomySeed")]
public sealed class PackagedEconomySeedScenario : EconomyBenchmarkScenarioBase
{
    [AtlasScenario(TimeoutMs = 3_600_000)]
    public async Task SeedHistory()
    {
        string sourcePath = await PreparePackagedSeed();
        string seedPath = Path.Combine(PackagedSeedDirectory, "atlas.vcdbs");
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        using var seed = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = seedPath }.ToString());
        source.Open();
        seed.Open();
        source.BackupDatabase(seed);
    }
}

[AtlasWorld(SaveFile = "PackagedBenchmarkSeeds/atlas.vcdbs")]
[AtlasDataFiles("PackagedBenchmarkSeeds/serverdata")]
[AtlasDataFiles("PackagedBenchmarkSeeds/restartdata")]
[Xunit.Trait("Category", "PackagedEconomyBenchmark")]
[Xunit.TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedEconomyBenchmarkScenarios : EconomyBenchmarkScenarioBase
{
    [AtlasScenario(TimeoutMs = 3_600_000)]
    public async Task S01_FullHistoryWith24Online()
    {
        using var probe = PackagedSaveTimingProbe.StartIfEnabled(World.Api);
        using var backup = PackagedBackupProbe.StartIfEnabled(World.Api);
        await Run(journal: true, packaged: true);
        backup?.Verify();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 480_000)]
    public Task S02_RecoverPackagedJournalAfterRestart() => Restart(journal: true, packaged: true);
}
