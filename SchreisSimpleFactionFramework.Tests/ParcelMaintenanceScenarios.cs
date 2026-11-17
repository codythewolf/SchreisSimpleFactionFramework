using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelMaintenanceSwitchesPoliciesAndCollectsOldestParcelBillFirst()
    {
        const string name = "Maintenance Governor";
        using var selection = new SelectedMarker();
        var governor = await Ordinary("UpkeepGovernor");
        var payer = await Ordinary("UpkeepPayer");
        var admin = await World.JoinPlayer("UpkeepAdmin");
        await Found(governor, "town", name);
        string creditor = Find(name)!.Id;
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, name, Preview(governor, name, "found"));
        LandFees();
        Currencies();

        string field = ClaimSelection(payer, "Upkeep Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        string exempt = ClaimSelection(governor, "Town Commons", name, x: 7);
        Good(Mod.Wilderness.Claim(As(governor), ["confirm", ClaimPreview(governor)]));
        Assert.Equal(creditor, Mod.Parcels!.Find(exempt).OwnerId);
        var parcels = Mod.Parcels!;
        var factions = Mod.Factions!;
        var economy = Mod.Economy!;
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);

        void Cross(long day)
        {
            ApproachTaxBoundary(calendar, day);
            TickPastTaxBoundary(calendar, day);
        }

        await governor.Say("/parcel maintenance draft coins 4 0.25");
        Assert.Empty(parcels.Snapshot().Taxes.Policies);
        await admin.Say("/parcel maintenance draft coins 4 0.25");
        await admin.Say("/parcel maintenance enable");
        long opening = parcels.Snapshot().Taxes.ActivePolicies["server"].NextCutoff;
        Cross(opening);
        var first = Assert.Single(parcels.Snapshot().Taxes.Cycles, cycle => cycle.ParcelId == field);
        Assert.Equal("server", first.CreditorId);
        Assert.Equal(5, first.Amount);
        Assert.Contains(parcels.Snapshot().Taxes.Cycles, cycle => cycle.ParcelId == exempt && cycle.CreditorId == "server");
        Cross(first.DueDay - 3);
        Assert.Contains(payer.Client.ChatLines(), line => line.Contains("Upcoming global maintenance") && line.Contains("Server treasury"));
        // Keep the governor current on the Commons maintenance bill so tax suspension does not interrupt this policy-transition test.
        Hold(governor, "game:gear-rusty", 5);
        Good(economy.Deposit(As(governor), "faction:" + creditor, "coins"));
        Cross(first.DueDay);
        Assert.Contains(parcels.Snapshot().Taxes.Obligations, bill => bill.CycleId == first.Id);
        var next = parcels.Snapshot().Taxes.Cycles.Single(cycle => cycle.ParcelId == field && cycle.Id != first.Id);
        var transfer = parcels.PreviewTaxTransfer(field, "player", payer.Player.PlayerUID);
        Assert.True(Assert.Single(transfer.Bills).GlobalMaintenance);
        Assert.True(Assert.Single(transfer.Cycles).GlobalMaintenance);

        await governor.Say("/faction tax \"Maintenance Governor\" draft coins 4 0");
        await governor.Say("/faction tax \"Maintenance Governor\" enable");
        var taxes = parcels.Snapshot().Taxes;
        Assert.Contains(taxes.ClosedCycles, cycle => cycle.CycleId == next.Id && cycle.Reason == ParcelTaxClosureReason.LostEligibility);
        Assert.Contains(taxes.ClosedCycles, cycle => taxes.Cycles.Any(open => open.ParcelId == exempt && open.Id == cycle.CycleId));
        Assert.Contains(taxes.Obligations, bill => bill.CycleId == first.Id);
        long taxOpening = taxes.ActivePolicies[creditor].NextCutoff;
        Cross(taxOpening);
        taxes = parcels.Snapshot().Taxes;
        var territorial = Assert.Single(taxes.Cycles, cycle => cycle.OpenedDay == taxOpening);
        Assert.Equal(creditor, territorial.CreditorId);
        Assert.Equal(field, territorial.ParcelId);

        Hold(payer, "game:gear-rusty", 4);
        Good(economy.Deposit(As(payer), "me", "coins"));
        Cross(territorial.DueDay);
        Assert.DoesNotContain(economy.InspectRegister(Admin).TaxPayments, payment => payment.CycleId == territorial.Id);
        Assert.Equal(4, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        Hold(payer, "game:gear-rusty", 1);
        Good(economy.Deposit(As(payer), "me", "coins"));
        Cross(territorial.DueDay + 1);
        var payment = Assert.Single(economy.InspectRegister(Admin).TaxPayments, p => p.CycleId == first.Id);
        Assert.Equal(first.Id, payment.CycleId);
        Assert.Equal("server", payment.CreditorId);
        Assert.Equal(10, TaxTestBalance("server", "server", "coins"));
        var log = new ParcelTaxCreditorLog(World.Api, parcels, factions, Mod.Currencies!);
        Assert.Contains("Global maintenance | Payment received", log.Handle(Admin, "server", ["incoming"]).Message);

        var paymentCommands = new ParcelTaxPaymentCommands(World.Api, parcels, factions, economy, Mod.Currencies!);
        Assert.Contains("Global maintenance | Paid", paymentCommands.Inspect(As(payer), [field]).Message);
        Assert.Contains("Territorial tax | Unpaid", paymentCommands.Inspect(As(payer), [field]).Message);

        await governor.Say("/faction tax \"Maintenance Governor\" disable");
        var fallback = parcels.Snapshot().Taxes.ActivePolicies["server"].NextCutoff;
        Cross(fallback);
        taxes = parcels.Snapshot().Taxes;
        Assert.Equal(2, taxes.Cycles.Count(cycle => cycle.OpenedDay == fallback && cycle.CreditorId == "server"));
        Assert.Contains(taxes.Obligations, bill => bill.CycleId == territorial.Id);

        parcels.Save();
        parcels.Load();
        Assert.Contains(parcels.Snapshot().Taxes.Cycles, cycle => cycle.OpenedDay == fallback && cycle.ParcelId == field);
        NoEngineErrors();
    }
}
