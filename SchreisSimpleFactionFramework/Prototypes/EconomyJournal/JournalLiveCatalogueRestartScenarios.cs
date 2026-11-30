using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class LiveCatalogueRestartSeed
{
    internal string World = "", Ledger = "", Catalogue = "";
    internal long Sequence;
    internal byte[] Config = [], Marker = [];
}

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalLiveCatalogueRestartScenarios(LiveCatalogueRestartSeed seed) : AtlasScenarioBase, IClassFixture<LiveCatalogueRestartSeed>
{
    private string ConfigPath => ConfigurationInitialization.ConfigPath(World.Api, CurrencyService.ConfigName);
    private string MarkerPath => Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkJournalCatalogue"),
        JournalPersistence.Hash(World.Api.WorldManager.SaveGame.SavegameIdentifier) + ".json");

    private JournalRuntime Host(bool fresh = false)
    {
        var host = new JournalRuntime(World.Api, () => ConfigurationInitialization.Read<CurrencyCatalogue>(World.Api, CurrencyService.ConfigName), _ => null,
            new(AllowFreshInitialization: fresh, TickMilliseconds: 60000, AutomaticArchives: false, InventoryAdapters: true, CatalogueAdapters: true));
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        host.RegisterEconomyCommands(_ => null);
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveOrderedRevaluationsBeforeTheConfigFileIsSynced()
    {
        ConfigurationInitialization.Store(World.Api, RuntimeFixture.Catalogue(), CurrencyService.ConfigName);
        var admin = await World.JoinPlayer("CatRestartAdmin");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        using var host = Host(fresh: true);
        seed.World = host.Read().WorldId;
        seed.Ledger = RuntimeFixture.Register(host, new(PartyKind.Server, "server"));
        RuntimeFixture.Issue(host, seed.Ledger, "2", 2);
        RuntimeFixture.Issue(host, seed.Ledger, "3", 1);
        Assert.Equal(48, host.Read().Balance(seed.Ledger, "coins"));
        byte[] initialFile = File.ReadAllBytes(ConfigPath);
        await Say(admin, "/currency value coins 2 10 confirm", "Currency catalogue applied");
        Assert.Equal(52, host.Read().Balance(seed.Ledger, "coins"));
        await Say(admin, "/currency removeitem coins 3", "Currency catalogue applied");
        await Say(admin, "/currency value coins 2 7 confirm", "Currency catalogue applied");
        Assert.Equal(37, host.Read().Balance(seed.Ledger, "coins"));
        seed.Catalogue = host.Read().CatalogueHash;
        seed.Sequence = host.Read().Sequence;
        admin.Player.Disconnect();
        await World.Until(() => !admin.IsConnected);
        await World.SaveNow();
        seed.Config = File.ReadAllBytes(ConfigPath);
        seed.Marker = File.ReadAllBytes(MarkerPath);
        Assert.Equal(initialFile, seed.Config);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RepairTheStaleFileFromTheSavedCatalogueWithoutRevaluingAgain()
    {
        Assert.Equal(seed.World, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        File.WriteAllBytes(ConfigPath, seed.Config);
        File.WriteAllBytes(MarkerPath, seed.Marker);
        using var host = Host();
        Assert.Equal(37, host.Read().Balance(seed.Ledger, "coins"));
        Assert.Equal(seed.Catalogue, host.Read().CatalogueHash);
        Assert.Equal(seed.Sequence, host.Read().Sequence);
        var saved = ConfigurationInitialization.Read<CurrencyCatalogue>(World.Api, CurrencyService.ConfigName).Currencies["coins"];
        Assert.Equal(7, saved.Items.Single(c => c.Id == "2").BaseUnits);
        Assert.DoesNotContain(saved.Items, c => c.Id == "3");
        Assert.False(File.Exists(MarkerPath));
        Assert.Equal(3, host.ReadAudit(history => history.Count(c => c.Request.Action == "catalogue.edit")));
    }
}
