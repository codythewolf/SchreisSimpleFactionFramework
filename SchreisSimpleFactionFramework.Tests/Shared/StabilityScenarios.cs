using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace SchreisSimpleFactionFramework.Tests;

public abstract class StabilityScenarioBase : AtlasScenarioBase
{
    // Standalone fault-injection parcel services use the same authority dependency as production.
    protected ParcelAuthorityService AttachAuthority(ParcelService parcels)
    {
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var authority = new ParcelAuthorityService(World.Api, mod.Factions!, mod.FactionTypes!, parcels);
        authority.Start();
        return authority;
    }

    protected async Task<ITestPlayer> Ordinary(string name)
    {
        var p = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(p.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(p.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(p.Player.PlayerUID, Privilege.controlserver);
        Assert.False(p.Player.HasPrivilege(Privilege.controlserver));
        return p;
    }
    protected async Task Found(ITestPlayer p, string type, string name, string? parent = null)
    {
        await p.GiveItem("game:gear-rusty", 1);
        await p.Say(parent == null ? $"/faction create \"{type}\" \"{name}\"" : $"/faction createchild \"{type}\" \"{name}\" \"{parent}\"");
        await World.Until(() => Find(name) != null);
        await p.Say($"/faction rank \"{name}\" entry member");
    }
    protected async Task Join(ITestPlayer leader, ITestPlayer member, string name)
    {
        await leader.Say($"/faction invite \"{member.Player.PlayerName}\" \"{name}\"");
        await member.Say($"/faction accept \"{name}\"");
        await World.Until(() => Find(name)!.MemberUids.Contains(member.Player.PlayerUID));
    }
    protected async Task SetChildMinimum(ITestPlayer owner, string faction, string rank)
    {
        int start = owner.Client.ChatLines().Count();
        await owner.Say($"/faction childleader \"{faction}\" preview \"{rank}\"");
        string command = owner.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n'))
            .Single(s => s.StartsWith("/faction childleader ", StringComparison.Ordinal));
        await owner.Say(command);
        Assert.Equal(rank, Find(faction)!.ChildLeaderMinimumRankId);
    }
    protected async Task ConfirmSeparation(ITestPlayer owner, string faction, bool unilateral = true)
    {
        await World.Until(() => JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame
            .GetData("schreissimplefactions:factiondata"))!.Factions.All(f => f.OwnershipTransition == null), timeoutTicks: 2400);
        string operation = unilateral ? "secede" : "separate";
        int start = owner.Client.ChatLines().Count();
        await owner.Say($"/faction {operation} \"{faction}\"" + (unilateral ? "" : " leaveparents"));
        string command = owner.Client.ChatLines().Skip(start).SelectMany(s => s.Split('\n'))
            .Single(s => s.StartsWith("/faction " + operation + " ", StringComparison.Ordinal));
        await owner.Say(command);
        Assert.Null(Find(faction)!.ParentResidenceId);
    }
    protected FactionRecord? Find(string name)
    {
        var data = World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
        return data == null || data.Length == 0 ? null : JsonSerializer.Deserialize<FactionWorldData>(data)!.Factions.SingleOrDefault(f => f.Name == name);
    }
    protected int Group(string name) => Find(name)!.NativeGroupId!.Value;
    protected async Task Disconnect(params ITestPlayer[] players)
    {
        foreach (var p in players) p.Player.Disconnect();
        await World.Until(() => players.All(p => !p.IsConnected));
        await World.Ticks(3); // Allow Atlas's settled-disconnect callback to release the names.
    }
    protected async Task FlushNativeFiles()
    {
        await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty
            && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
    }
    protected void AssertClientGroup(ITestPlayer p, string name, EnumPlayerGroupMemberShip rank)
    {
        var listing = p.Client.GroupListings().Last();
        var group = Assert.Single(listing.Groups, g => g.Uid == Group(name));
        Assert.Equal(rank, group.Membership);
        Assert.Equal(Find(name)!.LeaderUid, group.OwnerUid);
    }
    protected void NoEngineErrors() => Assert.DoesNotContain(World.BootDiagnostics,
        e => e.Level is EnumLogType.Error or EnumLogType.Fatal);
}

// These stages deliberately share one world. Run the entire class, in this order.
public sealed class RestartStageOrderer : ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> cases) where TTestCase : ITestCase
        => cases.OrderBy(c => c.TestMethod.Method.Name, StringComparer.Ordinal);
}

public sealed class RestartSeedFixture : IDisposable
{
    public static long PromotionMemberSince { get; set; }
    public static string SeedPath { get; } = Path.Combine(Path.GetDirectoryName(typeof(RestartSeedFixture).Assembly.Location)!, "RestartSeeds");
    public RestartSeedFixture()
    {
        PromotionMemberSince = 0;
        Directory.CreateDirectory(Path.Combine(SeedPath, "Playerdata"));
        Directory.CreateDirectory(Path.Combine(SeedPath, "ModConfig"));
        Clear();
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(RestartSeedFixture).Assembly.Location)!,
            "Fixtures", "ModConfig", "factionframework.json"),
            Path.Combine(SeedPath, "ModConfig", "factionframework.json"));
    }
    public void Dispose() => Clear();
    private static void Clear()
    {
        // Only these files are generated by this fixture, inside the test output.
        foreach (string file in new[] { "playerdata.json", "playergroups.json" })
        {
            File.Delete(Path.Combine(SeedPath, "Playerdata", file));
            File.Delete(Path.Combine(SeedPath, file)); // Previous fixture layout.
        }
        File.Delete(Path.Combine(SeedPath, "ModConfig", "factionframework.json"));
        File.Delete(Path.Combine(SeedPath, "ModConfig", "factionframework-separation.json"));
        File.Delete(Path.Combine(SeedPath, "ModConfig", "factionframework-economy.json"));
        File.Delete(Path.Combine(SeedPath, "ModConfig", "factionframework-currencies.json"));
        string auditPath = Path.Combine(SeedPath, "FactionFrameworkAudit");
        if (Directory.Exists(auditPath))
            foreach (string file in Directory.GetFiles(auditPath, "audit-*.jsonl", SearchOption.AllDirectories)) File.Delete(file);
    }
}

[AtlasDataFiles("RestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class RestartPersistenceScenarios : StabilityScenarioBase, IClassFixture<RestartSeedFixture>
{
    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_PrepareLeadershipOfflineRemovalAndInvitationForRestart()
    {
        Assert.Null(Find("RestartProvince"));
        var admin = await World.JoinPlayer("RestartAdmin");
        await admin.Say("/factiontype create guild");
        await admin.Say("/factiontype set guild Category Association");
        await admin.Say("/factiontype requirement set guild game:gear-rusty 1 consume");
        await Disconnect(admin);
        var alice = await Ordinary("RestartAlice");
        var bob = await Ordinary("RestartBob");
        var carol = await Ordinary("RestartCarol");
        var dave = await Ordinary("RestartDave");
        await Found(alice, "province", "RestartProvince");
        await SetChildMinimum(alice, "RestartProvince", "officer");
        await Found(alice, "town", "RestartTown", "RestartProvince");
        await Join(alice, bob, "RestartTown");
        await Join(alice, dave, "RestartTown");
        await Disconnect(dave, carol);
        await alice.Say("/faction kickdown \"RestartDave\" \"RestartProvince\"");
        Assert.DoesNotContain(dave.Player.PlayerUID, Find("RestartTown")!.MemberUids);
        await alice.Say("/faction nominateleader \"RestartBob\" \"RestartTown\"");
        await alice.Say("/faction approvechildleader \"RestartTown\"");
        await bob.Say("/faction acceptleader \"RestartTown\"");
        Assert.Equal(bob.Player.PlayerUID, Find("RestartTown")!.LeaderUid);
        // Ordinary changes resume after the native ownership recovery completes.
        await World.Until(() => Find("RestartTown")!.OwnershipTransition == null, timeoutTicks: 2400);
        await bob.Say("/faction invite \"RestartCarol\" \"RestartTown\"");
        Assert.Single(Find("RestartTown")!.Invitations);
        await Found(bob, "guild", "RestartGuild");
        await alice.Say("/faction approveaffiliation \"RestartGuild\" RestartProvince");
        await bob.Say("/faction affiliate \"RestartGuild\" RestartProvince");
        await bob.Say("/faction approveaffiliation \"RestartGuild\" RestartTown");
        Assert.Single(Find("RestartGuild")!.AffiliatedResidenceIds);
        Assert.Single(Find("RestartGuild")!.AffiliationApprovals);
        var initiate = await Ordinary("RestartInitiate");
        await bob.Say("/faction rank \"RestartGuild\" entry initiate");
        await Join(bob, initiate, "RestartGuild");
        RestartSeedFixture.PromotionMemberSince = Find("RestartGuild")!.MemberSinceUnixSeconds[initiate.Player.PlayerUID];
        await bob.Say("/faction promotion \"RestartGuild\" item game:gear-rusty 1 consume");
        await bob.Say("/faction promotion \"RestartGuild\" enabled true");
        await bob.Say("/faction rank \"RestartGuild\" create Archivist 500");
        await bob.Say("/faction rank \"RestartGuild\" permission Archivist EditDescription true");
        Assert.Null(initiate.Player.GetGroup(Group("RestartGuild")));
        await PrepareRestart(alice, bob, initiate);
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartRestoresOwnerRanksRemovalAndOfflineInvitation()
    {
        Assert.True(Find("RestartTown") != null, "Run the complete RestartPersistenceScenarios class, starting at S01.");
        var province = Find("RestartProvince")!;
        var town = Find("RestartTown")!;
        Assert.Equal(province.Id, town.ParentResidenceId);
        Assert.Equal("officer", province.ChildLeaderMinimumRankId);
        var alice = await Ordinary("RestartAlice");
        var bob = await Ordinary("RestartBob");
        var carol = await Ordinary("RestartCarol");
        var dave = await Ordinary("RestartDave");
        var initiate = await Ordinary("RestartInitiate");
        Assert.Equal("initiate", FactionRanks.Rank(Find("RestartGuild")!, initiate.Player.PlayerUID).Id);
        Assert.Null(initiate.Player.GetGroup(Group("RestartGuild")));
        Assert.Equal("officer", FactionRanks.Rank(town, alice.Player.PlayerUID).Id);
        Assert.True(Find("RestartGuild")!.PromotionPolicy.Enabled);
        Assert.Equal("game:gear-rusty", Assert.Single(Find("RestartGuild")!.PromotionPolicy.Items).ItemCode);
        long memberSince = Find("RestartGuild")!.MemberSinceUnixSeconds[initiate.Player.PlayerUID];
        Assert.Equal(RestartSeedFixture.PromotionMemberSince, memberSince);
        Assert.True(memberSince > 0 && memberSince < DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await initiate.GiveItem("game:gear-rusty", 2);
        await initiate.Say("/faction submitpromotion \"RestartGuild\"");
        Assert.Equal("member", FactionRanks.Rank(Find("RestartGuild")!, initiate.Player.PlayerUID).Id);
        Assert.Equal(memberSince, Find("RestartGuild")!.MemberSinceUnixSeconds[initiate.Player.PlayerUID]);
        Assert.Equal(1, new FactionRequirementService(World.Api).CountCarriedItem(initiate.Player, new AssetLocation("game:gear-rusty")));
        int auditStart = bob.Client.ChatLines().Count();
        await bob.Say("/faction audit \"RestartGuild\"");
        Assert.Contains(bob.Client.ChatLines().Skip(auditStart), s => s.Contains("faction rank"));
        await bob.Say("/faction setrank \"RestartGuild\" RestartInitiate Archivist");
        await initiate.Say("/faction config \"RestartGuild\" description \"Persisted by Archivist\"");
        Assert.Equal(bob.Player.PlayerUID, town.LeaderUid);
        Assert.Equal("officer", FactionRanks.Rank(province, bob.Player.PlayerUID).Id);
        Assert.Equal(bob.Player.PlayerUID, World.Api.Groups.PlayerGroupsById[Group("RestartTown")].OwnerUID);
        AssertClientGroup(bob, "RestartTown", EnumPlayerGroupMemberShip.Owner);
        AssertClientGroup(alice, "RestartTown", EnumPlayerGroupMemberShip.Member);
        AssertClientGroup(bob, "RestartProvince", EnumPlayerGroupMemberShip.Member);
        Assert.Equal(province.Id, Assert.Single(Find("RestartGuild")!.AffiliatedResidenceIds));
        Assert.Equal(town.Id, Assert.Single(Find("RestartGuild")!.AffiliationApprovals).ResidenceId);
        await bob.Say("/faction affiliate \"RestartGuild\" RestartTown");
        Assert.Equal(2, Find("RestartGuild")!.AffiliatedResidenceIds.Count);
        Assert.Empty(Find("RestartGuild")!.AffiliationApprovals);
        Assert.Null(dave.Player.GetGroup(Group("RestartTown")));
        Assert.Null(dave.Player.GetGroup(Group("RestartProvince")));
        Assert.DoesNotContain(dave.Client.GroupListings().Last().Groups, g => g.Uid == Group("RestartTown") || g.Uid == Group("RestartProvince"));
        Assert.Contains(carol.Client.ChatLines(), s => s.Contains("1 unexpired faction invitation"));
        await carol.Say("/faction accept \"RestartTown\"");
        Assert.Contains(carol.Player.PlayerUID, Find("RestartTown")!.MemberUids);
        // Completing a second transfer proves the first recovery window no longer blocks leadership.
        await bob.Say("/faction nominateleader \"RestartCarol\" \"RestartTown\"");
        Assert.Equal(carol.Player.PlayerUID, Find("RestartTown")!.LeadershipNomination?.NomineeUid);
        await alice.Say("/faction approvechildleader \"RestartTown\"");
        Assert.NotNull(Find("RestartTown")!.ChildLeaderApproval);
        await alice.Say("/faction leave \"RestartTown\"");
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("RestartTown")!.MemberUids);
        await PrepareRestart(alice, bob, carol, dave, initiate);
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S03_SecondRestartPreservesNewOwnerAndDepartureThenAllowsDissolution()
    {
        Assert.True(Find("RestartTown") != null, "Run the complete RestartPersistenceScenarios class, starting at S01.");
        var alice = await Ordinary("RestartAlice");
        var bob = await Ordinary("RestartBob");
        var carol = await Ordinary("RestartCarol");
        var initiate = await Ordinary("RestartInitiate");
        Assert.Equal("officer", Find("RestartProvince")!.ChildLeaderMinimumRankId);
        Assert.NotNull(Find("RestartTown")!.ChildLeaderApproval);
        await carol.Say("/faction acceptleader \"RestartTown\"");
        await World.Until(() => Find("RestartTown")!.OwnershipTransition == null, timeoutTicks: 2400);
        Assert.Equal("officer", FactionRanks.Rank(Find("RestartProvince")!, carol.Player.PlayerUID).Id);
        Assert.Equal("Archivist", FactionRanks.Rank(Find("RestartGuild")!, initiate.Player.PlayerUID).Name);
        Assert.Equal("Persisted by Archivist", Find("RestartGuild")!.Description);
        Assert.True(Find("RestartGuild")!.PromotionPolicy.Enabled);
        Assert.Single(Find("RestartGuild")!.PromotionPolicy.Items);
        Assert.Equal(RestartSeedFixture.PromotionMemberSince, Find("RestartGuild")!.MemberSinceUnixSeconds[initiate.Player.PlayerUID]);
        Assert.Equal(1, new FactionRequirementService(World.Api).CountCarriedItem(initiate.Player, new AssetLocation("game:gear-rusty")));
        await initiate.Say("/faction submitpromotion \"RestartGuild\"");
        Assert.Equal(1, new FactionRequirementService(World.Api).CountCarriedItem(initiate.Player, new AssetLocation("game:gear-rusty")));
        AssertClientGroup(initiate, "RestartGuild", EnumPlayerGroupMemberShip.Member);
        Assert.Null(initiate.Player.GetGroup(Group("RestartProvince")));
        await initiate.Say("/faction config \"RestartGuild\" description \"Still delegated after restart\"");
        Assert.Equal("Still delegated after restart", Find("RestartGuild")!.Description);
        Assert.Equal(carol.Player.PlayerUID, Find("RestartTown")!.LeaderUid);
        Assert.Equal(2, Find("RestartGuild")!.AffiliatedResidenceIds.Count);
        AssertClientGroup(carol, "RestartTown", EnumPlayerGroupMemberShip.Owner);
        AssertClientGroup(bob, "RestartTown", EnumPlayerGroupMemberShip.Member);
        Assert.Null(alice.Player.GetGroup(Group("RestartTown")));
        AssertClientGroup(alice, "RestartProvince", EnumPlayerGroupMemberShip.Owner);
        await bob.Say("/faction leave \"RestartTown\"");
        Assert.Null(bob.Player.GetGroup(Group("RestartTown")));
        AssertClientGroup(bob, "RestartProvince", EnumPlayerGroupMemberShip.Member);
        int townGroup = Group("RestartTown");
        await carol.Say("/faction unaffiliate \"RestartGuild\" RestartTown");
        Assert.Equal(Find("RestartProvince")!.Id, Assert.Single(Find("RestartGuild")!.AffiliatedResidenceIds));
        // This transfer now happens after restart; allow its native ownership journal to settle before dissolution.
        await World.Until(() => Find("RestartTown")!.OwnershipTransition == null, timeoutTicks: 2400);
        await carol.Say("/faction remove \"RestartTown\"");
        await World.Until(() => Find("RestartTown") == null);
        Assert.False(World.Api.Groups.PlayerGroupsById.ContainsKey(townGroup));
        Assert.NotNull(Find("RestartProvince"));
        NoEngineErrors();
    }

    private async Task PrepareRestart(params ITestPlayer[] players)
    {
        await Disconnect(players);
        await FlushNativeFiles();
        string auditRoot = World.Api.GetOrCreateDataPath("FactionFrameworkAudit");
        foreach (string file in Directory.GetFiles(auditRoot, "audit-*.jsonl", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(RestartSeedFixture.SeedPath, "FactionFrameworkAudit", Path.GetRelativePath(auditRoot, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
        string nativePath = World.Api.GetOrCreateDataPath("Playerdata");
        foreach (string name in new[] { "playerdata.json", "playergroups.json" })
        {
            string source = Path.Combine(nativePath, name);
            Assert.True(File.Exists(source), "The engine must persist native player/group data before restart.");
            File.Copy(source, Path.Combine(RestartSeedFixture.SeedPath, "Playerdata", name), overwrite: true);
        }
        foreach (string name in new[] { "factionframework.json", "factionframework-economy.json", "factionframework-currencies.json" })
            File.Copy(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), name),
                Path.Combine(RestartSeedFixture.SeedPath, "ModConfig", name), overwrite: true);
    }
}

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ReconnectAndRetryScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task OfflineInviteRemindsOnReconnectAndKickRemovesClientGroupListings()
    {
        var alice = await Ordinary("RetryAlice");
        var bob = await Ordinary("RetryBob");
        string uid = bob.Player.PlayerUID;
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Disconnect(bob);
        await alice.Say("/faction invite \"RetryBob\" \"Town\"");
        bob = await Ordinary("RetryBob");
        Assert.Equal(uid, bob.Player.PlayerUID);
        Assert.Contains(bob.Client.ChatLines(), s => s.Contains("1 unexpired faction invitation"));
        await bob.Say("/faction accept \"Town\"");
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Member);
        AssertClientGroup(bob, "Province", EnumPlayerGroupMemberShip.Member);
        await Disconnect(bob);
        await alice.Say("/faction kickdown \"RetryBob\" \"Province\"");
        bob = await Ordinary("RetryBob");
        Assert.Equal(uid, bob.Player.PlayerUID);
        Assert.Null(bob.Player.GetGroup(Group("Town")));
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        Assert.DoesNotContain(bob.Client.GroupListings().Last().Groups, g => g.Uid == Group("Town") || g.Uid == Group("Province"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task PeriodicRetryCompletesLeadershipJournalAfterNativeWriterPersistsOwner()
    {
        var alice = await Ordinary("RetryAlice");
        var bob = await Ordinary("RetryBob");
        await Found(alice, "town", "Town");
        await Join(alice, bob, "Town");
        await alice.Say("/faction nominateleader \"RetryBob\" \"Town\"");
        await bob.Say("/faction acceptleader \"Town\"");
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.NotNull(Find("Town")!.OwnershipTransition);
        // No manual sync or world save: let the game's writer and 30-second retry run.
        await World.Until(() => Find("Town")!.OwnershipTransition == null, timeoutTicks: 2400);
        Assert.Equal(bob.Player.PlayerUID, World.Api.Groups.PlayerGroupsById[Group("Town")].OwnerUID);
        await bob.Say("/faction nominateleader \"RetryAlice\" \"Town\"");
        Assert.Equal(alice.Player.PlayerUID, Find("Town")!.LeadershipNomination?.NomineeUid);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task SavedRemovalRetriesAfterMissingNativeGroupIsRestoredWithoutRecreatingIt()
    {
        var alice = await Ordinary("RetryAlice");
        var bob = await Ordinary("RetryBob");
        await Found(alice, "town", "Town");
        await Join(alice, bob, "Town");
        int id = Group("Town");
        var native = World.Api.Groups.PlayerGroupsById[id];
        int start = alice.Client.ChatLines().Count();
        World.Api.Groups.PlayerGroupsById.Remove(id); // Deliberate, temporary failure injection.
        try
        {
            await alice.Say("/faction kick \"RetryBob\" \"Town\"");
            Assert.DoesNotContain(bob.Player.PlayerUID, Find("Town")!.MemberUids);
            Assert.NotNull(bob.Player.GetGroup(id));
            Assert.False(World.Api.Groups.PlayerGroupsById.ContainsKey(id));
            Assert.Contains(alice.Client.ChatLines().Skip(start), s => s.Contains("synchronization pending"));
            start = alice.Client.ChatLines().Count();
            await alice.Say("/faction refreshmembers \"Town\"");
            Assert.Contains(alice.Client.ChatLines().Skip(start), s => s.Contains("Refresh for 'Town' is incomplete"));
            Assert.DoesNotContain(alice.Client.ChatLines().Skip(start), s => s.Contains("Refreshed 'Town'"));
        }
        finally { World.Api.Groups.PlayerGroupsById[id] = native; }
        await World.Until(() => bob.Player.GetGroup(id) == null, timeoutTicks: 2400);
        Assert.Same(native, World.Api.Groups.PlayerGroupsById[id]);
        Assert.DoesNotContain(bob.Client.GroupListings().Last().Groups, g => g.Uid == id);
        // The deliberately logged synchronization error is expected; clear the kick restriction before rejoining.
        await alice.Say("/faction unblock Town RetryBob kick");
        await Join(alice, bob, "Town");
        Assert.NotNull(bob.Player.GetGroup(id));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task UnexplainedNativeOwnerIsRejectedAndNeverSilentlyReassigned()
    {
        var alice = await Ordinary("RetryAlice");
        var bob = await Ordinary("RetryBob");
        var carol = await Ordinary("RetryCarol");
        await Found(alice, "town", "Town");
        await Join(alice, bob, "Town");
        int id = Group("Town");
        var group = World.Api.Groups.PlayerGroupsById[id];
        string owner = group.OwnerUID;
        group.OwnerUID = carol.Player.PlayerUID; // Deliberate identity mismatch, outside a recorded transfer.
        try
        {
            int start = alice.Client.ChatLines().Count();
            await alice.Say("/faction kick \"RetryBob\" \"Town\"");
            Assert.DoesNotContain(bob.Player.PlayerUID, Find("Town")!.MemberUids);
            Assert.Equal(alice.Player.PlayerUID, Find("Town")!.LeaderUid);
            Assert.Equal(carol.Player.PlayerUID, group.OwnerUID);
            Assert.NotNull(bob.Player.GetGroup(id));
            Assert.Null(carol.Player.GetGroup(id));
            Assert.Contains(alice.Client.ChatLines().Skip(start), s => s.Contains("synchronization pending"));
        }
        finally { group.OwnerUID = owner; }
        await World.Until(() => bob.Player.GetGroup(id) == null, timeoutTicks: 2400);
        Assert.Same(group, World.Api.Groups.PlayerGroupsById[id]);
        Assert.Equal(owner, group.OwnerUID);
        Assert.Equal(EnumPlayerGroupMemberShip.Owner, alice.Player.GetGroup(id)!.Level);
    }
}
