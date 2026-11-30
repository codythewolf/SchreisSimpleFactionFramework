using System.Diagnostics;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.Common;
using Xunit;

namespace EconomyJournalPrototype;

[Trait("Category", "BillingPublicationProfiling")]
public sealed class JournalBillingPublicationProfiling : AtlasScenarioBase
{
    private sealed record Sample(long Cutoff, int Bills, int BatchAttempts, int ConfiguredDelayMs, double CutoffToBarrierMs,
        int UnrelatedPayments, double MaxUnrelatedPaymentMs, double BarrierToSaveRequestMs, double NativeSaveMs,
        double ResumeMs, double TotalWaitMs);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public Task Measure24UpkeepBills() => Measure(8, 3);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public Task Measure96UpkeepBills() => Measure(16, 6);

    private async Task Measure(int factionsCount, int markersPerFaction)
    {
        const int batchAttempts = 16, fee = 5;
        var (factions, parcels, host, authority) = JournalBillingCalendarScenarios.Open(World.Api, fresh: true, inventory: false, batchAttempts);
        using var journal = host;
        using var territorial = authority;
        using var clock = new ParcelTaxClockCommands(World.Api, parcels);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        var byFaction = new Dictionary<string, string>();

        for (int i = 0; i < factionsCount; i++)
        {
            string faction = RuntimeFixture.Id(), leader = $"profile-leader-{i}";
            var added = factions.AddFaction(new() { Id = faction, Name = $"Profile settlement {i}", TypeId = "settlement", LeaderUid = leader, MemberUids = [leader] });
            Assert.True(added.Succeeded, added.Message);
            for (int j = 0; j < markersPerFaction; j++)
                JournalBillingCalendarScenarios.AddInfluence(factions, faction, calendar, 100 + (i * markersPerFaction + j) * 20);
            string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction));
            RuntimeFixture.Issue(host, ledger, "1", (long)markersPerFaction * fee * 4);
            byFaction.Add(faction, ledger);
        }

        var player = await World.JoinPlayer("JournalTiming");
        var receivingPlayer = await World.JoinPlayer("JTimingReceiver");
        string source = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID));
        string recipient = RuntimeFixture.Register(host, new(PartyKind.Player, receivingPlayer.Player.PlayerUID));
        RuntimeFixture.Issue(host, source, "1", 64);
        clock.Install();
        var scheduler = host.StartBillingCalendar(clock);
        Assert.True(scheduler.Ready);
        long opening = Assert.IsType<long>(factions.NextUpkeepCutoff());
        JournalBillingCalendarScenarios.Cross(calendar, opening);
        int bills = factionsCount * markersPerFaction;
        var samples = new List<Sample>();

        foreach (int delay in new[] { 0, 250, 1500 })
        {
            var currentCycles = factions.InfluenceSnapshot().Influence.Upkeep.Cycles.Where(c => c.OpenDay == opening).ToArray();
            Assert.Equal(bills, currentCycles.Length);
            long due = Assert.Single(currentCycles.Select(c => c.DueDay).Distinct());
            var timer = Stopwatch.StartNew();
            JournalBillingCalendarScenarios.Cross(calendar, due);
            for (int i = 0; i < 128 && host.BillingCalendar!.PendingBilling?.Phase != BillingPhase.FinancialState; i++)
                scheduler.Synchronize();
            Assert.Equal(BillingPhase.FinancialState, host.BillingCalendar!.PendingBilling?.Phase);
            double toBarrier = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            Assert.False(scheduler.Synchronize());
            Assert.Throws<InvalidOperationException>(() => host.BillingCalendar.RequireFundsAvailable(new(PartyKind.Faction, byFaction.Keys.First()), "coins"));
            var paymentTimer = new Stopwatch();
            var payments = new List<double>();
            do
            {
                paymentTimer.Restart();
                Assert.True(host.Ledgers.Pay(RuntimeFixture.As(player), RuntimeFixture.Id(), RuntimeFixture.Id(), source, recipient, "coins", 1, ContractFixture.Now).Paid);
                payments.Add(paymentTimer.Elapsed.TotalMilliseconds);
                if (timer.ElapsedMilliseconds >= delay) break;
                await World.Until(() => timer.ElapsedMilliseconds >= Math.Min(delay, payments.Count * 100));
                Assert.False(scheduler.Synchronize());
            } while (timer.ElapsedMilliseconds < delay);
            double saveRequested = timer.Elapsed.TotalMilliseconds;
            await World.SaveNow();
            double saveCompleted = timer.Elapsed.TotalMilliseconds;
            Assert.True(scheduler.Synchronize());
            Assert.Null(host.BillingCalendar.PendingBilling);
            double completed = timer.Elapsed.TotalMilliseconds;
            samples.Add(new(due, bills, batchAttempts, delay, toBarrier, payments.Count, payments.Max(),
                saveRequested, saveCompleted - saveRequested, completed - saveCompleted, completed));
            opening = due;
            Assert.All(currentCycles, bill => Assert.Equal(fee, host.Billing!.Read(bill.Id)!.Currencies["coins"].Delivered));
            Assert.Equal((long)bills * fee * samples.Count, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id, "coins"));
        }

        Assert.Equal(samples.Sum(s => s.UnrelatedPayments), host.Read().Balance(recipient, "coins"));
        string output = Environment.GetEnvironmentVariable("SSFF_BILLING_PUBLICATION_OUTPUT") ??
            Path.Combine(Path.GetTempPath(), "journal-billing-publication");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, $"journal-billing-publication-{bills}.json"),
            JsonSerializer.Serialize(new { MeasuredUtc = DateTimeOffset.UtcNow, Factions = factionsCount, ActiveSoIsPerFaction = markersPerFaction,
                Currencies = 1, OnlineAtlasPlayers = 2, Samples = samples }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
