using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SharedBillingCalendarAlignsAllThreeFeaturesAndPreservesRunningRatesAfterReload()
    {
        const string name = "Shared Calendar Town";
        using var selection = new SelectedMarker();
        var leader = await Ordinary("CalendarLeader");
        var member = await Ordinary("CalendarMember");
        await Found(leader, "town", name);
        await Join(leader, member, name);
        string factionId = Find(name)!.Id;
        Currencies();
        Configure(new() { Reach = 16, Founding = [], Upkeep = new("coins", 5, new(2, 0)) });
        Place(leader);
        Commit(leader, name, Preview(leader, name, "found"));
        LandFees();
        string parcelId = ClaimSelection(member, "Calendar Field", null);
        Good(Mod.Wilderness!.Claim(As(member), ["confirm", ClaimPreview(member)]));
        var parcels = Mod.Parcels!;
        var factions = Mod.Factions!;
        var economy = Mod.Economy!;
        Hold(leader, "game:gear-rusty", 50);
        Good(economy.Deposit(As(leader), "faction:" + factionId, "coins"));
        await leader.Say("/faction tax \"Shared Calendar Town\" draft coins 7 0 2 last");
        await leader.Say("/faction tax \"Shared Calendar Town\" enable");
        await leader.Say("/faction membertax \"Shared Calendar Town\" draft coins 3 2 last");
        await leader.Say("/faction membertax \"Shared Calendar Town\" rank leader 0");
        await leader.Say("/faction membertax \"Shared Calendar Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = parcels.Snapshot().Taxes.ActivePolicies[factionId].NextCutoff;
        Assert.Equal(opening, factions.MembershipTaxSnapshot().Active[factionId].NextCutoff);
        Assert.Equal(opening, Data.Upkeep.Schedules["town"].Cutoff);
        CrossUpkeep(calendar, opening);
        var parcelCycle = Assert.Single(parcels.Snapshot().Taxes.Cycles, c => c.ParcelId == parcelId);
        var memberCycle = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == member.Player.PlayerUID);
        var upkeepCycle = Assert.Single(Data.Upkeep.Cycles);
        Assert.Equal(parcelCycle.DueDay, memberCycle.DueDay);
        Assert.Equal(parcelCycle.DueDay, upkeepCycle.DueDay);
        Assert.Equal(opening + 2L * calendar.DaysPerMonth, parcelCycle.DueDay);

        await leader.Say("/faction tax \"Shared Calendar Town\" draft coins 11 0 2 last");
        await leader.Say("/faction tax \"Shared Calendar Town\" enable");
        await leader.Say("/faction membertax \"Shared Calendar Town\" draft coins 4 2 last");
        await leader.Say("/faction membertax \"Shared Calendar Town\" enable");
        Configure(new() { Reach = 16, Founding = [], Upkeep = new("coins", 9, new(2, 0)) });
        Assert.True(parcels.TaxScheduler!.Synchronize());
        factions.Load();
        parcels.Load();
        Assert.True(parcels.TaxScheduler!.Synchronize());
        Assert.Equal(7, parcels.Snapshot().Taxes.Cycles.Single(c => c.Id == parcelCycle.Id).Amount);
        Assert.Equal(3, factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == memberCycle.Id).Amount);
        Assert.Equal(5, Data.Upkeep.Cycles.Single(c => c.Id == upkeepCycle.Id).Amount);

        CrossUpkeep(calendar, parcelCycle.DueDay);
        Assert.Single(parcels.Snapshot().Taxes.Obligations, b => b.CycleId == parcelCycle.Id);
        Assert.NotNull(factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == memberCycle.Id).IssuanceOrder);
        Assert.True(Data.Upkeep.Cycles.Single(c => c.Id == upkeepCycle.Id).Issued);
        var nextParcel = Assert.Single(parcels.Snapshot().Taxes.Cycles, c => c.ParcelId == parcelId && c.Id != parcelCycle.Id);
        var nextMember = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == member.Player.PlayerUID && c.Id != memberCycle.Id);
        var nextUpkeep = Assert.Single(Data.Upkeep.Cycles, c => c.Id != upkeepCycle.Id);
        Assert.Equal(11, nextParcel.Amount);
        Assert.Equal(4, nextMember.Amount);
        Assert.Equal(9, nextUpkeep.Amount);
        Assert.Equal(nextParcel.DueDay, nextMember.DueDay);
        Assert.Equal(nextParcel.DueDay, nextUpkeep.DueDay);
        Assert.Equal(parcelCycle.DueDay + 2L * calendar.DaysPerMonth, nextParcel.DueDay);
        Assert.Single(economy.InspectRegister(Admin).TaxPayments, p => p.Upkeep && p.CycleId == upkeepCycle.Id);
        NoEngineErrors();
    }
}
