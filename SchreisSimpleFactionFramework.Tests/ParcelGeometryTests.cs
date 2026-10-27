using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelGeometryTests
{
    private static ParcelSubplot Rect(int x1, int z1, int x2, int z2) => ParcelSubplot.Between(x1, z1, x2, z2);
    [Fact]
    public void ReversedCornersHaveInclusiveAreaAndSingleBlocksAreValid()
    {
        var rectangle = Rect(4, 8, 2, 5);
        Assert.Equal(12, rectangle.Area); Assert.Equal(2, rectangle.MinX); Assert.Equal(8, rectangle.MaxZ);
        ParcelWorldData.ValidateGeometry([rectangle], 100, 100);
        Assert.Equal(1, Rect(1, 1, 1, 1).Area);
    }
    [Fact]
    public void EdgeContactConnectsButCornerContactAndDuplicateBlocksReject()
    {
        ParcelWorldData.ValidateGeometry([Rect(0, 0, 1, 1), Rect(2, 0, 3, 1)], 100, 100);
        Assert.Throws<InvalidOperationException>(() => ParcelWorldData.ValidateGeometry([Rect(0, 0, 1, 1), Rect(2, 2, 3, 3)], 100, 100));
        Assert.Throws<InvalidOperationException>(() => ParcelWorldData.ValidateGeometry([Rect(0, 0, 1, 1), Rect(1, 0, 2, 1)], 100, 100));
    }
    [Fact]
    public void RingHasAHoleAndAreaCountsOnlyRegisteredBlocks()
    {
        var plots = new[] { Rect(0, 0, 4, 0), Rect(0, 4, 4, 4), Rect(0, 1, 0, 3), Rect(4, 1, 4, 3) };
        ParcelWorldData.ValidateGeometry(plots, 100, 100);
        Assert.Equal(16, plots.Sum(p => p.Area));
        Assert.DoesNotContain(plots, p => p.Contains(2, 2)); Assert.Contains(plots, p => p.Contains(0, 2));
    }
    [Fact]
    public void WorldBoundsEmptySelectionsAndOverflowReject()
    {
        Assert.Throws<InvalidOperationException>(() => ParcelWorldData.ValidateGeometry([], 100, 100));
        Assert.Throws<InvalidOperationException>(() => ParcelWorldData.ValidateGeometry([Rect(-1, 0, 1, 1)], 100, 100));
        Assert.Throws<InvalidOperationException>(() => ParcelWorldData.ValidateGeometry([Rect(99, 0, 100, 1)], 100, 100));
        Assert.Throws<OverflowException>(() => Rect(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue).Area);
    }
    [Fact]
    public void MissingSavedBoundariesCannotSilentlyBecomeZero()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ParcelSubplot>("""{"Id":"0123456789abcdef0123456789abcdef","MinX":0,"MinZ":0,"MaxX":1}"""));
    }
    [Fact]
    public void SeededConnectedShapesMatchAnExplicitBlockSet()
    {
        var random = new Random(71);
        for (int iteration = 0; iteration < 30; iteration++)
        {
            var cells = new HashSet<(int X, int Z)> { (20, 20) };
            int x = 20, z = 20;
            for (int step = 0; step < 50; step++)
            {
                switch (random.Next(4)) { case 0: x++; break; case 1: x--; break; case 2: z++; break; default: z--; break; }
                cells.Add((x, z));
            }
            var plots = cells.Select(c => Rect(c.X, c.Z, c.X, c.Z)).ToArray();
            ParcelWorldData.ValidateGeometry(plots, 100, 100);
            Assert.Equal(cells.Count, plots.Sum(p => p.Area));
        }
    }
}
