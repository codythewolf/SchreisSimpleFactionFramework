using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalBillingBatchScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MembershipIncomeFundsTaxBeforeOldestUpkeepAndLostCursorDoesNotRepeatDebits()
    {
        var member = await World.JoinPlayer("CutoffMember");
        var taxpayer = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Taxpayer", LeaderUid = member.Player.PlayerUID };
        var creditor = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Creditor", LeaderUid = member.Player.PlayerUID };
        var factions = new[] { taxpayer, creditor }.ToDictionary(f => f.Id);
        var bills = new Dictionary<string, JournalRecurringBill>();
        string runId = RuntimeFixture.Id();
        const long day = 30;
        ParcelTaxCollectionBill Bill(string kind, string payerKind, string payer, string payee, long amount, long issuance)
        {
            string id = RuntimeFixture.Id();
            var terms = new RecurringChargeTerms(kind, day, payerKind, payer, payee, "coins", amount);
            bills.Add(id, new(terms, terms, ""));
            return new(id, issuance, payerKind, payer, payee, "coins", amount, kind == "membership", kind == "upkeep");
        }
        var membership = Bill("membership", "player", member.Player.PlayerUID, taxpayer.Id, 8, 1);
        var tax = Bill("parcel", "faction", taxpayer.Id, creditor.Id, 5, 1);
        var blockedTax = Bill("parcel", "faction", creditor.Id, taxpayer.Id, 8, 2);
        var firstUpkeep = Bill("upkeep", "faction", taxpayer.Id, "server", 3, 1);
        var nextUpkeep = Bill("upkeep", "faction", taxpayer.Id, "server", 1, 2);
        var lastUpkeep = Bill("upkeep", "faction", taxpayer.Id, "server", 1, 3);
        var blockedUpkeep = Bill("upkeep", "faction", creditor.Id, "server", 1, 4);
        var open = new BillingProgress
        {
            Day = day, EffectiveDay = day, Players = [membership], Factions = [tax, blockedTax],
            Upkeep = [firstUpkeep, nextUpkeep, lastUpkeep, blockedUpkeep],
            Scopes = [new("player", member.Player.PlayerUID, "coins"), new("faction", taxpayer.Id, "coins"), new("faction", creditor.Id, "coins")]
        };
        var environment = new JournalBillingEnvironment(id => bills.GetValueOrDefault(id),
            creditor => creditor.Kind == PartyKind.Server || factions.ContainsKey(creditor.Id));
        JournalRuntime Host(bool fresh)
        {
            var result = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, id => factions.GetValueOrDefault(id),
                new(AllowFreshInitialization: fresh, AutomaticArchives: false), billing: environment);
            result.Load();
            Assert.True(result.IsReady, result.LoadError?.ToString());
            return result;
        }
        string memberLedger, taxpayerLedger, creditorLedger;
        using (var host = Host(true))
        {
            memberLedger = RuntimeFixture.Register(host, new(PartyKind.Player, member.Player.PlayerUID));
            taxpayerLedger = RuntimeFixture.Register(host, new(PartyKind.Faction, taxpayer.Id));
            creditorLedger = RuntimeFixture.Register(host, new(PartyKind.Faction, creditor.Id));
            RuntimeFixture.Issue(host, memberLedger, "2", 1);
            var partial = host.BillingBatches!.Advance(runId, open, 1, ContractFixture.Now, _ => [creditor.Id]);
            Assert.False(host.IsBillingBatchPublished(partial));
            Assert.Equal(1, partial.Progress.Attempts);
            Assert.Equal(0, host.Read().Balance(memberLedger, "coins"));
            Assert.Equal(8, host.Read().Balance(taxpayerLedger, "coins"));
            Assert.Equal(0, open.Attempts);
            await World.SaveNow();
            Assert.True(host.IsBillingBatchPublished(partial));
        }
        using var resumed = Host(false);
        IReadOnlyList<string> Unpaid(long _) => new[] { tax, blockedTax }.Where(b => !Collected(resumed, b)).Select(b => b.PayerId).ToArray();
        var complete = resumed.BillingBatches!.Advance(runId, open, 32, ContractFixture.Now, Unpaid);
        Assert.Equal(BillingPhase.FinancialState, complete.Progress.Phase);
        Assert.True(Collected(resumed, membership));
        Assert.True(Collected(resumed, tax));
        Assert.True(Collected(resumed, firstUpkeep));
        Assert.False(Collected(resumed, blockedTax));
        Assert.False(Collected(resumed, nextUpkeep));
        Assert.Null(resumed.Billing!.Read(lastUpkeep.CycleId));
        Assert.Null(resumed.Billing.Read(blockedUpkeep.CycleId));
        Assert.Equal(0, resumed.Read().Balance(memberLedger, "coins"));
        Assert.Equal(0, resumed.Read().Balance(taxpayerLedger, "coins"));
        Assert.Equal(5, resumed.Read().Balance(creditorLedger, "coins"));
        Assert.Equal(3, resumed.Read().Balance(resumed.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id, "coins"));
        Assert.False(resumed.IsBillingBatchPublished(complete));
        await World.SaveNow();
        Assert.True(resumed.IsBillingBatchPublished(complete));
        long sequence = resumed.Read().Sequence;
        resumed.BillingBatches.Advance(runId, open, 32, ContractFixture.Now, Unpaid);
        Assert.Equal(sequence, resumed.Read().Sequence);
    }

    private static bool Collected(JournalRuntime host, ParcelTaxCollectionBill bill)
        => host.Billing!.Read(bill.CycleId)?.Currencies["coins"].Collected > 0;
}
