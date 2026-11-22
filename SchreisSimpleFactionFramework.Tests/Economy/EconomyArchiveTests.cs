using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyArchiveTests
{
    [Fact]
    public void FinalizationStartsAtCompletionAndRestartsAfterReview()
    {
        string id=Guid.NewGuid().ToString("N");var start=DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var before=new EconomyWorldData();before.Transactions.Add(new(){Id=id,Actor="server",Operation="payment",Utc=start.AddYears(-1).ToString("O"),State=TransactionState.Pending});
        var after=before.Copy();after.Transactions[0].State=TransactionState.Posted;
        TransactionArchiveStore.StampFinalization(before,after,start);
        Assert.Equal(start.ToString("O"),after.Transactions[0].FinalizedUtc);
        var later=after.Copy();TransactionArchiveStore.StampFinalization(after,later,start.AddDays(90));
        Assert.Equal(after.Transactions[0].FinalizedUtc,later.Transactions[0].FinalizedUtc);
        var review=later.Copy();review.Transactions[0].Outcome="requires review";
        TransactionArchiveStore.StampFinalization(later,review,start.AddDays(91));Assert.Null(review.Transactions[0].FinalizedUtc);
        var fixedRecord=review.Copy();fixedRecord.Transactions[0].Outcome="";
        TransactionArchiveStore.StampFinalization(review,fixedRecord,start.AddDays(92));
        Assert.Equal(start.AddDays(92).ToString("O"),fixedRecord.Transactions[0].FinalizedUtc);
    }

    [Fact]
    public void CompactReceiptPreservesNetAmountsAndDetectsEditedProof()
    {
        var record=new EconomyTransaction{Actor="alice",Operation="payment",State=TransactionState.Posted,FinalizedUtc=DateTimeOffset.UtcNow.ToString("O"),
            LedgerIds=["payer"],Changes=[new(){LedgerId="payer",Currency="coins",Before=4,BeforeUnitValue=8,After=2,UnitValue=8,EntryId="1",Template="mint-a"},
                new(){LedgerId="payer",Currency="coins",Before=0,BeforeUnitValue=0,After=3,UnitValue=1,EntryId="2",Template="mint-b"}]};
        var receipt=EconomyArchiveReceipt.Create(Guid.NewGuid().ToString("N"),record);
        Assert.Empty(receipt.Summary.Changes);Assert.Equal(-13,Assert.Single(receipt.LedgerDeltas).Amount);
        Assert.Equal(receipt.ProofHash,receipt.Checksum());
        receipt.Summary.Actor="another actor";Assert.NotEqual(receipt.ProofHash,receipt.Checksum());
    }
}
