using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalCatalogueScenarios : AtlasScenarioBase
{
    private JournalRuntime Host(System.Func<CurrencyCatalogue> catalogue, bool fresh = false, bool accept = true, System.Func<string, bool>? references = null)
    {
        var host = new JournalRuntime(World.Api, catalogue, _ => null,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true, CatalogueAdapters: accept, CheckpointAfterPages: 4),
            catalogueReferences: references);
        host.Load();
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task StartupRevaluesAndConvertsHoldingsAndKeepsPriorNativeReceiptsUsable()
    {
        var player = await World.JoinPlayer("CatalogueBuyer");
        var owner = new Party(PartyKind.Player, player.Player.PlayerUID);
        string ledger, oldHash, deposit;
        using (var host = Host(RuntimeFixture.Catalogue, fresh: true))
        {
            Assert.True(host.IsReady, host.LoadError?.ToString());
            ledger = RuntimeFixture.Register(host, owner);
            string tag = "coins";
            player.Player.InventoryManager.ActiveHotbarSlot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), 2);
            deposit = RuntimeFixture.Id();
            Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory!.Deposit(RuntimeFixture.As(player), deposit, ledger, tag, 2, ContractFixture.Now).Status);
            RuntimeFixture.Issue(host, ledger, "3", 1);
            RuntimeFixture.Issue(host, ledger, "4", 1);
            oldHash = host.Read().CatalogueHash;
            Assert.Equal(56, host.Read().Balance(ledger, tag));
            await World.SaveNow();
        }
        CurrencyCatalogue Changed()
        {
            var catalogue = RuntimeFixture.Catalogue();
            var coins = catalogue.Currencies["coins"];
            coins.Items.RemoveAll(i => i.Id == "3");
            coins.Items.Single(i => i.Id == "2").BaseUnits = 10;
            coins.Items.Single(i => i.Id == "4").ItemCode = "game:ingot-iron";
            return catalogue;
        }
        using (var host = Host(Changed))
        {
            Assert.True(host.IsReady, host.LoadError?.ToString());
            Assert.Equal(60, host.Read().Balance(ledger, "coins"));
            Assert.DoesNotContain(host.Read().Account(ledger, "coins")!.Coins.Values, c => c.EntryId == "3");
            var identity = Assert.Single(host.Read().Account(ledger, "coins")!.Coins.Values, c => c.EntryId == "4");
            Assert.Equal("game:ingot-iron", CurrencyInventoryPlan.Decode(identity.Template, World.Api.World)!.Item.Code.ToString());
            Assert.NotNull(host.Read().CatalogueAt(oldHash));
            Assert.Equal(16, host.Read().Transaction(deposit)!.Currencies["coins"].Delivered);
            Assert.Equal(JournalInventoryPaymentStatus.Completed,
                host.Inventory!.Deposit(RuntimeFixture.As(player), deposit, ledger, "coins", 2, ContractFixture.Now).Status);
            host.Pulse(DateTimeOffset.UtcNow);
            for (int i = 0; i < 100 && host.IsCheckpointing; i++) host.Pulse(DateTimeOffset.UtcNow);
            Assert.False(host.IsCheckpointing);
            await World.SaveNow();
        }
        using var reloaded = Host(Changed);
        Assert.True(reloaded.IsReady, reloaded.LoadError?.ToString());
        Assert.Equal(60, reloaded.Read().Balance(ledger, "coins"));
        Assert.NotNull(reloaded.Read().CatalogueAt(oldHash));
        Assert.Single(reloaded.ReadAudit(commits => commits.SelectMany(c => c.Events).Where(e => e.Kind == JournalTransactionKind.CatalogueChange && e.Payload is CatalogueCommitted).ToArray()));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task StartupRejectsRemovingAnExternallyReferencedCurrency()
    {
        using (var host = Host(RuntimeFixture.Catalogue, fresh: true))
        {
            Assert.True(host.IsReady, host.LoadError?.ToString());
            await World.SaveNow();
        }
        CurrencyCatalogue Removed() => new() { SchemaVersion = 1 };
        using (var host = Host(Removed, references: tag => tag == "coins"))
        {
            Assert.False(host.IsReady);
            Assert.Contains("referenced currency", host.LoadError!.Message, StringComparison.OrdinalIgnoreCase);
        }
        using var original = Host(RuntimeFixture.Catalogue);
        Assert.True(original.IsReady, original.LoadError?.ToString());
        Assert.Equal(0, original.Read().Sequence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task StartupChangeWaitsForAnInterruptedDebitAndAppliesAfterRecovery()
    {
        var payer = await World.JoinPlayer("CataloguePayer");
        var payee = await World.JoinPlayer("CataloguePayee");
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        var files = new InventoryEvidenceMemory();
        string payment = RuntimeFixture.Id();
        string before;
        JournalRuntime Runtime(System.Func<CurrencyCatalogue> config, bool fresh)
        {
            var host = new JournalRuntime(World.Api, config, _ => null,
                new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true, CatalogueAdapters: true),
                inventoryFiles: files);
            host.Load();
            Assert.True(host.IsReady, host.LoadError?.ToString());
            return host;
        }
        using (var host = Runtime(RuntimeFixture.Catalogue, true))
        {
            before = host.Read().CatalogueHash;
            bool interruption = true;
            files.AfterWrite = () =>
            {
                if (interruption && files.Data.Values.Any(bytes => JournalInventoryCodec.Decode(bytes).Stage == JournalInventoryStage.Applied))
                {
                    interruption = false;
                    InventoryPaymentFixture.Fill(World.Api, payee.Player);
                }
            };
            Assert.Equal(JournalInventoryPaymentStatus.Held,
                host.Inventory!.Pay(RuntimeFixture.As(payer), payment, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status);
            files.AfterWrite = null;
            await World.SaveNow();
        }
        CurrencyCatalogue Rename()
        {
            var catalogue = RuntimeFixture.Catalogue();
            catalogue.Currencies["coins"].DisplayName = "Renamed coinage";
            return catalogue;
        }
        using var restored = Runtime(Rename, false);
        Assert.Equal(before, restored.Read().CatalogueHash);
        var otherPayer = await World.JoinPlayer("CatQuotePayer");
        var otherPayee = await World.JoinPlayer("CatQuotePayee");
        InventoryPaymentFixture.Hold(World.Api, otherPayer.Player, 1);
        InventoryPaymentFixture.Hold(World.Api, otherPayee.Player, 0);
        restored.RegisterEconomyCommands(_ => null);
        string preview = await JournalEconomyCommandScenarios.Say(otherPayer, "/currency pay CatQuotePayee coins 13", "Expires in 60 seconds");
        string confirm = Assert.Single(preview.Split('\n'), line => line.StartsWith("/currency confirm ", StringComparison.Ordinal)).Trim();
        InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, restored.Inventory!.RetryDelivery(RuntimeFixture.As(payee), payment, ContractFixture.Now).Status);
        restored.Pulse(DateTimeOffset.UtcNow.AddMinutes(2));
        Assert.NotEqual(before, restored.Read().CatalogueHash);
        await JournalEconomyCommandScenarios.Say(otherPayer, confirm, "currency catalogue changed");
        Assert.Equal(32, InventoryPaymentFixture.Value(otherPayer.Player));
        Assert.Equal(0, InventoryPaymentFixture.Value(otherPayee.Player));
        Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        Assert.NotNull(restored.Read().CatalogueAt(before));
    }
}
