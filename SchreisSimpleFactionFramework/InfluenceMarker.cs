using System;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FactionFramework;

public sealed record InfluenceMarker(int Dimension, int MarkerX, int MarkerY, int MarkerZ, string MarkerCode, int X, int Y, int Z, string SupportCode)
{
    public static InfluenceMarker Resolve(ICoreServerAPI api, IPlayer player, InfluenceSettings settings)
    {
        var selection = player.CurrentBlockSelection ?? throw new InvalidOperationException("Look at a placed sign or plaque.");
        var pos = selection.Position.Copy();
        if (pos.dimension != 0) throw new InvalidOperationException("SoIs currently support the main world only.");
        var range = typeof(IPlayer).GetMethod("IsInInteractionRangeOf", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(BlockPos), typeof(float) }, null);
        if (range == null || range.Invoke(player, new object[] { pos, 0f }) is not true) throw new InvalidOperationException("Marker is outside interaction range or native range verification is unavailable.");
        var marker = api.World.BlockAccessor.GetBlock(pos);
        if (marker is not BlockSign || !settings.MarkerFamilies.Any(f => marker.Code.Domain == f.Split(':')[0] && marker.FirstCodePart() == f.Split(':')[1]))
            throw new InvalidOperationException("The selected block is not a permitted sign/plaque family.");
        string? attachment = marker.Variant["attachment"];
        BlockFacing supportDirection = attachment == "ground" ? BlockFacing.DOWN
            : attachment == "wall" ? BlockFacing.FromCode(marker.Variant["side"]) ?? throw new InvalidOperationException("Unknown marker attachment direction.")
            : throw new InvalidOperationException("Unsupported marker attachment.");
        // Native BlockSign.TryPlaceBlock stores wall side as the direction back to its support.
        var supportPos = pos.AddCopy(supportDirection);
        var support = api.World.BlockAccessor.GetBlock(supportPos);
        if (support.BlockId == 0 || !support.CanAttachBlockAt(api.World.BlockAccessor, marker, supportPos, supportDirection.Opposite)
            && support.GetAttributes(api.World.BlockAccessor, supportPos)?.IsTrue("partialAttachable") != true)
            throw new InvalidOperationException("The marker no longer has a valid supporting block.");
        if (!api.World.Claims.TryAccess(player, pos, EnumBlockAccessFlags.Use) || !api.World.Claims.TryAccess(player, supportPos, EnumBlockAccessFlags.Use))
            throw new InvalidOperationException("Native land protection denies marker registration.");
        return new(pos.dimension, pos.X, pos.Y, pos.Z, marker.Code.ToString(), supportPos.X, supportPos.Y, supportPos.Z, support.Code.ToString());
    }
}
