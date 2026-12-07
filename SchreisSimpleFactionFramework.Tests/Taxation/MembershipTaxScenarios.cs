using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MembershipTaxSharesCutoffAndPreservesRankSnapshots()
    {
        const string name = "Dues Test Town";
        const string dues = "/faction membertax \"Dues Test Town\" ";
        using var selection = new SelectedMarker();
        var leader = await Ordinary("DuesLeader");
        var member = await Ordinary("DuesMember");
        var initiate = await Ordinary("DuesInitiate");
        await Found(leader, "town", name);
        await Join(leader, member, name);
        await leader.Say("/faction rank \"Dues Test Town\" entry initiate");
        await Join(leader, initiate, name);
        Configure(new() { Reach = 16, Founding = [] });
        Place(leader);
        Commit(leader, name, Preview(leader, name, "found"));
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(member, "Dues Field", null);
        Good(Mod.Wilderness!.Claim(As(member), ["confirm", ClaimPreview(member)]));
        var factions = Mod.Factions!;
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        string creditor = Find(name)!.Id;

        await leader.Say("/faction tax \"Dues Test Town\" draft coins 5 0");
        await leader.Say("/faction tax \"Dues Test Town\" enable");
        await leader.Say(dues + "draft coins 10");
        await leader.Say(dues + "rank officer 0");
        await leader.Say(dues + "rank leader 0");
        await leader.Say(dues + "enable");

        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        void Cross(long boundary)
        {
            ApproachTaxBoundary(calendar, boundary);
            TickPastTaxBoundary(calendar, boundary);
        }

        long opening = factions.MembershipTaxSnapshot().Active[creditor].NextCutoff;
        Assert.Equal(opening, parcels.Snapshot().Taxes.ActivePolicies[creditor].NextCutoff);
        Cross(opening);
        var cycle = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == member.Player.PlayerUID);
        Assert.Equal(10, cycle.Amount);
        Assert.DoesNotContain(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == initiate.Player.PlayerUID);
        await leader.Say("/faction setrank \"Dues Test Town\" DuesMember officer");

        int prior = member.Client.ChatLines().Count();
        Cross(cycle.DueDay - 3);
        Assert.Single(member.Client.ChatLines().Skip(prior), line => line.Contains("Upcoming parcel tax")
            && line.Contains("Upcoming membership dues"));

        Hold(member, "game:gear-rusty", 5);
        Good(economy.Deposit(As(member), "me", "coins"));
        Cross(cycle.DueDay);
        var recorded = factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == cycle.Id);
        Assert.NotNull(recorded.IssuanceOrder);
        Assert.Equal(10, recorded.Amount);
        Assert.Equal(0, factions.MembershipTaxSnapshot().Cycles.Single(c => c.PlayerUid == member.Player.PlayerUID && c.Id != cycle.Id).Amount);
        Assert.Single(parcels.Snapshot().Taxes.Obligations);
        Assert.Empty(economy.InspectRegister(Admin).TaxPayments);
        Assert.Equal(5, TaxTestBalance("player", member.Player.PlayerUID, "coins"));

        var taxCommands = new ParcelTaxPaymentCommands(World.Api, parcels, factions, economy, Mod.Currencies!);
        var parcelBill = Assert.Single(parcels.Snapshot().Taxes.Obligations);
        string parcelPayment = Confirmation(taxCommands.Pay(As(member), [parcelId, parcelBill.CycleId, "ledger", "me"]), "/parcel taxpay confirm ");
        Good(taxCommands.Pay(As(member), ["confirm", parcelPayment]));
        await leader.Say("/faction setrank \"Dues Test Town\" DuesMember initiate");
        var cleared = factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == cycle.Id);
        Assert.Equal("Direct full membership ended", cleared.Clearance?.Reason);
        Assert.Single(economy.InspectRegister(Admin).TaxPayments, payment => !payment.Membership);
        Assert.Null(factions.CurrentMembershipTaxBill(cycle.Id, cycle.DueDay));
        factions.Load();
        Assert.Equal(cleared, factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == cycle.Id));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MembershipTaxFundsAtCutoffBeforeDepartureAndSharesLogScopes()
    {
        const string name = "Dues Cutoff Town";
        var leader = await Ordinary("DuesCutLeader");
        var payer = await Ordinary("DuesCutPayer");
        await Found(leader, "town", name);
        await Join(leader, payer, name);
        Currencies();
        var factions = Mod.Factions!;
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        string creditor = Find(name)!.Id;
        await leader.Say("/faction membertax \"Dues Cutoff Town\" draft coins 4");
        await leader.Say("/faction membertax \"Dues Cutoff Town\" rank leader 0");
        await leader.Say("/faction membertax \"Dues Cutoff Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = factions.MembershipTaxSnapshot().Active[creditor].NextCutoff;
        ApproachTaxBoundary(calendar, opening);
        TickPastTaxBoundary(calendar, opening);
        var cycle = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == payer.Player.PlayerUID);
        Hold(payer, "game:gear-rusty", 4);
        Good(economy.Deposit(As(payer), "me", "coins"));
        ApproachTaxBoundary(calendar, cycle.DueDay);
        TickPastTaxBoundary(calendar, cycle.DueDay);
        await payer.Say("/faction leave \"Dues Cutoff Town\"");
        Assert.DoesNotContain(payer.Player.PlayerUID, Find(name)!.MemberUids);
        var payment = Assert.Single(economy.InspectRegister(Admin).TaxPayments);
        Assert.Equal(cycle.Id, payment.CycleId);
        Assert.True(payment.Membership);
        Assert.False(payment.Held);
        Assert.Null(factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id == cycle.Id).Clearance);

        var log = new ParcelTaxCreditorLog(World.Api, parcels, factions, Mod.Currencies!);
        Assert.Contains("No entries.", log.Handle(As(leader), name, ["incoming"]).Message);
        Assert.Contains("Membership | Payment received", log.Handle(As(leader), name, ["both", "incoming"]).Message);
        Assert.False(log.Handle(As(payer), name, ["membership", "incoming"]).Succeeded);
        await leader.Say("/faction taxnotebook \"Dues Cutoff Town\" both incoming");
        Assert.Equal(TaxLogScope.Both, Assert.Single(parcels.Snapshot().Taxes.Notebooks).Value.TaxScope);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MembershipTaxManualPaymentAndDissolutionKeepHeldFundsSettled()
    {
        const string name = "Dues Closing Town";
        var leader = await Ordinary("DuesEndLeader");
        var payer = await Ordinary("DuesEndPayer");
        var other = await Ordinary("DuesEndOther");
        await Found(leader, "town", name);
        await Join(leader, payer, name);
        await Join(leader, other, name);
        Currencies();
        var factions = Mod.Factions!;
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        string creditor = Find(name)!.Id;
        string ledger = "faction:" + creditor;
        await leader.Say("/faction membertax \"Dues Closing Town\" draft coins 4");
        await leader.Say("/faction membertax \"Dues Closing Town\" rank leader 0");
        await leader.Say("/faction membertax \"Dues Closing Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = factions.MembershipTaxSnapshot().Active[creditor].NextCutoff;
        ApproachTaxBoundary(calendar, opening);
        TickPastTaxBoundary(calendar, opening);
        var cycle = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == payer.Player.PlayerUID);
        var unpaid = Assert.Single(factions.MembershipTaxSnapshot().Cycles, c => c.PlayerUid == other.Player.PlayerUID);
        ApproachTaxBoundary(calendar, cycle.DueDay);
        TickPastTaxBoundary(calendar, cycle.DueDay);

        Good(economy.Freeze(Admin, ledger, true, "Test held dues"));
        var utc = DateTimeOffset.UtcNow;
        var commands = new ParcelTaxPaymentCommands(World.Api, parcels, factions, economy, Mod.Currencies!, () => utc);
        Assert.False(commands.Pay(As(other), [cycle.Id], membership: true).Succeeded);
        string billAlias = BillReference.Alias(cycle.Id);
        string unpaidAlias = BillReference.Alias(unpaid.Id);
        static string Code(FactionOperationResult preview, string billAlias)
        {
            Good(preview);
            string prefix = $"/faction membertaxpay confirm {billAlias} ";
            return Assert.Single(preview.Message.Split('\n'), line => line.Contains(prefix, StringComparison.Ordinal)).Split(' ')[^1];
        }

        Hold(payer, "game:gear-rusty", 4);
        var expired = commands.Pay(As(payer), [cycle.Id], membership: true);
        string expiredCode = Code(expired, billAlias);
        string expiredToken = Confirmation(expired, "/faction membertaxpay confirm ");
        utc += TimeSpan.FromSeconds(60);
        Assert.Contains("expired", commands.Pay(As(payer), ["confirm", billAlias, expiredCode], membership: true).Message);
        var current = commands.Pay(As(payer), [billAlias], membership: true);
        string currentCode = Code(current, billAlias);
        Assert.NotEqual(expiredCode, currentCode);
        Assert.False(commands.Pay(As(payer), ["confirm", expiredToken], membership: true).Succeeded);
        Assert.False(commands.Pay(As(payer), ["confirm", unpaidAlias, currentCode], membership: true).Succeeded);
        Assert.Equal(4, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Good(commands.Pay(As(payer), ["confirm", billAlias, currentCode], membership: true));
        Assert.True(Assert.Single(economy.InspectRegister(Admin).TaxPayments).Held);
        Assert.False(economy.PreviewDissolution(As(leader), ledger).Succeeded);
        Good(economy.Freeze(Admin, ledger, false, "Restore creditor"));
        Hold(other, "game:gear-rusty", 4);
        string waivedCode = Code(commands.Pay(As(other), [unpaidAlias], membership: true), unpaidAlias);

        int start = leader.Client.ChatLines().Count();
        await leader.Say($"/ledger dissolve {ledger}");
        var output = leader.Client.ChatLines().Skip(start).SelectMany(line => line.Split('\n')).ToArray();
        Assert.Contains(output, line => line.Contains("Membership dues: 1 unpaid bill(s)"));
        await leader.Say(output.Single(line => line.StartsWith("/ledger dissolve ", StringComparison.Ordinal)));
        await World.Until(() => Find(name) == null, timeoutTicks: 2400);
        var retained = factions.MembershipTaxSnapshot();
        Assert.Equal("Faction dissolved", retained.Cycles.Single(c => c.Id == unpaid.Id).Clearance?.Reason);
        Assert.False(commands.Pay(As(other), ["confirm", unpaidAlias, waivedCode], membership: true).Succeeded);
        Assert.Equal(4, other.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Null(retained.Cycles.Single(c => c.Id == cycle.Id).Clearance);
        Assert.DoesNotContain(retained.Cycles, c => MembershipTaxData.Open(c));
        Assert.Empty(retained.Active);
        Assert.False(Assert.Single(economy.InspectRegister(Admin).TaxPayments).Held);
        Assert.Equal(4, TaxTestBalance("server", "server", "coins"));
        NoEngineErrors();
    }

}
