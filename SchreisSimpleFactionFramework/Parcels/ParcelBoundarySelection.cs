using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.MathTools;

namespace FactionFramework;

internal sealed class ParcelCornerSelection(BlockPos start, string missingEnd, string wrongDimension)
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal BlockPos Start { get; } = start.Copy();
    internal BlockPos? End { get; private set; }

    internal static void ValidateStart(BlockPos position, int dimension, int mapSizeX, int mapSizeZ, string message)
    {
        if (position.dimension != dimension || position.X < 0 || position.Z < 0
            || position.X >= mapSizeX || position.Z >= mapSizeZ)
            throw new InvalidOperationException(message);
    }

    internal void SetEnd(BlockPos position) => End = position.Copy();

    internal ParcelSubplot Bounds()
    {
        if (End == null) throw new InvalidOperationException(missingEnd);
        if (Start.dimension != End.dimension) throw new InvalidOperationException(wrongDimension);
        var bounds = ParcelSubplot.Between(Start.X, Start.Z, End.X, End.Z);
        bounds.Id = Id;
        return bounds;
    }
}

internal abstract class ParcelBoundarySelection(string missingStart, string missingEnd, string missingCorners,
    string wrongDimension)
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal List<ParcelSubplot> Plots { get; } = new();
    internal ParcelCornerSelection? Temporary { get; private set; }
    internal long Area => Plots.Aggregate(0L, (sum, plot) => checked(sum + plot.Area));

    internal static string ConfirmationPrompt(string operation, string token)
        => $"\nConfirm your current preview within 60 seconds:\n/parcel {operation} confirm"
            + $"\nOptional confirmation of this specific preview:\n/parcel {operation} confirm {token}";

    internal ParcelCornerSelection Start(BlockPos position, int dimension, int mapSizeX, int mapSizeZ, string message)
    {
        ParcelCornerSelection.ValidateStart(position, dimension, mapSizeX, mapSizeZ, message);
        Temporary = new(position, missingEnd, wrongDimension);
        return Temporary;
    }

    internal ParcelSubplot SetEnd(BlockPos position, Action<IReadOnlyList<ParcelSubplot>> validate)
    {
        var pending = Temporary ?? throw new InvalidOperationException(missingStart);
        pending.SetEnd(position);
        var bounds = pending.Bounds();
        validate(Plots.Append(bounds).ToList());
        return bounds;
    }

    internal ParcelSubplot AddPending(Action<IReadOnlyList<ParcelSubplot>> validate)
    {
        var bounds = Temporary?.Bounds() ?? throw new InvalidOperationException(missingCorners);
        validate(Plots.Append(bounds).ToList());
        Plots.Add(bounds);
        Temporary = null;
        return bounds;
    }

    internal void DiscardPending() => Temporary = null;

    internal void Remove(string subplotId)
    {
        if (Plots.RemoveAll(plot => plot.Id == subplotId) == 0)
            throw new InvalidOperationException("Unknown selected subplot ID.");
    }
}
