using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalEconomyCommandScenarios : AtlasScenarioBase
{
    internal static async Task<string> Say(ITestPlayer player, string command, string expected)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        var lines = player.Client.ChatLines().Skip(start).ToArray();
        Assert.True(lines.Any(line => line.Contains(expected, StringComparison.OrdinalIgnoreCase)),
            $"Expected '{expected}' after '{command}'. Replies:\n{string.Join("\n", lines)}");
        return string.Join("\n", lines);
    }

    private async Task<ITestPlayer> Join(string name)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0);
        return player;
    }

    private JournalRuntime Host(System.Func<string, FactionRecord?>? find = null)
    {
        find ??= _ => null;
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, find,
            new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true));
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        host.RegisterEconomyCommands(find);
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LedgerCommandsRespectDirectRightsAndMoveExactInventoryAndStoredValue()
    {
        var owner = await Join("JCofferOwner");
        var member = await Join("JCofferMember");
        var recipient = await Join("JCofferPayee");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Journal Town", TypeId = "settlement",
            LeaderUid = owner.Player.PlayerUID, MemberUids = [owner.Player.PlayerUID, member.Player.PlayerUID] };
        faction.RankData = FactionRankData.Create(faction, true);
        faction.RankData.MemberRankIds[member.Player.PlayerUID] = "officer";
        var permissions = FactionRanks.Required(faction, FactionRankKind.Officer).Permissions;
        permissions.Clear();
        permissions.Add(FactionPermission.LedgerView);
        using var host = Host(reference => reference == faction.Id || reference == faction.Name ? faction : null);
        Assert.Throws<InvalidDataException>(() => host.RegisterEconomyCommands(_ => null));
        const string reference = "\"faction:Journal Town\"";
        var actor = new Party(PartyKind.Faction, faction.Id);
        var payee = new Party(PartyKind.Player, recipient.Player.PlayerUID);
        long before = host.Read().Sequence;
        await Say(recipient, $"/ledger info {reference}", "direct permission");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Null(host.Read().Ledger(actor));
        await Say(member, $"/ledger info {reference} 1", "No stored coins");
        string source = host.Read().Ledger(actor)!.Id;
        Assert.Null(host.Read().Ledger(payee));

        var hotbar = member.Player.InventoryManager.ActiveHotbarSlot;
        hotbar.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), 3);
        hotbar.Itemstack.Attributes.SetString("testmark", "original coins");
        hotbar.MarkDirty();
        before = host.Read().Sequence;
        await Say(member, $"/ledger deposit {reference} coins 2", "direct permission");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(3, hotbar.StackSize);
        permissions.Clear();
        permissions.Add(FactionPermission.LedgerDeposit);
        await Say(member, $"/ledger deposit {reference} coins 2", "Deposit completed");
        Assert.Equal(1, hotbar.StackSize);
        Assert.Equal(16, host.Read().Balance(source, "coins"));
        await Say(member, $"/ledger info {reference}", "direct permission");

        string group = Assert.Single(host.Read().Account(source, "coins")!.Coins.Values).Id;
        string groupAlias = RecordAlias.Format(RecordAlias.CoinGroup, group);
        string details = await Say(owner, $"/ledger info {source} 1", "Group " + group);
        Assert.Contains(groupAlias, details);
        await Say(owner, $"/ledger info {source} 2", "Page 2/1");
        await Say(member, $"/ledger withdraw {reference} coins {group} 1", "direct permission");
        permissions.Clear();
        permissions.Add(FactionPermission.LedgerWithdraw);
        await Say(member, $"/ledger withdraw {reference} coins {groupAlias} 1", "Withdrawal completed");
        Assert.Equal(8, host.Read().Balance(source, "coins"));
        var restored = Assert.Single(InventoryPaymentFixture.Slots(member.Player), s => s.Itemstack != null).Itemstack!;
        Assert.Equal(2, restored.StackSize);
        Assert.Equal("original coins", restored.Attributes.GetString("testmark"));

        string target = "player:" + recipient.Player.PlayerName;
        await Say(member, $"/ledger pay {reference} {target} coins 5", "direct permission");
        Assert.Null(host.Read().Ledger(payee));
        permissions.Clear();
        permissions.Add(FactionPermission.LedgerPay);
        await Say(member, $"/ledger pay {reference} {target} coins 5", "Transaction:");
        string destination = host.Read().Ledger(payee)!.Id;
        Assert.Equal(3, host.Read().Balance(source, "coins"));
        Assert.Equal(5, host.Read().Balance(destination, "coins"));
        await Say(member, $"/ledger info {destination}", "direct permission");
        await Say(member, $"/ledger history {destination}", "direct permission");
        await Say(owner, $"/ledger history {source}", "-5");
        await Say(recipient, "/ledger history me", "+5");
        await Say(recipient, "/ledger info me", "Ledger " + destination);
        await Say(member, $"/ledger pay {reference} {target} coins 99", "Payment failed");
        Assert.Equal(3, host.Read().Balance(source, "coins"));
        Assert.Equal(5, host.Read().Balance(destination, "coins"));
        await Say(member, "/ledger balance", "Use /ledger info");
        await Say(member, $"/ledger deposit {reference} coins 0", "positive whole number");
        await Say(member, "/ledger info \"unclosed", "Unclosed double quote");
        before = host.Read().Sequence;
        await Say(recipient, "/ledger history me 2", "No entries on this page");
        Assert.Equal(before, host.Read().Sequence);
        await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WalletChatPreviewsBindToPayerAndConfirmExactlyOnce()
    {
        var payer = await Join("JCommandPayer");
        var payee = await Join("JCommandPayee");
        using var host = Host();
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);

        async Task<(string Full, string Short)> Quote()
        {
            string text = await Say(payer, $"/currency pay \"{payee.Player.PlayerName}\" coins 13", "Expires in 60 seconds");
            string full = Assert.Single(text.Split('\n'), line => line.StartsWith("/currency confirm ", StringComparison.Ordinal)).Trim();
            const string prefix = "Confirm within 60 seconds by typing: ";
            string shortForm = Assert.Single(text.Split('\n'), line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..].Trim();
            return (full, shortForm);
        }

        long before = host.Read().Sequence;
        await Say(payer, $"/currency pay {payer.Player.PlayerName} coins 13", "Source and recipient must differ");
        await Say(payer, "/currency pay MissingPlayer coins 13", "Recipient must be online");
        var quote = await Quote();
        await Say(payee, quote.Full, "preview is missing or expired");
        await Say(payee, quote.Short, "must match the recipient");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player));
        Assert.Equal(0, InventoryPaymentFixture.Value(payee.Player));

        var current = await Quote();
        await Say(payer, quote.Full, "preview is missing or expired");
        await Say(payer, quote.Short, "must match the recipient");
        string wrongRecipient = current.Short.Replace(payee.Player.PlayerName, payer.Player.PlayerName, StringComparison.Ordinal);
        await Say(payer, wrongRecipient, "must match the recipient");
        await Say(payer, current.Short, "Paid");
        string id = current.Full.Split(' ')[^1];
        Assert.Equal(13, host.Read().Transaction(id)!.Currencies["coins"].Delivered);
        before = host.Read().Sequence;
        await Say(payer, current.Full, "Payment already completed");
        await Say(payer, current.Short, "must match the recipient");
        await Say(payee, current.Full, "preview is missing or expired");
        await Say(payee, "/currency ledger " + RecordAlias.Format(RecordAlias.Transaction, id), "settled");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
        Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
    }
}
