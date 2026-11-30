using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class ProductionContractRestartScenarios : AtlasScenarioBase
{
    private static string world = "";
    private static JournalRequest review = null!;
    private static JournalManifest manifest = null!;

    private static string Key(string key)
    {
        Assert.StartsWith(JournalPersistence.Prefix, key);
        return "ssff:journal-prototype:production-contract:" + key[JournalPersistence.Prefix.Length..];
    }
    private static void Stage(SaveBufferedStore buffer, PreparedCheckpoint checkpoint)
    {
        foreach (var page in checkpoint.CopyPages()) buffer.Write(Key(page.Key), page.Value);
        buffer.Write(Key(JournalPersistence.RootKey), checkpoint.CopyManifest());
    }
    private LoadedJournal Load(SaveBufferedStore buffer)
        => JournalPersistence.Load(world, buffer.Read(Key(JournalPersistence.RootKey)), key => buffer.Read(Key(key)));

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveProductionCheckpointAndJournalWithUnpublishedLaterPages()
    {
        Assert.Null(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>());
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using var buffer = new SaveBufferedStore(World.Api);
        var snapshot = ContractFixture.Checkpoint() with { WorldId = world };
        var prepared = JournalPersistence.PrepareCheckpoint(snapshot, 1); Stage(buffer, prepared);
        review = ContractFixture.Request(40, 10, "{\"review\":\"adapter evidence\"}");
        var commit = new JournalCommit(review, ContractFixture.Receipt(review, 3, 3), [
            new(3, review.TransactionId, review.Id, review.Actor, ContractFixture.Now, JournalTransactionKind.Transfer, new ReviewRequired("adapter evidence"))]);
        var page = JournalPersistence.PrepareCommit(world, commit);
        manifest = prepared.Manifest with { LastSequence = 3, JournalPages = [page.Reference] };
        buffer.Write(Key(page.Reference.Key), page.CopyBytes()); buffer.Write(Key(JournalPersistence.RootKey), JournalPersistence.EncodeManifest(manifest));
        // These newer pages are intentionally unreferenced, simulating an interrupted checkpoint build.
        var future = JournalPersistence.PrepareCheckpoint(ContractFixture.Refund() with { WorldId = world }, 1);
        foreach (var orphan in future.CopyPages()) buffer.Write(Key(orphan.Key), orphan.Value);
        await World.SaveNow();
        Assert.Equal(2, Load(buffer).Checkpoint.Sequence); Assert.Single(Load(buffer).Commits);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartReadsTypedEventsAndPublishesTheExplicitProjection()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var buffer = new SaveBufferedStore(World.Api); var loaded = Load(buffer);
        Assert.Equal(2, loaded.Checkpoint.Sequence); Assert.Equal(3, Assert.Single(loaded.Commits).Events[0].Sequence);
        Assert.IsType<ReviewRequired>(loaded.Commits[0].Events[0].Payload);
        Assert.Equal(loaded.Commits[0].Receipt, JournalRequests.Match(review, loaded.Commits[0].Receipt));
        Assert.Equal(ContractFixture.Coin(3, 93).Template, loaded.Checkpoint.Accounts[0].Coins.Values.Single().Template);
        var transaction = loaded.Checkpoint.Transactions[0] with { Revision = 3, LastSequence = 3, NeedsReview = true, FinalizedUtc = null };
        Assert.Equal(ContractFixture.Catalogue, loaded.Checkpoint.CatalogueJson);
        // The state coordinator is a later phase. This fixture explicitly supplies its expected projection.
        var projected = loaded.Checkpoint with { Sequence = 3, Transactions = [transaction], Requests = loaded.Checkpoint.Requests.Add(loaded.Commits[0].Receipt) };
        Stage(buffer, JournalPersistence.PrepareCheckpoint(projected, 1)); await World.SaveNow();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartRetainsIndependentRequestIdentityAndUnresolvedRecovery()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var buffer = new SaveBufferedStore(World.Api); var loaded = Load(buffer);
        Assert.Equal(3, loaded.Checkpoint.Sequence); Assert.Empty(loaded.Commits); Assert.Equal(2, loaded.Checkpoint.Requests.Length);
        Assert.Single(loaded.Checkpoint.Transactions); Assert.True(loaded.Checkpoint.Transactions[0].NeedsReview);
        var receipt = loaded.Checkpoint.Requests.Single(r => r.Id == review.Id);
        JournalRequests.Match(review, receipt);
        Assert.Throws<InvalidDataException>(() => JournalRequests.Match(review with { PayloadJson = "{\"review\":\"different\"}" }, receipt));
        await World.SaveNow();
    }
}
