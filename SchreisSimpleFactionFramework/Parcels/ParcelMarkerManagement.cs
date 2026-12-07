using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FactionFramework;

internal enum ParcelMarkerEnd { Start, End }

internal sealed record ParcelMarkerItem(string SubplotId, ParcelMarkerEnd End, string Token)
{
    private const string Prefix = "ssffParcelMarker";

    internal static ParcelMarkerItem? Read(ItemStack? stack)
    {
        if (stack?.Block is not BlockParcelMarker) return null;
        var attrs = stack.Attributes;
        string? token = attrs.GetString(Prefix + "Token");
        if (token == null) return null;
        return new(attrs.GetString(Prefix + "Subplot", ""), (ParcelMarkerEnd)attrs.GetInt(Prefix + "End"), token);
    }

    internal void Write(ItemStack stack, string parcelName, int subplotNumber)
    {
        stack.Attributes.SetString(Prefix + "Subplot", SubplotId);
        stack.Attributes.SetInt(Prefix + "End", (int)End);
        stack.Attributes.SetString(Prefix + "Token", Token);
        stack.Attributes.SetString(Prefix + "ParcelName", parcelName);
        stack.Attributes.SetInt(Prefix + "Number", subplotNumber);
    }

    internal static (string Name, int Number) Snapshot(ItemStack stack)
        => (stack.Attributes.GetString(Prefix + "ParcelName", ""), stack.Attributes.GetInt(Prefix + "Number"));

    internal bool Valid => Guid.TryParseExact(SubplotId, "N", out _) && Guid.TryParseExact(Token, "N", out _) && Enum.IsDefined(End);
}

public sealed partial class ParcelService
{
    private sealed record MarkerTarget(ParcelRecord Parcel, ParcelSubplot Plot, ParcelMarkerEnd End)
    {
        internal ParcelMarkerCorner? Corner => End == ParcelMarkerEnd.Start ? Plot.StartMarker : Plot.EndMarker;
        internal ParcelMarkerCorner? Opposite => End == ParcelMarkerEnd.Start ? Plot.EndMarker : Plot.StartMarker;
        internal int Number => Parcel.SubplotNumber(Plot.Id);
    }

    private MarkerTarget? MarkerAt(BlockPos pos)
    {
        var parcel = ReadParcelAt(pos.dimension, pos.X, pos.Z);
        if (parcel == null) return null;
        foreach (var plot in parcel.Subplots)
        {
            if (plot.StartMarker?.Matches(pos) == true) return new(parcel, plot, ParcelMarkerEnd.Start);
            if (plot.EndMarker?.Matches(pos) == true) return new(parcel, plot, ParcelMarkerEnd.End);
        }
        return null;
    }

    private MarkerTarget? PendingMarker(ParcelMarkerItem item)
    {
        if (!item.Valid) return null;
        foreach (var parcel in data.Parcels)
        foreach (var plot in parcel.Subplots)
        {
            if (plot.Id != item.SubplotId) continue;
            var target = new MarkerTarget(parcel, plot, item.End);
            if (target.Corner?.RelocationId == item.Token) return target;
        }
        return null;
    }

    internal FactionOperationResult MarkerCommand(Caller caller, string[] args)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("This command requires an in-game player.");
            RequireLoaded();
            switch (args)
            {
                case ["link", var parcel, var subplot, var corner]:
                    return LinkMarker(caller, MarkerTargetFor(caller, parcel, subplot, corner), LookedAtMarker(player));
                case ["lift"]:
                    var pos = LookedAtMarker(player);
                    var target = MarkerAt(pos) ?? throw new InvalidOperationException("That Parcel Marker is unlinked.");
                    AuthorizeMarker(caller, target.Parcel);
                    if (target.Corner!.RelocationId != null) throw new InvalidOperationException("This corner is awaiting replacement. Use /parcel marker replace.");
                    return IssueMarker(caller, player, target, lift: true);
                case ["replace", var parcel, var subplot, var corner]:
                    var missing = MarkerTargetFor(caller, parcel, subplot, corner);
                    var link = missing.Corner ?? throw new InvalidOperationException("That corner has no marker link. Use /parcel marker link.");
                    var p = link.Position(missing.Parcel.DimensionId);
                    var blocks = api.World.BlockAccessor;
                    if (link.RelocationId == null && (blocks.GetChunkAtBlockPos(p) == null || blocks.GetBlock(p) is BlockParcelMarker))
                        throw new InvalidOperationException("To replace a missing locked marker, load its location and verify it is gone. Use /parcel marker lift if it still exists.");
                    return IssueMarker(caller, player, missing, lift: false);
                default:
                    throw new InvalidOperationException("Use /parcel marker link <parcel> <subplot> <start|end>, /parcel marker lift, or /parcel marker replace <parcel> <subplot> <start|end>.");
            }
        }
        catch (Exception ex) { return MutationFailure("Parcel Marker operation rejected", ex); }
    }

    private void AuthorizeMarker(Caller caller, ParcelRecord parcel)
    {
        RequireManagement(caller, parcel, ParcelManagementPermission.ManageParcelMarkers);
        RequireEditable(parcel.Id);
    }

    private MarkerTarget MarkerTargetFor(Caller caller, string parcelRef, string subplotRef, string cornerRef)
    {
        string reference = ResolveReference(caller, parcelRef);
        var parcel = ReadParcel(reference) ?? throw new InvalidOperationException("Unknown parcel name or ID.");
        AuthorizeMarker(caller, parcel);
        var plot = parcel.ResolveSubplot(subplotRef, allowBareNumber: true);
        var end = cornerRef.ToLowerInvariant() switch
        {
            "start" => ParcelMarkerEnd.Start,
            "end" => ParcelMarkerEnd.End,
            _ => throw new InvalidOperationException("Choose start or end for the subplot corner.")
        };
        return new(parcel, plot, end);
    }

    private BlockPos LookedAtMarker(IPlayer player)
    {
        var pos = player.CurrentBlockSelection?.Position;
        if (pos == null || !IsMarkerInReach(player, pos) || api.World.BlockAccessor.GetBlock(pos) is not BlockParcelMarker)
            throw new InvalidOperationException("Look at a nearby placed Parcel Marker.");
        return pos.Copy();
    }

    internal static bool IsMarkerInReach(IPlayer player, BlockPos pos)
    {
        var playerPos = player.Entity.Pos;
        if (pos.dimension != playerPos.Dimension) return false;
        const double reach = 10;
        double dx = pos.X + .5 - playerPos.X, dy = pos.Y + .5 - playerPos.Y, dz = pos.Z + .5 - playerPos.Z;
        return dx * dx + dy * dy + dz * dz <= reach * reach;
    }

    private FactionOperationResult LinkMarker(Caller caller, MarkerTarget target, BlockPos pos)
    {
        if (target.Corner != null) throw new InvalidOperationException("That corner already has a marker link. Use lift or replace.");
        if (MarkerAt(pos) != null) throw new InvalidOperationException("That marker already belongs to a subplot corner.");
        var plot = target.Plot;
        var opposite = target.Opposite;
        int x = opposite == null ? (target.End == ParcelMarkerEnd.Start ? plot.MinX : plot.MaxX)
            : (opposite.X == plot.MinX ? plot.MaxX : plot.MinX);
        int z = opposite == null ? (target.End == ParcelMarkerEnd.Start ? plot.MinZ : plot.MaxZ)
            : (opposite.Z == plot.MinZ ? plot.MaxZ : plot.MinZ);
        if (pos.dimension != target.Parcel.DimensionId || pos.X != x || pos.Z != z)
            throw new InvalidOperationException("Place the marker at the selected subplot corner's X/Z. Use /parcel info to see the bounds.");
        StoreMarker(caller, target, new(pos.X, pos.Y, pos.Z), "linked");
        return FactionOperationResult.Success($"Parcel Marker linked and locked to '{target.Parcel.Name}', subplot {ParcelSubplotAliases.Format(target.Number)} {target.End.ToString().ToLowerInvariant()} corner.");
    }

    private FactionOperationResult IssueMarker(Caller caller, IPlayer player, MarkerTarget target, bool lift)
    {
        var block = api.World.GetBlock(new AssetLocation("schreissimplefactionframework:parcelmarker-ew-free"))
            ?? throw new InvalidOperationException("Parcel Marker block is unavailable.");
        string token = Guid.NewGuid().ToString("N");
        var linked = new ItemStack(block);
        new ParcelMarkerItem(target.Plot.Id, target.End, token).Write(linked, target.Parcel.Name, target.Number);
        var corner = target.Corner!;
        StoreMarker(caller, target, corner with { RelocationId = token }, lift ? "lifted" : "replacement issued");
        if (lift)
        {
            var p = corner.Position(target.Parcel.DimensionId);
            api.World.BlockAccessor.SetBlock(0, p, BlockLayersAccess.Solid);
            api.World.BlockAccessor.TriggerNeighbourBlockUpdate(p);
        }
        if (!player.InventoryManager.TryGiveItemstack(linked, slotNotifyEffect: true) && linked.StackSize > 0)
            api.World.SpawnItemEntity(linked, player.Entity.Pos.XYZ);
        return FactionOperationResult.Success(lift
            ? "Parcel Marker lifted. Place it at a new height on the same X/Z corner."
            : "Replacement Parcel Marker issued. Any earlier relocation item for this corner is now unlinked.");
    }

    internal bool PrepareMarkerPlacement(Caller caller, ParcelMarkerItem item, BlockPos pos)
    {
        RequireLoaded();
        var target = PendingMarker(item);
        if (target == null) return false;
        AuthorizeMarker(caller, target.Parcel);
        var corner = target.Corner!;
        if (pos.dimension != target.Parcel.DimensionId || pos.X != corner.X || pos.Z != corner.Z)
            throw new InvalidOperationException("A linked Parcel Marker must be placed on its original X/Z corner.");
        var opposite = target.Opposite;
        if (opposite?.Matches(pos) == true) throw new InvalidOperationException("That position belongs to the opposite marker.");
        return true;
    }

    internal void CompleteMarkerPlacement(Caller caller, ParcelMarkerItem item, BlockPos pos)
    {
        if (!PrepareMarkerPlacement(caller, item, pos)) throw new InvalidOperationException("Marker relocation changed during placement. Try again.");
        if (api.World.BlockAccessor.GetBlock(pos) is not BlockParcelMarker)
            throw new InvalidOperationException("Parcel Marker placement could not be verified.");
        var target = PendingMarker(item)!;
        StoreMarker(caller, target, new(pos.X, pos.Y, pos.Z), "relocated");
    }

    private void StoreMarker(Caller caller, MarkerTarget target, ParcelMarkerCorner corner, string operation)
    {
        var candidate = Copy(data);
        var plot = candidate.Parcels.Single(p => p.Id == target.Parcel.Id).Subplots.Single(p => p.Id == target.Plot.Id);
        if (target.End == ParcelMarkerEnd.Start) plot.StartMarker = corner;
        else plot.EndMarker = corner;
        Store(candidate);
        data = candidate;
        api.Logger.Audit($"[FactionFramework] Parcel Marker {operation}: parcel={target.Parcel.Id}; subplot={target.Plot.Id}; corner={target.End}; actor={caller.Player?.PlayerUID}; position={corner.X}/{corner.Y}/{corner.Z}.");
    }

    internal ParcelMarkerView InspectMarker(BlockPos pos)
    {
        if (!IsApiReadable) return new() { Status = ParcelMarkerStatus.Unavailable };
        return MarkerView(MarkerAt(pos));
    }

    internal ParcelMarkerView InspectMarker(ParcelMarkerItem item) => !IsApiReadable
        ? new() { Status = ParcelMarkerStatus.Unavailable } : MarkerView(PendingMarker(item));

    private static ParcelMarkerView MarkerView(MarkerTarget? target) => target == null ? new() : new()
    {
        Status = target.Corner?.RelocationId == null ? ParcelMarkerStatus.Locked : ParcelMarkerStatus.AwaitingReplacement,
        Name = target.Parcel.Name, Subplot = target.Number, End = target.End
    };
}
