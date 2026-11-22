using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveCarriedPaymentUsesWorldProofWhenArchiveIsMissing()
    {
        Coins();var alice=await Ordinary("ArchWalletA");var bob=await Ordinary("ArchWalletB");
        var admin=await World.JoinPlayer("ArchWalletAdmin");
        Hold(alice,"game:gear-rusty",5);string id=Guid.NewGuid().ToString("N");
        var cost=new CurrencyCost{CurrencyId="coins",BaseUnits=2};
        Good(Currency.Pay(alice.Player,bob.Player,cost,id,Currency.Fingerprint));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        string path=ArchivePath(Data.ArchivedTransactions.Single(r=>r.Summary.Id==id).BatchId);
        byte[] backup=File.ReadAllBytes(path);
        await admin.Say("/currency transactions");Assert.Contains(admin.Client.ChatLines(),line=>line.Contains(id));
        await admin.Say("/currency transaction "+id);Assert.Contains(admin.Client.ChatLines(),line=>line.Contains("WalletPayment"));
        await bob.Say("/currency ledger "+id);Assert.Contains(bob.Client.ChatLines(),line=>line.Contains(id+": carried payment"));
        try
        {
            File.Delete(path);Currency.Journal.Load();Eco.Initialize();
            Good(Currency.Pay(alice.Player,bob.Player,cost,id,Currency.Fingerprint));
            Assert.True(Eco.RecordedWalletPayment(id,alice.Player.PlayerUID)!.Succeeded);
            Assert.False(Currency.Pay(alice.Player,bob.Player,new(){CurrencyId="coins",BaseUnits=3},id,Currency.Fingerprint).Succeeded);
            Assert.Equal(3,Count(alice));Assert.Equal(2,Count(bob));
            Assert.Throws<RecoveryRequiredException>(()=>Eco.Transaction(id));
        }
        finally { File.WriteAllBytes(path,backup); }
        NoEngineErrors();
        long Count(Atlas.Api.ITestPlayer p)=>new[]{"hotbar","backpack"}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n))
            .Where(s=>!s.Empty&&s.Itemstack!.Collectible.Code.ToString()=="game:gear-rusty").Sum(s=>(long)s.StackSize);
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveAutomaticMaintenanceRespectsToggleBacklogDailyIntervalAndBatchLimit()
    {
        Coins();var player=await Ordinary("ArchSchedule");var admin=await World.JoinPlayer("ArchSchedAdmin");
        Hold(player,"game:gear-rusty",10);Good(Eco.Deposit(As(player),"me","coins"));
        var next=Data;
        for(int i=0;i<5;i++)next.Transactions.Add(new(){Actor="server",Operation="archive-schedule-fixture"});
        Good(Eco.Commit(next,"administrator-adjustment","server",[],"archive schedule fixture"));
        var config=World.Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName)!;
        config.HistoryArchiveEnabled=false;config.HistoryArchiveBatchSize=2;
        World.Api.StoreModConfig(config,EconomyService.ConfigName);Good(Eco.ReloadConfig(Admin));
        var now=DateTimeOffset.UtcNow.AddDays(31);
        Assert.Null(Eco.MaintainHistory(now));Assert.Empty(Data.ArchiveBatches);
        config.HistoryArchiveEnabled=true;World.Api.StoreModConfig(config,EconomyService.ConfigName);Good(Eco.ReloadConfig(Admin));
        Good(Eco.MaintainHistory(now)!);Assert.Equal(2,Assert.Single(Data.ArchiveBatches).Count);
        Assert.Null(Eco.MaintainHistory(now.AddSeconds(30)));Assert.Single(Data.ArchiveBatches);
        Good(Eco.MaintainHistory(now.AddMinutes(1))!);Assert.Equal(2,Data.ArchiveBatches.Count);
        // Drain one batch per minute, then verify the 24-hour idle interval.
        var step=now.AddMinutes(2);bool caughtUp=false;
        for(int i=0;i<20;i++,step=step.AddMinutes(1))
        {
            var pass=Eco.MaintainHistory(step);
            if(pass==null){caughtUp=true;break;}
            Good(pass);
        }
        Assert.True(caughtUp);Assert.Null(Eco.MaintainHistory(step.AddHours(23)));
        Good(Eco.MaintainHistory(step.AddDays(1))!);
        Assert.All(Data.ArchiveBatches,b=>Assert.InRange(b.Count,1,2));Assert.Equal(10,Value(player));
        await player.Say("/ledger archive preview");Assert.Contains(player.Client.ChatLines(),line=>line.Contains("Administrator privilege required"));
        foreach(string command in new[]{"info","preview","run"})await admin.Say("/ledger archive "+command);
        Assert.Contains(admin.Client.ChatLines(),line=>line.Contains("History retention"));
        var wrongWorld=Data.Copy();wrongWorld.ArchiveBatches[0].WorldId="another-world";
        Assert.Throws<RecoveryRequiredException>(()=>new TransactionArchiveStore(World.Api).CheckWorld(wrongWorld));
        Data.Validate();NoEngineErrors();
    }
}
