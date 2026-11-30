using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class BillingProgressTests
{
    [Theory]
    [InlineData(0, 1000)] [InlineData(1025, 1000)] [InlineData(32, -1)] [InlineData(32, 60001)]
    public void RejectsUnsafeBatchLimits(int attempts, int milliseconds)
        => Assert.Throws<InvalidOperationException>(() => new EconomyConfig
            { BillingBatchAttempts = attempts, BillingBatchIntervalMilliseconds = milliseconds }.Validate());

    [Fact]
    public void ShippingDefaultsUseBoundedTrialAndContinuationIsDetached()
    {
        var config = new EconomyConfig(); config.Validate();
        Assert.Equal(32, config.BillingBatchAttempts); Assert.Equal(1000, config.BillingBatchIntervalMilliseconds);
        var original = new EconomyWorldData { Billing = new()
        {
            Day = 10, EffectiveDay = 10, Phase = BillingPhase.Players, Cursor = 1, Attempts = 1,
            Players = [new("bill-a", 1, "player", "payer", "creditor", "coins", 4), new("bill-b", 2, "player", "payer", "creditor", "coins", 3)],
            Scopes = [new("player", "payer", "coins")], Paused = true
        } };
        var copy = original.Copy();
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(copy));
        copy.Billing!.Players.RemoveAt(0); copy.Billing.Scopes.Clear(); copy.Billing.Cursor = 0;
        Assert.Equal(2, original.Billing.Players.Count); Assert.Single(original.Billing.Scopes);
        Assert.Equal(1, original.Billing.Cursor);
    }

    [Fact]
    public void RejectsAnOutOfRangeContinuationCursor()
    {
        var world = new EconomyWorldData { Billing = new() { Day = 1, EffectiveDay = 1, Phase = BillingPhase.HeldCredits, Cursor = 1 } };
        Assert.Throws<InvalidOperationException>(world.Validate);
    }
    [Theory]
    [InlineData(false, 10, false)]
    [InlineData(true, 4, false)]
    [InlineData(true, 5, true)]
    [InlineData(true, 10, true)]
    public void CreditsRevisitOnlyFailedGroupsWhichCanNowPay(bool failed, long available, bool restart)
    {
        var previous = new EconomyWorldData
        {
            Ledgers = [new() { Id = "ledger", OwnerKind = "player", OwnerId = "payer",
                Currencies = [new() { Tag = "coins", Coins = [new() { Quantity = 1, UnitValue = 1 }] }] }],
            Billing = new() { Day = 1, EffectiveDay = 1, Phase = BillingPhase.Upkeep,
                Players = [new("bill", 1, "player", "payer", "creditor", "coins", 5)],
                Scopes = [new("player", "payer", "coins")],
                Retries = failed ? [new("bill", "creditor", TaxRetryOutcome.InsufficientFunds)] : [] }
        };
        var next = previous.Copy(); next.Ledgers[0].Currencies[0].Coins[0].Quantity = available;
        TransactionService.NoteBillingCredits(previous, next);
        Assert.Equal(restart ? BillingPhase.HeldCredits : BillingPhase.Upkeep, next.Billing!.Phase);
    }}