using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class ReviewBatchScenarios
{
    private ItemStack Document(ITestPlayer owner, string id)
    {
        Good(Mod.Documents!.Issue(As(owner), id));
        return Slots(owner).Single(s => !s.Empty && s.Itemstack!.Attributes.HasAttribute(ParcelDocumentService.AttributeKey)
            && JsonSerializer.Deserialize<ParcelDocumentReference>(s.Itemstack.Attributes.GetString(ParcelDocumentService.AttributeKey))!.ParcelId == id).Itemstack!.Clone();
    }
    private static void Hold(ITestPlayer p, ItemStack stack)
    { p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = stack.Clone(); p.Player.InventoryManager.ActiveHotbarSlot.MarkDirty(); }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task HeldReferencesWorkAcrossWorkflowsWithoutRetargetingConfirmations()
    {
        Coins(); var admin = await World.JoinPlayer("HeldAdmin"); var owner = await Ordinary("HeldOwner"); var buyer = await Ordinary("HeldBuyer");
        string a = Register("Held First", 100, ParcelSubplot.Between(100,100,101,101), ParcelSubplot.Between(102,100,103,101));
        string b = Register("Held Second", 104); await Assign(admin, a, "player HeldOwner"); await Assign(admin, b, "player HeldOwner");
        var docA = Document(owner, a); var docB = Document(owner, b); Hold(owner, docA);
        Good(Mod.Boundaries!.Expand(As(owner), ["select", "@held"])); Good(Mod.Boundaries.Expand(As(owner), ["cancel"]));
        Good(Mod.Boundaries.Release(As(owner), ["@held", Parcels.Find(a).Subplots[0].Id]));
        Good(Mod.Boundaries.ReleaseAll(As(owner), ["@held"]));
        Good(Mod.Boundaries.Subdivide(As(owner), ["@held", "Quoted New Name", Parcels.Find(a).Subplots[0].Id]));
        Good(Mod.Boundaries.Assemble(As(owner), ["@held", b])); Good(Mod.Boundaries.Assemble(As(owner), [b, "@held"]));
        var gift = Mod.Gifts!.Handle(As(owner), ["@held", "player", "HeldBuyer"]); Good(gift);
        Good(Mod.Gifts.Handle(As(owner), ["cancel", gift.Message.Split("/parcel gift cancel ", StringSplitOptions.None)[^1]]));
        Good(Mod.Sales!.List(As(owner), ["@held", "coins", "1"])); Good(Mod.Sales.List(As(owner), ["@held", "info"]));
        Hold(buyer, docA); var wallet = Slots(buyer).ToArray()[1]; wallet.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 1); wallet.MarkDirty();
        Assert.True(Mod.Sales.HandlesBuy(As(buyer), ["@held"]));
        int start = buyer.Client.ChatLines().Count(); await buyer.Say("/parcel buy @held"); string confirm = ConfirmLine(buyer, start, "/parcel buy confirm ");
        Hold(buyer, docB); await buyer.Say(confirm); Assert.Equal(buyer.Player.PlayerUID, Parcels.Find(a).OwnerId); Assert.Equal(owner.Player.PlayerUID, Parcels.Find(b).OwnerId);
        Hold(admin, docB); start = admin.Client.ChatLines().Count(); await admin.Say("/parcel owner @held player HeldBuyer"); confirm = ConfirmLine(admin, start, "/parcel owner confirm ");
        Hold(admin, docA); await admin.Say(confirm); Assert.Equal(buyer.Player.PlayerUID, Parcels.Find(b).OwnerId);
        // Names created by these commands are literal values, even when the name is @held.
        await admin.Say("/parcel create @held"); string literalId = Parcels.Snapshot().Parcels.Single(p => p.Name == "@held").Id;
        Hold(admin, docA); Assert.Equal(a, Parcels.Find(As(admin), "@held").Id); Assert.True(Parcels.Find(literalId).IsDraft);
        admin.Player.InventoryManager.ActiveHotbarSlot.Itemstack = null;
        Assert.Throws<InvalidOperationException>(() => Parcels.Find(As(admin), "@held"));
        Assert.False(Mod.Boundaries.ReleaseAll(As(admin), ["@held"]).Succeeded); Assert.False(Mod.Sales.List(As(admin), ["@held", "info"]).Succeeded);
        string unowned = Register("Held Offer", 110); var offerDoc = Document(admin, unowned); Hold(admin, offerDoc);
        var purchases = new ParcelPurchaseService(World.Api, Parcels, Mod.Factions!, Currency); Good(purchases.Offer(As(admin), "@held", ["free"])); Good(purchases.Offer(As(admin), "@held", ["enable", "true"]));
        Hold(buyer, offerDoc); start = buyer.Client.ChatLines().Count(); await buyer.Say("/parcel buy @held"); confirm = ConfirmLine(buyer, start, "/parcel buy confirm ");
        Hold(buyer, docA); await buyer.Say(confirm); Assert.Equal(buyer.Player.PlayerUID, Parcels.Find(unowned).OwnerId); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task MembershipProjectionRefreshDoesNotInvalidateAuthoritativeOwnershipTerms()
    {
        var admin = await World.JoinPlayer("TermsAdmin"); var leader = await Ordinary("TermsLeader"); var member = await Ordinary("TermsMember"); var recipient = await Ordinary("TermsRecipient");
        await Found(leader, "town", "Terms Town"); string id = Register("Terms Land"); await Assign(admin, id, "faction \"Terms Town\"");
        Good(Parcels.ParcelRulesCommand(As(leader), id, ["set", "members", "exactrank", "member", "use"]));
        int start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} player TermsRecipient"); string confirm = ConfirmLine(admin, start, "/parcel owner confirm ");
        Assert.DoesNotContain(member.Player.PlayerUID, Parcels.Find(id).NativeInteractionAccess.Keys);
        await Join(leader, member, "Terms Town"); await World.Until(() => Parcels.Find(id).NativeInteractionAccess.ContainsKey(member.Player.PlayerUID));
        await admin.Say(confirm); Assert.Equal(recipient.Player.PlayerUID, Parcels.Find(id).OwnerId); NoEngineErrors();
    }

    private static ItemSlot? failSlot;
    private static bool failBefore, armed, foreignAfterWrite;
    public static void BeforeSlotWrite(ItemSlot __instance)
    { if (armed && failBefore && ReferenceEquals(__instance, failSlot)) { armed = false; throw new IOException("Injected slot setter failure before assignment."); } }
    public static void AfterSlotWrite(ItemSlot __instance)
    {
        if (armed && !failBefore && ReferenceEquals(__instance, failSlot))
        {
            armed = false;
            if (foreignAfterWrite) __instance.Itemstack!.Attributes.SetString("foreign", "preserve");
            throw new IOException("Injected slot setter failure after assignment.");
        }
    }

    private static Harmony PatchInventoryApply()
    {
        var harmony = new Harmony("factionframework.reviewbatch.slotsetter");
        harmony.Patch(AccessTools.Method(typeof(CurrencyInventoryPlan), nameof(CurrencyInventoryPlan.Apply)),
            transpiler: new HarmonyMethod(typeof(ReviewBatchScenarios).GetMethod(nameof(InterceptSlotWrite))!));
        return harmony;
    }

    public static IEnumerable<CodeInstruction> InterceptSlotWrite(IEnumerable<CodeInstruction> instructions)
    {
        var setter = AccessTools.PropertySetter(typeof(ItemSlot), nameof(ItemSlot.Itemstack));
        var intercept = AccessTools.Method(typeof(ReviewBatchScenarios), nameof(AssignSlotWithFault));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(setter))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = intercept;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1) throw new InvalidOperationException($"Expected one slot assignment, found {replaced}.");
    }

    public static void AssignSlotWithFault(ItemSlot slot, ItemStack? target)
    {
        BeforeSlotWrite(slot);
        slot.Itemstack = target;
        AfterSlotWrite(slot);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PartialInventorySetterFailuresRestoreOnlyAttemptedKnownWrites()
    {
        var player = await Ordinary("PartialSlots"); var slots = Slots(player).ToArray();
        var harmony = PatchInventoryApply();
        try
        {
            foreach (bool before in new[] { true, false })
            {
                slots[0].Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 10);
                slots[1].Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), 10);
                slots[2].Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")), 1); var untouched = slots[2].Itemstack;
                var plan = new CurrencyInventoryPlan(World.Api.World); plan.Include(player.Player);
                plan.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 3); plan.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:ingot-copper", 3);
                failSlot = slots[1]; failBefore = before; armed = true; Assert.Throws<IOException>(plan.Apply); plan.Restore();
                Assert.Equal(10, slots[0].StackSize); Assert.Equal(10, slots[1].StackSize); Assert.Same(untouched, slots[2].Itemstack);
            }
        }
        finally { armed = foreignAfterWrite = false; failSlot = null; harmony.UnpatchAll(harmony.Id); }
        NoEngineErrors();
    }

    private sealed class FaultClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailAdd, FailRestoration;
        public List<LandClaim> All => inner.All;
        public LandClaim[] Get(BlockPos p) => inner.Get(p);
        public bool TryAccess(IPlayer p, BlockPos at, EnumBlockAccessFlags flags) => inner.TryAccess(p, at, flags);
        public EnumWorldAccessResponse TestAccess(IPlayer p, BlockPos at, EnumBlockAccessFlags flags) => inner.TestAccess(p, at, flags);
        public void Add(LandClaim c) { inner.Add(c); if (FailAdd) { FailAdd = false; throw new IOException("rollback failed is merely operation text"); } }
        public bool Remove(LandClaim c) { if (FailRestoration) { FailRestoration = false; throw new IOException("restoration error with no special wording"); } return inner.Remove(c); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NativeQuarantineUsesRollbackTypeRatherThanErrorWording()
    {
        var claims = new FaultClaims(World.Api.World.Claims); var service = new ParcelService(World.Api, claims, Mod.Factions); service.Load(); using var isolatedAuthority=AttachAuthority(service);
        Good(service.Create("Typed Failure", 0, "test-admin", out var draft));
        claims.FailAdd = true; var rejected = service.AddSubplot(draft!.Id, ParcelSubplot.Between(100,100,101,101), "test-admin");
        Assert.False(rejected.Succeeded); Assert.False(rejected.RequiresRecovery); Assert.Equal("none (draft)", service.ProtectionStatus(draft.Id));
        claims.FailAdd = claims.FailRestoration = true; var uncertain = service.AddSubplot(draft.Id, ParcelSubplot.Between(100,100,101,101), "test-admin");
        Assert.True(uncertain.RequiresRecovery, uncertain.Message); Assert.StartsWith("blocked:", service.ProtectionStatus(draft.Id));
        Assert.False(service.AddSubplot(draft.Id, ParcelSubplot.Between(100,100,101,101), "test-admin").Succeeded);
        foreach (var c in claims.All.Where(c => c.Description == ParcelNativeProtection.Marker(draft.Id)).ToArray()) claims.Remove(c);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData())); Parcels.Load(); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task FoundingRecoveryRejectsReverseMarkersAdvancedReceiptsAndUnavailableEvidence()
    {
        Coins(); byte[] baseline = World.Api.WorldManager.SaveGame.GetData(FactionKey) ?? JsonSerializer.SerializeToUtf8Bytes(new FactionWorldData { SchemaVersion = 1 });
        try
        {
            for (int mode = 0; mode < 3; mode++)
            {
                var player = await Ordinary("ProofPlayer" + mode); await player.GiveItem("game:gear-rusty", 10);
                string id = Guid.NewGuid().ToString("N"), action = Guid.NewGuid().ToString("N");
                var plan = new CurrencyInventoryPlan(World.Api.World); Currency.Prepare(plan, player.Player, new() { CurrencyId = "coins", BaseUnits = 3 });
                Assert.False(Currency.Journal.Execute(id, "founding", action, player.Player, null, null, plan, () => FactionOperationResult.Error("Known rejection")).Succeeded);
                var record = Currency.Journal.Transactions.Single(t => t.Id == id); Assert.Equal("rolledback", record.State); Assert.Equal(10, Balance(player));
                if (mode == 0)
                {
                    var world = JsonSerializer.Deserialize<FactionWorldData>(baseline)!; world.CompletedFoundingTransactions.Add(action);
                    World.Api.WorldManager.SaveGame.StoreData(FactionKey, JsonSerializer.SerializeToUtf8Bytes(world)); Mod.Factions!.Load();
                }
                else if (mode == 1)
                {
                    record.State = "prepared";
                    string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(World.Api.WorldManager.SaveGame.SavegameIdentifier)));
                    File.WriteAllText(Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/" + hash), id + ".json"), JsonSerializer.Serialize(record));
                }
                else { World.Api.WorldManager.SaveGame.StoreData(FactionKey, Encoding.UTF8.GetBytes("{")); Mod.Factions!.Load(); Assert.False(Mod.Factions.IsLoaded); }
                Currency.Journal.Load(); Assert.ThrowsAny<InvalidOperationException>(() => Currency.Journal.EnsureReady(player.Player));
                Assert.Equal("review", Currency.Journal.Transactions.Single(t => t.Id == id).State); Assert.Equal(10, Balance(player));
                World.Api.WorldManager.SaveGame.StoreData(FactionKey, baseline); Mod.Factions!.Load();
            }
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(FactionKey, baseline); Mod.Factions!.Load(); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DiscardAfterWriteFailureRestoresDraftAndRetainsGlobalFinancialMarkers()
    {
        var admin = await World.JoinPlayer("DiscardStore"); await admin.Say("/parcel create Draft"); string id = Parcels.Find("Draft").Id;
        var stored = Parcels.Snapshot(); string marker = Guid.NewGuid().ToString("N"); stored.CompletedPurchaseTransactionIds.Add(marker);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(stored)); Parcels.Load();
        int start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel discard {id}"); string confirm = ConfirmLine(admin, start, "/parcel discard confirm ");
        using (new StorageFault(ParcelService.DataKey)) await admin.Say(confirm);
        Assert.Equal(id, Parcels.Find(id).Id); Parcels.Load(); Assert.Equal(id, Parcels.Find(id).Id); Assert.True(Parcels.HasCompletedPurchaseTransaction(marker));
        start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel discard {id}"); await admin.Say(ConfirmLine(admin, start, "/parcel discard confirm "));
        Assert.Empty(Parcels.Snapshot().Parcels); Assert.True(Parcels.HasCompletedPurchaseTransaction(marker)); NoEngineErrors();
    }
}

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class ReviewBatchDraftRestartScenarios : StabilityScenarioBase
{
    private static string removed = "", retained = "";
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_DiscardEmptyDraftAndSave()
    {
        var admin = await World.JoinPlayer("DraftRestart"); var parcels = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
        await admin.Say("/parcel create Removed"); removed = parcels.Find("Removed").Id;
        int start = admin.Client.ChatLines().Count(); await admin.Say("/parcel discard Removed");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n')).Single(s => s.StartsWith("/parcel discard confirm ", StringComparison.Ordinal)));
        await admin.Say("/parcel create Retained"); retained = parcels.Find("Retained").Id;
        await Disconnect(admin); await FlushNativeFiles(); NoEngineErrors();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartKeepsDraftDeletionAndOtherDraft()
    {
        var parcels = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
        Assert.Throws<InvalidOperationException>(() => parcels.Find(removed)); Assert.Equal("Retained", parcels.Find(retained).Name);
        Assert.DoesNotContain(World.Api.World.Claims.All, ParcelNativeProtection.IsManaged); NoEngineErrors(); await Task.CompletedTask;
    }
}
