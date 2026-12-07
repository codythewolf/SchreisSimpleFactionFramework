using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed record ParcelMarkerCorner(int X, int Y, int Z,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelocationId = null)
{
    internal bool Matches(BlockPos pos) => pos.X == X && pos.Y == Y && pos.Z == Z;
    internal BlockPos Position(int dimension) => new(X, Y, Z, dimension);
}

public sealed partial class ParcelService
{
    internal void ValidateWildernessSelection(int dimension, IReadOnlyList<ParcelSubplot> plots)
    {
        ValidateSelection(dimension, plots);
        ValidateSurveyMarkers(dimension, plots);
    }

    private void ValidateSurveyMarkers(int dimension, IReadOnlyList<ParcelSubplot> plots)
    {
        var blocks = api.World.BlockAccessor;
        foreach (var plot in plots)
        {
            Validate(plot.StartMarker);
            Validate(plot.EndMarker);
        }

        void Validate(ParcelMarkerCorner? marker)
        {
            if (marker == null) return;
            if (marker.Y >= api.WorldManager.MapSizeY)
                throw new InvalidOperationException("A Parcel Marker is outside the world height.");
            var pos = marker.Position(dimension);
            // A remote corner may be outside the surveyor's loaded chunks. The registered position still identifies the marker there.
            if (blocks.GetChunkAtBlockPos(pos) != null && blocks.GetBlock(pos) is not BlockParcelMarker)
                throw new InvalidOperationException("A surveyed Parcel Marker is missing. Replace it at the original position or survey that rectangle again.");
        }
    }

    internal bool IsSurveyMarkerLocked(BlockPos pos)
    {
        if (!IsApiReadable) return true;
        return MarkerAt(pos)?.Corner is { RelocationId: null };
    }

    internal bool CanModifySurveyMarker(IServerPlayer player, BlockSelection selection, out string claimant)
    {
        var pos = selection.Position;
        if (api.World.BlockAccessor.GetBlock(pos) is BlockParcelMarker && IsSurveyMarkerLocked(pos))
        {
            claimant = "custommessage-schreissimplefactionframework:parcel-marker-locked";
            return false;
        }
        claimant = "";
        return true;
    }
}
