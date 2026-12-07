using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class AdmissionScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private FactionService Factions => Mod.Factions!;
    private async Task<string> Reply(ITestPlayer p, string command)
    {
        int start = p.Client.ChatLines().Count(); await p.Say(command);
        string reply = string.Join("\n", p.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>"); return reply;
    }
    private void Seed(Action<FactionWorldData> edit)
    {
        var data = Factions.InfluenceSnapshot(); edit(data);
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", JsonSerializer.SerializeToUtf8Bytes(data));
        Factions.Load(); Assert.True(Factions.IsLoaded, Factions.LoadError);
    }
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdmissionModesUseEntryRanksRecognitionAndSeparateApplicationAuthority()
    {
        var owner = await Ordinary("AdmitOwner"); var officer = await Ordinary("AdmitOfficer"); var alice = await Ordinary("AdmitAlice");
        await Found(owner, "province", "Parent"); await Found(owner, "town", "Town", "Parent");
        await Join(owner, officer, "Town");
        await owner.Say("/faction rank Town entry initiate");
        Assert.Contains("not open", await Reply(alice, "/faction join Town"));
        Assert.Contains("not accepting", await Reply(alice, "/faction apply Town"));
        await owner.Say("/faction setrank Town AdmitOfficer officer");
        await owner.Say("/faction rank Town permission officer manageApplications true");
        Assert.Contains("Only", await Reply(officer, "/faction admission Town mode open"));
        await owner.Say("/faction admission Town mode application");
        Assert.Contains("submitted", await Reply(alice, "/faction apply Town"));
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Contains("already", await Reply(alice, "/faction apply Town"));
        Assert.Contains("permit", await Reply(alice, "/faction application Town list"));
        string alias = RecordAlias.Format(RecordAlias.Application, Assert.Single(Find("Town")!.Applications).Id);
        string list = await Reply(officer, "/faction application Town list");
        Assert.Contains("AdmitAlice", list);
        Assert.Contains(alias, list);
        await officer.Say("/faction application Town approve " + alias);
        Assert.Equal("initiate", FactionRanks.Rank(Find("Town")!, alice.Player.PlayerUID).Id);
        Assert.Null(alice.Player.GetGroup(Group("Town")));
        Assert.Equal("accepted", Assert.Single(Find("Town")!.Applications).State);
        await owner.Say("/faction setrank Town AdmitAlice member");
        await owner.Say("/faction rank Parent entry initiate");
        await owner.Say("/faction admission Parent mode open");
        await alice.Say("/faction join Parent");
        Assert.Equal("member", FactionRanks.Rank(Find("Parent")!, alice.Player.PlayerUID).Id);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ApplicationExpiryWithdrawalPolicyChangesAndInvitationsKeepTheirOwnConsent()
    {
        var owner = await Ordinary("AppOwner"); var alice = await Ordinary("AppAlice");
        await Found(owner, "town", "Town");
        await owner.Say("/faction admission Town mode application");
        await alice.Say("/faction apply Town");
        var request = Assert.Single(Find("Town")!.Applications);
        Assert.Equal(7 * 24 * 60 * 60, request.ExpiresAtUnixSeconds - request.SubmittedAtUnixSeconds);
        await owner.Say("/faction admission Town applicationlifetime 30");
        Assert.Equal(request.ExpiresAtUnixSeconds, Assert.Single(Find("Town")!.Applications).ExpiresAtUnixSeconds);
        await alice.Say("/faction application Town withdraw");
        Assert.Equal("withdrawn", Assert.Single(Find("Town")!.Applications).State);
        await alice.Say("/faction apply Town");
        Assert.Equal(1800, Assert.Single(Find("Town")!.Applications).ExpiresAtUnixSeconds - Assert.Single(Find("Town")!.Applications).SubmittedAtUnixSeconds);
        Seed(data => { var a = data.Factions.Single().Applications.Single(); a.SubmittedAtUnixSeconds = FactionAdmissions.Now - 60; a.ExpiresAtUnixSeconds = FactionAdmissions.Now - 1; });
        Assert.Contains("expired", await Reply(alice, "/faction application Town status"));
        string alias = RecordAlias.Format(RecordAlias.Application, Assert.Single(Find("Town")!.Applications).Id);
        Assert.Contains("unexpired", await Reply(owner, "/faction application Town approve " + alias));
        await alice.Say("/faction apply Town");
        await owner.Say("/faction admission Town mode open");
        Assert.Equal("cancelled", Assert.Single(Find("Town")!.Applications).State);
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        await owner.Say("/faction admission Town mode application");
        await alice.Say("/faction apply Town");
        await owner.Say("/faction invite AppAlice Town");
        await alice.Say("/faction accept Town");
        Assert.Contains(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Equal("accepted", Assert.Single(Find("Town")!.Applications).State);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KickAndManualBlocksCoexistExpireAndSupportExplicitUnblockingAndZeroDuration()
    {
        var owner = await Ordinary("BlockOwner"); var alice = await Ordinary("BlockAlice");
        await Found(owner, "town", "Town"); await Join(owner, alice, "Town");
        await owner.Say("/faction admission Town mode open");
        await owner.Say("/faction block Town BlockAlice \"Manual review\"");
        Assert.Contains(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        await owner.Say("/faction kick BlockAlice Town");
        Assert.Equal(2, Find("Town")!.AdmissionBlocks.Count);
        var timed = Find("Town")!.AdmissionBlocks.Single(b => b.Kind == "kick");
        Assert.Equal(86400, timed.ExpiresAtUnixSeconds - timed.CreatedAtUnixSeconds);
        Assert.Contains("blocked", await Reply(alice, "/faction join Town"));
        await owner.Say("/faction unblock Town BlockAlice kick");
        Assert.Single(Find("Town")!.AdmissionBlocks);
        Assert.Contains("blocked", await Reply(alice, "/faction join Town"));
        await owner.Say("/faction unblock Town BlockAlice");
        await alice.Say("/faction join Town");
        await owner.Say("/faction admission Town kickblock 0");
        await owner.Say("/faction kick BlockAlice Town");
        Assert.Empty(Find("Town")!.AdmissionBlocks);
        await alice.Say("/faction join Town");
        await owner.Say("/faction admission Town kickblock 1");
        await owner.Say("/faction kick BlockAlice Town");
        Seed(data => { var b = data.Factions.Single().AdmissionBlocks.Single(); b.CreatedAtUnixSeconds = FactionAdmissions.Now - 100; b.ExpiresAtUnixSeconds = FactionAdmissions.Now - 1; });
        await alice.Say("/faction join Town");
        Assert.Contains(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Equal("member", FactionRanks.Rank(Find("Town")!, alice.Player.PlayerUID).Id);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KickdownUsesEachFactionPolicyAndFailedKicksDoNotApplyRestrictions()
    {
        var owner = await Ordinary("CascadeOwner"); var alice = await Ordinary("CascadeAlice");
        await Found(owner, "province", "Parent"); await Found(owner, "town", "Town", "Parent");
        await Join(owner, alice, "Parent"); await Join(owner, alice, "Town");
        await owner.Say("/faction admission Parent kickblock 10");
        await owner.Say("/faction admission Town kickblock 30");
        await owner.Say("/faction kickdown CascadeOwner Parent");
        Assert.Empty(Find("Parent")!.AdmissionBlocks); Assert.Empty(Find("Town")!.AdmissionBlocks);
        await owner.Say("/faction kickdown CascadeAlice Parent");
        foreach (var (name, minutes) in new[] { ("Parent", 10), ("Town", 30) })
        {
            Assert.DoesNotContain(alice.Player.PlayerUID, Find(name)!.MemberUids);
            var b = Assert.Single(Find(name)!.AdmissionBlocks); Assert.Equal(minutes * 60, b.ExpiresAtUnixSeconds - b.CreatedAtUnixSeconds);
        }
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DelegatedRightsAreIndependentAndAdmissionRechecksCapacity()
    {
        var owner = await Ordinary("RightsOwner"); var clerk = await Ordinary("RightsClerk"); var alice = await Ordinary("RightsAlice"); var bob = await Ordinary("RightsBob");
        var admin = await World.JoinPlayer("RightsAdmin");
        await Found(owner, "town", "Town"); await Join(owner, clerk, "Town");
        await owner.Say("/faction setrank Town RightsClerk officer");
        await owner.Say("/faction admission Town mode application");
        await owner.Say("/faction rank Town permission officer ViewApplications true");
        await alice.Say("/faction apply Town"); await bob.Say("/faction apply Town");
        Assert.Contains("permit", await Reply(clerk, "/faction application Town approve RightsAlice"));
        await owner.Say("/faction rank Town permission officer RejectApplications true");
        await clerk.Say("/faction application Town reject RightsBob \"Review declined\"");
        Assert.Equal("rejected", Find("Town")!.Applications.Single(a => a.PlayerUid == bob.Player.PlayerUID).State);
        Assert.Contains("rejected", await Reply(bob, "/faction application Town status"));
        await bob.Say("/faction apply Town");
        await owner.Say("/faction rank Town permission officer ApproveApplications true");
        await admin.Say("/factiontype set town MaxMembers 3");
        await clerk.Say("/faction application Town approve RightsAlice");
        Assert.Contains(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Contains("limit", await Reply(clerk, "/faction application Town approve RightsBob"));
        Assert.Equal("pending", Find("Town")!.Applications.Single(a => a.PlayerUid == bob.Player.PlayerUID).State);
        Assert.Contains("permit", await Reply(clerk, "/faction block Town RightsBob"));
        await owner.Say("/faction rank Town permission officer BlockAdmissions true");
        await clerk.Say("/faction block Town RightsBob");
        Assert.Contains("permit", await Reply(clerk, "/faction unblock Town RightsBob"));
        Assert.Contains("lower", await Reply(clerk, "/faction block Town RightsOwner"));
        await owner.Say("/faction rank Town permission officer UnblockAdmissions true");
        await clerk.Say("/faction unblock Town RightsBob");
        Assert.Empty(Find("Town")!.AdmissionBlocks);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task BlocksPreventNewFoundingAndVoluntaryParentStandingButKeepExistingMembership()
    {
        var owner = await Ordinary("HierarchyOwner"); var founder = await Ordinary("HierarchyFounder"); var successor = await Ordinary("HierarchyNext");
        await Found(owner, "province", "Parent");
        await owner.Say("/faction block Parent HierarchyFounder");
        await owner.Say("/faction approvechild HierarchyFounder town Parent");
        await founder.GiveItem("game:gear-rusty", 1);
        Assert.Contains("blocked", await Reply(founder, "/faction createchild town Town Parent"));
        Assert.Null(Find("Town"));
        Assert.Equal(1, new FactionRequirementService(World.Api).CountCarriedItem(founder.Player, new AssetLocation("game:gear-rusty")));
        await owner.Say("/faction unblock Parent HierarchyFounder");
        await founder.Say("/faction createchild town Town Parent");
        Assert.NotNull(Find("Town"));
        await founder.Say("/faction rank Town entry member");
        await Join(founder, successor, "Town");
        await owner.Say("/faction block Parent HierarchyNext");
        await founder.Say("/faction nominateleader HierarchyNext Town");
        await owner.Say("/faction approvechildleader Town");
        Assert.Contains("blocked", await Reply(successor, "/faction acceptleader Town"));
        Assert.Equal(founder.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.DoesNotContain(successor.Player.PlayerUID, Find("Parent")!.MemberUids);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RejectedRegisterWriteRestoresMembershipAndKickRestrictionTogether()
    {
        var owner = await Ordinary("AtomicOwner"); var alice = await Ordinary("AtomicAlice");
        await Found(owner, "town", "Town"); await Join(owner, alice, "Town");
        bool rejected = false;
        using (new RegisterWriteFault((key, bytes) =>
        {
            if (rejected || key != "schreissimplefactions:factiondata") return;
            var data = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            if (data.Factions.Single().AdmissionBlocks.Count == 0) return;
            rejected = true; throw new IOException("Injected admission write rejection");
        }, (_, _) => { }))
            Assert.False(Factions.KickMember(owner.Player, "AtomicAlice", "Town", false).Succeeded);
        Assert.True(rejected);
        Assert.Contains(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Empty(Find("Town")!.AdmissionBlocks);
        Good(Factions.KickMember(owner.Player, "AtomicAlice", "Town", false));
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Single(Find("Town")!.AdmissionBlocks);
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RecoveryBlocksAdmissionChangesAndTheRegisterRejectsIndirectBlockBypasses()
    {
        var owner = await Ordinary("GuardOwner"); var alice = await Ordinary("GuardAlice");
        var admin = await World.JoinPlayer("GuardAdmin");
        await Found(owner, "town", "Town");
        await owner.Say("/faction admission Town mode application");
        await alice.Say("/faction apply Town");
        Seed(data => data.Factions.Single().RemovalPending = true);
        Assert.True(Factions.AdmissionCommand(owner.Player, "Town", ["info"]).Succeeded);
        Assert.True(Factions.ApplicationCommand(owner.Player, "Town", ["list"]).Succeeded);
        Assert.True(Factions.ApplicationCommand(alice.Player, "Town", ["status"]).Succeeded);
        foreach (var actor in new[] { owner, admin })
        {
            Assert.False(Factions.AdmissionCommand(actor.Player, "Town", ["mode", "open"]).Succeeded);
            Assert.False(Factions.BlockAdmissionCommand(actor.Player, "Town", ["block", "GuardAlice"]).Succeeded);
            Assert.False(Factions.ApplicationCommand(actor.Player, "Town", ["approve", "GuardAlice"]).Succeeded);
        }
        Seed(data => data.Factions.Single().RemovalPending = false);
        Good(Factions.BlockAdmissionCommand(owner.Player, "Town", ["block", "GuardAlice"]));
        var changed = Factions.InfluenceSnapshot(); var target = changed.Factions.Single();
        target.MemberUids.Add(alice.Player.PlayerUID);
        target.RankData!.MemberRankIds[alice.Player.PlayerUID] = "member";
        target.MemberSinceUnixSeconds[alice.Player.PlayerUID] = FactionAdmissions.Now;
        // Historical Mutiny evidence is not an authorization for a new ordinary admission.
        target.MutinyAdmissions.Add(new(alice.Player.PlayerUID, target.Id, FactionAdmissions.Now, "Historical transfer"));
        Assert.False(Factions.CommitInfluence(changed).Succeeded);
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Town")!.MemberUids);
        NoEngineErrors();
    }

}
