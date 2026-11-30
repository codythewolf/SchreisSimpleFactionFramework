using System.Diagnostics;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalBillingSaveRequestTests
{
    [Fact]
    public void ACompletedNativeSaveSatisfiesAQueuedRequest()
    {
        var trigger = new JournalBillingSaveRequest();
        int requests = 0;
        trigger.Poll(null, 0, _ => false, () => requests++);
        trigger.Poll(10, 1, sequence => sequence <= 10, () => requests++);
        Assert.Equal(0, requests);

        trigger.Poll(11, 2, sequence => sequence <= 10, () => requests++);
        trigger.Poll(12, 3, _ => false, () => requests++);
        trigger.Poll(12, 31 * Stopwatch.Frequency, sequence => sequence <= 12, () => requests++);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void AFailedOrSkippedNativeSaveLeavesTheCutoffWaitingAndRetriesAtABoundedRate()
    {
        var trigger = new JournalBillingSaveRequest();
        int retries = 0;
        Assert.Throws<IOException>(() => trigger.Poll(15, 0, _ => false, () => throw new IOException("Native save unavailable.")));
        trigger.Poll(15, Stopwatch.Frequency, _ => false, () => retries++);
        Assert.Equal(0, retries);

        trigger.Poll(null, 15 * Stopwatch.Frequency, _ => false, () => retries++);
        Assert.Equal(0, retries);
        trigger.Poll(15, 16 * Stopwatch.Frequency, sequence => sequence < 15, () => retries++);
        Assert.Equal(1, retries);
        trigger.Poll(15, 32 * Stopwatch.Frequency, sequence => sequence <= 15, () => retries++);
        Assert.Equal(1, retries);
    }
}
