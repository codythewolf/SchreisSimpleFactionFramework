using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxGiftAndForcedTransferPreserveLiabilityUntilAdministratorUnassigns()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("TransferTaxGov");
        var giver = await Ordinary("TransferTaxGiver");
        var buyer = await Ordinary("TransferTaxBuyer");
        await Found(governor, "town", "Transfer Tax Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Transfer Tax Town", Preview(governor, "Transfer Tax Town", "found"));
        LandFees();
        string id = ClaimSelection(giver, "Transfer Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(giver), ["confirm", ClaimPreview(giver)]));

        var parcels = Mod.Parcels!;
        var gifts = Mod.Gifts!;
        var snapshot = parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        string creditor = Find("Transfer Tax Town")!.Id;
        var calendar = World.Api.World.Calendar;
        long opens = (long)Math.Floor(calendar.TotalDays) + 1;
        var terms = new ParcelTaxTerms("coins", 1, 0.25m);
        var first = snapshot.Taxes.StartCycle(parcel, creditor, terms, opens, opens + 1,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, creditor, opens));
        var second = snapshot.Taxes.StartCycle(parcel, creditor, terms, opens + 1, opens + 2,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, creditor, opens + 1));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        calendar.Add((float)((opens + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));

        string buyerUid = buyer.Player.PlayerUID;
        string stale = Confirmation(gifts.Handle(As(giver), [id, "player", buyerUid]), "/parcel gift accept ");
        var unread = gifts.Handle(As(buyer), ["accept", stale]);
        Assert.False(unread.Succeeded);
        Assert.Contains("Review the parcel tax terms", unread.Message);
        Good(gifts.Handle(As(buyer), ["info", stale]));
        calendar.Add((float)(calendar.HoursPerDay));
        Assert.Equal(1, parcels.ProcessVerifiedTaxCutoffs(first.DueDay));
        var rejected = gifts.Handle(As(buyer), ["accept", stale]);
        Assert.False(rejected.Succeeded);
        Assert.Contains("tax obligations or billing cycles changed", rejected.Message);
        Assert.Equal(giver.Player.PlayerUID, parcels.Find(id).OwnerId);

        var offered = gifts.Handle(As(giver), [id, "player", buyerUid]);
        string gift = Confirmation(offered, "/parcel gift accept ");
        var termsForBuyer = gifts.Handle(As(buyer), ["info", gift]);
        Good(termsForBuyer);
        Assert.Contains("Totals by currency: 2 coins base units", termsForBuyer.Message);
        Assert.Contains("Transfer Tax Town", termsForBuyer.Message);
        Assert.Contains($"day {second.DueDay}", termsForBuyer.Message);
        Good(gifts.Handle(As(buyer), ["accept", gift]));
        Assert.Equal(buyerUid, parcels.Find(id).OwnerId);
        Assert.Empty(parcels.Snapshot().Taxes.ClosedCycles);

        string giverUid = giver.Player.PlayerUID;
        await Disconnect(giver);
        var admin = new ParcelAdministratorTransferService(World.Api, parcels, Mod.Factions!);
        string forced = Confirmation(admin.Handle(Admin, [id, "player", giverUid]), "/parcel owner confirm ");
        Good(admin.Handle(Admin, ["confirm", forced]));
        Assert.Equal(giverUid, parcels.Find(id).OwnerId);
        parcels.Load();
        var pending = Assert.Single(parcels.Snapshot().Taxes.Transfers);
        Assert.True(pending.NoticePending);
        Assert.Equal(first.Id, Assert.Single(pending.Disclosure.Bills).CycleId);
        Assert.Equal(second.Id, Assert.Single(pending.Disclosure.Cycles).CycleId);

        giver = await Ordinary("TransferTaxGiver");
        Assert.Contains(giver.Client.ChatLines(), line => line.Contains("assigned parcel") && line.Contains("Transfer Tax Field"));
        Assert.False(Assert.Single(parcels.Snapshot().Taxes.Transfers).NoticePending);

        var unowned = admin.Handle(Admin, [id, "unowned"]);
        string unassign = Confirmation(unowned, "/parcel owner confirm ");
        Assert.Contains("Unpaid parcel taxes to clear", unowned.Message);
        Assert.Contains("ends on unassignment", unowned.Message);
        Good(admin.Handle(Admin, ["confirm", unassign]));
        parcels.Load();
        var cleared = parcels.Snapshot().Taxes;
        Assert.Equal("unowned", parcels.Find(id).OwnerKind);
        Assert.Equal(2, Assert.Single(cleared.Obligations).Amount);
        Assert.Equal(0, cleared.OutstandingAmount(Assert.Single(cleared.Obligations)));
        Assert.Equal(ParcelTaxClosureReason.OwnerUnassigned, Assert.Single(cleared.ClosedCycles).Reason);
        Assert.Equal(second.Id, Assert.Single(cleared.ClosedCycles).CycleId);
        Assert.Empty(parcels.PreviewTaxTransfer(id, "player", buyerUid).Bills);
        Assert.Empty(parcels.PreviewTaxTransfer(id, "player", buyerUid).Cycles);

        string reassign = Confirmation(admin.Handle(Admin, [id, "player", buyerUid]), "/parcel owner confirm ");
        Good(admin.Handle(Admin, ["confirm", reassign]));
        var newOwnerState = parcels.Snapshot();
        var taxable = newOwnerState.Parcels.Single(p => p.Id == id);
        long nextCutoff = (long)Math.Floor(calendar.TotalDays) + 1;
        var third = newOwnerState.Taxes.StartCycle(taxable, creditor, terms, nextCutoff, nextCutoff + 1,
            ParcelTaxEligibilityReader.CaptureOpening(newOwnerState, taxable, creditor, nextCutoff));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(newOwnerState));
        parcels.Load();
        calendar.Add((float)((nextCutoff + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));
        var selfOwnership = admin.Handle(Admin, [id, "faction", creditor]);
        Assert.Contains("ends under the governing faction's exemption", selfOwnership.Message);
        string exempt = Confirmation(selfOwnership, "/parcel owner confirm ");
        Good(admin.Handle(Admin, ["confirm", exempt]));
        var exemptState = parcels.Snapshot().Taxes;
        Assert.Equal(0, exemptState.OutstandingAmount(Assert.Single(exemptState.Obligations)));
        Assert.Equal(ParcelTaxClosureReason.LostEligibility, exemptState.ClosedCycles.Single(c => c.CycleId == third.Id).Reason);
        NoEngineErrors();
    }
}
