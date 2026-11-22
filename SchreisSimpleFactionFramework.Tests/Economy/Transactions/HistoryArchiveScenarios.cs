using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    private string ArchivePath(string batch) => Path.Combine(new TransactionArchiveStore(World.Api).ArchiveDirectory, batch + ".json");

    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchivePreservesHoldingsFullAuditAndExactlyOncePaymentAcrossReload()
    {
        Coins(); var alice=await Ordinary("ArchiveAlice"); var bob=await Ordinary("ArchiveBob");
        Hold(alice,"game:gear-rusty",30,"original mint"); Good(Eco.Deposit(As(alice),"me","coins"));
        string id=Guid.NewGuid().ToString("N"); Good(Eco.Pay(As(alice),"me","player:ArchiveBob","coins",7,id));
        var original=Eco.Transaction(id)!;
        Assert.NotNull(original.FinalizedUtc);
        string holdings=JsonSerializer.Serialize(Data.Ledgers);
        Good(Eco.ArchiveHistory(Admin,preview:true,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Empty(Data.ArchiveBatches);
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Equal(holdings,JsonSerializer.Serialize(Data.Ledgers));
        Assert.DoesNotContain(Data.Transactions,t=>t.Id==id);
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==id);
        Assert.Equal(JsonSerializer.Serialize(original),JsonSerializer.Serialize(Eco.Transaction(id)));
        long revision=Data.Revision;
        Good(Eco.Pay(As(alice),"me","player:ArchiveBob","coins",7,id));
        Assert.Equal(revision,Data.Revision);
        Assert.False(Eco.Pay(As(alice),"me","player:ArchiveBob","coins",8,id).Succeeded);
        Assert.False(Eco.ArchiveHistory(As(alice),at:DateTimeOffset.UtcNow.AddDays(31)).Succeeded);
        await alice.Say("/ledger history me");
        Assert.Contains(alice.Client.ChatLines(),line=>line.Contains(id));
        Mod.Factions!.Save(); Mod.Factions.Load(); Currency.Journal.Load(); Eco.Initialize();
        Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);
        Assert.Equal(23,Value(alice)); Assert.Equal(7,Value(bob));
        Good(Eco.Pay(As(alice),"me","player:ArchiveBob","coins",7,id));
        Assert.Equal(23,Value(alice));
        Assert.Equal(JsonSerializer.Serialize(original),JsonSerializer.Serialize(Eco.Transaction(id)));
        Data.Validate(); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveMissingOrCorruptFilesNeverPermitASecondCharge()
    {
        Coins(); var alice=await Ordinary("MissingArchiveA"); var bob=await Ordinary("MissingArchiveB");
        Hold(alice,"game:gear-rusty",10); Good(Eco.Deposit(As(alice),"me","coins"));
        string id=Guid.NewGuid().ToString("N"); Good(Eco.Pay(As(alice),"me","player:MissingArchiveB","coins",3,id));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        string batch=Data.ArchivedTransactions.Single(r=>r.Summary.Id==id).BatchId,path=ArchivePath(batch);
        byte[] backup=File.ReadAllBytes(path);
        try
        {
            File.Delete(path);
            Assert.Throws<RecoveryRequiredException>(()=>Eco.Transaction(id));
            Good(Eco.Pay(As(alice),"me","player:MissingArchiveB","coins",3,id));
            Assert.Equal(7,Value(alice)); Assert.Equal(3,Value(bob));
            File.WriteAllBytes(path,backup.Select((b,i)=>i==backup.Length/2?(byte)(b^1):b).ToArray());
            Assert.Throws<RecoveryRequiredException>(()=>Eco.Transaction(id));
            Good(Eco.Pay(As(alice),"me","player:MissingArchiveB","coins",3,id));
            Data.Validate(); // Compact world evidence is independently usable while full audit is unavailable.
        }
        finally { File.WriteAllBytes(path,backup); }
        Assert.NotNull(Eco.Transaction(id)); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveInterruptedCheckpointRetainsLiveRecordsAndRetryIgnoresOrphans()
    {
        Coins();var alice=await Ordinary("ArchiveRollback");
        Hold(alice,"game:gear-rusty",10);Good(Eco.Deposit(As(alice),"me","coins"));
        var before=Data;var ids=before.Transactions.Select(t=>t.Id).ToArray();
        using(new FailStore("history-archived"))
            Assert.False(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)).Succeeded);
        Assert.True(Mod.Factions!.IsLoaded);Assert.Empty(Data.ArchiveBatches);
        Assert.Equal(ids,Data.Transactions.Select(t=>t.Id));Assert.Equal(10,Value(alice));
        Assert.NotEmpty(Directory.GetFiles(new TransactionArchiveStore(World.Api).ArchiveDirectory,"*.json"));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Single(Data.ArchiveBatches);Assert.Equal(10,Value(alice));Data.Validate();
        // The injected write failure is an expected engine diagnostic.
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveUsesFinalizationAgeAndKeepsUnresolvedTransactionsLive()
    {
        Coins();var alice=await Ordinary("ArchiveAge");Hold(alice,"game:gear-rusty",5);Good(Eco.Deposit(As(alice),"me","coins"));
        Good(Eco.ArchiveHistory(Admin));Assert.Empty(Data.ArchiveBatches);
        var next=Data;string pending=Guid.NewGuid().ToString("N"),review=Guid.NewGuid().ToString("N");
        next.Transactions.Add(new(){Id=pending,Actor="server",Operation="unresolved",Utc=DateTimeOffset.UtcNow.AddYears(-2).ToString("O"),State=TransactionState.Pending});
        next.Transactions.Add(new(){Id=review,Actor="server",Operation="review",Utc=DateTimeOffset.UtcNow.AddYears(-2).ToString("O"),State=TransactionState.Review});
        Good(Eco.Commit(next,"administrator-adjustment","server",[],"archive eligibility fixture"));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.Transactions,t=>t.Id==pending);Assert.Contains(Data.Transactions,t=>t.Id==review);
        Assert.DoesNotContain(Data.ArchivedTransactions,r=>r.Summary.Id==pending||r.Summary.Id==review);
        Assert.Equal(5,Value(alice));NoEngineErrors();
    }
}
