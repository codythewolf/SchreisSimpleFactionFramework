using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalDissolutionScenarios : AtlasScenarioBase
{
    private static FactionRecord Faction(ITestPlayer leader, params ITestPlayer[] members)
    {
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Dissolving faction", TypeId = "config-type",
            LeaderUid = leader.Player.PlayerUID, MemberUids = members.Prepend(leader).Select(p => p.Player.PlayerUID).ToList() };
        faction.RankData = FactionRankData.Create(faction, true);
        return faction;
    }

    private JournalRuntime Host(FactionRecord faction, System.Func<string, IEnumerable<string>> beneficiaries,
        System.Func<string, bool> cleaned, bool fresh = true)
    {
        var environment = new JournalDissolutionEnvironment(beneficiaries, _ => true, _ => "settled-tax-fixture", cleaned);
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, id => id == faction.Id ? faction : null,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false), dissolution: environment);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task TreasuryDistributionPublishesBeforeRemovalAndReplaysWithoutAnotherPayout()
    {
        var leader = await World.JoinPlayer("DissolveLeader");
        var faction = Faction(leader);
        bool cleaned = false;
        string ledger, transaction;
        using (var host = Host(faction, _ => faction.MemberUids, _ => cleaned))
        {
            ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
            RuntimeFixture.Issue(host, ledger, "3", 1);
            var adapter = host.Dissolution!;
            var quote = adapter.Preview(RuntimeFixture.As(leader), faction.Id, EconomyDisposal.Server, new Dictionary<int, int>(), DateTimeOffset.UtcNow);
            adapter.Approve(RuntimeFixture.As(leader), quote.Id, DateTimeOffset.UtcNow);
            Assert.ThrowsAny<Exception>(() => adapter.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow));
            faction.RemovalPending = true;
            Assert.ThrowsAny<Exception>(() => adapter.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow));
            cleaned = true;
            transaction = adapter.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow).Id;
            Assert.True(host.Read().Ledger(ledger)!.Closed);
            Assert.Equal(32, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id, "coins"));
            Assert.ThrowsAny<Exception>(() => adapter.RequireFinalRemoval(faction.Id));
            await World.SaveNow();
            adapter.RequireFinalRemoval(faction.Id);
        }
        using var reloaded = Host(faction, _ => faction.MemberUids, _ => true, fresh: false);
        var resumed = reloaded.Dissolution!;
        resumed.RequireFinalRemoval(faction.Id);
        long sequence = reloaded.Read().Sequence;
        Assert.Equal(transaction, resumed.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow).Id);
        Assert.Equal(sequence, reloaded.Read().Sequence);
        Assert.Equal(32, reloaded.Read().Balance(reloaded.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EmptyUnassignedLedgerCanCloseWithoutDistributionApproval()
    {
        var leader = await World.JoinPlayer("EmptyLeader");
        var faction = Faction(leader);
        using var host = Host(faction, _ => faction.MemberUids, _ => true);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        faction.RemovalPending = true;
        var posting = host.Dissolution!.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow);
        Assert.True(host.Read().Ledger(ledger)!.Closed);
        Assert.Empty(host.Read().Transaction(posting.Id)!.Currencies);
        await World.SaveNow();
        host.Dissolution.RequireFinalRemoval(faction.Id);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DestroyPostsAnAuditedSinkAndClosesSource()
    {
        var leader = await World.JoinPlayer("DestroyLeader");
        var faction = Faction(leader);
        using var host = Host(faction, _ => faction.MemberUids, _ => true);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        RuntimeFixture.Issue(host, ledger, "2", 2);
        var quote = host.Dissolution!.Preview(RuntimeFixture.As(leader), faction.Id, EconomyDisposal.Destroy, new Dictionary<int, int>(), DateTimeOffset.UtcNow);
        host.Dissolution.Approve(RuntimeFixture.As(leader), quote.Id, DateTimeOffset.UtcNow);
        faction.RemovalPending = true;
        var result = host.Dissolution.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow);
        Assert.Equal(0, host.Read().Balance(ledger, "coins"));
        Assert.Null(host.Read().Ledger(new Party(PartyKind.Server, "server")));
        var posting = host.ReadAudit(commits => commits.Single(c => c.Request.Id == result.Id).Events.Select(e => e.Payload).OfType<DissolutionPosted>().Single());
        Assert.Contains(posting.Movement!.Postings, p => p.Endpoint == new Endpoint(EndpointKind.System, "destroyed") && p.Delta == 16);
        await World.SaveNow();
        host.Dissolution.RequireFinalRemoval(faction.Id);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SplitCreatesMissingLedgersAndFrozenRecipientBlocksTheEntireDistribution()
    {
        var leader = await World.JoinPlayer("SplitLeader");
        var member = await World.JoinPlayer("SplitMember");
        var inherited = await World.JoinPlayer("SplitInherited");
        var faction = Faction(leader, member);
        using var host = Host(faction, _ => faction.MemberUids.Append(inherited.Player.PlayerUID), _ => true);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        RuntimeFixture.Issue(host, ledger, "1", 13);
        var memberParty = new Party(PartyKind.Player, member.Player.PlayerUID);
        string memberLedger = RuntimeFixture.Register(host, memberParty);
        var shares = new Dictionary<int, int> { [FactionRanks.Rank(faction, leader.Player.PlayerUID).Precedence] = 5000 };
        var quote = host.Dissolution!.Preview(RuntimeFixture.As(leader), faction.Id, EconomyDisposal.Split, shares, DateTimeOffset.UtcNow);
        host.Dissolution.Approve(RuntimeFixture.As(leader), quote.Id, DateTimeOffset.UtcNow);
        faction.RemovalPending = true;
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), memberLedger, true, "paused", ContractFixture.Now);
        Assert.ThrowsAny<Exception>(() => host.Dissolution.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow));
        Assert.Equal(13, host.Read().Balance(ledger, "coins"));
        Assert.False(host.Read().Ledger(ledger)!.Closed);
        Assert.Null(host.Read().Ledger(new Party(PartyKind.Player, leader.Player.PlayerUID)));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), memberLedger, false, "usable", ContractFixture.Now);
        host.Dissolution.Distribute(RuntimeFixture.As(leader), faction.Id, DateTimeOffset.UtcNow);
        Assert.Equal(7, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Player, leader.Player.PlayerUID))!.Id, "coins"));
        Assert.Equal(3, host.Read().Balance(memberLedger, "coins"));
        Assert.Equal(3, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Player, inherited.Player.PlayerUID))!.Id, "coins"));
        await World.SaveNow();
        host.Dissolution.RequireFinalRemoval(faction.Id);
    }
}
