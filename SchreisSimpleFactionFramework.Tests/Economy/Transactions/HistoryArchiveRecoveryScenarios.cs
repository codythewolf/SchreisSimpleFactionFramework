using System.Diagnostics;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveRestoresFullRecordWhenInventoryReceiptNeedsReview()
    {
        Coins();var player=await Ordinary("ArchiveRecovery");
        Hold(player,"game:gear-rusty",10);Good(Eco.Deposit(As(player),"me","coins"));
        string id=Currency.Journal.Transactions.Last(t=>t.Kind=="economy").Id;
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==id);
        var receipt=Currency.Journal.Transactions.Single(t=>t.Id==id);
        receipt.State="review";receipt.Message="Injected inventory review evidence";
        Eco.ReconcileTransactionReceipts(player.Player.PlayerUID);
        Assert.DoesNotContain(Data.ArchivedTransactions,r=>r.Summary.Id==id);
        var restored=Assert.Single(Data.Transactions,t=>t.Id==id);
        Assert.NotEmpty(restored.Changes);Assert.Contains("requires review",restored.Outcome);
        Assert.Null(restored.FinalizedUtc);Assert.Equal(10,Value(player));Data.Validate();
        receipt.State="committed";receipt.Message="";
        Eco.ReconcileTransactionReceipts(player.Player.PlayerUID);
        Assert.Equal("",Data.Transactions.Single(t=>t.Id==id).Outcome);
        Assert.NotNull(Data.Transactions.Single(t=>t.Id==id).FinalizedUtc);
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==id);
        Assert.Equal(10,Value(player));Data.Validate();NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=300000)]
    public async Task HistoryArchiveCompactionMeasuresLargeHistoryWithoutChangingHoldings()
    {
        Coins();var alice=await Ordinary("ArchiveScaleA");var bob=await Ordinary("ArchiveScaleB");
        Hold(alice,"game:gear-rusty",30);Good(Eco.Deposit(As(alice),"me","coins"));
        Hold(bob,"game:gear-rusty",30);Good(Eco.Deposit(As(bob),"me","coins"));
        string id=Guid.NewGuid().ToString("N");Good(Eco.Pay(As(alice),"me","player:ArchiveScaleB","coins",1,id));
        var sample=Eco.Transaction(id)!;var data=Data;
        const int count=1000;
        var synthetic=new HashSet<string>();
        for(int i=0;i<count;i++)
        {
            var copy=EconomyService.Copy(sample);copy.Id=Guid.NewGuid().ToString("N");
            copy.Request=null;copy.Reason="Synthetic finalized history for archive scale measurement";
            // Alternate around the actual starting quantities, preserving final holdings exactly.
            foreach(var change in copy.Changes)
            {
                long quantity=data.Ledgers.Single(l=>l.Id==change.LedgerId).Currencies.Single(c=>c.Tag==change.Currency)
                    .Coins.Single(c=>c.Id==change.GroupId).Quantity;
                long delta=change.After-change.Before;
                change.Before=quantity+(i%2==0?0:delta);
                change.After=quantity+(i%2==0?delta:0);
            }
            if(i%2!=0)copy.Legs=copy.Legs.Select(l=>l with { Delta=-l.Delta }).ToList();
            data.Transactions.Add(copy);synthetic.Add(copy.Id);
        }
        Good(Eco.Commit(data,"administrator-adjustment","server",[],"Archive scale fixture"));
        string holdings=JsonSerializer.Serialize(Data.Ledgers);
        int before=JsonSerializer.SerializeToUtf8Bytes(Data).Length;
        double[] beforePay=MeasurePayments();
        var clock=Stopwatch.StartNew();int runs=0;
        while(Data.Transactions.Any(t=>synthetic.Contains(t.Id)))
        {
            Assert.True(++runs<=5,"Archive batch failed to advance");
            Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        }
        clock.Stop();int after=JsonSerializer.SerializeToUtf8Bytes(Data).Length;
        Assert.Equal(holdings,JsonSerializer.Serialize(Data.Ledgers));
        Assert.True(after<before,$"Compaction must reduce register size: {before} -> {after}");
        Assert.Equal(count,Eco.History(Data,synthetic).Count);
        double[] afterPay=MeasurePayments();
        var report=new { Count=count,BeforeBytes=before,AfterBytes=after,ReductionPercent=100.0*(before-after)/before,
            Batches=runs,ArchiveMilliseconds=clock.Elapsed.TotalMilliseconds,BeforePaymentMilliseconds=beforePay,
            AfterPaymentMilliseconds=afterPay,Receipts=Data.ArchivedTransactions.Count,
            ArchiveBytes=Data.ArchiveBatches.Sum(b=>b.Bytes),Utc=DateTimeOffset.UtcNow };
        string folder=Environment.GetEnvironmentVariable("SSFF_ARCHIVE_PROFILE_OUTPUT")??Path.Combine(FixtureConfiguration.OutputDirectory,"TestResults");
        Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"history-archive-scale.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Data.Validate();NoEngineErrors();
        double[] MeasurePayments()
        {
            var values=new List<double>();
            for(int n=0;n<3;n++)
            {
                var timer=Stopwatch.StartNew();
                Good(Eco.Pay(As(alice),"me","player:ArchiveScaleB","coins",1));
                Good(Eco.Pay(As(bob),"me","player:ArchiveScaleA","coins",1));
                values.Add(timer.Elapsed.TotalMilliseconds/2);
            }
            return values.ToArray();
        }
    }
}
