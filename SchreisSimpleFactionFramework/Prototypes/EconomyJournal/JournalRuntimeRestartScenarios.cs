using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalRuntimeRestartScenarios : AtlasScenarioBase
{
    private static string world = "", source = "", target = "", request = "", transaction = "", failedRequest = "", failedTransaction = "", retry = "";
    private static FactionRecord faction = null!;
    private JournalRuntime Host(bool fresh = false)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, id => faction.Id == id ? faction : null,
            new(AllowFreshInitialization: fresh, CheckpointAfterPages: 2, AutomaticArchives: false));
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SavePaidAndRejectedRequestsWithRealTemplatesAndPolicy()
    {
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        faction = new() { Id = RuntimeFixture.Id(), Name = "Framework-defined owner", TypeId = "custom", LeaderUid = "test-leader", MemberUids = ["test-leader"] };
        faction.RankData = FactionRankData.Create(faction, true);
        using var host = Host(true); source = RuntimeFixture.Register(host, new(PartyKind.Server, "server"));
        target = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id)); RuntimeFixture.Issue(host, source, "3", 1);
        request = RuntimeFixture.Id(); transaction = RuntimeFixture.Id(); failedRequest = RuntimeFixture.Id(); failedTransaction = RuntimeFixture.Id();
        Assert.True(host.Ledgers.Pay(RuntimeFixture.Admin, request, transaction, source, target, "coins", 13, ContractFixture.Now).Paid);
        Assert.False(host.Ledgers.Pay(RuntimeFixture.Admin, failedRequest, failedTransaction, source, target, "coins", 100, ContractFixture.Now).Paid);
        Assert.Equal(19, host.Read().Balance(source, "coins")); Assert.Equal(13, host.Read().Balance(target, "coins")); await World.SaveNow();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartDoesNotReplayDebitOrAutomaticallyRetryRejectedPayment()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier); using var host = Host();
        long sequence = host.Read().Sequence;
        Assert.True(host.Ledgers.Pay(RuntimeFixture.Admin, request, transaction, source, target, "coins", 13, ContractFixture.Now).Paid);
        Assert.False(host.Ledgers.Pay(RuntimeFixture.Admin, failedRequest, failedTransaction, source, target, "coins", 100, ContractFixture.Now).Paid);
        Assert.Equal(sequence, host.Read().Sequence); Assert.Equal(19, host.Read().Balance(source, "coins"));
        RuntimeFixture.Issue(host, source, "3", 4); retry = RuntimeFixture.Id();
        Assert.Equal(RequestOutcome.Accepted, host.Ledgers.RetryPayment(RuntimeFixture.Admin, retry, failedTransaction, ContractFixture.Now).Outcome);
        Assert.Equal(47, host.Read().Balance(source, "coins")); Assert.Equal(113, host.Read().Balance(target, "coins"));
        await World.SaveNow();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartRetainsFailedAttemptAndExactlyOneLaterFunding()
    {
        using var host = Host(); Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        long sequence = host.Read().Sequence;
        Assert.Equal(RequestOutcome.Accepted, host.Ledgers.RetryPayment(RuntimeFixture.Admin, retry, failedTransaction, ContractFixture.Now).Outcome);
        Assert.False(host.Ledgers.Pay(RuntimeFixture.Admin, failedRequest, failedTransaction, source, target, "coins", 100, ContractFixture.Now).Paid);
        Assert.Equal(sequence, host.Read().Sequence); Assert.Equal(47, host.Read().Balance(source, "coins")); Assert.Equal(113, host.Read().Balance(target, "coins"));
        var progress = host.Read().Transaction(failedTransaction)!.Currencies["coins"];
        Assert.Equal(100, progress.Assessed); Assert.Equal(100, progress.Collected); Assert.Equal(100, progress.Delivered);
        Assert.Equal(RequestOutcome.Rejected, host.Read().Request(JournalLedgerAdapter.AttemptId(failedRequest))!.Outcome);
        Assert.True(host.ReadAudit(history => history.Count()) > 10); await World.SaveNow();
    }
}
