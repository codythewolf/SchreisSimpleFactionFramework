using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class CurrencyScenarios : StabilityScenarioBase
{
    private CurrencyService Service => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Currencies!;
    private IEnumerable<ItemSlot> Slots(ITestPlayer p) => new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
        .SelectMany(name => p.Player.InventoryManager.GetOwnInventory(name)).Where(s => s != null && s is not ItemSlotBackpack);
    private void Clear(ITestPlayer p) { foreach (var s in Slots(p)) { s.Itemstack = null; s.MarkDirty(); } }
    private void Held(ITestPlayer p, string code, string? mint = null)
    {
        var slot = p.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation(code)), 1);
        if (mint != null)
        {
            slot.Itemstack.Attributes.SetString("mint", mint);
            slot.Itemstack.Attributes.SetLong("coinType", mint == "Copper Mint" ? 9007199254740993L : 9007199254740995L);
            slot.Itemstack.Attributes.SetLong("coinShape", 7L);
        }
        slot.MarkDirty();
    }
    private async Task<ITestPlayer> Configure()
    {
        var admin = await World.JoinPlayer("CurrencyAdmin");
        await admin.Say("/currency create coins \"Test Currency\"");
        Held(admin, "game:gear-rusty");
        await admin.Say("/currency held");
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("game:gear-rusty"));
        await CaptureAndEnable(admin, 1, "Copper");
        Held(admin, "game:ingot-copper");
        await CaptureAndEnable(admin, 10, "Silver");
        Held(admin, "game:gear-temporal");
        await CaptureAndEnable(admin, 100, "Gold");
        await admin.Say("/currency enable coins true");
        Assert.True(Service.Snapshot().Currencies.ContainsKey("coins"), string.Join("\n", admin.Client.ChatLines()));
        Assert.True(Service.Snapshot().Currencies["coins"].Enabled, string.Join("\n", admin.Client.ChatLines()));
        Clear(admin);
        return admin;
    }
    private async Task<string> CaptureAndEnable(ITestPlayer admin, long value, string name)
    {
        await admin.Say("/currency capture coins");
        string id = Service.Snapshot().Currencies["coins"].Items.Last().Id;
        await admin.Say($"/currency name coins {id} \"{name}\"");
        await admin.Say($"/currency value coins {id} {value} confirm");
        await admin.Say($"/currency enableitem coins {id} true");
        Assert.True(Service.Snapshot().Currencies["coins"].Items.Single(i => i.Id == id).Enabled,
            string.Join("\n", admin.Client.ChatLines()));
        return id;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PresetInspectionListsLoadedPatternsAndRequiredAttributesWithoutChangingCatalogue()
    {
        var player = await Ordinary("PresetReader");
        await player.Say("/currency presets");
        Assert.Contains(player.Client.ChatLines(), line => line.Contains("No capture presets are configured."));
        Assert.True(Service.Edit(c => c.CapturePresets["coinage"] = new()
        {
            ["coin-*"] = new() { RequiredAttributes = ["coinType", "coinShape"] },
            ["coin-special"] = new() { RequiredAttributes = [] }
        }).Succeeded);
        string fingerprint = Service.Fingerprint;
        await player.Say("/currency presets");
        Assert.Contains(player.Client.ChatLines(), line => line.Contains("coinage:coin-* (prefix); required attributes: coinType, coinShape"));
        Assert.Contains(player.Client.ChatLines(), line => line.Contains("coinage:coin-special (exact); required attributes: none (item code only)"));
        Assert.Equal(fingerprint, Service.Fingerprint);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CaptureCreatesPersistentDisabledDraftAndEnablingRequiresConfiguration()
    {
        var admin = await World.JoinPlayer("CaptureAdmin");
        await admin.Say("/currency create coins Coins"); Clear(admin);
        await admin.Say("/currency capture coins");
        Assert.Empty(Service.Snapshot().Currencies["coins"].Items);
        Held(admin, "game:gear-rusty", "Copper Mint");
        await admin.Say("/currency capture coins");
        var item = Assert.Single(Service.Snapshot().Currencies["coins"].Items);
        string first = item.Id;
        Assert.Equal("1", first);
        Assert.False(item.Enabled); Assert.Null(item.DisplayName); Assert.Null(item.BaseUnits);
        Assert.Equal(3, item.CapturedAttributes.Count);
        Assert.Equal(item.CapturedAttributes, item.IdentityAttributes);
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains(first) && line.Contains("No capture preset matched"));
        await admin.Say($"/currency enableitem coins {first} true");
        Assert.False(Service.Snapshot().Currencies["coins"].Items[0].Enabled);
        await admin.Say($"/currency name coins {first} \"Copper Crown\"");
        await admin.Say($"/currency value coins {first} 1 confirm");
        await admin.Say("/currency enable coins true"); // A disabled one-unit draft cannot enable the currency.
        Assert.False(Service.Snapshot().Currencies["coins"].Enabled);
        await admin.Say($"/currency enableitem coins {first} true");
        await admin.Say("/currency enable coins true");
        await admin.Say("/currency capture coins"); // Duplicate predicates still reject, even for a draft.
        Assert.Single(Service.Snapshot().Currencies["coins"].Items);
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("Duplicate currency entry") && line.Contains(first));
        await admin.Say("/currency info coins");
        string inspection = admin.Client.ChatLines().Last(line => line.Contains("Captured Item Attributes:"));
        Assert.Equal(1, inspection.Split("coinType=").Length - 1);
        Assert.Equal(1, inspection.Split("coinShape=").Length - 1);
        Held(admin, "game:gear-temporal");
        await admin.Say("/currency capture coins");
        var second = Service.Snapshot().Currencies["coins"].Items.Last();
        Assert.Equal("2", second.Id); Assert.False(second.Enabled);
        Assert.Single(Service.Resolve("coins").Items);
        await admin.Say($"/currency enableitem coins {first} false");
        Assert.True(Service.Snapshot().Currencies["coins"].Items[0].Enabled); // Preserve enabled unit requirement.
        await admin.Say("/currency reload");
        Assert.Equal(new[] { first, second.Id }, Service.Snapshot().Currencies["coins"].Items.Select(i => i.Id));
        Assert.Null(Service.Snapshot().Currencies["coins"].Items[1].BaseUnits);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CapturePresetsSelectKeysPreserveSnapshotAndRejectMissingRequiredAttributes()
    {
        var admin = await World.JoinPlayer("PresetAdmin");
        await admin.Say("/currency create coins Coins");
        Assert.True(Service.Edit(c => c.CapturePresets["game"] = new()
        {
            ["gear-*"] = new() { RequiredAttributes = ["missing"] },
            ["gear-rusty"] = new() { RequiredAttributes = ["coinType", "coinShape"] }
        }).Succeeded);
        Held(admin, "game:gear-rusty", "Copper Mint");
        await admin.Say("/currency capture coins");
        var item = Assert.Single(Service.Snapshot().Currencies["coins"].Items);
        Assert.Equal("game:gear-rusty", item.CapturePreset);
        Assert.Equal(3, item.CapturedAttributes.Count); Assert.Equal(2, item.IdentityAttributes.Count);
        Assert.False(item.IdentityAttributes.ContainsKey("mint"));
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("Capture preset 'game:gear-rusty' used"));
        Assert.Equal(9007199254740993L, Service.CreateStack(item).Attributes.GetLong("coinType"));
        Held(admin, "game:gear-temporal");
        await admin.Say("/currency capture coins");
        Assert.Single(Service.Snapshot().Currencies["coins"].Items);
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("requires missing attribute 'missing'"));
        await admin.Say($"/currency attributes coins {item.Id} mint none");
        Assert.Single(Service.Snapshot().Currencies["coins"].Items[0].IdentityAttributes);
        Assert.Single(Service.Snapshot().Currencies["coins"].Items[0].OutputAttributes);
        await admin.Say($"/currency attributes coins {item.Id} absent none");
        Assert.Single(Service.Snapshot().Currencies["coins"].Items[0].IdentityAttributes);
        await admin.Say("/currency reload");
        Assert.Equal("game:gear-rusty", Service.Snapshot().Currencies["coins"].Items[0].CapturePreset);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NumericIdsRemainStableAcrossMoveDeleteAndReloadAndAttributeOrderDoesNotHideDuplicates()
    {
        var admin = await World.JoinPlayer("ReadableAdmin");
        await admin.Say("/currency create coins Coins");
        Held(admin, "game:gear-rusty", "Copper Mint");
        var slot = admin.Player.InventoryManager.ActiveHotbarSlot;
        var nested = new Vintagestory.API.Datastructures.TreeAttribute();
        nested.SetString("a", "first"); nested.SetLong("b", 2);
        slot.Itemstack!.Attributes["details"] = nested;
        await admin.Say("/currency capture coins");
        Assert.Equal("1", Assert.Single(Service.Snapshot().Currencies["coins"].Items).Id);
        var reordered = new Vintagestory.API.Datastructures.TreeAttribute();
        reordered.SetLong("b", 2); reordered.SetString("a", "first");
        slot.Itemstack!.Attributes["details"] = reordered;
        await admin.Say("/currency capture coins");
        Assert.Single(Service.Snapshot().Currencies["coins"].Items);
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("Duplicate currency entry"));
        Held(admin, "game:gear-rusty", "Gold Mint");
        await admin.Say("/currency capture coins");
        Assert.Equal("2", Service.Snapshot().Currencies["coins"].Items[1].Id);
        await admin.Say("/currency move coins 1 2");
        Assert.Equal("1", Service.Snapshot().Currencies["coins"].Items[1].Id);
        await admin.Say("/currency removeitem coins 2");
        await admin.Say("/currency reload");
        await admin.Say("/currency capture coins");
        Assert.Equal(new[] { "1", "3" }, Service.Snapshot().Currencies["coins"].Items.Select(i => i.Id));
        // Configuration edits and reloads must also reject duplicate snapshots, independently of selected matching keys.
        string fingerprint = Service.Fingerprint;
        var duplicate = Service.Edit(c =>
        {
            var copy = System.Text.Json.JsonSerializer.Deserialize<CurrencyItemDefinition>(
                System.Text.Json.JsonSerializer.Serialize(c.Currencies["coins"].Items[0]))!;
            copy.Id = "duplicate"; c.Currencies["coins"].Items.Add(copy);
        });
        Assert.False(duplicate.Succeeded); Assert.Contains("Duplicate currency entry", duplicate.Message);
        Assert.Equal(fingerprint, Service.Fingerprint);
        var reused=Service.Edit(c=>c.Currencies["coins"].Items.Add(new(){Id="2",ItemCode="game:ingot-tin",Enabled=false}));
        Assert.False(reused.Succeeded);Assert.Contains("retired",reused.Message);Assert.Equal(fingerprint,Service.Fingerprint);
        var duplicateId=Service.Edit(c=>c.Currencies["coins"].Items.Add(new(){Id="1",ItemCode="game:ingot-tin",Enabled=false}));
        Assert.False(duplicateId.Succeeded);Assert.Equal(fingerprint,Service.Fingerprint);
        var invalid=Service.Snapshot();invalid.Currencies["coins"].Items[1].Id="1";World.Api.StoreModConfig(invalid,CurrencyService.ConfigName);
        Assert.False(Service.Load().Succeeded);Assert.Equal(fingerprint,Service.Fingerprint);World.Api.StoreModConfig(Service.Snapshot(),CurrencyService.ConfigName);Assert.True(Service.Load().Succeeded);
        NoEngineErrors();
    }

    private string EntryId(string name) => Service.Snapshot().Currencies["coins"].Items.Single(i => i.DisplayName == name).Id;
    private long Balance(ITestPlayer player) => Service.Resolve("coins").Items.Sum(item =>
        Slots(player).Where(s => !s.Empty && CurrencyService.Matches(item, s.Itemstack)).Sum(s => (long)s.StackSize * item.BaseUnits!.Value));
    private async Task<string> Preview(ITestPlayer payer, ITestPlayer recipient, long cost)
    {
        int start = payer.Client.ChatLines().Count();
        await payer.Say($"/currency pay {recipient.Player.PlayerName} coins {cost}");
        return payer.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n')).Single(s => s.StartsWith("/currency confirm "));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PaymentReturnsChangeAndRepeatedConfirmationUsesOnePosting()
    {
        await Configure();
        var alice = await Ordinary("CoinAlice"); var bob = await Ordinary("CoinBob");
        Clear(alice); Clear(bob);
        var backpack = alice.Player.InventoryManager.GetOwnInventory(GlobalConstants.backpackInvClassName);
        var bagSlot = backpack.First(s => s is ItemSlotBackpack);
        bagSlot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:backpack-normal")), 1);
        bagSlot.MarkDirty(); await World.Ticks(3);
        var bagStorage = backpack.First(s => s is not ItemSlotBackpack);
        bagStorage.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")), 1);
        bagStorage.MarkDirty();
        string confirm = await Preview(alice, bob, 37);
        const string prefix = "Confirm within 60 seconds by typing: ";
        string shortForm = alice.Client.ChatLines().SelectMany(line => line.Split('\n'))
            .Last(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        Assert.StartsWith("/currency confirm \"CoinBob\" q-", shortForm);
        Assert.Equal(100, Balance(alice)); Assert.Equal(0, Balance(bob));
        await alice.Say(shortForm);
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        Assert.Equal("game:backpack-normal", bagSlot.Itemstack!.Item.Code.ToString());
        Assert.Equal(3, Slots(alice).Where(s => !s.Empty && s.Itemstack.Item.Code.ToString() == "game:gear-rusty").Sum(s => s.StackSize));
        await alice.Say(confirm);
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        var replay = Service.Pay(alice.Player, bob.Player, new() { CurrencyId = "coins", BaseUnits = 37 }, confirm.Split(' ').Last(), Service.Fingerprint);
        Assert.True(replay.Succeeded, replay.Message);
        string id = confirm.Split(' ').Last();
        var altered = Service.Pay(alice.Player, bob.Player, new() { CurrencyId = "coins", BaseUnits = 38 }, id, Service.Fingerprint);
        Assert.False(altered.Succeeded);
        await bob.Say(confirm);
        Assert.Contains(bob.Client.ChatLines(), line => line.Contains("does not match"));
        string alias = RecordAlias.Format(RecordAlias.Transaction, id);
        int start = bob.Client.ChatLines().Count();
        await bob.Say("/currency ledger " + alias);
        Assert.Contains(bob.Client.ChatLines().Skip(start), line => line.Contains(id + ": carried payment") && line.Contains(alias));
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        var receipt = Assert.Single(Service.Journal.Transactions);
        Assert.Equal("committed", receipt.State); Assert.True(receipt.EvidenceOnly);
        var posting = Assert.Single(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Economy!.InspectRegister(new Caller
            { Type = EnumCallerType.Console, CallerPrivileges = [Vintagestory.API.Server.Privilege.controlserver] }).Transactions, t => t.Id == id);
        Assert.Equal(TransactionState.Posted, posting.State);
        Assert.Equal(new WalletPaymentTerms(bob.Player.PlayerUID, "coins", 37), posting.WalletPayment);
        Assert.Equal([new TransactionLeg("inventory:" + alice.Player.PlayerUID, "coins", -37),
            new TransactionLeg("inventory:" + bob.Player.PlayerUID, "coins", 37)], posting.Legs);
        await alice.Say($"/currency value coins {EntryId("Gold")} 1000 confirm");
        Assert.Equal(100, Service.Resolve("coins").Items.Single(i => i.DisplayName == "Gold").BaseUnits);
        await Disconnect(alice, bob);
        alice = await Ordinary("CoinAlice"); bob = await Ordinary("CoinBob");
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CurrencyOnlyFoundingConsumesPriceAndFailedFoundingRefundsEverything()
    {
        var admin = await Configure();
        await admin.Say("/currency cost town coins 37");
        await admin.Say("/factiontype requirement remove town game:gear-rusty");
        var alice = admin; Clear(alice);
        await alice.GiveItem("game:gear-temporal", 1);
#if SSFF_DEVELOPER_DIAGNOSTICS
        await alice.Say("/factiongroupdebug failnextcreation");
        await alice.Say("/faction create town \"Currency Town\"");
        Assert.Null(Find("Currency Town"));
        Assert.Equal(100, Balance(alice));
        Assert.DoesNotContain(World.Api.Groups.PlayerGroupsById.Values, g => g.OwnerUID == alice.Player.PlayerUID);
        Assert.Equal("rolledback", Assert.Single(Service.Journal.Transactions).State);
#endif
        int priorTransactions = Service.Journal.Transactions.Count;
        await alice.Say("/faction requirements town");
        Assert.Contains(alice.Client.ChatLines(), s => s.Contains("Currency: 37 coins"));
        await alice.Say("/faction create town \"Currency Town\"");
        await World.Until(() => Find("Currency Town") != null);
        Assert.Equal(63, Balance(alice));
        Assert.Contains(Slots(alice), s => !s.Empty && s.Itemstack.Attributes.GetString("schreissimplefactions:factionid") == Find("Currency Town")!.Id);
        Assert.Equal(priorTransactions + 1, Service.Journal.Transactions.Count);
        var committed = Service.Journal.Transactions.Last();
        committed.State = "prepared";
        SaveJournalRecord(committed); // Simulate the action saved before the final journal update.
        foreach (var change in committed.Slots)
            alice.Player.InventoryManager.GetOwnInventory(change.Inventory)![change.Index]!.Itemstack = CurrencyInventoryPlan.Decode(change.Before, World.Api.World);
        alice.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey, committed.PreviousReceipts[alice.Player.PlayerUID]);
        Service.Journal.Load(); Service.Journal.EnsureReady(alice.Player);
        Assert.Equal(63, Balance(alice)); Assert.Equal("committed", Service.Journal.Transactions.Last().State);
        Assert.NotNull(Find("Currency Town"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FullInventoriesRejectWithoutTakingCurrencyOrDroppingChange()
    {
        await Configure(); var alice = await Ordinary("FullAlice"); var bob = await Ordinary("FullBob");
        Clear(alice); Clear(bob);
        foreach (var s in Slots(alice)) { var item = World.Api.World.GetItem(new AssetLocation("game:ingot-copper"))!; s.Itemstack = new ItemStack(item, item.MaxStackSize); s.MarkDirty(); }
        var gold = Slots(alice).First(); gold.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")), 1); gold.MarkDirty();
        long before = Balance(alice);
        // No copper ones and only a single slot freed: change needs both silver and copper stacks.
        await alice.Say("/currency pay FullBob coins 37");
        Assert.Equal(before, Balance(alice)); Assert.Equal(0, Balance(bob)); Assert.Empty(Service.Journal.Transactions);
        Clear(alice); await alice.GiveItem("game:gear-temporal", 1);
        foreach (var s in Slots(bob)) { var item = World.Api.World.GetItem(new AssetLocation("game:gear-temporal"))!; s.Itemstack = new ItemStack(item, item.MaxStackSize); s.MarkDirty(); }
        await alice.Say("/currency pay FullBob coins 37");
        Assert.Equal(100, Balance(alice)); Assert.Empty(Service.Journal.Transactions);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SelectedAttributesDistinguishItemsAndOutputPreservesIdentity()
    {
        var admin = await World.JoinPlayer("MintAdmin");
        await admin.Say("/currency create coins Coins");
        Held(admin, "game:gear-rusty", "Copper Mint");
        await CaptureAndEnable(admin, 1, "Copper");
        Held(admin, "game:gear-rusty", "Gold Mint");
        await CaptureAndEnable(admin, 100, "Gold");
        await admin.Say("/currency enable coins true");
        var alice = await Ordinary("MintAlice"); var bob = await Ordinary("MintBob"); Clear(alice); Clear(bob);
        Held(alice, "game:gear-rusty", "Gold Mint");
        alice.Player.InventoryManager.ActiveHotbarSlot.Itemstack!.Attributes.SetString("irrelevant", "allowed");
        string confirm = await Preview(alice, bob, 37); await alice.Say(confirm);
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        Assert.All(Slots(bob).Where(s => !s.Empty), s =>
        {
            Assert.Equal("Copper Mint", s.Itemstack!.Attributes.GetString("mint"));
            Assert.Equal(9007199254740993L, s.Itemstack.Attributes.GetLong("coinType"));
            Assert.Equal(7L, s.Itemstack.Attributes.GetLong("coinShape"));
            Assert.IsType<Vintagestory.API.Datastructures.LongAttribute>(s.Itemstack.Attributes["coinType"]);
            Assert.False(s.Itemstack.Attributes.HasAttribute("irrelevant"));
        });
        await admin.Say("/currency info coins");
        Assert.Contains(admin.Client.ChatLines(), line => line.Contains("coinType=9007199254740993"));
        await admin.Say($"/currency removeitem coins {EntryId("Copper")}");
        Assert.Equal(2, Service.Resolve("coins").Items.Count);
        await admin.Say("/currency capture coins");
        Assert.Equal(2, Service.Resolve("coins").Items.Count);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CatalogueChangesInvalidateQuotesAndReferencedCurrenciesCannotBeDeleted()
    {
        var admin = await Configure(); var alice = await Ordinary("QuoteAlice"); var bob = await Ordinary("QuoteBob");
        Clear(alice); Clear(bob); await alice.GiveItem("game:gear-temporal", 1);
        string confirm = await Preview(alice, bob, 37);
        await admin.Say($"/currency value coins {EntryId("Gold")} 200 confirm");
        await alice.Say(confirm);
        Assert.Equal(200, Balance(alice)); Assert.Equal(0, Balance(bob)); Assert.Empty(Service.Journal.Transactions);
        await admin.Say("/currency cost town coins 37");
        await admin.Say("/currency remove coins");
        Assert.Contains("coins", Service.Snapshot().Currencies.Keys);
        await admin.Say("/currency reload");
        Assert.Equal(37, Service.FoundingCost("town")!.BaseUnits);
        await admin.Say($"/currency move coins {EntryId("Copper")} 3");
        Assert.Equal(EntryId("Copper"), Service.Snapshot().Currencies["coins"].Items[2].Id);
        await admin.Say("/currency clearcost town");
        Assert.Null(Service.FoundingCost("town"));
        await admin.Say("/currency remove coins");
        Assert.Empty(Service.Snapshot().Currencies);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FoundingRetainsRequiredItemsEvenWhenTheyAreAcceptedCurrency()
    {
        var admin = await Configure();
        await admin.Say("/currency cost town coins 37");
        await admin.Say("/factiontype requirement remove town game:gear-rusty");
        await admin.Say("/factiontype requirement set town game:gear-temporal 1 keep");
        var alice = await Ordinary("RetainAlice"); Clear(alice);
        await alice.GiveItem("game:gear-temporal", 1);
        await alice.Say("/faction create town RetainedTown");
        Assert.Null(Find("RetainedTown")); Assert.Equal(100, Balance(alice));
        // Temporal gears are non-stackable. Place the second coin in another storage slot.
        var secondCoin = Slots(alice).First(slot => slot.Empty);
        secondCoin.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")), 1);
        secondCoin.MarkDirty();
        Assert.Equal(200, Balance(alice));
        int start = alice.Client.ChatLines().Count();
        await alice.Say("/faction create town RetainedTown");
        Assert.True(Find("RetainedTown") != null, string.Join("\n", alice.Client.ChatLines().Skip(start)));
        await World.Until(() => Find("RetainedTown") != null);
        Assert.Equal(163, Balance(alice));
        Assert.Equal(1, Slots(alice).Where(s => !s.Empty && s.Itemstack.Item.Code.ToString() == "game:gear-temporal").Sum(s => s.StackSize));
        NoEngineErrors();
    }

    private void SaveJournalRecord(CurrencyTransaction record)
    {
        string root = World.Api.GetOrCreateDataPath("FactionFrameworkCurrency");
        string directory = Directory.GetDirectories(root).Single();
        File.WriteAllText(Path.Combine(directory, record.Id + ".json"), JsonSerializer.Serialize(record));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PreparedFoundingWithoutPersistedActionRestoresOriginalCurrency()
    {
        await Configure(); var alice = await Ordinary("AbortAlice"); Clear(alice);
        await alice.GiveItem("game:gear-temporal", 1);
        var inventory = new CurrencyInventoryPlan(World.Api.World);
        Service.Prepare(inventory, alice.Player, new() { CurrencyId = "coins", BaseUnits = 37 });
        var record = new CurrencyTransaction { Id = Guid.NewGuid().ToString("N"), Sequence = 1,
            Kind = "founding", ActionId = Guid.NewGuid().ToString("N"), PayerUid = alice.Player.PlayerUID,
            State = "prepared", PreviousReceipts = new() { [alice.Player.PlayerUID] = 0 }, Slots = inventory.Records() };
        SaveJournalRecord(record); inventory.Apply(); // Interrupt between deduction and faction persistence.
        Assert.Equal(63, Balance(alice));
        Service.Journal.Load(); Service.Journal.EnsureReady(alice.Player);
        Assert.Equal(100, Balance(alice)); Assert.Equal("rolledback", Assert.Single(Service.Journal.Transactions).State);
        Service.Journal.Load(); Service.Journal.EnsureReady(alice.Player);
        Assert.Equal(100, Balance(alice));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RefusedWalletPostingRestoresBothInventories()
    {
        await Configure();
        var alice = await Ordinary("RollAlice"); var bob = await Ordinary("RollBob");
        Clear(alice); Clear(bob); await alice.GiveItem("game:gear-temporal", 1);
        string confirm = await Preview(alice, bob, 37);
        string id = confirm.Split(' ').Last();
        bool refused = false;
        using (new RegisterWriteFault((key, bytes) =>
        {
            if (refused || key != "schreissimplefactions:factiondata") return;
            var data = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            if (!data.Economy.Transactions.Any(t => t.Id == id && t.State == TransactionState.Posted)) return;
            refused = true;
            throw new InvalidOperationException("Simulated failure saving the wallet posting.");
        }, (_, _) => { }))
        {
            await alice.Say(confirm);
        }
        Assert.True(refused);
        var posting = Assert.Single(Service.TransactionEconomy!.Data().Transactions, t => t.Id == id);
        Assert.Equal(TransactionState.Rejected, posting.State);
        Assert.Empty(posting.Legs);
        Assert.Equal("rolledback", Assert.Single(Service.Journal.Transactions).State);
        await alice.Say(confirm);
        Assert.Equal(100, Balance(alice)); Assert.Equal(0, Balance(bob));
        Assert.Single(Service.Journal.Transactions);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingWalletReceiptBlocksBothParticipants()
    {
        await Configure();
        var alice = await Ordinary("MissingAlice"); var bob = await Ordinary("MissingBob");
        Clear(alice); Clear(bob); await alice.GiveItem("game:gear-temporal", 1);
        await alice.Say(await Preview(alice, bob, 37));
        var receipt = Assert.Single(Service.Journal.Transactions);
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        string worldKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(world)));
        string path = Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkCurrency/" + worldKey), receipt.Id + ".json");
        var contents = File.ReadAllBytes(path);
        try
        {
            File.Delete(path);
            Service.Journal.Load();
            var economy = Service.TransactionEconomy!;
            economy.ReconcileTransactionReceipts(alice.Player.PlayerUID);
            Assert.True(economy.RecordedWalletPayment(receipt.Id, alice.Player.PlayerUID)!.RequiresRecovery);
            Assert.Throws<RecoveryRequiredException>(() => Service.Journal.EnsureReady(alice.Player));
            Assert.Throws<RecoveryRequiredException>(() => Service.Journal.EnsureReady(bob.Player));
            Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        }
        finally
        {
            File.WriteAllBytes(path, contents);
            Service.Journal.Load();
        }
        Service.Journal.EnsureReady(alice.Player);
        Service.Journal.EnsureReady(bob.Player);
        Service.TransactionEconomy!.ReconcileTransactionReceipts(bob.Player.PlayerUID);
        Assert.True(Service.TransactionEconomy.RecordedWalletPayment(receipt.Id, alice.Player.PlayerUID)!.Succeeded);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task JournalReplayRestoresMissingInventoryOnceAndAmbiguousStateBlocks()
    {
        await Configure(); var alice = await Ordinary("RecoverAlice"); var bob = await Ordinary("RecoverBob");
        Clear(alice); Clear(bob); await alice.GiveItem("game:gear-temporal", 1);
        await alice.Say(await Preview(alice, bob, 37));
        var record = Assert.Single(Service.Journal.Transactions);
        // Simulate inventory save lagging behind the durable payment decision.
        foreach (var change in record.Slots.Where(s => s.PlayerUid == alice.Player.PlayerUID))
            alice.Player.InventoryManager.GetOwnInventory(change.Inventory)![change.Index]!.Itemstack = CurrencyInventoryPlan.Decode(change.Before, World.Api.World);
        alice.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey, 0);
        Service.Journal.Load(); Service.Journal.EnsureReady(alice.Player);
        Assert.Equal(63, Balance(alice));
        Service.Journal.Load(); Service.Journal.EnsureReady(alice.Player);
        Assert.Equal(63, Balance(alice)); Assert.Equal(37, Balance(bob));
        alice.Player.Entity.Attributes.SetLong(CurrencyJournal.ReceiptKey, 0);
        var first = record.Slots.First(s => s.PlayerUid == alice.Player.PlayerUID);
        alice.Player.InventoryManager.GetOwnInventory(first.Inventory)![first.Index]!.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-temporal")), 2);
        Service.Journal.Load();
        Assert.Throws<InvalidOperationException>(() => Service.Journal.EnsureReady(alice.Player));
        Assert.Equal("review", Assert.Single(Service.Journal.Transactions).State);
    }
}
