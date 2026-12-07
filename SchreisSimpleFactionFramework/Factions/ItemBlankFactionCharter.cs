using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace FactionFramework;

public sealed class ItemBlankFactionCharter : Item
{
    internal const string ItemCode = "schreissimplefactionframework:blankcharter";
    internal const string TypeAttribute = "schreissimplefactions:typeid";

    internal static string? ReadType(ItemStack? stack)
        => stack?.Item is ItemBlankFactionCharter
            && stack.Attributes.GetString(TypeAttribute) is { Length: > 0 and <= 32 } typeId ? typeId : null;

    internal static ItemSlot? HeldSlot(IPlayer? player)
        => player?.InventoryManager.ActiveHotbarSlot is { Itemstack: { StackSize: 1, Item: ItemBlankFactionCharter } } slot
            && slot.CanTake() ? slot : null;

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        dsc.AppendLine(ReadType(inSlot.Itemstack) is { } typeId
            ? Lang.Get("schreissimplefactionframework:blank-charter-tooltip-type", NativeChatText.Escape(typeId))
            : Lang.Get("schreissimplefactionframework:blank-charter-tooltip-unassigned"));
    }

    public override bool MatchesForCrafting(ItemStack inputStack, IRecipeBase recipe, IRecipeIngredient ingredient)
        => ReadType(inputStack) != null && base.MatchesForCrafting(inputStack, recipe, ingredient);

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
        EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
    {
        handling = EnumHandHandling.PreventDefault;
        if (firstEvent && byEntity.World.Api is ICoreClientAPI client
            && ReferenceEquals(slot, HeldSlot(client.World.Player)))
            client.ModLoader.GetModSystem<FactionFrameworkModSystem>().BlankCharterClient?.Open();
    }
}
