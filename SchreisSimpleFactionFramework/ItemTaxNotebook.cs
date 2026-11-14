using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace FactionFramework;

public sealed class ItemTaxNotebook : Item
{
    public override string GetHeldItemName(ItemStack stack)
        => stack.Attributes.GetString(ParcelTaxNotebookService.LabelAttribute) is { Length: > 0 and <= 128 } label
            ? NativeChatText.Escape(label) : base.GetHeldItemName(stack);

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
        EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
    {
        handling = EnumHandHandling.PreventDefault;
        if (firstEvent && byEntity.World.Api is ICoreClientAPI client)
            client.ModLoader.GetModSystem<FactionFrameworkModSystem>().TaxNotebookReader?.Open();
    }
}

internal sealed class TaxNotebookReader : System.IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly IClientNetworkChannel channel;
    private GuiDialogReadonlyBook? dialog;

    internal TaxNotebookReader(ICoreClientAPI api)
    {
        this.api = api;
        channel = api.Network.RegisterChannel(ParcelTaxNotebookService.ChannelName)
            .RegisterMessageType<TaxNotebookOpenRequest>().RegisterMessageType<TaxNotebookPage>();
        channel.SetMessageHandler<TaxNotebookPage>(Show);
    }

    internal void Open()
    {
        if (channel.Connected) channel.SendPacket(new TaxNotebookOpenRequest { Page = 1 });
    }

    private void Show(TaxNotebookPage page)
    {
        var player = api.World.Player;
        if (player == null || ParcelTaxNotebookService.HeldId(player) != page.NotebookId) return;
        var held = player.InventoryManager.ActiveHotbarSlot?.Itemstack;
        if (held == null) return;
        var display = held.Clone();
        display.Attributes.SetString("title", NativeChatText.Escape(page.Title));
        display.Attributes.SetString("text", NativeChatText.Escape(page.Text));
        Dispose();
        dialog = new GuiDialogReadonlyBook(display, api, null);
        dialog.TryOpen();
    }

    public void Dispose()
    {
        dialog?.TryClose();
        dialog?.Dispose();
        dialog = null;
    }
}
