using FactionFramework;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelBoundarySelectionTests
{
    private sealed class Selection() : ParcelBoundarySelection(_ => Guid.NewGuid().ToString("N"), "missing start", "missing end", "missing corners", "wrong dimension");

    private static void Validate(IReadOnlyList<ParcelSubplot> plots) => ParcelWorldData.ValidateGeometry(plots, 100, 100);

    [Fact]
    public void CornersAreCopiedAndRectangleIdentitySurvivesReversedCoordinatesAndHeightChanges()
    {
        var start = new BlockPos(5, 80, 6, 0);
        var end = new BlockPos(3, 10, 4, 0);
        var pending = new ParcelCornerSelection(Guid.NewGuid().ToString("N"), start, "missing end", "wrong dimension");
        string id = pending.Id;
        pending.SetEnd(end);
        start.X = 99;
        end.Z = 99;
        var first = pending.Bounds();
        Assert.Equal((3, 4, 5, 6, 9L), (first.MinX, first.MinZ, first.MaxX, first.MaxZ, first.Area));
        pending.SetEnd(new BlockPos(5, 120, 6, 0));
        Assert.Equal(1, pending.Bounds().Area);
        Assert.Equal(id, pending.Bounds().Id);
    }

    [Fact]
    public void FailedEndKeepsInspectableCornersAndCanBeCorrectedWithoutChangingTheSubplotId()
    {
        var selection = new Selection();
        selection.Start(new BlockPos(10, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false);
        string id = selection.Temporary!.Id;
        Assert.Throws<InvalidOperationException>(() => selection.SetEnd(new BlockPos(100, 60, 10, 0), false, Validate));
        Assert.Equal(100, selection.Temporary!.End!.X);
        Assert.Empty(selection.Plots);
        selection.SetEnd(new BlockPos(11, 5, 11, 0), false, Validate);
        var added = selection.AddPending(Validate);
        Assert.Equal(id, added.Id);
        Assert.Equal(4, selection.Area);
        Assert.Null(selection.Temporary);
    }

    [Fact]
    public void AddRevalidatesWithoutLosingPendingLandAfterAnOverlapOrLateRejection()
    {
        var selection = new Selection();
        selection.Start(new BlockPos(10, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false);
        selection.SetEnd(new BlockPos(11, 60, 11, 0), false, Validate);
        var first = selection.AddPending(Validate);
        selection.Start(new BlockPos(11, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false);
        Assert.Throws<InvalidOperationException>(() => selection.SetEnd(new BlockPos(12, 60, 11, 0), false, Validate));
        Assert.Throws<InvalidOperationException>(() => selection.AddPending(Validate));
        Assert.Equal(first.Id, Assert.Single(selection.Plots).Id);
        Assert.NotNull(selection.Temporary);
        selection.DiscardPending();

        selection.Start(new BlockPos(12, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false);
        selection.SetEnd(new BlockPos(13, 60, 11, 0), false, Validate);
        string pendingId = selection.Temporary!.Id;
        Assert.Throws<InvalidOperationException>(() => selection.AddPending(_ => throw new InvalidOperationException("late permission failure")));
        Assert.Equal(pendingId, selection.Temporary!.Id);
        Assert.Single(selection.Plots);
        selection.AddPending(Validate);
        Assert.Equal(8, selection.Area);
    }

    [Fact]
    public void InvalidStartsAndWrongDimensionEndsRetainTheExistingSelectionForCorrection()
    {
        var selection = new Selection();
        selection.Start(new BlockPos(10, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false);
        var pending = selection.Temporary;
        Assert.Throws<InvalidOperationException>(() => selection.Start(new BlockPos(-1, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false));
        Assert.Throws<InvalidOperationException>(() => selection.Start(new BlockPos(100, 60, 10, 0), 0, 100, 100, "invalid start", isMarker: false));
        Assert.Throws<InvalidOperationException>(() => selection.Start(new BlockPos(10, 60, 10, 1), 0, 100, 100, "invalid start", isMarker: false));
        Assert.Same(pending, selection.Temporary);
        Assert.Throws<InvalidOperationException>(() => selection.SetEnd(new BlockPos(11, 60, 11, 1), false, Validate));
        Assert.Equal(1, selection.Temporary!.End!.dimension);
        Assert.Empty(selection.Plots);
        selection.SetEnd(new BlockPos(11, 60, 11, 0), false, Validate);
        selection.AddPending(Validate);
        Assert.Equal(4, selection.Area);
    }

    [Fact]
    public void DiscardAndRemoveDoNotAffectOtherBatchesOrSelectionIdentity()
    {
        var selection = new Selection();
        var other = new Selection();
        string id = selection.Id;
        selection.Start(new BlockPos(0, 0, 0, 0), 0, 100, 100, "invalid start", isMarker: false);
        selection.SetEnd(new BlockPos(1, 100, 1, 0), false, Validate);
        var first = selection.AddPending(Validate);
        selection.Start(new BlockPos(2, 0, 0, 0), 0, 100, 100, "invalid start", isMarker: false);
        selection.DiscardPending();
        Assert.Equal(4, selection.Area);
        Assert.Empty(other.Plots);
        Assert.Throws<InvalidOperationException>(() => selection.Remove("unknown"));
        Assert.Single(selection.Plots);
        selection.Remove(first.Id);
        Assert.Equal(id, selection.Id);
        Assert.Equal(0, selection.Area);
        Assert.Throws<InvalidOperationException>(() => selection.SetEnd(new BlockPos(1, 1, 1, 0), false, Validate));
    }
}
