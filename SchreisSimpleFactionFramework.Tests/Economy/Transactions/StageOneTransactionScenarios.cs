using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task StageOneTransactionsRecordBothSidesAndRejectConflictingReplays()
    {
        Coins();
        var payer = await Ordinary("TransactionPayer");
        var payee = await Ordinary("TransactionPayee");
        Hold(payer, "game:gear-rusty", 10);
        Good(Eco.Deposit(As(payer), "me", "coins"));
        string payerLedger = Ledger("player", payer.Player.PlayerUID).Id;
        var deposit = Assert.Single(Data.Transactions, t => t.Operation == "deposit");
        Assert.Equal(TransactionState.Posted, deposit.State);
        Assert.Contains(new TransactionLeg("ledger:" + payerLedger, "coins", 10), deposit.Legs);
        Assert.Contains(new TransactionLeg("inventory:" + payer.Player.PlayerUID, "coins", -10), deposit.Legs);
        Assert.True(Assert.Single(Currency.Journal.Transactions, t => t.Id == deposit.Id).EvidenceOnly);

        string payment = Guid.NewGuid().ToString("N");
        string destination = "player:" + payee.Player.PlayerName;
        Good(Eco.Pay(As(payer), "me", destination, "coins", 6, payment));
        Good(Eco.Pay(As(payer), "me", destination, "coins", 6, payment));
        Assert.False(Eco.Pay(As(payer), "me", destination, "coins", 3, payment).Succeeded);
        Assert.Equal(4, Value(payer));
        Assert.Equal(6, Value(payee));
        var posted = Assert.Single(Data.Transactions, t => t.Id == payment);
        Assert.Equal(TransactionState.Posted, posted.State);
        Assert.Contains(new TransactionLeg("ledger:" + payerLedger, "coins", -6), posted.Legs);
        Assert.Contains(new TransactionLeg("ledger:" + Ledger("player", payee.Player.PlayerUID).Id, "coins", 6), posted.Legs);
        Assert.DoesNotContain(Currency.Journal.Transactions, t => t.Id == payment);

        string refused = Guid.NewGuid().ToString("N");
        Assert.False(Eco.Pay(As(payer), "me", destination, "coins", 9, refused).Succeeded);
        Assert.False(Eco.Pay(As(payer), "me", destination, "coins", 9, refused).Succeeded);
        var rejected = Assert.Single(Data.Transactions, t => t.Id == refused);
        Assert.Equal(TransactionState.Rejected, rejected.State);
        Assert.NotEmpty(rejected.Outcome);
        Assert.Empty(rejected.Legs);
        Assert.False(Eco.HasCommitted(refused));
        Assert.Equal(4, Value(payer));
        Assert.Equal(6, Value(payee));
        NoEngineErrors();
    }
}
