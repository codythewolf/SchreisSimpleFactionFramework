using System.Text;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RegistryReadReplayPreservesLiveArchivedAndReloadedPaymentOutcomes()
    {
        Coins(); var payer = await Ordinary("ReplayReadA"); var payee = await Ordinary("ReplayReadB");
        Hold(payer, "game:gear-rusty", 10); Good(Eco.Deposit(As(payer), "me", "coins"));
        string target = "player:" + payee.Player.PlayerName;
        string posted = Guid.NewGuid().ToString("N"), rejected = Guid.NewGuid().ToString("N");
        Good(Eco.Pay(As(payer), "me", target, "coins", 4, posted));
        Assert.False(Eco.Pay(As(payer), "me", target, "coins", 20, rejected).Succeeded);
        var before = Eco.Read(); long revision = Data.Revision;
        CheckReplay(); Assert.Equal(revision, Data.Revision);
        Good(Eco.ArchiveHistory(Admin, at: DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions, r => r.Summary.Id == posted);
        Assert.Contains(Data.ArchivedTransactions, r => r.Summary.Id == rejected);
        Assert.True(Eco.Read().Revision > before.Revision); revision = Data.Revision;
        CheckReplay(); Assert.Equal(revision, Data.Revision);
        Mod.Factions!.Load(); Eco.Initialize();
        Assert.False(Mod.Factions.IsCurrentEconomyRead(before));
        CheckReplay(); Assert.Equal(revision, Data.Revision);
        Assert.Equal(6, Value(payer)); Assert.Equal(4, Value(payee)); NoEngineErrors();
        void CheckReplay()
        {
            Good(Eco.Pay(As(payer), "me", target, "coins", 4, posted));
            Assert.False(Eco.Pay(As(payer), "me", target, "coins", 3, posted).Succeeded);
            Assert.False(Eco.Pay(As(payer), "me", target, "coins", 20, rejected).Succeeded);
        }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RegistryUtf8PayloadMatchesLegacyBytesAtTheNativeStoreBoundary()
    {
        Coins(); var payer = await Ordinary("Utf8Payer"); var payee = await Ordinary("Utf8Payee");
        Hold(payer, "game:gear-rusty", 10); Good(Eco.Deposit(As(payer), "me", "coins"));
        Eco.Describe(As(payee), "me");
        int writes = 0;
        using (var capture = new RegisterWriteFault((key, bytes) =>
        {
            if (key != FactionDataKey) return;
            var candidate = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            Assert.Equal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(candidate)), bytes);
            writes++;
        }, (_, _) => { }))
        {
            Good(Eco.Commit(Data, "administrator-adjustment", "server", [], "£ Élan 雪 \"quoted\" <tag>&"));
            Good(Eco.Pay(As(payer), "me", "player:" + payee.Player.PlayerName, "coins", 3));
        }
        Assert.Equal(3, writes);
        Assert.Equal(7, Value(payer)); Assert.Equal(3, Value(payee)); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RegistryTerritoryReadsDetachNestedHistoryAndFollowPublicationAndReload()
    {
        var owner = await Ordinary("TerritoryReader");
        await Found(owner, "town", "Read Territory");
        var factions = Mod.Factions!;
        string expected = JsonSerializer.Serialize(factions.InfluenceSnapshot().Territory);
        var detached = factions.TerritorySnapshot();
        Assert.Equal(expected, JsonSerializer.Serialize(detached));
        var faction = detached.Events.SelectMany(e => e.Factions).First();
        faction.Affiliations.Add("detached-only"); faction.Policy.AllowForeignNeutralFactions = true;
        detached.Events[0].Actor = "detached actor"; detached.Events.Clear(); detached.Sequence = 0;
        Assert.Equal(expected, JsonSerializer.Serialize(factions.TerritorySnapshot()));
        var previous = factions.TerritorySnapshot();
        var other = await Ordinary("TerritoryOther");
        await Found(other, "town", "Other Territory");
        Assert.True(factions.TerritorySnapshot().Sequence > previous.Sequence);
        Assert.Equal(expected, JsonSerializer.Serialize(previous));
        string published = JsonSerializer.Serialize(factions.TerritorySnapshot());
        factions.Load(); Assert.True(factions.IsLoaded);
        Assert.Equal(published, JsonSerializer.Serialize(factions.TerritorySnapshot()));
        Good(Mod.Authority!.Reconcile()); NoEngineErrors();
    }
}