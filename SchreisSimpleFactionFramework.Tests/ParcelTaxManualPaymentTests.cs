using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxManualPaymentSelectsBillAndRechecksOwnerAndLedgerPermissions()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("ManualTaxGov");
        var payer = await Ordinary("ManualTaxPayer");
        var leader = await Ordinary("ManualTaxLeader");
        var delegatePlayer = await Ordinary("ManualTaxDeputy");
        await Found(governor, "town", "Manual Tax Town");
        await Found(leader, "town", "Manual Tenant");
        await Join(leader, delegatePlayer, "Manual Tenant");
        await leader.Say("/faction setrank \"Manual Tenant\" ManualTaxDeputy officer");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Manual Tax Town", Preview(governor, "Manual Tax Town", "found"));
        LandFees();
        Currencies();
        string id = ClaimSelection(payer, "Manual Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var manual = new ParcelTaxPaymentCommands(World.Api, parcels, Mod.Factions!, economy, Mod.Currencies!);
        string creditor = Find("Manual Tax Town")!.Id;
        var snapshot = parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var old = snapshot.Taxes.StartCycle(parcel, creditor, new("coins", 6, 0), today - 4, today - 3);
        var newer = snapshot.Taxes.StartCycle(parcel, creditor, new("coins", 3, 0), today - 2, today - 1);
        snapshot.Taxes.Issue(old.Id, today);
        snapshot.Taxes.Issue(newer.Id, today);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();

        Assert.False(manual.Inspect(As(delegatePlayer), [id]).Succeeded);
        Good(economy.Freeze(Admin, "faction:" + creditor, true, "Hold manual tax payment"));
        Hold(payer, "game:gear-rusty", 10);
        string rejectedToken = Confirmation(manual.Pay(As(payer), [id, newer.Id]), "/parcel taxpay confirm ");
        using (new ManualTaxStoreFault(newer.Id))
        {
            var rejected = manual.Pay(As(payer), ["confirm", rejectedToken]);
            Assert.False(rejected.Succeeded);
            Assert.False(rejected.RequiresRecovery);
        }
        Assert.Equal(10, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Empty(economy.InspectRegister(Admin).TaxPayments);
        Assert.Equal("rolledback", Mod.Currencies!.Journal.Transactions.Single(t => t.Id == rejectedToken).State);
        int before = payer.Client.ChatLines().Count();
        await payer.Say($"/parcel taxpay \"Manual Tax Field\" {newer.Id}");
        string confirmation = payer.Client.ChatLines().Skip(before).SelectMany(line => line.Split('\n'))
            .Single(line => line.StartsWith("/parcel taxpay confirm ", StringComparison.Ordinal));
        await payer.Say(confirmation);
        Assert.Equal(7, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        var inventory = Assert.Single(economy.InspectRegister(Admin).TaxPayments);
        Assert.Equal(newer.Id, inventory.CycleId);
        Assert.True(inventory.Held);
        Assert.Equal(payer.Player.PlayerUID, inventory.InventoryPayerUid);
        Assert.Equal(newer.Id, inventory.FundingId);
        await payer.Say(confirmation);
        Assert.Equal(7, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Contains("Funded, awaiting delivery", manual.Inspect(As(payer), [id]).Message);
        Mod.Factions!.Load();
        Mod.Currencies!.Journal.Load();
        Mod.Currencies.Journal.EnsureReady(payer.Player);
        Assert.Equal("rolledback", Mod.Currencies.Journal.Transactions.Single(t => t.Id == rejectedToken).State);
        Assert.Equal("committed", Mod.Currencies.Journal.Transactions.Single(t => t.Id == inventory.FundingTransactionId).State);
        parcels.Load();
        Assert.Equal(inventory, Assert.Single(economy.InspectRegister(Admin).TaxPayments));
        Good(economy.Freeze(Admin, "faction:" + creditor, false, "Deliver manual tax payment"));

        string stale = Confirmation(manual.Pay(As(payer), [id, old.Id]), "/parcel taxpay confirm ");
        var admin = new ParcelAdministratorTransferService(World.Api, parcels, Mod.Factions!);
        var assigned = admin.Handle(Admin, [id, "faction", "Manual Tenant"]);
        Good(admin.Handle(Admin, ["confirm", Confirmation(assigned, "/parcel owner confirm ")]));
        Assert.False(manual.Pay(As(payer), ["confirm", stale]).Succeeded);
        Assert.Equal(7, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);

        Deposit(leader, "Manual Tenant", "game:gear-rusty", "coins", 9);
        await leader.Say("/faction rank \"Manual Tenant\" permission officer PayParcelTaxes true");
        Assert.False(manual.Inspect(As(delegatePlayer), [id]).Succeeded);
        Assert.False(manual.Pay(As(delegatePlayer), [id, old.Id, "ledger", "faction:Manual Tenant"]).Succeeded);
        await leader.Say("/faction rank \"Manual Tenant\" permission officer ViewParcelTaxBills true");
        Good(manual.Inspect(As(delegatePlayer), [id]));
        await leader.Say("/faction rank \"Manual Tenant\" permission officer LedgerPay true");
        string token = Confirmation(manual.Pay(As(delegatePlayer), [id, old.Id, "ledger", "faction:Manual Tenant"]), "/parcel taxpay confirm ");
        await leader.Say("/faction rank \"Manual Tenant\" permission officer LedgerPay false");
        Assert.False(manual.Pay(As(delegatePlayer), ["confirm", token]).Succeeded);
        Assert.Equal(9, Ledger("Manual Tenant", "coins"));
        await leader.Say("/faction rank \"Manual Tenant\" permission officer LedgerPay true");
        token = Confirmation(manual.Pay(As(delegatePlayer), [id, old.Id, "ledger", "faction:Manual Tenant"]), "/parcel taxpay confirm ");
        Good(manual.Pay(As(delegatePlayer), ["confirm", token]));
        Assert.Equal(3, Ledger("Manual Tenant", "coins"));
        Assert.Equal(9, Ledger("Manual Tax Town", "coins"));
        Assert.Equal(2, economy.InspectRegister(Admin).TaxPayments.Count);
        Assert.Empty(parcels.PreviewTaxTransfer(id, "faction", Find("Manual Tenant")!.Id).Bills);
        var loggedError = Assert.Single(World.BootDiagnostics, entry => entry.Level is EnumLogType.Error or EnumLogType.Fatal);
        Assert.Contains("Injected tax payment write failure.", loggedError.Message);
    }


    private sealed class ManualTaxStoreFault : IDisposable
    {
        private readonly Harmony harmony = new("factionframework.test.manual-tax-payment");
        private static string? billId;

        public ManualTaxStoreFault(string bill)
        {
            billId = bill;
            var store = AccessTools.Method(typeof(WorldRegisterCommit), nameof(WorldRegisterCommit.Store));
            harmony.Patch(store, prefix: new HarmonyMethod(typeof(ManualTaxStoreFault).GetMethod(nameof(BeforeStore))!));
        }

        public static void BeforeStore(string key, byte[] candidate)
        {
            if (key != "schreissimplefactions:factiondata" || billId == null
                || !JsonSerializer.Deserialize<FactionWorldData>(candidate)!.Economy.TaxPayments.Any(p => p.CycleId == billId)) return;
            billId = null;
            throw new IOException("Injected tax payment write failure.");
        }

        public void Dispose()
        {
            billId = null;
            harmony.UnpatchAll(harmony.Id);
        }
    }

}
