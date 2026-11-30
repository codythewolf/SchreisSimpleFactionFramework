using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalLiveCatalogueScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Join(string name, bool admin = false)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, admin ? "admin" : "suplayer");
        if (!admin) World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.Equal(admin, player.Player.HasPrivilege(Privilege.controlserver));
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0);
        return player;
    }

    private JournalRuntime Host(IJournalInventoryFiles? files = null)
    {
        ConfigurationInitialization.Store(World.Api, RuntimeFixture.Catalogue(), CurrencyService.ConfigName);
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(AllowFreshInitialization: true, TickMilliseconds: 60000, AutomaticArchives: false, InventoryAdapters: true, CatalogueAdapters: true),
            inventoryFiles: files);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        host.RegisterEconomyCommands(_ => null);
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DraftCommandsShareValidationAndPublishAfterTheNativeSave()
    {
        var admin = await Join("LiveCatAdmin", admin: true);
        var member = await Join("LiveCatMember");
        using var host = Host();
        string path = ConfigurationInitialization.ConfigPath(World.Api, CurrencyService.ConfigName);
        byte[] original = File.ReadAllBytes(path);
        long sequence = host.Read().Sequence;
        await member.Say("/currency create stolen \"Denied coins\"");
        Assert.Equal(sequence, host.Read().Sequence);
        Assert.Equal(original, File.ReadAllBytes(path));
        await Say(admin, "/currency create iron \"Iron Tokens\"", "Currency catalogue applied");
        var slot = admin.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 2);
        slot.Itemstack.Attributes.SetString("mint", "atlas");
        slot.MarkDirty();
        await Say(admin, "/currency capture iron", "item ID '1' (disabled)");
        await Say(admin, "/currency name iron 1 \"Iron Token\"", "Currency catalogue applied");
        await Say(admin, "/currency plural iron 1 \"Iron Tokens\"", "Currency catalogue applied");
        await Say(admin, "/currency units iron crown crowns", "Currency catalogue applied");
        await Say(admin, "/currency value iron 1 1 missing", "Append confirm");
        await Say(admin, "/currency value iron 1 1 confirm", "Currency catalogue applied");
        await Say(admin, "/currency attributes iron 1 mint mint", "already matches");
        await Say(admin, "/currency enableitem iron 1 true", "Currency catalogue applied");
        await Say(admin, "/currency enable iron true", "Currency catalogue applied");
        await Say(admin, "/currency capture iron", "Duplicate currency entry");
        await Say(member, "/currency info iron", "Iron Tokens");
        await Say(admin, "/currency balance iron", "2 crowns");
        await Say(admin, "/currency transactions", "catalogue");
        Assert.Equal(original, File.ReadAllBytes(path));
        await World.SaveNow();
        await World.Until(() =>
        {
            host.Pulse(DateTimeOffset.UtcNow);
            return ConfigurationInitialization.Read<CurrencyCatalogue>(World.Api, CurrencyService.ConfigName).Currencies.ContainsKey("iron");
        });
        string firstId = host.ReadAudit(history => history.First(c => c.Request.Action == "catalogue.edit").Request.Id);
        await Say(admin, "/currency transaction " + firstId, admin.Player.PlayerUID);

        await Say(admin, "/ledger deposit me iron 1", "Deposit completed");
        var ledger = host.Read().Ledger(new Party(PartyKind.Player, admin.Player.PlayerUID))!;
        string group = Assert.Single(host.Read().Account(ledger.Id, "iron")!.Coins.Keys);
        await Say(admin, "/currency enable iron false", "Currency catalogue applied");
        await Say(admin, $"/ledger withdraw me iron {group} 1", "Withdrawal completed");
        Assert.Equal(0, host.Read().Balance(ledger.Id, "iron"));
        await Say(admin, "/currency enable iron true", "Currency catalogue applied");

        // Operator changes made while a live edit is waiting for native publication are left intact.
        await Say(admin, "/currency units iron token tokens", "Currency catalogue applied");
        var external = host.CurrencySnapshot();
        external.Currencies["iron"].BaseUnitPluralName = "ironmarks";
        ConfigurationInitialization.Store(World.Api, external, CurrencyService.ConfigName);
        byte[] externalBytes = File.ReadAllBytes(path);
        await World.SaveNow();
        await World.Ticks(5);
        host.Pulse(DateTimeOffset.UtcNow);
        Assert.Equal(externalBytes, File.ReadAllBytes(path));
        await Say(admin, "/currency units iron ingot ingots", "changed on disk");
        await Say(admin, "/ledger reconcilecatalogue", "Currency catalogue reloaded");
        await Say(admin, "/currency balance iron", "2 ironmarks");
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task HeldMoneyBlocksLiveCatalogueChangesAndSettledEditInvalidatesWalletQuote()
    {
        var admin = await Join("GuardCatAdmin", admin: true);
        var payer = await Join("GuardCatPayer");
        var payee = await Join("GuardCatPayee");
        var files = new InventoryEvidenceMemory();
        using var host = Host(files);
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        bool fill = true;
        files.AfterWrite = () =>
        {
            if (!fill || !files.Data.Values.Any(bytes => JournalInventoryCodec.Decode(bytes).Stage == JournalInventoryStage.Applied)) return;
            fill = false;
            InventoryPaymentFixture.Fill(World.Api, payee.Player);
        };
        string root = RuntimeFixture.Id();
        Assert.Equal(JournalInventoryPaymentStatus.Held,
            host.Inventory!.Pay(RuntimeFixture.As(payer), root, payee.Player.PlayerUID, "coins", 13, DateTimeOffset.UtcNow).Status);
        files.AfterWrite = null;
        string before = host.Read().CatalogueHash;
        string path = ConfigurationInitialization.ConfigPath(World.Api, CurrencyService.ConfigName);
        byte[] source = File.ReadAllBytes(path);
        await Say(admin, "/currency value coins 2 10 confirm", "Resolve pending funding");
        Assert.Equal(before, host.Read().CatalogueHash);
        Assert.Equal(source, File.ReadAllBytes(path));
        InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory.RetryDelivery(RuntimeFixture.As(payee), root, DateTimeOffset.UtcNow).Status);
        string preview = await Say(payer, "/currency pay GuardCatPayee coins 4", "Expires in 60 seconds");
        string confirmation = Assert.Single(preview.Split('\n'), line => line.StartsWith("/currency confirm ", StringComparison.Ordinal)).Trim();
        await Say(admin, "/currency value coins 2 10 confirm", "Currency catalogue applied");
        await Say(payer, confirmation, "currency catalogue changed");
        Assert.Null(host.Read().Transaction(confirmation.Split(' ')[^1]));
        Assert.Equal(13, host.Read().Transaction(root)!.Currencies["coins"].Delivered);
    }
}
