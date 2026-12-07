using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalAdministrationCommandScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Join(string name, bool administrator = false)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, administrator ? "admin" : "suplayer");
        if (!administrator) World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.Equal(administrator, player.Player.HasPrivilege(Privilege.controlserver));
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0);
        return player;
    }

    private JournalRuntime Host(IJournalInventoryFiles? files = null)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true), inventoryFiles: files);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        host.RegisterEconomyCommands(_ => null);
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdministratorChatRecordsExactCorrectionsAndVerifiesArchivedAudit()
    {
        var admin = await Join("JournalAdmin", administrator: true);
        var member = await Join("JournalMember");
        using var host = Host();
        string reference = "player:" + member.Player.PlayerName;
        long before = host.Read().Sequence;
        await Say(member, "/ledger freeze me true \"No authority\"", "Administrator privilege required");
        await Say(member, "/ledger adjust me coins add 1 10 \"No authority\"", "Administrator privilege required");
        await Say(member, "/ledger archive preview", "Administrator privilege required");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Null(host.Read().Ledger(ParcelPaymentFixture.Personal(member)));

        await Say(admin, $"/ledger freeze {reference} true \" \"", "reason of");
        var frozen = await Say(admin, $"/ledger freeze {reference} true \"Counted by staff\"", "frozen");
        Assert.Contains("Transaction:", frozen);
        string ledger = host.Read().Ledger(ParcelPaymentFixture.Personal(member))!.Id;
        await Say(admin, $"/ledger adjust {reference} coins add 2 3 \"Verified opening coins\"", "Ledger correction posted");
        var coins = Assert.Single(host.Read().Account(ledger, "coins")!.Coins.Values);
        Assert.Equal(24, host.Read().Balance(ledger, "coins"));
        await Say(admin, $"/ledger adjust {reference} coins remove {coins.Id} 4 \"Exceeds count\"", "negative quantity");
        string alias = RecordAlias.Format(RecordAlias.CoinGroup, coins.Id);
        string removal = await Say(admin, $"/ledger adjust {reference} coins remove {alias} 2 \"Correct duplicate count\"", "Ledger correction posted");
        string id = removal[(removal.IndexOf("Transaction: ", StringComparison.Ordinal) + "Transaction: ".Length)..].Trim().TrimEnd('.');
        Assert.Equal(8, host.Read().Balance(ledger, "coins"));
        var after = Assert.Single(host.Read().Account(ledger, "coins")!.Coins.Values);
        Assert.Equal(coins with { Quantity = 1 }, after);
        await Say(member, "/ledger transaction " + id, "Administrator privilege required");
        await Say(member, "/ledger export " + id, "Administrator privilege required");
        await Say(admin, "/ledger export ..", "canonical stable ID");
        string transactionAlias = RecordAlias.Format(RecordAlias.Transaction, id);
        Assert.Contains(transactionAlias, removal);
        await Say(admin, "/ledger transaction " + id, "Correct duplicate count");
        await Say(member, "/ledger transaction " + transactionAlias, "Administrator privilege required");
        await Say(admin, "/ledger export " + transactionAlias, "Audit record exported");
        string worldHash = JournalPersistence.Hash(host.Read().WorldId);
        using var export = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkEconomyAudit/" + worldHash), id + ".json")));
        var commit = Assert.Single(export.RootElement.GetProperty("Commits").EnumerateArray());
        Assert.Equal("ledger.remove", commit.GetProperty("Request").GetProperty("Action").GetString());
        Assert.Equal(admin.Player.PlayerUID, commit.GetProperty("Request").GetProperty("Actor").GetString());

        await Say(admin, $"/ledger freeze {reference} false \"Reopen spending\"", "unfrozen");
        await Say(admin, $"/ledger adjust {reference} coins add 1 1 \"Open balance\"", "Freeze an open ledger");
        Assert.Equal(8, host.Read().Balance(ledger, "coins"));

        var oldTime = DateTimeOffset.UtcNow.AddDays(-3);
        string old = RuntimeFixture.Id();
        host.Ledgers.Freeze(RuntimeFixture.As(admin), old, old, ledger, false, "Older entry for archive verification", oldTime);
        World.Api.StoreModConfig(new EconomyConfig { HistoryArchiveEnabled = false, HistoryRetentionDays = 1, HistoryArchiveBatchSize = 2 }, EconomyService.ConfigName);
        await Say(member, "/ledger reload", "Administrator privilege required");
        await Say(admin, "/ledger reload", "Economy settings reloaded");
        await Say(admin, "/ledger archive run", "incremental checkpoint");
        for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(DateTimeOffset.UtcNow);
        Assert.False(host.IsCheckpointing);
        before = host.Read().Sequence;
        string archiveDir = World.Api.GetOrCreateDataPath("FactionFrameworkJournalArchives/" + worldHash);
        await Say(admin, "/ledger archive preview", "1 transaction(s)");
        Assert.Empty(Directory.EnumerateFiles(archiveDir, "*.json"));
        Assert.Equal(before, host.Read().Sequence);
        await Say(admin, "/ledger archive run", "Archived 1 transaction(s)");
        Assert.Single(Directory.EnumerateFiles(archiveDir, "*.json"));
        await Say(admin, "/ledger transaction " + old, "Older entry for archive verification");
        await Say(member, "/ledger history " + reference, old);
        await Say(admin, "/ledger export " + RecordAlias.Format(RecordAlias.Transaction, old), "Audit record exported");
        Assert.Equal(8, host.Read().Balance(ledger, "coins"));
        await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ManualRecoveryUsesAppliedNativeEvidenceAndPreservesUnknownSlotImages()
    {
        var admin = await Join("JRecoveryAdmin", administrator: true);
        var payer = await Join("JRecoveryPayer");
        var payee = await Join("JRecoveryPayee");
        var files = new InventoryEvidenceMemory();
        using var host = Host(files);
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        string payment = RuntimeFixture.Id();
        bool blockDelivery = true;
        files.AfterWrite = () =>
        {
            if (!blockDelivery || !files.Data.Values.Any(bytes => JournalInventoryCodec.Decode(bytes) is
                { Stage: JournalInventoryStage.Applied, Operation.Input.Kind: EvidenceKind.InventoryFunding })) return;
            blockDelivery = false;
            InventoryPaymentFixture.Fill(World.Api, payee.Player);
        };
        host.Inventory!.Pay(RuntimeFixture.As(payer), payment, payee.Player.PlayerUID, "coins", 13, DateTimeOffset.UtcNow);
        files.AfterWrite = null;
        var hold = host.Read().Transaction(payment)!;
        Assert.Equal(13, hold.Currencies["coins"].AvailableHeld);
        Assert.Equal(0, InventoryPaymentFixture.Value(payee.Player));
        string receipt = Assert.Single(hold.InventoryPlans!.Values, intent => intent.Input.Kind == EvidenceKind.InventoryFunding).Id;
        await Say(payer, $"/ledger recover {receipt} \"No authority\"", "Administrator privilege required");
        InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        await Say(admin, $"/ledger recover {RecordAlias.Format(RecordAlias.Transaction, payment)} \"Confirmed receipt after interruption\"", "Inventory transaction is settled");
        Assert.Equal(13, host.Read().Transaction(payment)!.Currencies["coins"].Delivered);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
        Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        var first = host.ReadAudit(history => history.Single(c => c.Events.Any(e => e.Payload is LedgerRecoveryRequested)));
        var note = Assert.Single(first.Events.Select(e => e.Payload).OfType<LedgerRecoveryRequested>());
        Assert.Equal(payment, note.Target);
        Assert.Equal("Confirmed receipt after interruption", note.Reason);
        Assert.Equal(admin.Player.PlayerUID, first.Request.Actor);

        // A missing native receipt and a changed slot make a settled debit unsafe to reapply.
        string delivery = Assert.Single(host.Read().Transaction(payment)!.InventoryPlans!.Values,
            intent => intent.Input.Kind == EvidenceKind.InventoryDelivery).Id;
        var saved = JournalInventoryCodec.Decode(files.Data[delivery]);
        var row = saved.Operation.Slots[0];
        var slot = payee.Player.InventoryManager.GetOwnInventory(row.Inventory)[row.Index]!;
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 1);
        slot.MarkDirty();
        payee.Player.Entity.Attributes.RemoveAttribute(JournalInventoryProvider.ReceiptPrefix + delivery);
        string? slotBefore = CurrencyInventoryPlan.Encode(slot.Itemstack);
        await Say(admin, $"/ledger recover {payment} \"Investigate unrecognized slot\"", "Unknown recovery slot image");
        Assert.Equal(slotBefore, CurrencyInventoryPlan.Encode(slot.Itemstack));
        Assert.Equal(13, host.Read().Transaction(payment)!.Currencies["coins"].Delivered);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
        var attempts = host.ReadAudit(history => history.SelectMany(c => c.Events).Select(e => e.Payload).OfType<LedgerRecoveryRequested>().ToArray());
        Assert.Equal(2, attempts.Length);
        Assert.All(attempts, attempt => Assert.Equal(payment, attempt.Target));
    }
}
