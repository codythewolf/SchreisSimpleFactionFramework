using System;
using System.Text.Json;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FactionFramework;

internal sealed class CofferViewInventory : InventoryGeneric
{
    internal Action<int, ItemStackMoveOperation>? Click;
    internal CofferViewInventory(ICoreClientAPI api) : base(EconomyService.CofferSlots, "cofferview", Guid.NewGuid().ToString("N"), api, null)
    { TakeLocked = PutLocked = true; foreach (var s in this) s.MaxSlotStackSize = EconomyService.CofferSlotMaximum; }
    public override object ActivateSlot(int slotId, ItemSlot sourceSlot, ref ItemStackMoveOperation op) { Click?.Invoke(slotId, op); return null!; }
    public override bool CanPlayerModify(IPlayer player, Vintagestory.API.Common.Entities.EntityPos pos) => false;
    public override ItemSlot GetAutoPullFromSlot(BlockFacing atBlockFace) => null!;
    public override ItemSlot GetAutoPushIntoSlot(BlockFacing atBlockFace, ItemSlot fromSlot) => null!;
}

// Custom click handling bypasses native drag-painting prediction. The server performs each checked transfer.
internal sealed class CofferSlotGrid : GuiElementItemSlotGrid
{
    internal CofferSlotGrid(ICoreClientAPI api, IInventory inventory, ElementBounds bounds) : base(api, inventory, _ => { }, CofferDialogLayout.Columns, null, bounds) { }
    public override void OnMouseDownOnElement(ICoreClientAPI api, MouseEvent args)
    {
        for (int i = 0; i < SlotBounds.Length; i++)
            if (SlotBounds[i].PointInside(args.X, args.Y))
            {
                SlotClick(api, renderedSlots.GetKeyAtIndex(i), args.Button,
                    api.Input.KeyboardKeyState[(int)GlKeys.ShiftLeft] || api.Input.KeyboardKeyState[(int)GlKeys.ShiftRight], false, false);
                args.Handled = true; return;
            }
    }
}

public sealed class GuiDialogCoffer : GuiDialogBlockEntity
{
    private readonly CofferViewInventory viewInventory;
    private CofferView view = new();
    public bool ServerClosing { get; set; }
    public string Session => view.Session;
    public GuiDialogCoffer(BlockPos pos, ICoreClientAPI api) : base("Currency Coffer", pos, api)
    {
        viewInventory = new(api);
        viewInventory.Click = (slot, op) => Send(new() { Action = "click", Slot = slot, Button = (int)op.MouseButton, Shift = op.ShiftDown, Wheel = op.WheelDir });
    }
    private void Send(CofferRequest request)
    {
        request.Session = view.Session; request.Revision = view.Revision;
        capi.Network.SendBlockEntityPacket(BlockEntityPosition, BlockEntityEconomyCoffer.ActionPacket, JsonSerializer.SerializeToUtf8Bytes(request));
    }
    public void Update(CofferView next)
    {
        view = next;
        for (int i = 0; i < viewInventory.Count; i++)
        {
            var slot = viewInventory[i]; slot.Itemstack = i < view.Slots.Count ? CurrencyInventoryPlan.Decode(view.Slots[i].Template, capi.World) : null;
            if (slot.Itemstack != null) slot.Itemstack.StackSize = view.Slots[i].Quantity;
            viewInventory.DirtySlots.Add(i);
        }
        if (SingleComposer != null)
        {
            SingleComposer.GetDynamicText("summary").SetNewText(view.Summary);
            SingleComposer.GetDynamicText("pages").SetNewText($"Page {view.Page + 1}/{view.Pages}");
            return;
        }
        var layout = new CofferDialogLayout();
        SingleComposer = capi.Gui.CreateCompo("factionframework-coffer", layout.Frame)
            .AddShadedDialogBG(layout.Background)
            .AddDialogTitleBar(view.Title, () => TryClose(), bounds: layout.TitleBar)
            .BeginChildElements(layout.Content)
            .AddDynamicText(view.Summary, CairoFont.WhiteSmallText(), layout.Summary, "summary")
            .AddInteractiveElement(new CofferSlotGrid(capi, viewInventory, layout.Grid), "coins")
            .AddSmallButton("Previous", () => { Send(new() { Action = "page", Page = view.Page - 1 }); return true; }, layout.Previous)
            .AddDynamicText($"Page {view.Page + 1}/{view.Pages}", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), layout.Pages, "pages")
            .AddSmallButton("Next", () => { Send(new() { Action = "page", Page = view.Page + 1 }); return true; }, layout.Next)
            .EndChildElements().Compose();
    }
    public override void OnGuiClosed()
    {
        if (!ServerClosing) RequestSessionClose();
        foreach (var slot in viewInventory) slot.Itemstack = null;
        base.OnGuiClosed();
    }

    internal void RequestSessionClose()
    {
        if (!string.IsNullOrEmpty(view.Session)) Send(new() { Action = "close" });
    }
}
