using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class ParcelBoundaryHighlight(ICoreServerAPI api)
{
    // Shared by both parcel workflows, outside the game's reserved highlight slots.
    internal const int Slot = 0x535346;
    internal const int RegisteredSlot = Slot + 1;
    private static readonly int PreviewColor = ColorUtil.ToRgba(64, 148, 210, 246);
    private static readonly int RegisteredColor = ColorUtil.ToRgba(64, 246, 188, 92);
    private readonly Dictionary<string, (IPlayer Player, object Workflow)> visible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RegisteredHighlight> registered = new(StringComparer.Ordinal);

    private sealed record RegisteredHighlight(IServerPlayer Player, string ParcelId, IReadOnlyList<ParcelSubplot> Subplots, int Bottom);

    internal void Show(IPlayer player, object workflow, ParcelCornerSelection corners, ParcelSubplot bounds)
    {
        int worldHeight = api.WorldManager.MapSizeY;
        var end = corners.End!;
        int bottom = Math.Clamp(Math.Min(corners.Start.Y, end.Y), 0, worldHeight - 1);
        int top = (int)Math.Clamp((long)Math.Max(corners.Start.Y, end.Y) + 2, bottom + 1L, worldHeight);
        int dimension = corners.Start.dimension;
        List<BlockPos> box = new(2);
        AddBox(box, bounds, bottom, top, dimension);
        if (Send(player, Slot, box, [PreviewColor], EnumHighlightShape.Cube)) visible[player.PlayerUID] = (player, workflow);
    }

    internal void Clear(IPlayer player, object? workflow = null)
    {
        if (!visible.TryGetValue(player.PlayerUID, out var preview)
            || preview.Player != player || (workflow != null && preview.Workflow != workflow))
            return;
        visible.Remove(player.PlayerUID);
        Send(player, Slot, [], [], EnumHighlightShape.Cube);
    }

    internal void Forget(IServerPlayer player)
    {
        if (visible.TryGetValue(player.PlayerUID, out var preview) && preview.Player == player)
            visible.Remove(player.PlayerUID);
    }

    internal void ClearWorkflow(object workflow)
    {
        foreach (var preview in visible.Values.Where(p => p.Workflow == workflow).ToArray())
            Clear(preview.Player, workflow);
    }

    internal bool HideRegistered(IServerPlayer player)
    {
        if (!registered.TryGetValue(player.PlayerUID, out var current) || current.Player != player) return false;
        if (!Send(player, RegisteredSlot, [], [], EnumHighlightShape.Cubes))
            throw new InvalidOperationException("Could not hide parcel boundaries.");
        registered.Remove(player.PlayerUID);
        return true;
    }

    internal string ToggleRegistered(IServerPlayer player, ParcelRecord parcel, BlockPos position)
    {
        if (registered.TryGetValue(player.PlayerUID, out var current) && current.ParcelId == parcel.Id && HideRegistered(player))
            return "Parcel boundaries hidden.";
        if (parcel.IsDraft) throw new InvalidOperationException("This parcel is a draft and has no registered boundaries.");
        if (position.dimension != parcel.DimensionId) throw new InvalidOperationException("You must be in the parcel's dimension to show its boundaries.");
        if (!ShowRegistered(player, parcel, BoundaryBottom(position)))
            throw new InvalidOperationException("Could not show parcel boundaries.");
        return $"Showing boundaries for '{parcel.Name}'. Run /parcel bounds again to hide them.";
    }

    internal void RefreshRegistered(System.Func<string, ParcelRecord?> readParcel)
    {
        if (registered.Count == 0) return;
        foreach (var current in registered.Values.ToArray())
        {
            var player = current.Player;
            if (player.ConnectionState != EnumClientState.Playing)
            {
                ForgetRegistered(player);
                continue;
            }

            var parcel = readParcel(current.ParcelId);
            var position = player.Entity.Pos.AsBlockPos;
            if (parcel == null || parcel.IsDraft || parcel.DimensionId != position.dimension)
            {
                if (Send(player, RegisteredSlot, [], [], EnumHighlightShape.Cubes)) ForgetRegistered(player);
                continue;
            }

            int bottom = BoundaryBottom(position);
            if (current.Bottom != bottom || !SameBounds(current.Subplots, parcel.Subplots))
                ShowRegistered(player, parcel, bottom);
            else if (!ReferenceEquals(current.Subplots, parcel.Subplots))
                registered[player.PlayerUID] = current with { Subplots = parcel.Subplots };
        }
    }

    internal void ForgetRegistered(IServerPlayer player)
    {
        if (registered.TryGetValue(player.PlayerUID, out var current) && current.Player == player)
            registered.Remove(player.PlayerUID);
    }

    internal void ClearRegistered()
    {
        foreach (var current in registered.Values)
            Send(current.Player, RegisteredSlot, [], [], EnumHighlightShape.Cubes);
        registered.Clear();
    }

    private int BoundaryBottom(BlockPos position) => Math.Clamp(position.Y, 0, api.WorldManager.MapSizeY - 1);

    private bool ShowRegistered(IServerPlayer player, ParcelRecord parcel, int bottom)
    {
        int top = (int)Math.Min(bottom + 2L, api.WorldManager.MapSizeY);
        List<BlockPos> boxes = new(parcel.Subplots.Count * 2);
        foreach (var subplot in parcel.Subplots)
            AddBox(boxes, subplot, bottom, top, parcel.DimensionId);
        if (!Send(player, RegisteredSlot, boxes, [RegisteredColor], EnumHighlightShape.Cubes)) return false;
        registered[player.PlayerUID] = new(player, parcel.Id, parcel.Subplots, bottom);
        return true;
    }

    private static void AddBox(List<BlockPos> blocks, ParcelSubplot bounds, int bottom, int top, int dimension)
    {
        // Native highlights use exclusive upper edges. Parcel coordinates include both surveyed blocks.
        blocks.Add(new(bounds.MinX, bottom, bounds.MinZ, dimension));
        blocks.Add(new(bounds.MaxX + 1, top, bounds.MaxZ + 1, dimension));
    }

    private static bool SameBounds(IReadOnlyList<ParcelSubplot> left, IReadOnlyList<ParcelSubplot> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.MinX != b.MinX || a.MaxX != b.MaxX || a.MinZ != b.MinZ || a.MaxZ != b.MaxZ) return false;
        }
        return true;
    }

    private bool Send(IPlayer player, int slot, List<BlockPos> blocks, List<int> colors, EnumHighlightShape shape)
    {
        if (player is not IServerPlayer { ConnectionState: EnumClientState.Playing }) return false;
        try
        {
            api.World.HighlightBlocks(player, slot, blocks, colors, EnumHighlightBlocksMode.Absolute, shape);
            return true;
        }
        catch (Exception exception)
        {
            api.Logger.Warning("[FactionFramework] Could not send parcel boundary highlight: {0}", exception.Message);
            return false;
        }
    }
}
