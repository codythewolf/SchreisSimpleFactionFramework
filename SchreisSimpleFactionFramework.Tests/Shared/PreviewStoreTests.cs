using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class PreviewStoreTests
{
    private sealed record Preview(string Token, string Actor, string Target, DateTimeOffset Expires);
    private static readonly DateTimeOffset Start = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ConfirmationRequiresTheExactTokenAndCallerWithoutConsumingAnotherCallersPreview()
    {
        var store = new PreviewStore<Preview>(p => p.Expires, p => p.Token, p => p.Actor);
        store["selection"] = new("token", "alice", "parcel", Start.AddMinutes(1));
        Assert.False(store.TryMatch("selection", "token", "bob", Start, out _));
        Assert.False(store.TryMatch("selection", "TOKEN", "alice", Start, out _));
        Assert.False(store.TryMatch("other", "token", "alice", Start, out _));
        Assert.True(store.TryMatch("selection", "token", "alice", Start, out var preview));
        Assert.Equal("parcel", preview!.Target);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void ExpiryUsesTheExactDeadlineAndEquivalentUtcOffsets()
    {
        var store = new PreviewStore<Preview>(p => p.Expires, p => p.Token);
        var deadline = Start.AddSeconds(60);
        store["alice"] = new("token", "alice", "parcel", deadline.ToOffset(TimeSpan.FromHours(-7)));
        Assert.True(store.TryMatch("alice", "token", "alice", deadline.AddTicks(-1), out _));
        Assert.False(store.TryMatch("alice", "token", "alice", deadline, out _));
        store.Prune(deadline);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ARejectedSaveCanRetryTheSamePreviewUntilTheFeatureConsumesIt()
    {
        var store = new PreviewStore<Preview>(p => p.Expires, p => p.Token, p => p.Actor);
        store["alice:faction:secede"] = new("token", "alice", "faction", Start.AddMinutes(5));
        Assert.True(store.TryMatch("alice:faction:secede", "token", "alice", Start.AddMinutes(1), out var first));
        Assert.True(store.TryMatch("alice:faction:secede", "token", "alice", Start.AddMinutes(4), out var retry));
        Assert.Same(first, retry);
        store.Remove("alice:faction:secede");
        Assert.False(store.TryMatch("alice:faction:secede", "token", "alice", Start.AddMinutes(4), out _));
    }

    [Fact]
    public void ReplacementDisconnectAndExpiryKeepUnrelatedPreviews()
    {
        var store = new PreviewStore<Preview>(p => p.Expires, p => p.Token);
        store["alice"] = new("old", "alice", "first", Start.AddMinutes(1));
        store["alice"] = new("new", "alice", "second", Start.AddMinutes(1));
        store["bob"] = new("bob-token", "bob", "third", Start.AddMinutes(2));
        Assert.False(store.TryMatch("alice", "old", "alice", Start, out _));
        store.Prune(Start.AddMinutes(1));
        Assert.True(store.TryMatch("bob", "bob-token", "bob", Start.AddMinutes(1), out _));
        store.RemoveWhere(p => p.Actor == "bob");
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void OperationStoresRemainIndependentAndTokenKeysRetainCallerBinding()
    {
        var sale = new PreviewStore<Preview>(p => p.Expires, owner: p => p.Actor);
        var gift = new PreviewStore<Preview>(p => p.Expires, owner: p => p.Actor);
        string token = PreviewConfirmation.NewToken();
        Assert.True(Guid.TryParseExact(token, "N", out _));
        sale[token] = new(token, "alice", "parcel", Start.AddMinutes(1));
        Assert.False(gift.TryMatch(token, token, "alice", Start, out _));
        Assert.False(sale.TryMatch(token, token, "bob", Start, out _));
        Assert.True(sale.TryMatch(token, token, "alice", Start, out _));
        sale.Clear();
        Assert.False(sale.TryGetValue(token, out _));
    }
}
