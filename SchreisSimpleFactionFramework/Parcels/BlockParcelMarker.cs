using System;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FactionFramework;

public class BlockParcelMarker : BlockFence
{
    public override void OnLoaded(ICoreAPI api)
    {
        // Match the native hitboxes for each connection shape while the marker uses the oak fence model.
        var fence = api.World.GetBlock(new AssetLocation("game", $"woodenfence-oak-{Variant["type"]}-free"));
        if (fence != null)
        {
            CollisionBoxes = fence.CollisionBoxes.Select(box => box.Clone()).ToArray();
            SelectionBoxes = fence.SelectionBoxes.Select(box => box.Clone()).ToArray();
        }
        base.OnLoaded(api);
    }

    private static bool IsLocked(IWorldAccessor world, BlockPos pos)
        => world.Side == EnumAppSide.Server
            && world.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.Parcels?.IsSurveyMarkerLocked(pos) == true;

    public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection selection, ref string failureCode)
    {
        if (world.Side != EnumAppSide.Server || ParcelMarkerItem.Read(itemstack) is not { } item)
            return base.TryPlaceBlock(world, byPlayer, itemstack, selection, ref failureCode);

        try
        {
            var parcels = world.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.Parcels
                ?? throw new InvalidOperationException("Parcel register is unavailable.");
            var caller = new Caller { Player = byPlayer, Type = EnumCallerType.Player };
            var pos = selection.Position;
            bool linked = parcels.PrepareMarkerPlacement(caller, item, pos);
            int prior = world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid).Id;
            if (!base.TryPlaceBlock(world, byPlayer, itemstack, selection, ref failureCode)) return false;
            if (!linked) return true;
            try { parcels.CompleteMarkerPlacement(caller, item, pos); }
            catch (Exception ex) when (RecoveryRequiredException.Contains(ex))
            {
                world.Logger.Error("[FactionFramework] Parcel Marker placement requires administrator review: " + ex);
                Notify(byPlayer, "Parcel Marker placement requires administrator review.");
            }
            catch
            {
                world.BlockAccessor.SetBlock(prior, pos, BlockLayersAccess.Solid);
                world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
                throw;
            }
            return true;
        }
        catch (Exception ex)
        {
            Notify(byPlayer, ex.Message);
            return false;
        }
    }

    private static void Notify(IPlayer player, string message)
    {
        if (player is IServerPlayer server)
            server.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(message), EnumChatType.CommandError);
    }

    public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
    {
        string original = base.GetPlacedBlockInfo(world, pos, forPlayer);
        var mod = world.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var view = world.Side == EnumAppSide.Client ? mod?.ParcelMarkerClient?.Read(pos) : mod?.Parcels?.InspectMarker(pos);
        return string.IsNullOrEmpty(original) ? view?.Tooltip() ?? "Checking marker link…"
            : original.TrimEnd() + "\n" + (view?.Tooltip() ?? "Checking marker link…");
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        var stack = inSlot.Itemstack;
        if (stack == null || ParcelMarkerItem.Read(stack) is not { Valid: true } item)
        {
            dsc.AppendLine("Unlinked · Use while surveying with /parcel claim mark or /parcel expand mark.");
            return;
        }

        var mod = world.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var view = world.Side == EnumAppSide.Client ? mod?.ParcelMarkerClient?.Read(item) : mod?.Parcels?.InspectMarker(item);
        if (view != null) dsc.AppendLine(view.Tooltip());
        else
        {
            var (name, number) = ParcelMarkerItem.Snapshot(stack);
            dsc.AppendLine("Relocation item · Checking marker link…");
            dsc.AppendLine(ParcelMarkerView.Details(name, number, item.End));
        }
    }

    public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
    {
        if (!IsLocked(world, pos)) base.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier);
    }

    public override void OnBlockExploded(IWorldAccessor world, BlockPos pos, BlockPos explosionCenter,
        EnumBlastType blastType, string ignitedByPlayerUid)
    {
        if (!IsLocked(world, pos)) base.OnBlockExploded(world, pos, explosionCenter, blastType, ignitedByPlayerUid);
    }
}
