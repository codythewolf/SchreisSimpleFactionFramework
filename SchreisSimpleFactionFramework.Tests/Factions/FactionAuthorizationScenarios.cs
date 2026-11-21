using System.Reflection;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class FactionAuthorizationScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static Caller As(ITestPlayer player) => new() { Player = player.Player, Type = EnumCallerType.Player };
    private async Task<string> Reply(ITestPlayer player, string command)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        return string.Join("\n", player.Client.ChatLines().Skip(start));
    }
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AliasCommandsExpandPersistRevokeAndPreserveDelegationLimits()
    {
        var leader = await Ordinary("AliasLeader");
        var officer = await Ordinary("AliasOfficer");
        var citizen = await Ordinary("AliasCitizen");
        await Found(leader, "town", "Aliases");
        await Join(leader, officer, "Aliases");
        await Join(leader, citizen, "Aliases");
        await leader.Say("/faction setrank Aliases AliasOfficer officer");
        await leader.Say("/faction rank Aliases permission officer LedgerView true");
        foreach (string alias in FactionPermissionAliases.Names)
            Assert.Contains("saved", await Reply(leader, $"/faction rank Aliases permission officer {alias} true"));
        var rank = FactionRanks.Required(Find("Aliases")!, FactionRankKind.Officer);
        Assert.Equal(Enum.GetValues<FactionPermission>().Length - 1, rank.Permissions.Distinct().Count());
        Assert.DoesNotContain(FactionPermission.ReadAudit, rank.Permissions);
        Assert.Empty(rank.AssignableRankIds);
        Assert.Contains("Only", await Reply(officer, "/faction rank Aliases permission officer ReadAudit true"));
        Assert.Contains("saved", await Reply(officer, "/faction config Aliases description Delegated"));
        await officer.Say("/faction setrank Aliases AliasCitizen officer");
        Assert.Equal("member", FactionRanks.Rank(Find("Aliases")!, citizen.Player.PlayerUID).Id);
        await leader.Say("/faction rank Aliases permission officer MANAGELEDGER false");
        rank = FactionRanks.Required(Find("Aliases")!, FactionRankKind.Officer);
        Assert.DoesNotContain(rank.Permissions, p => FactionPermissionAliases.Resolve("manageLedger").Contains(p));
        Assert.Contains(FactionPermission.EditDescription, rank.Permissions);
        Assert.Contains("unchanged", await Reply(leader, "/faction rank Aliases permission member manageLedger true"));
        await leader.Say("/faction rank Aliases create SafeEntry 500");
        await leader.Say("/faction rank Aliases entry SafeEntry");
        Assert.Contains("unchanged", await Reply(leader, "/faction rank Aliases permission SafeEntry manageMembers true"));
        Assert.Empty(FactionRanks.Resolve(Find("Aliases")!, "SafeEntry")!.Permissions);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RecoveryBlocksOrdinaryAndAdminChangesButAllowsInspectionAndCompletion()
    {
        var leader = await Ordinary("RecoveryLeader");
        var former = await Ordinary("RecoveryFormer");
        var admin = await World.JoinPlayer("RecoveryAdmin");
        await Found(leader, "town", "Recovery");
        var factions = Mod.Factions!;
        var economy = Mod.Economy!;
        var ledger = economy.Resolve(As(leader), "faction:Recovery", EconomyRight.View, false);
        var original = factions.InfluenceSnapshot();
        var field = typeof(FactionService).GetField("factionData", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            // Seed each interrupted state without yielding to the periodic repair callback.
            // Completion still uses the real persistence/validation path.
            foreach (string state in new[] { "removal", "ownership", "membership" })
            {
                var seeded = original.Copy();
                var target = seeded.Factions.Single(f => f.Name == "Recovery");
                if (state == "ownership") target.OwnershipTransition = new()
                    { GroupId = target.NativeGroupId!.Value, FromUid = former.Player.PlayerUID, ToUid = target.LeaderUid };
                else target.RemovalPending = true;
                field.SetValue(factions, seeded);
                if (state == "membership") Good(factions.StoreMembershipRecovery(new()
                    { GroupId = target.NativeGroupId!.Value, GroupName = target.Name, GroupOwnerUid = target.LeaderUid, PlayerUid = former.Player.PlayerUID }));
                foreach (var actor in new[] { leader, admin })
                {
                    Assert.False(factions.ConfigureFaction(actor.Player, "Recovery", "description", "Blocked").Succeeded);
                    Assert.False(factions.ConfigureRanks(actor.Player, "Recovery", ["permission", "officer", "manageLedger", "true"]).Succeeded);
                    // Exercise the common persistence gate independently of command preflight.
                    var changed = factions.InfluenceSnapshot();
                    changed.Factions.Single(f => f.Id == target.Id).Description = "Blocked";
                    Assert.False(factions.CommitInfluence(changed).Succeeded);
                    Assert.Throws<InvalidOperationException>(() => economy.Resolve(As(actor), ledger.Id, EconomyRight.Deposit));
                    Assert.Throws<InvalidOperationException>(() => economy.Resolve(As(actor), ledger.Id, EconomyRight.ManageCoffers, false));
                    Assert.Equal(ledger.Id, economy.InspectLedger(As(actor), ledger.Id).Id);
                    Good(factions.DescribeRanks(actor.Player, "Recovery"));
                    var parcelTaxes = new ParcelTaxCommands(World.Api, factions, Mod.Parcels!, Mod.Currencies!);
                    Good(parcelTaxes.Handle(As(actor), "Recovery", ["info"]));
                    Assert.False(parcelTaxes.Handle(As(actor), "Recovery", ["disable"]).Succeeded);
                    var log = new ParcelTaxCreditorLog(World.Api, Mod.Parcels!, factions, Mod.Currencies!);
                    var notebooks = new ParcelTaxNotebookService(World.Api, Mod.Parcels!, factions, log, Mod.Currencies!.Journal);
                    int issued = Mod.Parcels!.Snapshot().Taxes.Notebooks.Count;
                    var rejected = notebooks.Issue(As(actor), target.Id, ["full"]);
                    Assert.False(rejected.Succeeded, state + ": " + rejected.Message);
                    Assert.Equal(issued, Mod.Parcels.Snapshot().Taxes.Notebooks.Count);
                    var memberTaxes = new MembershipTaxCommands(World.Api, factions, Mod.Parcels!, Mod.Currencies!);
                    Good(memberTaxes.Handle(As(actor), "Recovery", ["info"]));
                    Assert.False(memberTaxes.Handle(As(actor), "Recovery", ["disable"]).Succeeded);
                }
                if (state == "ownership") Good(factions.CompleteOwnershipTransition(target.Id, target.OwnershipTransition!));
                if (state == "membership")
                {
                    Good(factions.ClearMembershipRecovery(target.NativeGroupId!.Value, former.Player.PlayerUID));
                    Assert.Null(factions.GetMembershipRecovery(target.NativeGroupId.Value));
                }
            }
        }
        finally { field.SetValue(factions, original); }
        Good(factions.ConfigureFaction(leader.Player, "Recovery", "description", "Restored"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RecoveryDoesNotBlockUnrelatedWritesWhenApprovalExpires()
    {
        var leader = await Ordinary("FrozenLeader");
        var former = await Ordinary("FrozenFormer");
        await Found(leader, "province", "Parent");
        await Found(leader, "town", "Child", "Parent");
        var factions = Mod.Factions!;
        var seeded = factions.InfluenceSnapshot();
        var parent = seeded.Factions.Single(f => f.Name == "Parent");
        var child = seeded.Factions.Single(f => f.Name == "Child");
        child.OwnershipTransition = new() { GroupId = child.NativeGroupId!.Value,
            FromUid = former.Player.PlayerUID, ToUid = child.LeaderUid };
        child.SeparationApproval = new() { ParentId = parent.Id, ParentLeaderUid = parent.LeaderUid,
            ChildLeaderUid = child.LeaderUid, ApprovedByUid = parent.LeaderUid, ExpiresAtUnixSeconds = 1 };
        var field = typeof(FactionService).GetField("factionData", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(factions, seeded);
        var unrelated = factions.InfluenceSnapshot();
        unrelated.Factions.Single(f => f.Id == parent.Id).Description = "Still available";
        Good(factions.CommitInfluence(unrelated));
        Assert.NotNull(factions.GetFactions().Single(f => f.Id == child.Id).SeparationApproval);
        // A separate ledger/register write must also leave the locked record untouched.
        Mod.Economy!.Resolve(As(leader), "me", EconomyRight.View, false);
        Assert.NotNull(factions.GetFactions().Single(f => f.Id == child.Id).SeparationApproval);
        Good(factions.CompleteOwnershipTransition(child.Id, child.OwnershipTransition!));
        Assert.Null(factions.GetFactions().Single(f => f.Id == child.Id).SeparationApproval);
        NoEngineErrors();
    }

}
