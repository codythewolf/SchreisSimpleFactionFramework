using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed partial class ReviewBatchScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels => Mod.Parcels!;
    private CurrencyService Currency => Mod.Currencies!;
    private const string FactionKey = "schreissimplefactions:factiondata";
    private static Caller As(ITestPlayer p) => new() { Player = p.Player, Type = EnumCallerType.Player };
    private static void Good(FactionOperationResult r) => Assert.True(r.Succeeded, r.Message);
    private static string Token(FactionOperationResult r, string prefix)
    { Good(r); return r.Message.Split('\n').Single(s => s.StartsWith(prefix, StringComparison.Ordinal)).Split(' ')[^1]; }
    private IEnumerable<ItemSlot> Slots(ITestPlayer p) => new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
        .SelectMany(n => p.Player.InventoryManager.GetOwnInventory(n)).Where(s => s != null && s is not ItemSlotBackpack);
    private long Balance(ITestPlayer p) => Slots(p).Where(s => !s.Empty && s.Itemstack!.Item?.Code.ToString() == "game:gear-rusty").Sum(s => (long)s.StackSize);
    private void Coins() => Good(Currency.Edit(c => c.Currencies["coins"] = new()
    { Enabled = true, DisplayName = "Coins", Items = [new() { Id = "1", DisplayName = "Coin", ItemCode = "game:gear-rusty", BaseUnits = 1 }] }));
    private string Register(string name, int x = 100, params ParcelSubplot[] plots)
    {
        string id = Guid.NewGuid().ToString("N");
        Good(Parcels.Register(id, name, 0, plots.Length == 0 ? [ParcelSubplot.Between(x, 100, x + 1, 101)] : plots, "test-admin"));
        return id;
    }
    private async Task Assign(ITestPlayer admin, string id, string recipient)
    {
        int start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {recipient}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n')).Single(s => s.StartsWith("/parcel owner confirm ", StringComparison.Ordinal)));
    }
    private static string ConfirmLine(ITestPlayer p, int start, string prefix) => p.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n')).Single(s => s.StartsWith(prefix, StringComparison.Ordinal));

    // Controlled StoreData faults: before writing, after acceptance, and restoration rejected before writing.
    private sealed class StorageFault : IDisposable
    {
        private readonly RegisterWriteFault fault;
        private readonly string key;
        private readonly string needle;
        private readonly bool before;
        private readonly bool rejectRestore;
        private int stage;

        public StorageFault(string target, bool beforeWrite = false, bool restorationFails = false, string candidateContains = "")
        {
            key = target;
            needle = candidateContains;
            before = beforeWrite;
            rejectRestore = restorationFails;
            fault = new RegisterWriteFault(Before, After);
        }

        private void Before(string target, byte[] bytes)
        {
            if (target != key) return;
            if (rejectRestore && stage == 1) throw new IOException("Injected restoration rejection before write.");
            if (before && stage == 0 && Encoding.UTF8.GetString(bytes).Contains(needle, StringComparison.Ordinal))
            {
                stage = 2;
                throw new IOException("Injected rejection before write.");
            }
        }

        private void After(string target, byte[] bytes)
        {
            if (target == key && stage == 0 && Encoding.UTF8.GetString(bytes).Contains(needle, StringComparison.Ordinal))
            {
                stage = 1;
                throw new IOException("Injected failure after accepting candidate.");
            }
        }

        public void Dispose() => fault.Dispose();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UnownedProtectionSurvivesPermissiveOrMissingNativeProjection()
    {
        var visitor = await Ordinary("GuardVisitor"); visitor.Player.WorldData.CurrentGameMode = EnumGameMode.Survival;
        string id = Register("Guard Land"); var claim = Assert.Single(World.Api.World.Claims.All, c => c.Description == ParcelNativeProtection.Marker(id));
        var pos = new BlockPos(100, 60, 100, 0);
        claim.AllowUseEveryone = true; Assert.False(Parcels.ReconcileProtection().Succeeded);
        Assert.Equal(EnumWorldAccessResponse.LandClaimed, World.Api.World.Claims.TestAccess(visitor.Player, pos, EnumBlockAccessFlags.Use));
        claim.AllowUseEveryone = false; Assert.True(World.Api.World.Claims.Remove(claim)); Assert.False(Parcels.ReconcileProtection().Succeeded);
        foreach (var flags in new[] { EnumBlockAccessFlags.Use, EnumBlockAccessFlags.BuildOrBreak })
            Assert.Equal(EnumWorldAccessResponse.LandClaimed, World.Api.World.Claims.TestAccess(visitor.Player, pos, flags));
        string claimant = "";
        Assert.Equal(EnumWorldAccessResponse.Granted, Parcels.CheckOwnerAccess(visitor.Player, new() { Position = pos }, EnumBlockAccessFlags.Traverse, ref claimant, null!, EnumWorldAccessResponse.Granted));
        Assert.Equal(EnumWorldAccessResponse.LandClaimed, Parcels.CheckOwnerAccess(visitor.Player, new() { Position = pos }, EnumBlockAccessFlags.Traverse, ref claimant, null!, EnumWorldAccessResponse.LandClaimed));
        Assert.Equal(EnumWorldAccessResponse.Granted, World.Api.World.Claims.TestAccess(visitor.Player, new(104, 60, 100, 0), EnumBlockAccessFlags.BuildOrBreak));
        visitor.Player.WorldData.CurrentGameMode = EnumGameMode.Creative;
        Assert.Equal(EnumWorldAccessResponse.Granted, World.Api.World.Claims.TestAccess(visitor.Player, pos, EnumBlockAccessFlags.Use));
        World.Api.World.Claims.Add(claim); Good(Parcels.ReconcileProtection()); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LedgerRequiresAnIdentifiedParticipantOrExplicitAdministrator()
    {
        Coins(); var payer = await Ordinary("GuardPayer"); var recipient = await Ordinary("GuardReceiver"); var outsider = await Ordinary("GuardOutsider");
        await payer.GiveItem("game:gear-rusty", 10);
        string id = Guid.NewGuid().ToString("N"); Good(Currency.Pay(payer.Player, recipient.Player, new() { CurrencyId = "coins", BaseUnits = 3 }, id, Currency.Fingerprint));
        var caller = new Caller { Type = EnumCallerType.Unknown, CallerPrivileges = [Privilege.chat], CallerRole = "suplayer", Pos = new(100, 60, 100) };
        Assert.False(Mod.Ledger!.Inspect(caller, []).Succeeded); Assert.False(Mod.Ledger.Inspect(caller, [id]).Succeeded);
        Assert.False(Mod.Ledger.Inspect(As(outsider), [id]).Succeeded);
        Good(Mod.Ledger.Inspect(As(payer), [id])); Good(Mod.Ledger.Inspect(As(recipient), [id]));
        Good(Mod.Ledger.Inspect(new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.chat, Privilege.controlserver] }, [id]));
        TextCommandResult? command = null;
        World.Api.ChatCommands.ExecuteUnparsed("/currency ledger " + id, new() { Caller = caller, LanguageCode = "en" }, r => command = r);
        await World.Until(() => command != null); Assert.Equal(EnumCommandStatus.Error, command!.Status);
        var saved = World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        try
        {
            World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, Encoding.UTF8.GetBytes("{")); Parcels.Load();
            Assert.False(Mod.Ledger.Inspect(caller, [id]).Succeeded); Good(Mod.Ledger.Inspect(As(payer), [id]));
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, saved ?? JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData())); Parcels.Load(); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PayerReconnectCancelsOldPreviewAndFreshPaymentRemainsSingleUse()
    {
        Coins(); var payer = await Ordinary("RejoinPayer"); var recipient = await Ordinary("RejoinReceiver"); await payer.GiveItem("game:gear-rusty", 10);
        int start = payer.Client.ChatLines().Count(); await payer.Say("/currency pay RejoinReceiver coins 3");
        string old = ConfirmLine(payer, start, "/currency confirm "); string uid = payer.Player.PlayerUID;
        await Disconnect(payer); payer = await Ordinary("RejoinPayer"); Assert.Equal(uid, payer.Player.PlayerUID);
        await payer.Say(old); Assert.Equal(10, Balance(payer)); Assert.Equal(0, Balance(recipient)); Assert.Empty(Currency.Journal.Transactions);
        start = payer.Client.ChatLines().Count(); await payer.Say("/currency pay RejoinReceiver coins 3"); string fresh = ConfirmLine(payer, start, "/currency confirm ");
        await recipient.Say(fresh); Assert.Empty(Currency.Journal.Transactions);
        await payer.Say(fresh); await payer.Say(fresh); Assert.Equal(7, Balance(payer)); Assert.Equal(3, Balance(recipient));
        Assert.Equal("committed", Assert.Single(Currency.Journal.Transactions).State); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChangedSlotPlanningDoesNotReplaceUnchangedStacksOrRestoreBeforeValidation()
    {
        var player = await Ordinary("SlotGuard"); var slots = Slots(player).ToArray();
        slots[0].Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 10);
        slots[1].Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), 4); var untouched = slots[1].Itemstack;
        var plan = new CurrencyInventoryPlan(World.Api.World); plan.Include(player.Player); plan.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 3);
        plan.Apply(); Assert.Same(untouched, slots[1].Itemstack); Assert.Equal(7, slots[0].StackSize);
        slots[1].Itemstack!.Attributes.SetString("changed-after-apply", "retained");
        plan.Restore(); Assert.Same(untouched, slots[1].Itemstack); Assert.Equal("retained", slots[1].Itemstack!.Attributes.GetString("changed-after-apply")); Assert.Equal(10, slots[0].StackSize);
        var rejected = new CurrencyInventoryPlan(World.Api.World); rejected.Include(player.Player); rejected.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 3);
        slots[0].Itemstack!.StackSize = 9; var changed = slots[0].Itemstack;
        Assert.Throws<InvalidOperationException>(rejected.Apply); rejected.Restore(); Assert.Same(changed, slots[0].Itemstack); Assert.Equal(9, slots[0].StackSize);
        var unknown = new CurrencyInventoryPlan(World.Api.World); unknown.Include(player.Player); unknown.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 3); unknown.Apply();
        slots[0].Itemstack!.Attributes.SetString("foreign", "do-not-overwrite"); string image = CurrencyInventoryPlan.Encode(slots[0].Itemstack)!;
        Assert.Throws<RecoveryRequiredException>(unknown.Restore); Assert.Equal(image, CurrencyInventoryPlan.Encode(slots[0].Itemstack)); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UnknownInventoryRollbackIsPersistedForReviewInsteadOfOverwritten()
    {
        Coins(); var player = await Ordinary("ReviewWallet"); await player.GiveItem("game:gear-rusty", 10);
        var plan = new CurrencyInventoryPlan(World.Api.World); Currency.Prepare(plan, player.Player, new() { CurrencyId = "coins", BaseUnits = 3 });
        var result = Currency.Journal.Execute(Guid.NewGuid().ToString("N"), "testaction", "", player.Player, null, null, plan, () =>
        { player.Player.InventoryManager.ActiveHotbarSlot.Itemstack!.Attributes.SetString("foreign", "preserve"); return FactionOperationResult.Error("Injected action rejection."); });
        Assert.False(result.Succeeded); Assert.True(result.RequiresRecovery); Assert.Equal(7, Balance(player));
        Assert.Equal("preserve", player.Player.InventoryManager.ActiveHotbarSlot.Itemstack!.Attributes.GetString("foreign"));
        Assert.Equal("review", Assert.Single(Currency.Journal.Transactions).State);
        Currency.Journal.Load(); Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(player.Player)); Assert.Equal(7, Balance(player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelDraftAndOfferAfterWriteFailuresRestorePriorRegisterBeforeReload()
    {
        var admin = await World.JoinPlayer("StoreAdmin");
        foreach (bool before in new[] { true, false })
        {
            using (new StorageFault(ParcelService.DataKey, beforeWrite: before))
            { var r = Parcels.Create("Rejected Draft", 0, admin.Player.PlayerUID, out var record); Assert.False(r.Succeeded); Assert.False(r.RequiresRecovery); Assert.Null(record); }
            Assert.Empty(Parcels.Snapshot().Parcels); Parcels.Load(); Assert.Empty(Parcels.Snapshot().Parcels);
        }
        string id = Register("Store Land"); var offers = new ParcelPurchaseService(World.Api, Parcels, Mod.Factions!, Currency);
        Good(offers.Offer(As(admin), id, ["free"]));
        using (new StorageFault(ParcelService.DataKey)) Assert.False(offers.Offer(As(admin), id, ["enable", "true"]).Succeeded);
        Assert.False(Parcels.Find(id).PurchaseOffer!.Enabled); Parcels.Load(); Assert.False(Parcels.Find(id).PurchaseOffer!.Enabled); Good(Parcels.ReconcileProtection()); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UncertainParcelRestorationBlocksWritesAndDoesNotClaimUnchangedState()
    {
        var player = await Ordinary("WorldFault"); var original = World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey) ?? JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData());
        try
        {
            using (new StorageFault(ParcelService.DataKey, restorationFails: true))
            {
                var result = Parcels.Create("Uncertain Draft", 0, player.Player.PlayerUID, out var record);
                Assert.True(result.RequiresRecovery, result.Message); Assert.Null(record);
                Assert.Throws<RecoveryRequiredException>(Parcels.EnsurePurchaseReady);
                Assert.True(Parcels.Create("Blocked", 0, player.Player.PlayerUID, out _).RequiresRecovery);
                Assert.Single(JsonSerializer.Deserialize<ParcelWorldData>(World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey))!.Parcels);
            }
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, original); Parcels.Load(); }
        Assert.Empty(Parcels.Snapshot().Parcels); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FoundingKnownAfterWriteFailureRefundsAndNeverReappearsOnReload()
    {
        Coins(); Good(Currency.Edit(c => c.FoundingCosts["town"] = new() { CurrencyId = "coins", BaseUnits = 3 }));
        var player = await Ordinary("FoundStore"); await player.GiveItem("game:gear-rusty", 10);
        using (new StorageFault(FactionKey, candidateContains: "Found Write Review"))
        {
            await player.Say("/faction create town \"Found Write Review\"");
            await World.Until(() => Currency.Journal.Transactions.Any(t => t.Kind == "founding" && t.State == "rolledback"), timeoutTicks: 2400);
        }
        Assert.Equal(10, Balance(player)); Assert.Empty(Mod.Factions!.GetFactions());
        var journal = Assert.Single(Currency.Journal.Transactions); Assert.Equal("rolledback", journal.State);
        var stored = JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData(FactionKey))!;
        Assert.Empty(stored.Factions); Assert.DoesNotContain(journal.ActionId, stored.CompletedFoundingTransactions);
        Assert.DoesNotContain(World.Api.Groups.PlayerGroupsById.Values, g => g.Name.Contains("Found Write Review", StringComparison.Ordinal));
        Mod.Factions.Load(); Currency.Journal.Load(); Currency.Journal.EnsureReady(player.Player); Assert.Empty(Mod.Factions.GetFactions()); Assert.Equal(10, Balance(player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FoundingUncertainWriteKeepsDeductionAndNativeGroupForReview()
    {
        Coins(); Good(Currency.Edit(c => c.FoundingCosts["town"] = new() { CurrencyId = "coins", BaseUnits = 3 }));
        var player = await Ordinary("FoundUncertain"); await player.GiveItem("game:gear-rusty", 10);
        byte[] original = World.Api.WorldManager.SaveGame.GetData(FactionKey) ?? JsonSerializer.SerializeToUtf8Bytes(new FactionWorldData { SchemaVersion = 1 });
        try
        {
            using (new StorageFault(FactionKey, restorationFails: true, candidateContains: "Found Write Review"))
            {
                await player.Say("/faction create town \"Found Write Review\"");
                await World.Until(() => Currency.Journal.Transactions.Any(t => t.Kind == "founding" && t.State == "review"), timeoutTicks: 2400);
            }
            Assert.Equal(6, Balance(player)); Assert.False(Mod.Factions!.IsLoaded);
            var journal = Assert.Single(Currency.Journal.Transactions); Assert.Equal("review", journal.State);
            var stored = JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData(FactionKey))!;
            var faction = Assert.Single(stored.Factions); Assert.Contains(journal.ActionId, stored.CompletedFoundingTransactions);
            Assert.True(World.Api.Groups.PlayerGroupsById.ContainsKey(faction.NativeGroupId!.Value));
            Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(player.Player));
            Mod.Factions.Load(); Currency.Journal.Load(); Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(player.Player)); Assert.Equal(6, Balance(player));
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(FactionKey, original); Mod.Factions!.Load(); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EmptyDraftDiscardRequiresAdminConfirmationAndRejectsChangedOrProtectedDraft()
    {
        var admin = await World.JoinPlayer("DraftAdmin"); var other = await World.JoinPlayer("DraftOther"); var player = await Ordinary("DraftUser");
        await admin.Say("/parcel create \"Unused Draft\""); string id = Parcels.Find("Unused Draft").Id;
        await player.Say($"/parcel discard {id}"); Assert.Equal(id, Parcels.Find(id).Id);
        int start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel discard {id}"); string confirm = ConfirmLine(admin, start, "/parcel discard confirm ");
        await other.Say(confirm);
        Assert.Equal(id, Parcels.Find(id).Id);
        start = admin.Client.ChatLines().Count();
        bool notificationReached = false;
        void FailDiscardNotification(EnumLogType _, string message, object[] args)
        {
            if (!message.Contains("Discarded empty unowned draft", StringComparison.Ordinal)
                && !args.OfType<string>().Any(arg => arg.Contains("Discarded empty unowned draft", StringComparison.Ordinal))) return;
            notificationReached = true;
            throw new InvalidOperationException("Injected post-commit log subscriber failure");
        }
        World.Api.Logger.EntryAdded += FailDiscardNotification;
        try { await admin.Say(confirm); }
        finally { World.Api.Logger.EntryAdded -= FailDiscardNotification; }
        Assert.True(notificationReached);
        Assert.Contains(admin.Client.ChatLines().Skip(start), s => s.Contains("Discarded empty draft"));
        Assert.Throws<InvalidOperationException>(() => Parcels.Find(id));
        await admin.Say("/parcel addsubplot start"); Assert.Contains(admin.Client.ChatLines(), s => s.Contains("Create a parcel with /parcel create"));
        await admin.Say("/parcel create \"Unused Draft\""); var newDraft = Parcels.Find("Unused Draft"); Assert.NotEqual(id, newDraft.Id);
        start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel discard {newDraft.Id}"); confirm = ConfirmLine(admin, start, "/parcel discard confirm ");
        Good(Parcels.AddSubplot(newDraft.Id, ParcelSubplot.Between(100, 100, 101, 101), admin.Player.PlayerUID));
        await admin.Say(confirm); Assert.False(Parcels.Find(newDraft.Id).IsDraft);
        Good(Parcels.Create("Ambiguous", 0, admin.Player.PlayerUID, out var ambiguous));
        var claim = LandClaim.CreateClaim("Unexpected", 1); claim.Description = ParcelNativeProtection.Marker(ambiguous!.Id); claim.Areas.Add(new(110, 0, 100, 111, World.Api.WorldManager.MapSizeY, 101)); World.Api.World.Claims.Add(claim);
        start = admin.Client.ChatLines().Count(); await admin.Say($"/parcel discard {ambiguous.Id}"); Assert.DoesNotContain(admin.Client.ChatLines().Skip(start), s => s.StartsWith("/parcel discard confirm ", StringComparison.Ordinal));
        Assert.Equal(ambiguous.Id, Parcels.Find(ambiguous.Id).Id); World.Api.World.Claims.Remove(claim);
        Parcels.Save(); Parcels.Load(); Assert.Throws<InvalidOperationException>(() => Parcels.Find(id)); NoEngineErrors();
    }
}
