using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    private sealed class ViewCapture : IDisposable
    {
        private readonly Harmony harmony=new("factionframework.economy-coffer-views");
        internal static readonly Dictionary<string,CofferView> Views=new();
        internal ViewCapture(EconomyScenarios owner)
        {
            Views.Clear();harmony.Patch(owner.World.Api.Network.GetType().GetMethod("SendBlockEntityPacket",[typeof(IServerPlayer),typeof(BlockPos),typeof(int),typeof(byte[])])!,
                postfix:new HarmonyMethod(typeof(ViewCapture).GetMethod(nameof(Capture))!));
        }
        public static void Capture(IServerPlayer __0,BlockPos __1,int __2,byte[] __3){if(__2==BlockEntityEconomyCoffer.ViewPacket)Views[__0.PlayerUID]=JsonSerializer.Deserialize<CofferView>(__3)!;}
        internal CofferView Get(ITestPlayer p)=>Views[p.Player.PlayerUID];
        public void Dispose(){harmony.UnpatchAll(harmony.Id);Views.Clear();}
    }
    private BlockEntityEconomyCoffer Place(ITestPlayer p,BlockPos? at=null,ItemStack? assigned=null)
    {
        var pos=at??p.Player.Entity.Pos.AsBlockPos.AddCopy(2,1,0);var block=World.Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode))!;
        Assert.True(block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=pos,Face=BlockFacing.UP},assigned??new ItemStack(block,1)));
        return Assert.IsType<BlockEntityEconomyCoffer>(World.Api.World.BlockAccessor.GetBlockEntity(pos));
    }
    private static void Packet(BlockEntityEconomyCoffer be,ITestPlayer p,CofferRequest request)=>be.OnReceivedClientPacket(p.Player,BlockEntityEconomyCoffer.ActionPacket,JsonSerializer.SerializeToUtf8Bytes(request));
    private static CofferRequest Click(CofferView view,int slot=0,bool shift=false)=>new(){Action="click",Session=view.Session,Revision=view.Revision,Slot=slot,Button=(int)EnumMouseButton.Left,Shift=shift};

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CofferViewsArePrivateSingleViewerAndMouseTransfersAreJournaledAndReplaySafe()
    {
        Coins();var owner=await Ordinary("CofferWallet");var admin=await World.JoinPlayer("CofferViewer");var outsider=await Ordinary("CofferIntruder");Hold(owner,"game:gear-rusty",10);Good(Eco.Deposit(As(owner),"me","coins"));var be=Place(owner);Good(Eco.BindCoffer(As(owner),"me","coins",be.Pos));
        foreach(var p in new[]{admin,outsider}){p.Player.Entity.Pos.X=owner.Player.Entity.Pos.X;p.Player.Entity.Pos.Y=owner.Player.Entity.Pos.Y;p.Player.Entity.Pos.Z=owner.Player.Entity.Pos.Z;}
        using var capture=new ViewCapture(this);Packet(be,outsider,new(){Action="open"});Assert.False(ViewCapture.Views.ContainsKey(outsider.Player.PlayerUID));
        Packet(be,owner,new(){Action="open"});var first=capture.Get(owner);Assert.False(first.Close);Assert.Equal(10,Assert.Single(first.Slots).Quantity);
        Packet(be,admin,new(){Action="open"});Assert.False(ViewCapture.Views.ContainsKey(admin.Player.PlayerUID));Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("being used"));
        Hold(owner,"game:gear-rusty",2);Good(Eco.Deposit(As(owner),"me","coins"));var fresh=capture.Get(owner);Assert.NotEqual(first.Revision,fresh.Revision);Assert.Equal(12,fresh.Slots.Single().Quantity);
        Packet(be,owner,Click(first));Assert.Equal(12,Value(owner));Assert.True(owner.Player.InventoryManager.MouseItemSlot.Empty);
        fresh=capture.Get(owner);var mouse=owner.Player.InventoryManager.MouseItemSlot;mouse.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")),5);mouse.Itemstack.Attributes.SetString("mint-note","cursor coin");mouse.MarkDirty();
        Packet(be,owner,Click(fresh));Assert.True(mouse.Empty);Assert.Equal(17,Value(owner));
        var request=Click(capture.Get(owner));Packet(be,owner,request);Assert.Equal(12,mouse.StackSize);Assert.Equal(5,Value(owner));
        Packet(be,owner,request);Assert.Equal(12,mouse.StackSize);Assert.Equal(5,Value(owner));
        Packet(be,owner,Click(capture.Get(owner),0,true));Assert.Equal(0,Value(owner));Assert.Contains(Slots(owner),s=>s.Itemstack?.Attributes.GetString("mint-note")=="cursor coin");
        var deposit = Assert.Single(Data.Transactions, t => t.Operation == "coffer-deposit");
        Assert.Equal(TransactionState.Posted, deposit.State);
        Assert.Contains(deposit.Legs, leg => leg.Endpoint == "inventory:" + owner.Player.PlayerUID && leg.Delta == -5);
        Assert.Equal(2, Data.Transactions.Count(t => t.Operation == "coffer-withdraw" && t.State == TransactionState.Posted));
        Assert.Contains(Currency.Journal.Transactions,t=>t.Kind=="economy"&&t.EvidenceOnly&&t.Slots.Any(s=>s.Inventory==mouse.Inventory.ClassName));
        var tree=new TreeAttribute();be.ToTreeAttributes(tree);Assert.False(tree.HasAttribute("inventory"));Assert.DoesNotContain("Template",tree.ToJsonToken());
        Packet(be,owner,new(){Action="close",Session=capture.Get(owner).Session});Packet(be,admin,new(){Action="open"});Assert.False(capture.Get(admin).Close);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CofferRelocationPreservesReservationAndInvalidationRejectsOldCopies()
    {
        Coins();var p=await Ordinary("CofferMove");Hold(p,"game:gear-rusty",8);Good(Eco.Deposit(As(p),"me","coins"));var be=Place(p);Good(Eco.BindCoffer(As(p),"me","coins",be.Pos));string id=be.CofferId;var oldPos=be.Pos.Copy();
        be.Block.OnBlockBroken(World.Api.World,be.Pos,p.Player);
        Assert.Null(Data.Coffers.Single(c=>c.Id==id).X);
        var drop=Assert.Single(World.Api.World.GetEntitiesAround(new Vec3d(oldPos.X+.5,oldPos.Y+.5,oldPos.Z+.5),4,4).OfType<EntityItem>(),e=>e.Itemstack.Attributes.GetString(EconomyService.CofferAttribute)==id).Itemstack.Clone();
        var replacement=Place(p,oldPos.AddCopy(0,0,1),drop);Assert.Equal(id,replacement.CofferId);Assert.Equal(8,Value(p));
        Assert.False(replacement.Block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=oldPos,Face=BlockFacing.UP},drop));
        int start=p.Client.ChatLines().Count();await p.Say("/coffer invalidate "+Ledger("player",p.Player.PlayerUID).Id+" coins");string confirm=p.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/coffer confirm ",StringComparison.Ordinal));await p.Say(confirm);Assert.True(Data.Coffers.Single(c=>c.Id==id).Invalidated);Assert.Empty(replacement.CofferId);
        Assert.False(replacement.Block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=oldPos,Face=BlockFacing.UP},drop));Good(Eco.BindCoffer(As(p),"me","coins",replacement.Pos));Assert.NotEqual(id,replacement.CofferId);Assert.Equal(8,Value(p));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task VirtualStacksExceedNativeLimitsWhileWithdrawalsAndLocalProtectionRemainBounded()
    {
        Coins();var p=await Ordinary("CofferLarge");Eco.Describe(As(p),"me");string reference="player:CofferLarge";Good(Eco.Freeze(Admin,reference,true,"technical stack test"));Good(Eco.Adjust(Admin,reference,"coins","add","1",(long)int.MaxValue+3,"large virtual holdings"));Good(Eco.Freeze(Admin,reference,false,"test ready"));
        var be=Place(p);Good(Eco.BindCoffer(As(p),"me","coins",be.Pos));using var capture=new ViewCapture(this);Packet(be,p,new(){Action="open"});var view=capture.Get(p);Assert.Equal(int.MaxValue,view.Slots[0].Quantity);Assert.Equal(3,view.Slots[1].Quantity);
        Packet(be,p,Click(view,1));Assert.Equal(3,p.Player.InventoryManager.MouseItemSlot.StackSize);Assert.Equal((long)int.MaxValue,Value(p));
        Packet(be,p,Click(capture.Get(p)));Assert.True(p.Player.InventoryManager.MouseItemSlot.Empty);
        Packet(be,p,Click(capture.Get(p)));Assert.Equal(p.Player.InventoryManager.MouseItemSlot.Itemstack!.Collectible.MaxStackSize,p.Player.InventoryManager.MouseItemSlot.StackSize);long after=Value(p);
        p.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;Good(Mod.Parcels!.Register(Guid.NewGuid().ToString("N"),"Protected Coffer",0,[ParcelSubplot.Between(be.Pos.X,be.Pos.Z,be.Pos.X,be.Pos.Z)],"test-admin"));
        Packet(be,p,Click(capture.Get(p)));Assert.Equal(after,Value(p));Packet(be,p,new(){Action="open"});Assert.Equal(after,Value(p));NoEngineErrors();
    }
}
