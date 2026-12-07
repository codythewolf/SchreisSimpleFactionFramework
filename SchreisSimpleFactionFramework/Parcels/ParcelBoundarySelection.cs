using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.MathTools;

namespace FactionFramework;

internal sealed class ParcelCornerSelection(string id, BlockPos start, string missingEnd, string wrongDimension, bool startIsMarker = false)
{
    internal string Id { get; } = id;
    internal string Alias => SubplotAlias(Id);
    internal BlockPos Start { get; } = start.Copy();
    internal BlockPos? End { get; private set; }
    private bool endIsMarker;

    internal static string SubplotAlias(string id) => RecordAlias.Format(RecordAlias.TemporarySubplot, id);

    internal static void ValidateStart(BlockPos position, int dimension, int mapSizeX, int mapSizeZ, string message)
    {
        if (position.dimension != dimension || position.X < 0 || position.Z < 0
            || position.X >= mapSizeX || position.Z >= mapSizeZ)
            throw new InvalidOperationException(message);
    }

    internal void SetEnd(BlockPos position, bool isMarker = false)
    {
        End = position.Copy();
        endIsMarker = isMarker;
    }

    internal ParcelSubplot Bounds()
    {
        if (End == null) throw new InvalidOperationException(missingEnd);
        if (Start.dimension != End.dimension) throw new InvalidOperationException(wrongDimension);
        var bounds = ParcelSubplot.Between(Start.X, Start.Z, End.X, End.Z);
        bounds.Id = Id;
        if (startIsMarker) bounds.StartMarker = new(Start.X, Start.Y, Start.Z);
        if (endIsMarker) bounds.EndMarker = new(End.X, End.Y, End.Z);
        return bounds;
    }
}

internal abstract class ParcelBoundarySelection(Func<string, string> newBoundaryId, string missingStart, string missingEnd, string missingCorners,
    string wrongDimension)
{
    internal string Id { get; } = newBoundaryId(RecordAlias.LandSelection);
    internal string Alias => RecordAlias.Format(RecordAlias.LandSelection, Id);
    internal List<ParcelSubplot> Plots { get; } = new();
    internal ParcelCornerSelection? Temporary { get; private set; }
    internal long Area => Plots.Aggregate(0L, (sum, plot) => checked(sum + plot.Area));

    internal static string ConfirmationPrompt(string operation, string token)
        => $"\nConfirm your current preview within 60 seconds:\n/parcel {operation} confirm"
            + $"\nOptional confirmation of this specific preview:\n/parcel {operation} confirm {token}";

    internal ParcelCornerSelection Start(BlockPos position, int dimension, int mapSizeX, int mapSizeZ, string message, bool isMarker)
    {
        ParcelCornerSelection.ValidateStart(position, dimension, mapSizeX, mapSizeZ, message);
        Temporary = new(newBoundaryId(RecordAlias.TemporarySubplot), position, missingEnd, wrongDimension, isMarker);
        return Temporary;
    }

    internal ParcelSubplot SetEnd(BlockPos position, bool isMarker, Action<IReadOnlyList<ParcelSubplot>> validate)
    {
        var pending = Temporary ?? throw new InvalidOperationException(missingStart);
        pending.SetEnd(position, isMarker);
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

    internal void Remove(string reference)
    {
        string subplotId = RecordAlias.Resolve(RecordAlias.TemporarySubplot, reference, Plots.Select(plot => plot.Id));
        if (Plots.RemoveAll(plot => plot.Id == subplotId) == 0)
            throw new InvalidOperationException("Unknown or expired selected subplot alias or ID.");
    }

    internal static T? Find<T>(IReadOnlyDictionary<string, T> selections, string callerUid, string reference) where T : ParcelBoundarySelection
    {
        if (reference == "@selection") return selections.GetValueOrDefault(callerUid);
        const string fullPrefix = "selection:";
        if (reference.StartsWith(fullPrefix, StringComparison.Ordinal)) reference = reference[fullPrefix.Length..];
        string id = RecordAlias.Resolve(RecordAlias.LandSelection, reference, selections.Values.Select(selection => selection.Id));
        return selections.Values.FirstOrDefault(selection => selection.Id == id);
    }
}
