using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InfluenceUpkeepChargesFoundingOrderAndReactivatesAfterManualPayment()
    {
        const string name = "Upkeep Town";
        using var selection = new SelectedMarker();
        var leader = await Ordinary("UpkeepFounder");
        await Found(leader, "town", name);
        string factionId = Find(name)!.Id;
        Currencies();
        Configure(new() { Founding = [], Upkeep = new("coins", 5, new(1, 1)) });
        for (int i = 0; i < 3; i++)
        {
            Place(leader, 100 + i * 25);
            Commit(leader, name, Preview(leader, name, "found", "Site " + i));
        }

        var economy = Mod.Economy!;
        Hold(leader, "game:gear-rusty", 5);
        Good(economy.Deposit(As(leader), "faction:" + factionId, "coins"));
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = Data.Upkeep.Schedules["town"].Cutoff;
        CrossUpkeep(calendar, opening);
        var running = Data.Upkeep.Cycles.ToArray();
        Assert.Equal(3, running.Length);
        Good(economy.Freeze(Admin, "server", true, "Hold upkeep"));
        CrossUpkeep(calendar, running[0].DueDay);
        var records = Data.Records.OrderBy(r => r.FoundedSequence).ToArray();
        Assert.True(records[0].Active);
        Assert.All(records.Skip(1), r => { Assert.False(r.Active); Assert.Equal(FactionService.UpkeepSuspension, r.StateReason); });
        Assert.Equal(running.Single(c => c.InfluenceId == records[0].Id).Id,
            Assert.Single(economy.InspectRegister(Admin).TaxPayments, p => p.Upkeep).CycleId);

        var register = economy.InspectRegister(Admin);
        Assert.True(Assert.Single(register.TaxPayments, p => p.Upkeep).Held);
        // Simulate interruption between saving unfreeze and running its delivery callback.
        var treasury = register.Ledgers.Single(l => l.OwnerKind == "server");
        treasury.Frozen = false;
        Good(economy.Commit(register, "ledger-unfrozen", "server", [treasury.Id], "Test daily delivery"));
        CrossUpkeep(calendar, running[0].DueDay + 1);
        Assert.False(Assert.Single(economy.InspectRegister(Admin).TaxPayments, p => p.Upkeep).Held);

        var second = running.Single(c => c.InfluenceId == records[1].Id);
        Hold(leader, "game:gear-rusty", 5);
        Good(economy.Deposit(As(leader), "faction:" + factionId, "coins"));
        var limited = new InfluenceSettings { Founding = [], Upkeep = new("coins", 5, new(1, 1)) };
        limited.Maintenance.Add(new() { Type = new() { Kind = InfluenceRuleKind.EffectiveMembers }, BaseValue = 2, MinimumActiveCount = 2 });
        Configure(limited);
        var clock = DateTimeOffset.UtcNow;
        using var upkeep = new InfluenceService(World.Api, Mod.FactionTypes!, Mod.Factions!, Mod.Parcels!, Mod.Currencies!, economy, () => clock);
        var caller = As(leader);
        string alias = BillReference.Alias(second.Id);
        string otherAlias = BillReference.Alias(running.Single(c => c.InfluenceId == records[2].Id).Id);
        string Code(FactionOperationResult preview)
        {
            Good(preview);
            return Assert.Single(preview.Message.Split('\n'), line => line.Contains($" upkeep confirm {alias} ", StringComparison.Ordinal))
                .Split(' ')[^1];
        }

        var expired = upkeep.Handle(caller, name, ["upkeep", "pay", alias]);
        string expiredCode = Code(expired);
        clock += TimeSpan.FromSeconds(60);
        Assert.Contains("expired", upkeep.Handle(caller, name, ["upkeep", "confirm", alias, expiredCode]).Message);

        var quoted = upkeep.Handle(caller, name, ["upkeep", "pay", second.Id]);
        string stale = Code(quoted);
        Assert.Contains("must match", upkeep.Handle(caller, name, ["upkeep", "confirm", otherAlias, stale]).Message);
        void SetIssuedAmount(long amount)
        {
            var snapshot = Mod.Factions!.InfluenceSnapshot();
            int index = snapshot.Influence.Upkeep.Cycles.FindIndex(c => c.Id == second.Id);
            snapshot.Influence.Upkeep.Cycles[index] = snapshot.Influence.Upkeep.Cycles[index] with { Amount = amount };
            Good(Mod.Factions.CommitInfluence(snapshot));
        }
        SetIssuedAmount(4);
        Assert.Contains("Upkeep terms changed", upkeep.Handle(caller, name, ["upkeep", "confirm", alias, stale]).Message);
        Assert.Equal(5, TaxTestBalance("faction", factionId, "coins"));
        Assert.Equal(5, TaxTestBalance("server", "server", "coins"));
        SetIssuedAmount(second.Amount);

        Hold(leader, "game:gear-rusty", 5);
        Good(economy.Deposit(caller, "me", "coins"));
        quoted = upkeep.Handle(caller, name, ["upkeep", "pay", alias, "ledger", "me"]);
        string personalCode = Code(quoted);
        Assert.Contains("player:UpkeepFounder", quoted.Message);
        quoted = upkeep.Handle(caller, name, ["upkeep", "pay", alias]);
        Assert.Contains("faction: Upkeep Town", quoted.Message);
        Assert.Contains("must match", upkeep.Handle(caller, name, ["upkeep", "confirm", alias, personalCode]).Message);
        Good(upkeep.Handle(caller, name, ["upkeep", "confirm", Token(quoted)]));
        Assert.Equal(5, TaxTestBalance("player", leader.Player.PlayerUID, "coins"));
        Assert.True(Mod.Parcels!.TaxScheduler!.Synchronize());
        Assert.False(Data.Records.Single(r => r.Id == second.InfluenceId).Active);
        Configure(new() { Founding = [], Upkeep = limited.Upkeep });
        Assert.True(Mod.Parcels!.TaxScheduler!.Synchronize());
        Assert.True(Data.Records.Single(r => r.Id == second.InfluenceId).Active);
        Assert.False(Data.Records.Single(r => r.Id == records[2].Id).Active);

        var deletion = Soi.Handle(As(leader), name, ["delete", records[2].Id]);
        Assert.Contains("waives its unpaid upkeep bills", deletion.Message);
        Commit(leader, name, Token(deletion));
        var waived = Data.Upkeep.Cycles.Single(c => c.Issued && c.InfluenceId == records[2].Id);
        Assert.Equal("Waived on SoI deletion", waived.Closure);
        Assert.Equal(10, TaxTestBalance("server", "server", "coins"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InfluenceUpkeepCollectsIncomingTaxesBeforeSuspendingForFactionTaxDebt()
    {
        const string name = "Tax Paying Town";
        using var selection = new SelectedMarker();
        var leader = await Ordinary("UpkeepTaxLead");
        var resident = await Ordinary("UpkeepResident");
        await Found(leader, "town", name);
        string factionId = Find(name)!.Id;
        Configure(new() { Reach = 16, Founding = [] });
        Place(leader);
        Commit(leader, name, Preview(leader, name, "found"));
        Place(leader, 150);
        Commit(leader, name, Preview(leader, name, "found"));
        LandFees();
        Currencies();
        string incoming = ClaimSelection(resident, "Tax Source", null);
        Good(Mod.Wilderness!.Claim(As(resident), ["confirm", ClaimPreview(resident)]));
        string outgoing = ClaimSelection(leader, "Faction Farm", name, x: 90);
        Good(Mod.Wilderness!.Claim(As(leader), ["confirm", ClaimPreview(leader)]));

        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var commands = new ParcelTaxCommands(World.Api, Mod.Factions!, parcels, Mod.Currencies!);
        Good(commands.HandleMaintenance(Admin, ["draft", "coins", "10", "0"]));
        Good(commands.HandleMaintenance(Admin, ["enable"]));
        await leader.Say("/faction tax \"Tax Paying Town\" draft coins 10 0");
        await leader.Say("/faction tax \"Tax Paying Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = parcels.Snapshot().Taxes.ActivePolicies[factionId].NextCutoff;
        CrossUpkeep(calendar, opening);
        var initial = parcels.Snapshot().Taxes.Cycles;
        long due = initial.Single(c => c.ParcelId == outgoing).DueDay;
        Hold(resident, "game:gear-rusty", 10);
        Good(economy.Deposit(As(resident), "me", "coins"));
        CrossUpkeep(calendar, due);
        Assert.All(Data.Records, record => Assert.True(record.Active));
        Assert.Equal(10, TaxTestBalance("server", "server", "coins"));
        Assert.Contains(economy.InspectRegister(Admin).TaxPayments, p => p.CycleId == initial.Single(c => c.ParcelId == incoming).Id);
        Assert.Contains(economy.InspectRegister(Admin).TaxPayments, p => p.CycleId == initial.Single(c => c.ParcelId == outgoing).Id);

        long secondDue = parcels.Snapshot().Taxes.Cycles.Single(c => c.ParcelId == outgoing && c.OpenedDay == due).DueDay;
        CrossUpkeep(calendar, secondDue);
        Assert.All(Data.Records, record => { Assert.False(record.Active); Assert.Equal(FactionService.TaxSuspension, record.StateReason); });
        Assert.Empty(Data.Upkeep.Cycles);
        Place(leader, 205);
        Assert.Contains("unpaid taxes", Soi.Handle(As(leader), name, ["found"]).Message);
        var unpaid = parcels.Snapshot().Taxes.Cycles.Single(c => c.ParcelId == outgoing && c.DueDay == secondDue);
        Hold(leader, "game:gear-rusty", 10);
        Good(economy.Deposit(As(leader), "faction:" + factionId, "coins"));
        var payments = new ParcelTaxPaymentCommands(World.Api, parcels, Mod.Factions!, economy, Mod.Currencies!);
        string payment = Confirmation(payments.Pay(As(leader), [outgoing, unpaid.Id, "ledger", "faction:" + factionId]), "/parcel taxpay confirm ");
        Good(payments.Pay(As(leader), ["confirm", payment]));
        Assert.True(parcels.TaxScheduler!.Synchronize());
        Assert.All(Data.Records, record => Assert.True(record.Active));
        NoEngineErrors();
    }


    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InfluenceUpkeepReciprocalFactionTaxesSettleAfterIncomingCredit()
    {
        using var selection = new SelectedMarker();
        var leaderA = await Ordinary("TaxCycleAlpha");
        var leaderB = await Ordinary("TaxCycleBeta");
        await Found(leaderA, "town", "Reciprocal Alpha");
        await Found(leaderB, "town", "Reciprocal Beta");
        string a = Find("Reciprocal Alpha")!.Id;
        string b = Find("Reciprocal Beta")!.Id;
        Configure(new() { Reach = 8, Founding = [] });
        Place(leaderA);
        Commit(leaderA, "Reciprocal Alpha", Preview(leaderA, "Reciprocal Alpha", "found"));
        Place(leaderB, 140);
        Commit(leaderB, "Reciprocal Beta", Preview(leaderB, "Reciprocal Beta", "found"));
        LandFees();
        Currencies();
        var wilderness = Mod.Wilderness!;
        string parcelA = ClaimSelection(leaderA, "Reciprocal Farm A", "Reciprocal Alpha", x: 80);
        Good(wilderness.Claim(As(leaderA), ["confirm", ClaimPreview(leaderA)]));
        string parcelB = ClaimSelection(leaderB, "Reciprocal Farm B", "Reciprocal Beta", x: 90);
        Good(wilderness.Claim(As(leaderB), ["confirm", ClaimPreview(leaderB)]));

        var parcels = Mod.Parcels!;
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var snapshot = parcels.Snapshot();
        string Issue(string parcel, string creditor)
        {
            var cycle = snapshot.Taxes.StartCycle(snapshot.Parcels.Single(p => p.Id == parcel), creditor, new("coins", 5, 0), today - 2, today - 1);
            snapshot.Taxes.Issue(cycle.Id, today);
            return cycle.Id;
        }
        string first = Issue(parcelA, b);
        string second = Issue(parcelB, a);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        var economy = Mod.Economy!;
        Hold(leaderB, "game:gear-rusty", 5);
        Good(economy.Deposit(As(leaderB), "faction:" + b, "coins"));
        economy.ProcessTaxCollections(parcels, today);
        var funded = economy.InspectRegister(Admin).TaxPayments;
        Assert.Equal(new[] { second, first }, funded.Select(payment => payment.CycleId));
        Assert.DoesNotContain(economy.InspectRegister(Admin).TaxRetries, retry => retry.CycleId == first);
        Assert.All(Data.Records, record => Assert.True(record.Active));
        Assert.Equal(5, TaxTestBalance("faction", b, "coins"));
        NoEngineErrors();
    }

    private static void CrossUpkeep(GameCalendar calendar, long day)
    {
        ApproachTaxBoundary(calendar, day);
        TickPastTaxBoundary(calendar, day);
    }
}
