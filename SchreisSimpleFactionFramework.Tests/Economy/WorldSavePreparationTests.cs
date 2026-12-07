using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class WorldSavePreparationTests
{
    [Fact]
    public void RestorationSnapshotOwnsItsInputAndEveryReturnedArray()
    {
        byte[] input = [1, 2, 3]; var snapshot = new WorldRegisterSnapshot(input);
        input[0] = 9; byte[] first = snapshot.CopyBytes();
        Assert.Equal(new byte[] { 1, 2, 3 }, first);
        first[1] = 9; Assert.Equal(new byte[] { 1, 2, 3 }, snapshot.CopyBytes());
        Assert.NotSame(first, snapshot.CopyBytes());
        Assert.Throws<ArgumentNullException>(() => new WorldRegisterSnapshot(null!));
    }

    [Fact]
    public void CountedUtf8LengthMatchesPublicationAcrossPayloadsAndEscapes()
    {
        foreach (string? text in new string?[] { null, "", "plain", "£ Élan 雪 \"quoted\" <tag>&", "\ud800", new('x', 100000) })
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(text).LongLength, JsonSize.Bytes(text));
        var data = EconomyDeepCopyTests.Populated();
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(data).LongLength, JsonSize.Bytes(data));
        var world = new FactionWorldData { Economy = data, SchemaVersion = 1 };
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(world).LongLength, JsonSize.Bytes(world));
    }

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(1)]
    public void CountedSizePreservesTheExact64MiBBoundary(int offset)
    {
        const int limit = 64 * 1024 * 1024;
        string text = new('x', limit - 2 + offset);
        Assert.Equal((long)limit + offset, JsonSize.Bytes(text));
        Assert.Equal(offset > 0, JsonSize.Bytes(text) > limit);
    }

    [Fact]
    public void SizeCountingStillPropagatesSerializationFailures()
    {
        var cyclic = new List<object>(); cyclic.Add(cyclic);
        Assert.Throws<JsonException>(() => JsonSerializer.SerializeToUtf8Bytes(cyclic));
        Assert.Throws<JsonException>(() => JsonSize.Bytes(cyclic));
        Assert.Throws<ArgumentException>(() => JsonSerializer.SerializeToUtf8Bytes(double.NaN));
        Assert.Throws<ArgumentException>(() => JsonSize.Bytes(double.NaN));
    }
}
