using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(EconomyRestartSeed).Assembly.Location)!,"EconomyRestartSeeds");
    public EconomyRestartSeed(){Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(EconomyRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));}
    public void Dispose()=>Clear();
    private static void Clear(){string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories)){if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe fixture path.");File.Delete(file);}}
}
[AtlasDataFiles("EconomyRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class EconomyRestartScenarios : StabilityScenarioBase,IClassFixture<EconomyRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private EconomyService Eco=>Mod.Economy!;
    private static Caller As(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string aliceId="",cofferId="",carriedId="",replayId="",factionId="",paymentId="";
    private static BlockPos at=null!,carriedAt=null!;
    private static int transactionCount;
    private EconomyWorldData Data=>Eco.InspectRegister(Admin);
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s is not ItemSlotBackpack);
    private EconomyLedger Personal(ITestPlayer p)=>Data.Ledgers.Single(l=>l.OwnerKind=="player"&&l.OwnerId==p.Player.PlayerUID);
    private void Hold(ITestPlayer p,string code,int count,string note=""){p.Player.InventoryManager.ActiveHotbarSlot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(code)),count);if(note!="")p.Player.InventoryManager.ActiveHotbarSlot.Itemstack.Attributes.SetString("mint-note",note);p.Player.InventoryManager.ActiveHotbarSlot.MarkDirty();}
    private BlockEntityEconomyCoffer Place(ITestPlayer p,BlockPos pos,ItemStack? stack=null){var block=World.Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode))!;Assert.True(block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=pos,Face=BlockFacing.UP},stack??new ItemStack(block,1)));return Assert.IsType<BlockEntityEconomyCoffer>(World.Api.World.BlockAccessor.GetBlockEntity(pos));}
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveMulticurrencyLedgersPlacedAndCarriedCoffersAndPreparedInventoryJournal()
    {
        var alice=await Ordinary("EcoRestAlice");var bob=await Ordinary("EcoRestBob");await Found(alice,"town","Restart Treasury");factionId=Find("Restart Treasury")!.Id;
        Good(Mod.Currencies!.Edit(c=>{c.Currencies["coins"]=new(){DisplayName="Coins",Enabled=true,Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Copper",BaseUnits=1},new(){Id="2",ItemCode="game:ingot-copper",DisplayName="Silver",BaseUnits=10}]};c.Currencies["tokens"]=new(){DisplayName="Tokens",Enabled=true,Items=[new(){Id="1",ItemCode="game:ingot-tin",DisplayName="Token",BaseUnits=1}]};}));
        Hold(alice,"game:ingot-copper",5,"persistent mint");Good(Eco.Deposit(As(alice),"me","coins"));paymentId = Guid.NewGuid().ToString("N");Good(Eco.Pay(As(alice),"me","player:EcoRestBob","coins",13,paymentId));aliceId=Personal(alice).Id;Assert.Equal(37,Personal(alice).Currencies.Single(c=>c.Tag=="coins").Value);
        Hold(alice,"game:ingot-tin",4);Good(Eco.Deposit(As(alice),"me","tokens"));Hold(alice,"game:gear-rusty",20);Good(Eco.Deposit(As(alice),"faction:Restart Treasury","coins"));
        at=alice.Player.Entity.Pos.AsBlockPos.AddCopy(2,1,0);var placed=Place(alice,at);Good(Eco.BindCoffer(As(alice),"me","coins",at));cofferId=placed.CofferId;
        carriedAt=at.AddCopy(0,0,1);var carry=Place(alice,carriedAt);Good(Eco.BindCoffer(As(alice),"me","tokens",carriedAt));carriedId=carry.CofferId;carry.Block.OnBlockBroken(World.Api.World,carriedAt,alice.Player);
        var drop=Assert.Single(World.Api.World.GetEntitiesAround(new Vec3d(carriedAt.X+.5,carriedAt.Y+.5,carriedAt.Z+.5),4,4).OfType<EntityItem>(),e=>e.Itemstack.Attributes.GetString(EconomyService.CofferAttribute)==carriedId);
        Assert.True(alice.Player.InventoryManager.TryGiveItemstack(drop.Itemstack.Clone()));World.Api.World.DespawnEntity(drop,new EntityDespawnData{Reason=EnumDespawnReason.Removed});
        var tin=Personal(alice).Currencies.Single(c=>c.Tag=="tokens").Coins.Single();Good(Eco.Withdraw(As(alice),"me","tokens",tin.Id,1));Assert.Equal(3,Personal(alice).Currencies.Single(c=>c.Tag=="tokens").Value);
        var journal=Mod.Currencies.Journal.Transactions.Last();replayId=journal.Id;journal.State="prepared";alice.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey,journal.PreviousReceipts[alice.Player.PlayerUID]);
        foreach (var image in journal.Slots.Where(s => s.PlayerUid == alice.Player.PlayerUID))
        {
            var slot = alice.Player.InventoryManager.GetOwnInventory(image.Inventory)[image.Index]
                ?? throw new InvalidOperationException("Expected replay inventory slot.");
            slot.Itemstack = CurrencyInventoryPlan.Decode(image.Before, World.Api.World);
            slot.MarkDirty();
        }
        Assert.DoesNotContain(Slots(alice), s => s.Itemstack?.Item?.Code.ToString() == "game:ingot-tin");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier)));File.WriteAllText(Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/"+hash),journal.Id+".json"),JsonSerializer.Serialize(journal));transactionCount=Data.Transactions.Count;
        await Disconnect(alice,bob);await FlushNativeFiles();foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string source=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(EconomyRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRetainsHoldingsReferencesAndCompletesInventoryOutputOnce()
    {
        var alice=await Ordinary("EcoRestAlice");var bob=await Ordinary("EcoRestBob");Assert.Equal(aliceId,Personal(alice).Id);Assert.Equal(transactionCount,Data.Transactions.Count);
        Assert.Equal(37,Personal(alice).Currencies.Single(c=>c.Tag=="coins").Value);Assert.Equal(13,Personal(bob).Currencies.Single(c=>c.Tag=="coins").Value);Assert.Equal(3,Personal(alice).Currencies.Single(c=>c.Tag=="tokens").Value);Assert.Equal(20,Data.Ledgers.Single(l=>l.OwnerKind=="faction"&&l.OwnerId==factionId).Currencies.Single().Value);
        Assert.Equal("persistent mint",CurrencyInventoryPlan.Decode(Personal(alice).Currencies.Single(c=>c.Tag=="coins").Coins.Single(g=>g.EntryId=="2").Template,World.Api.World)!.Attributes.GetString("mint-note"));
        Assert.Equal("committed",Mod.Currencies!.Journal.Transactions.Single(t=>t.Id==replayId).State);Assert.Equal(1,Slots(alice).Where(s=>s.Itemstack?.Item?.Code.ToString()=="game:ingot-tin").Sum(s=>s.StackSize));Mod.Currencies.Journal.EnsureReady(alice.Player);Assert.Equal(1,Slots(alice).Where(s=>s.Itemstack?.Item?.Code.ToString()=="game:ingot-tin").Sum(s=>s.StackSize));
        await World.Until(()=>World.Api.World.BlockAccessor.GetBlockEntity(at) is BlockEntityEconomyCoffer);Assert.Equal(cofferId,((BlockEntityEconomyCoffer)World.Api.World.BlockAccessor.GetBlockEntity(at)!).CofferId);Assert.Null(Data.Coffers.Single(c=>c.Id==carriedId).X);
        var item=Assert.Single(Slots(alice),s=>s.Itemstack?.Attributes.GetString(EconomyService.CofferAttribute)==carriedId).Itemstack!;Place(alice,carriedAt,item);Assert.NotNull(Data.Coffers.Single(c=>c.Id==carriedId).X);
        var withdrawal = Assert.Single(Data.Transactions, t => t.Id == replayId);
        Assert.Equal(TransactionState.Posted, withdrawal.State);
        Assert.Equal(2, withdrawal.Legs.Count);
        int beforeReplay = Data.Transactions.Count;
        Good(Eco.Pay(As(alice), "me", "player:EcoRestBob", "coins", 13, paymentId));
        Assert.Equal(beforeReplay, Data.Transactions.Count);
        Assert.Equal(37, Personal(alice).Currencies.Single(c => c.Tag == "coins").Value);
        Assert.Equal(13, Personal(bob).Currencies.Single(c => c.Tag == "coins").Value);
        Good(Eco.Pay(As(alice),"me","player:EcoRestBob","coins",7));Assert.Equal(30,Personal(alice).Currencies.Single(c=>c.Tag=="coins").Value);Assert.Equal(20,Personal(bob).Currencies.Single(c=>c.Tag=="coins").Value);NoEngineErrors();
    }
}
