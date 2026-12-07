using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalForgivenessSeed
{
    internal string World = "", Faction = "", Parcel = "", ParcelBill = "", Membership = "", Held = "", Leader = "", Receipt = "";
}

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalTaxForgivenessScenarios(JournalForgivenessSeed seed) : AtlasScenarioBase, IClassFixture<JournalForgivenessSeed>
{
    private const string Name = "Forgiveness settlement";

    private (FactionService Factions, ParcelService Parcels, JournalRuntime Journal, ParcelAuthorityService Authority) Open(bool fresh)
    {
        var fixture = JournalBillingCalendarScenarios.Open(World.Api, fresh, true, 1);
        World.Api.ChatCommands.Create("parcel").RequiresPrivilege(Privilege.chat);
        World.Api.ChatCommands.Create("faction").RequiresPrivilege(Privilege.chat);
        fixture.Journal.RegisterBillingCommands();
        fixture.Journal.RegisterEconomyCommands(fixture.Factions.ReadEconomy().FactionSnapshot);
        return fixture;
    }

    private async Task<ITestPlayer> Join(string name)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        return player;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_OnlyAuthorizedUnfundedBillsCanBeForgivenAndTermsAreRechecked()
    {
        var (factions, parcels, runtime, authority) = Open(fresh: true);
        using var host = runtime;
        using var territorial = authority;
        var leader = await Join("JForgiveLeader");
        var payer = await Join("JForgivePayer");
        var outsider = await Join("JForgiveBuyer");
        seed.World = host.Read().WorldId;
        seed.Faction = RuntimeFixture.Id();
        seed.Parcel = RuntimeFixture.Id();
        seed.Leader = leader.Player.PlayerUID;
        string payerId = payer.Player.PlayerUID;
        Good(factions.AddFaction(new() { Id = seed.Faction, Name = Name, TypeId = "settlement", LeaderUid = seed.Leader, MemberUids = [seed.Leader, payerId] }));
        Good(factions.AssignRank(leader.Player, Name, payer.Player.PlayerName, "member"));
        Good(parcels.RegisterWilderness(seed.Parcel, "Forgiveness field", 0, [ParcelSubplot.Between(130, 130, 131, 131)],
            "player", payerId, payerId, "server", RuntimeFixture.Id()));
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var parcelWorld = parcels.Snapshot();
        string Issue(long start, long amount)
        {
            var cycle = parcelWorld.Taxes.StartCycle(parcels.Find(seed.Parcel), seed.Faction, new("coins", amount, 0), start, start + 1);
            parcelWorld.Taxes.Issue(cycle.Id, today);
            return cycle.Id;
        }
        seed.ParcelBill = Issue(today - 5, 3);
        seed.Held = Issue(today - 3, 2);
        string changes = Issue(today - 2, 4);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(parcelWorld));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);

        var factionWorld = JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey))!;
        seed.Membership = RuntimeFixture.Id();
        var member = factions.ParcelOwnerRecord(seed.Faction)!;
        Assert.True(FactionRanks.Full(member, payerId));
        factionWorld.MembershipTaxes.Cycles.Add(new(seed.Membership, seed.Faction, payerId, FactionRanks.Rank(member, payerId).Id,
            "coins", 5, today - 5, today - 4, ++factionWorld.MembershipTaxes.Issued));
        World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey, JsonSerializer.SerializeToUtf8Bytes(factionWorld));
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        host.Billing!.Synchronize(seed.Membership, ContractFixture.Now);

        string creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, seed.Faction));
        string wallet = RuntimeFixture.Register(host, new(PartyKind.Player, payerId));
        RuntimeFixture.Issue(host, wallet, "2", 1);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "Hold test payment", ContractFixture.Now);
        Assert.Equal(2, host.Billing.Collect(seed.Held, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].AvailableHeld);
        long sequence = host.Read().Sequence;
        await Say(leader, $"/faction taxforgive {seed.Held} \"Already funded\"", "No unpaid parcel tax bill");
        await Say(outsider, $"/faction taxforgive {seed.ParcelBill} \"Cannot waive\"", "does not permit");
        Assert.Equal(sequence, host.Read().Sequence);

        string parcelConfirm = Confirmation(await Say(leader, $"/faction taxforgive {seed.ParcelBill} \"Duplicate assessment\"", "Outstanding amount"));
        await Say(outsider, parcelConfirm, "fresh forgiveness preview");
        var parcelReply = await Say(leader, parcelConfirm, "Forgave");
        Assert.Contains(seed.ParcelBill, parcelReply);
        seed.Receipt = parcelConfirm.Split(' ')[^1];
        Assert.Equal(new ParcelTaxForgiveness(seed.Receipt, seed.Leader, "Duplicate assessment", 3,
            host.Billing.Read(seed.ParcelBill)!.Forgiveness!.GameDay), host.Billing.Read(seed.ParcelBill)!.Forgiveness);
        Assert.True(host.Billing.Collect(seed.ParcelBill, RuntimeFixture.Id(), ContractFixture.Now).Cancelled);
        Assert.Empty(parcels.Snapshot().Taxes.Forgiveness);
        Assert.DoesNotContain(seed.ParcelBill, parcels.PreviewTaxTransfer(seed.Parcel, "player", outsider.Player.PlayerUID).Bills.Select(b => b.CycleId));
        var inspection = await Say(payer, $"/parcel taxbills {seed.Parcel}", "Forgiven");
        Assert.Contains(seed.ParcelBill, inspection);

        string memberAlias = BillReference.Alias(seed.Membership);
        string memberPreview = await Say(leader, $"/faction taxforgive {memberAlias} \"Membership correction\"", "Outstanding amount");
        const string shortPrefix = "Confirm within 60 seconds by typing: ";
        string membership = Assert.Single(memberPreview.Split('\n'), line => line.StartsWith(shortPrefix, StringComparison.Ordinal))[shortPrefix.Length..];
        Assert.StartsWith($"/faction taxforgive confirm {memberAlias} q-", membership);
        await Say(leader, membership.Replace(memberAlias, BillReference.Alias(changes), StringComparison.Ordinal), "must match");
        await Say(leader, membership, "Forgave");
        await Say(leader, membership, "fresh forgiveness preview");
        Assert.Null(factions.CurrentMembershipTaxBill(seed.Membership, today));
        Assert.Null(Assert.Single(factions.MembershipTaxSnapshot().Cycles).Clearance);
        await Say(payer, "/faction membertaxbills", "Forgiven");
        await Say(leader, $"/faction taxlog \"{Name}\" membership full", "Membership correction");
        await Say(leader, $"/faction taxlog \"{Name}\" membership incoming", "No entries.");

        string stale = Confirmation(await Say(leader, $"/faction taxforgive {changes} \"Prior payer\"", "Outstanding amount"));
        var parcel = parcels.Find(seed.Parcel);
        string recipient = outsider.Player.PlayerUID;
        Good(parcels.TransferOwnership(seed.Parcel, ParcelService.Fingerprint(parcel), "player", recipient, recipient,
            "server", parcels.PreviewTaxTransfer(seed.Parcel, "player", recipient).Stamp));
        await Say(leader, stale, "balance or payer changed");
        Assert.Equal(recipient, parcels.CurrentTaxCollectionBill(changes, today)!.PayerId);
        Assert.Equal(6, host.Read().Balance(wallet, "coins"));
        Assert.Equal(2, host.Billing.Read(seed.Held)!.Currencies["coins"].AvailableHeld);

        Assert.True(host.PrepareCheckpoint());
        for (int step = 0; host.IsCheckpointing && step < 200; step++) host.Pulse(DateTimeOffset.UtcNow);
        Assert.False(host.IsCheckpointing);
        foreach (var player in new[] { leader, payer, outsider }) player.Player.Disconnect();
        await World.Until(() => !leader.IsConnected && !payer.IsConnected && !outsider.IsConnected);
        await World.Ticks(3);
        await World.SaveNow();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RecordedForgivenessSurvivesNativeRestartAndConfirmationIsIdempotent()
    {
        var (factions, parcels, runtime, authority) = Open(fresh: false);
        using var host = runtime;
        using var territorial = authority;
        Assert.Equal(seed.World, host.Read().WorldId);
        var leader = await Join("JForgiveLeader");
        Assert.Equal(seed.Leader, leader.Player.PlayerUID);
        long sequence = host.Read().Sequence;
        await Say(leader, "/faction taxforgive confirm " + seed.Receipt, "Forgiveness already recorded");
        Assert.Equal(sequence, host.Read().Sequence);
        Assert.Null(factions.CurrentMembershipTaxBill(seed.Membership, long.MaxValue));
        Assert.Null(parcels.CurrentTaxCollectionBill(seed.ParcelBill, long.MaxValue));
        Assert.Equal(2, host.Read().Transaction(seed.Held)!.Currencies["coins"].AvailableHeld);
        Assert.Equal(1, host.ReadAudit(commits => commits.Count(c => c.Request.Id == seed.Receipt)));
        var log = new ParcelTaxCreditorLog(World.Api, parcels, factions, host);
        Assert.Contains("Duplicate assessment", log.Read(seed.Faction, Name, false, 1));
        Assert.DoesNotContain("Duplicate assessment", log.Read(seed.Faction, Name, true, 1));
    }

    private static string Confirmation(string reply) => Assert.Single(reply.Split('\n'), line => line.StartsWith("/faction taxforgive confirm ", StringComparison.Ordinal)).Trim();
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
}
