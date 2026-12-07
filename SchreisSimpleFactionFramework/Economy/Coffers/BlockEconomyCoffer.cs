using System;
using System.Text;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Client;
using Vintagestory.GameContent;

namespace FactionFramework;

public sealed class BlockEconomyCoffer : Block
{
    private static ICofferBackend Economy(IWorldAccessor world) => CofferBackends.Require(world);
    public override bool DoPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ItemStack byItemStack)
    {
        string id = byItemStack.Attributes.GetString(EconomyService.CofferAttribute, "");
        if (world.Side == EnumAppSide.Client) return base.DoPlaceBlock(world, byPlayer, blockSel, byItemStack);
        try
        {
            var economy = Economy(world); economy.CanPlace(byPlayer, id, blockSel.Position);
            if (!base.DoPlaceBlock(world, byPlayer, blockSel, byItemStack)) return false;
            try
            {
                var be = world.BlockAccessor.GetBlockEntity(blockSel.Position) as BlockEntityEconomyCoffer ?? throw new InvalidOperationException("Coffer block entity was not created.");
                be.SetAssignment(id); economy.Place(byPlayer, id, blockSel.Position); return true;
            }
            catch { world.BlockAccessor.SetBlock(0, blockSel.Position); throw; }
        }
        catch (Exception ex) { if (byPlayer is Vintagestory.API.Server.IServerPlayer p) p.SendMessage(0, NativeChatText.Escape(ex.Message), EnumChatType.CommandError); return false; }
    }
    public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
    {
        if (world.Api is ICoreClientAPI capi) capi.Network.SendBlockEntityPacket(blockSel.Position, BlockEntityEconomyCoffer.ActionPacket, JsonSerializer.SerializeToUtf8Bytes(new CofferRequest { Action = "open" }));
        return true;
    }
    public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
    {
        if (world.Side == EnumAppSide.Client) return;
        var be = world.BlockAccessor.GetBlockEntity(pos) as BlockEntityEconomyCoffer; string id = be?.CofferId ?? "";
        if (byPlayer == null) { base.OnBlockBroken(world, pos, byPlayer!, dropQuantityMultiplier); return; }
        try
        {
            var economy = Economy(world); economy.CanBreak(byPlayer, id, pos);
            if (!string.IsNullOrEmpty(id) && !economy.RecoverableAssignment(id, pos)) id = "";
            if (string.IsNullOrEmpty(id)) { base.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier); return; }
            economy.Unplaced(id, pos);
            var stack = new ItemStack(this, 1); stack.Attributes.SetString(EconomyService.CofferAttribute, id);
            world.BlockAccessor.SetBlock(0, pos); world.SpawnItemEntity(stack, new Vec3d(pos.X + .5, pos.Y + .25, pos.Z + .5));
        }
        catch (Exception ex) { if (byPlayer is Vintagestory.API.Server.IServerPlayer p) p.SendMessage(0, NativeChatText.Escape(ex.Message), EnumChatType.CommandError); }
    }
    public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) => new(this, 1);
}

// Deliberately not IBlockEntityContainer: there is no persistent/automatable coin inventory here.
public sealed class BlockEntityEconomyCoffer : BlockEntity
{
    public const int ActionPacket = 24051, ViewPacket = 24052;
    private const string LidAnimation = "lidopen";
    private const string LidOpenAttribute = "lidOpen";
    public string CofferId { get; private set; } = "";
    private GuiDialogCoffer? dialog;
    private bool lidOpen;

    internal static void SetLidOpen(IWorldAccessor world, BlockPos pos, bool open)
    {
        if (world.BlockAccessor.GetBlockEntity(pos) is not BlockEntityEconomyCoffer coffer || coffer.lidOpen == open) return;
        coffer.lidOpen = open;
        coffer.MarkDirty();
    }

    public override void Initialize(ICoreAPI api)
    {
        base.Initialize(api);
        if (api.Side == EnumAppSide.Client && lidOpen) UpdateLidAnimation();
    }

    private void UpdateLidAnimation()
    {
        var animation = GetBehavior<BEBehaviorAnimatable>()?.animUtil;
        if (animation == null) return;
        if (!lidOpen)
        {
            animation.StopAnimation(LidAnimation);
            return;
        }

        if (animation.animator == null) animation.InitializeAnimator(Block.Code.ToString());
        if (!animation.activeAnimationsByAnimCode.ContainsKey(LidAnimation))
            animation.StartAnimation(new AnimationMetaData { Animation = LidAnimation, Code = LidAnimation });
    }

    internal void SetAssignment(string id) { CofferId = id; MarkDirty(true); }
    public override void OnBlockPlaced(ItemStack byItemStack)
    { base.OnBlockPlaced(byItemStack); CofferId = byItemStack?.Attributes.GetString(EconomyService.CofferAttribute, "") ?? ""; MarkDirty(true); }
    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        tree.SetString("cofferId", CofferId);
        tree.SetBool(LidOpenAttribute, lidOpen);
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor world)
    {
        base.FromTreeAttributes(tree, world);
        CofferId = tree.GetString("cofferId", "");
        // The server starts with no live session when a block entity is loaded from the save.
        if (world.Side != EnumAppSide.Client) return;
        lidOpen = tree.GetBool(LidOpenAttribute);
        if (Api != null) UpdateLidAnimation();
    }
    public override void OnBlockRemoved()
    {
        if (Api.Side == EnumAppSide.Server)
            try { CofferBackends.Find(Api.World)?.Unplaced(CofferId, Pos); }
            catch (Exception ex) { Api.Logger.Warning("{0}", "[FactionFramework] Removed Coffer link needs review; funds preserved: " + ex.Message); }
        dialog?.TryClose(); dialog?.Dispose(); dialog = null; base.OnBlockRemoved();
    }
    public override void OnBlockUnloaded()
    {
        if (Api.Side == EnumAppSide.Server) CofferBackends.Find(Api.World)?.CloseAt(Pos);
        dialog?.TryClose(); dialog?.Dispose(); dialog = null; base.OnBlockUnloaded();
    }
    public override void OnReceivedClientPacket(IPlayer fromPlayer, int packetid, byte[] data)
    {
        if (packetid != ActionPacket || Api.Side != EnumAppSide.Server) return;
        try
        {
            if (data == null || data.Length > 2048) throw new InvalidOperationException("Invalid Coffer request size.");
            var request = JsonSerializer.Deserialize<CofferRequest>(data) ?? throw new InvalidOperationException("Invalid Coffer request.");
            var economy = CofferBackends.Require(Api.World);
            if (request.Action == "open") economy.OpenCoffer(fromPlayer, Pos, CofferId); else economy.CofferAction(fromPlayer, Pos, request);
        }
        catch (Exception ex) { if (fromPlayer is Vintagestory.API.Server.IServerPlayer p) p.SendMessage(0, NativeChatText.Escape(ex.Message), EnumChatType.CommandError); }
    }
    public override void OnReceivedServerPacket(int packetid, byte[] data)
    {
        if (packetid != ViewPacket || Api is not ICoreClientAPI capi || data.Length > 2 * 1024 * 1024) return;
        var view = JsonSerializer.Deserialize<CofferView>(data); if (view == null) return;
        if (view.Close)
        {
            if (dialog?.Session == view.Session) { dialog.ServerClosing = true; dialog.TryClose(); dialog.Dispose(); dialog = null; }
            return;
        }
        if (dialog != null && dialog.Session != view.Session) { dialog.ServerClosing = true; dialog.TryClose(); dialog.Dispose(); dialog = null; }
        if (dialog != null)
        {
            // A refresh in flight must not reopen the inventory after the player closes it.
            if (dialog.IsOpened()) dialog.Update(view);
            return;
        }

        dialog = new GuiDialogCoffer(Pos.Copy(), capi);
        dialog.Update(view);
        if (!dialog.TryOpen())
        {
            dialog.RequestSessionClose();
            dialog.Dispose();
            dialog = null;
        }
    }
    public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
    { base.GetBlockInfo(forPlayer, dsc); dsc.AppendLine(string.IsNullOrEmpty(CofferId) ? "Unassigned currency Coffer" : "Assigned currency Coffer; ledger authorization required."); }
}
