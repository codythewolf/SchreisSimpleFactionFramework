using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExplicitEconomyCopiesPreserveLiveArchivedAuditAndReplayWithoutAliasing()
    {
        Coins(); var payer = await Ordinary("CopyGraphA"); var payee = await Ordinary("CopyGraphB");
        Hold(payer, "game:gear-rusty", 10, "original mint"); Good(Eco.Deposit(As(payer), "me", "coins"));
        string id = Guid.NewGuid().ToString("N"); string target = "player:" + payee.Player.PlayerName;
        Good(Eco.Pay(As(payer), "me", target, "coins", 3, id));
        foreach (bool archived in new[] { false, true })
        {
            if (archived) Good(Eco.ArchiveHistory(Admin, at: DateTimeOffset.UtcNow.AddDays(31)));
            var original = Data; var copy = original.Copy();
            var legacy = JsonSerializer.Deserialize<EconomyWorldData>(JsonSerializer.Serialize(original))!;
            Assert.Equal(JsonSerializer.Serialize(legacy), JsonSerializer.Serialize(copy)); copy.Validate();
            copy.Ledgers.Single(l => l.OwnerId == payer.Player.PlayerUID).Currencies[0].Coins[0].Template = "detached";
            copy.Ledgers.Single(l => l.OwnerId == payer.Player.PlayerUID).Shares[50] = 100;
            if (archived) copy.ArchivedTransactions.First(r => r.Summary.Id == id).Summary.Request = "detached request";
            else copy.Transactions.Single(t => t.Id == id).Request = "detached request";
            long revision = Data.Revision; Good(Eco.Pay(As(payer), "me", target, "coins", 3, id));
            Assert.Equal(revision, Data.Revision); Assert.Equal(7, Value(payer)); Assert.Equal(3, Value(payee));
            Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(Data));
            Assert.NotEmpty(Eco.Transaction(id)!.Changes);
        }
        Mod.Factions!.Load(); Eco.Initialize();
        Good(Eco.Pay(As(payer), "me", target, "coins", 3, id));
        Assert.Equal(7, Value(payer)); Assert.Equal(3, Value(payee)); NoEngineErrors();
    }
}