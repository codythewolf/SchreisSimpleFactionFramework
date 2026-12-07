using System;
using FactionFramework;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class RecordAliasTests
{
    private const string First = "a1b2c3d4e5f600000000000000000001";
    private const string Collision = "a1b2c3d4e5f600000000000000000002";

    [Fact]
    public void BillingAliasesResolveAcrossDuplicatedCopiesOfTheSameBill()
    {
        string alias = BillReference.Alias(First);
        Assert.Equal("b-a1b2c3d4e5f6", alias);
        Assert.Equal(First, RecordAlias.Resolve(RecordAlias.Bill, alias.ToUpperInvariant(), [First, First]));
        Assert.Equal(alias, RecordAlias.Resolve(RecordAlias.CoinGroup, alias, [First]));
    }

    private sealed record Quote(string Owner, DateTimeOffset Expires);

    [Fact]
    public void ShortQuotesMatchOnlyTheCurrentCallerAndRejectAtExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new PreviewStore<Quote>(q => q.Expires, owner: q => q.Owner);
        store[First] = new("Alice", now.AddSeconds(60));
        string code = PreviewConfirmation.Code(First);
        Assert.Equal(First, store.ResolveCode(code, now, quote => quote.Owner == "Alice"));
        Assert.Null(store.ResolveCode(code, now, quote => quote.Owner == "Bob"));
        Assert.True(store.TryMatchShort(First, code, "Alice", now, out _));
        Assert.True(store.TryMatchShort(First, First, "Alice", now, out _));
        Assert.False(store.TryMatchShort(First, code, "Bob", now, out _));
        store[Collision] = new("Alice", now.AddSeconds(60));
        Assert.Throws<InvalidOperationException>(() => store.ResolveCode(code, now, quote => quote.Owner == "Alice"));
        Assert.Null(store.ResolveCode(code, now.AddSeconds(60), _ => true));
    }

    [Fact]
    public void AmbiguousAliasesRejectAndBothOriginalIdsStillWork()
    {
        string alias = RecordAlias.Format(RecordAlias.CoinGroup, First);
        Assert.Contains("ambiguous", Assert.Throws<InvalidOperationException>(() =>
            RecordAlias.Resolve(RecordAlias.CoinGroup, alias, [First, Collision])).Message);
        Assert.Equal(First, RecordAlias.Resolve(RecordAlias.CoinGroup, First, [First, Collision]));
        Assert.Equal(Collision, RecordAlias.Resolve(RecordAlias.CoinGroup, Collision, [First, Collision]));
        Assert.Equal(alias, RecordAlias.Resolve(RecordAlias.CoinGroup, alias, []));
    }
}
