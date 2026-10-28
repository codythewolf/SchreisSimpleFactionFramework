using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ReviewBatchTests
{
    [Fact]
    public void ExhaustedExactSearchFallsBackToOverpaymentAndChange()
    {
        var result = CurrencyMath.Select([20, 10, 1], [640, 640, 0], 9999);
        Assert.Equal(new long[] { 500, 0, 0 }, result.Counts);
        Assert.Equal(10000, result.Paid); Assert.Equal(1, result.Change);
    }

    [Fact]
    public void BudgetIsBoundedEvenWhenAnExactCombinationExistsLateInSearch()
    {
        // 640 of the second denomination would be exact; a bounded search may choose change instead.
        var result = CurrencyMath.Select([10007, 10000, 1], [640, 640, 0], 6400000);
        Assert.Equal(new long[] { 640, 0, 0 }, result.Counts);
        Assert.Equal(6404480, result.Paid); Assert.Equal(4480, result.Change);
        Assert.Equal(4480, CurrencyMath.MakeChange([10007, 10000, 1], result.Change)[2]);
    }

    [Fact]
    public void RollbackClassificationUsesTypesThroughWrappersAndRetainsBothErrors()
    {
        var operation = new IOException("a"); var restoration = new IOException("b");
        var failure = new OperationRollbackException("arbitrary wording", operation, restoration);
        Assert.Same(operation, failure.OperationError); Assert.Same(restoration, failure.RollbackError);
        Assert.True(OperationRollbackException.ContainsRollback(new Exception("wrapper", new AggregateException(failure))));
        Assert.True(RecoveryRequiredException.Contains(new Exception("wrapper", failure)));
        Assert.False(OperationRollbackException.ContainsRollback(new Exception("rollback failed")));
    }

}
