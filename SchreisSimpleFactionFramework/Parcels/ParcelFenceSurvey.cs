using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed record ParcelFenceCorner(BlockPos Position, bool IsParcelMarker);

internal sealed class ParcelFenceSurvey(ICoreServerAPI api)
{
    private sealed record Survey(object Workflow, string Command, bool NeedsEnd,
        System.Func<Caller, string[], ParcelFenceCorner?, FactionOperationResult> SelectCorner);

    private readonly Dictionary<string, Survey> armed = new(StringComparer.Ordinal);

    internal FactionOperationResult Toggle(IPlayer player, object workflow, string command, ParcelCornerSelection? pending,
        System.Func<Caller, string[], ParcelFenceCorner?, FactionOperationResult> selectCorner)
    {
        if (Disarm(player, workflow)) return FactionOperationResult.Success("Fence surveying turned off. Current corners were kept.");
        if (pending?.End != null)
            return FactionOperationResult.Error($"Add or discard the pending rectangle before using /parcel {command} mark.");

        bool needsEnd = pending != null;
        armed[player.PlayerUID] = new(workflow, command, needsEnd, selectCorner);
        string corner = needsEnd ? "end" : "start";
        return FactionOperationResult.Success($"Fence surveying armed. Place a Parcel Marker or wooden fence at the {corner} corner. Run /parcel {command} mark again to turn it off.");
    }

    internal bool Disarm(IPlayer player, object? workflow = null)
        => armed.TryGetValue(player.PlayerUID, out var survey) && (workflow == null || survey.Workflow == workflow)
            && armed.Remove(player.PlayerUID);

    internal void Start() => api.Event.DidPlaceBlock += OnPlaced;

    internal void Stop()
    {
        api.Event.DidPlaceBlock -= OnPlaced;
        armed.Clear();
    }

    private void OnPlaced(IServerPlayer player, int oldBlockId, BlockSelection selection, ItemStack withItemStack)
    {
        if (!armed.TryGetValue(player.PlayerUID, out var survey)) return;
        var position = selection.Position;
        var block = api.World.BlockAccessor.GetBlock(position);
        if (!IsMarker(block)) return;

        var caller = new Caller { Player = player, Type = EnumCallerType.Player };
        var result = survey.SelectCorner(caller, survey.NeedsEnd ? ["end"] : ["start"], new(position, block is BlockParcelMarker));
        if (!result.Succeeded)
        {
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message
                + $" The fence remains in place. Try another corner or turn off surveying with /parcel {survey.Command} mark."), EnumChatType.Notification);
            return;
        }

        if (survey.NeedsEnd) Disarm(player);
        else armed[player.PlayerUID] = survey with { NeedsEnd = true };
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
    }

    private static bool IsMarker(Block block) => block is BlockParcelMarker
        || (block.Code is { Domain: "game" } code && code.Path.StartsWith("woodenfence-", StringComparison.Ordinal));
}
