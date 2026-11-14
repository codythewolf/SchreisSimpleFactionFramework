using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxReminderReachesReturningPayerAndIncomingFactionLeaderOnce()
    {
        using var selection = new SelectedMarker();
        var creditor = await Ordinary("NoticeGov");
        var payer = await Ordinary("NoticePayer");
        var incoming = await Ordinary("NoticeLeader");
        await Found(creditor, "town", "Reminder Town");
        await Found(incoming, "town", "Incoming Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(creditor);
        Commit(creditor, "Reminder Town", Preview(creditor, "Reminder Town", "found"));
        LandFees();
        Currencies();
        string id = ClaimSelection(payer, "Reminder Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        Assert.Equal(3, parcels.TaxReminderLeadDays);
        await payer.Say("/parcel taxnotice 5");
        Assert.Equal(3, parcels.TaxReminderLeadDays);
        TextCommandResult? result = null;
        World.Api.ChatCommands.ExecuteUnparsed("/parcel taxnotice 2", new() { Caller = Admin, LanguageCode = "en" }, r => result = r);
        Assert.NotNull(result);
        Assert.Contains("begin 2 in-game", result.StatusMessage);
        parcels.Load();
        Assert.Equal(2, parcels.TaxReminderLeadDays);

        await creditor.Say("/faction tax \"Reminder Town\" draft coins 10 0.25");
        await creditor.Say("/faction tax \"Reminder Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = Assert.Single(parcels.Snapshot().Taxes.ActivePolicies).Value.NextCutoff;
        ApproachTaxBoundary(calendar, opening);
        TickPastTaxBoundary(calendar, opening);
        var cycle = Assert.Single(parcels.Snapshot().Taxes.Cycles);
        ApproachTaxBoundary(calendar, cycle.DueDay - 2);
        Assert.Empty(parcels.Snapshot().Taxes.ReminderReceipts);
        Assert.DoesNotContain(payer.Client.ChatLines(), IsUpcomingTaxReminder);

        await Disconnect(payer);
        TickPastTaxBoundary(calendar, cycle.DueDay - 2);
        Assert.Empty(parcels.Snapshot().Taxes.ReminderReceipts);
        payer = await Ordinary("NoticePayer");
        Assert.Single(payer.Client.ChatLines(), IsUpcomingTaxReminder);
        Assert.Equal(payer.Player.PlayerUID, Assert.Single(parcels.Snapshot().Taxes.ReminderReceipts).RecipientUid);
        parcels.Load();
        parcels.DeliverTaxRemindersOnLogin(payer.Player);
        Assert.Single(payer.Client.ChatLines(), IsUpcomingTaxReminder);

        var gifts = Mod.Gifts!;
        string incomingFaction = Find("Incoming Town")!.Id;
        var offered = gifts.Handle(As(payer), [id, "faction", incomingFaction]);
        string gift = Confirmation(offered, "/parcel gift accept ");
        Good(gifts.Handle(As(incoming), ["info", gift]));
        Good(gifts.Handle(As(incoming), ["accept", gift]));
        Assert.Equal(incomingFaction, parcels.Find(id).OwnerId);
        Assert.Single(incoming.Client.ChatLines(), IsUpcomingTaxReminder);
        Assert.DoesNotContain(creditor.Client.ChatLines(), IsUpcomingTaxReminder);
        Assert.Equal(2, parcels.Snapshot().Taxes.ReminderReceipts.Count);

        ApproachTaxBoundary(calendar, cycle.DueDay);
        TickPastTaxBoundary(calendar, cycle.DueDay);
        var next = parcels.Snapshot().Taxes.Cycles.Single(c => c.Id != cycle.Id);
        ApproachTaxBoundary(calendar, next.DueDay - 2);
        Assert.Equal(2, parcels.Snapshot().Taxes.ReminderReceipts.Count);
        TickPastTaxBoundary(calendar, next.DueDay - 2);
        Assert.Equal(2, incoming.Client.ChatLines().Count(IsUpcomingTaxReminder));
        Assert.Contains(incoming.Client.ChatLines(), line => line.Contains(Mod.Currencies!.FormatAmount("coins", 11))
            && line.Contains($"elapsed game day {next.DueDay}"));
        Assert.Equal(3, parcels.Snapshot().Taxes.ReminderReceipts.Count);
        NoEngineErrors();
    }

    private static bool IsUpcomingTaxReminder(string line) => line.Contains("Upcoming parcel tax for 'Reminder Field'");
}
