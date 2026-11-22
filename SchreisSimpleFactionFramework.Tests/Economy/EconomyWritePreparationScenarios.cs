using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ReplacementEconomyCommitDetachesTheSuppliedDraft()
    {
        Coins(); var player = await Ordinary("WriteDraft");
        Hold(player, "game:gear-rusty", 5); Good(Eco.Deposit(As(player), "me", "coins"));
        var draft = Data;
        var ledger = draft.Ledgers.Single(l => l.OwnerId == player.Player.PlayerUID);
        ledger.Currencies[0].Coins[0].Quantity = 9;
        Good(Eco.Commit(draft, "administrator-adjustment", "server", [ledger.Id], "copy isolation regression"));
        ledger.Currencies[0].Coins[0].Quantity = 999;
        ledger.Frozen = true; draft.Transactions.Clear();
        Assert.Equal(9, Value(player));
        Assert.False(Ledger("player", player.Player.PlayerUID).Frozen);
        Assert.Contains(Data.Transactions, t => t.Operation == "administrator-adjustment");
        Good(Eco.Pay(As(player), "me", "server", "coins", 1));
        Assert.Equal(8, Value(player)); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ScopedRecoveryReadsFollowPublishedInventoryReviewAndClearance()
    {
        Coins(); var player = await Ordinary("WriteReview");
        Hold(player, "game:gear-rusty", 6); Good(Eco.Deposit(As(player), "me", "coins"));
        var ledger = Ledger("player", player.Player.PlayerUID);
        var before = Eco.Read(); before.RequireSettledInventory(ledger.Id);
        var receipt = Currency.Journal.Transactions.Last(t => t.Kind == "economy");
        receipt.State = "review"; receipt.Message = "Injected review for scoped-read regression";
        Eco.ReconcileTransactionReceipts(player.Player.PlayerUID);
        var guarded = Eco.Read();
        Assert.NotSame(before, guarded);
        Assert.Throws<RecoveryRequiredException>(() => Eco.Movable(ledger));
        Assert.Throws<RecoveryRequiredException>(() => guarded.RequireSettledInventory(ledger.Id));
        before.RequireSettledInventory(ledger.Id);
        receipt.State = "committed"; receipt.Message = "";
        Eco.ReconcileTransactionReceipts(player.Player.PlayerUID);
        Eco.Movable(ledger);
        Assert.Throws<RecoveryRequiredException>(() => guarded.RequireSettledInventory(ledger.Id));
        Mod.Factions!.Load(); Eco.Initialize(); Eco.Movable(ledger);
        Assert.Equal(6, Value(player)); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ScopedCompletionEvidenceAcknowledgesArchivedPreparedReceiptsExactlyOnce()
    {
        Coins(); var player = await Ordinary("WriteReceipt");
        Hold(player, "game:gear-rusty", 7); Good(Eco.Deposit(As(player), "me", "coins"));
        var receipt = Currency.Journal.Transactions.Last(t => t.Kind == "economy");
        Good(Eco.ArchiveHistory(Admin, at: DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions, r => r.Summary.Id == receipt.ActionId);
        receipt.State = "prepared";
        long revision = Data.Revision;
        Eco.Movable(Ledger("player", player.Player.PlayerUID));
        Assert.Equal("committed", receipt.State);
        Eco.Movable(Ledger("player", player.Player.PlayerUID));
        Assert.Equal(revision, Data.Revision); Assert.Equal(7, Value(player));
        receipt.State = "review";
        Assert.Throws<RecoveryRequiredException>(() => Eco.Movable(Ledger("player", player.Player.PlayerUID)));
        receipt.State = "committed"; NoEngineErrors();
    }
}