using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyArchiveValidationTests
{
    [Theory]
    [InlineData(0,256)]
    [InlineData(36501,256)]
    [InlineData(30,0)]
    [InlineData(30,1025)]
    public void InvalidRetentionAndBatchLimitsReject(int days,int batch)
        => Assert.Throws<InvalidOperationException>(()=>new EconomyConfig{HistoryRetentionDays=days,HistoryArchiveBatchSize=batch}.Validate());

    [Fact]
    public void ArchivedEvidenceRejectsEditingDuplicateLiveIdsAndMalformedCollections()
    {
        var source=new EconomyTransaction{Actor="server",Operation="test",FinalizedUtc=DateTimeOffset.UtcNow.ToString("O")};
        var batch=new EconomyArchiveBatch{Id=Guid.NewGuid().ToString("N"),WorldId="world",CreatedUtc=source.Utc,
            CutoffUtc=source.Utc,Checksum=new string('A',64),HoldingsHash=new string('B',64),Count=1,Bytes=100};
        var data=new EconomyWorldData{ArchiveBatches=[batch],ArchivedTransactions=[EconomyArchiveReceipt.Create(batch.Id,source)]};
        data.Validate();
        var edited=data.Copy();edited.ArchivedTransactions[0].Summary.Actor="other";
        Assert.Throws<InvalidOperationException>(edited.Validate);
        var duplicated=data.Copy();duplicated.Transactions.Add(source);
        Assert.Throws<InvalidOperationException>(duplicated.Validate);
        var malformed=data.Copy();var receipt=malformed.ArchivedTransactions[0];receipt.Summary.Changes=null!;receipt.ProofHash=receipt.Checksum();
        Assert.Throws<InvalidOperationException>(malformed.Validate);
        malformed=data.Copy();receipt=malformed.ArchivedTransactions[0];receipt.LedgerDeltas=[null!];receipt.ProofHash=receipt.Checksum();
        Assert.Throws<InvalidOperationException>(malformed.Validate);
    }
}
