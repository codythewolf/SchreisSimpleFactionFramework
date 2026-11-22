using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyReadStateTests
{
    [Fact]
    public void ReadProjectionsPreserveDistinctCoinGroupsAndCannotMutatePublishedRecords()
    {
        var world = new FactionWorldData();
        var ledger = new EconomyLedger { Id = "ledger", OwnerKind = "player", OwnerId = "alice" };
        ledger.Currencies.Add(new() { Tag = "coins", Coins = [
            new() { Id = "group-a", EntryId = "1", Template = "mint-a", Quantity = 3, UnitValue = 8 },
            new() { Id = "group-b", EntryId = "1", Template = "mint-b", Quantity = 2, UnitValue = 8 }] });
        world.Economy.Ledgers.Add(ledger);
        world.Economy.Coffers.Add(new() { Id = "coffer", LedgerId = ledger.Id, Currency = "coins", X = 1 });
        world.Factions.Add(new() { Id = "faction", Name = "Example", MemberUids = ["alice"] });
        var read = new EconomyReadState(world);
        Assert.Equal(ledger.Id, read.LedgerId("player", "alice"));
        Assert.Null(read.Ledger("unknown"));
        Assert.Null(read.Currency(ledger.Id, "missing"));
        var currency = read.Currency(ledger.Id, "coins")!;
        Assert.Equal(40, currency.Value);
        Assert.Equal(2, currency.Coins.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<EconomyCoinRead>)currency.Coins).Clear());
        var detached = read.LedgerSnapshot(ledger.Id)!;
        detached.Currencies[0].Coins[0].Quantity = 999;
        detached.Currencies.Clear();
        read.CofferSnapshot("coffer").Invalidated = true;
        read.FactionSnapshot("example")!.MemberUids.Clear();
        Assert.Equal(40, read.Currency(ledger.Id, "coins")!.Value);
        Assert.False(read.CofferSnapshot("coffer").Invalidated);
        Assert.Single(read.FactionSnapshot("faction")!.MemberUids);
        Assert.Single(ledger.Currencies);
    }

    [Fact]
    public void PublishedReadContextsRetainTheirOwnValuesWhenNewStateIsPrepared()
    {
        var world = new FactionWorldData();
        world.Economy.Ledgers.Add(new() { Id = "ledger", OwnerKind = "player", OwnerId = "alice",
            Currencies = [new() { Tag = "coins", Coins = [new() { Id = "group", EntryId = "1", Template = "coin", Quantity = 4, UnitValue = 1 }] }] });
        var before = new EconomyReadState(world);
        Assert.Equal(4, before.Currency("ledger", "coins")!.Value);
        var candidate = world.Copy();
        candidate.Economy.Ledgers[0].Currencies[0].Coins[0].Quantity = 7;
        var after = new EconomyReadState(candidate);
        Assert.Equal(4, before.Currency("ledger", "coins")!.Value);
        Assert.Equal(7, after.Currency("ledger", "coins")!.Value);
    }
}
