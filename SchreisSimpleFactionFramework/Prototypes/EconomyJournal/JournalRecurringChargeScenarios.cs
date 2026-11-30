using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalRecurringChargeScenarios : AtlasScenarioBase
{
    private JournalRuntime Host(Dictionary<string, JournalRecurringBill> bills, FactionRecord? faction = null, bool fresh = true,
        Action<Caller, string, RecurringChargeTerms, LedgerDefinition>? authorizeManual = null)
    {
        var billing = new JournalBillingEnvironment(id => bills.GetValueOrDefault(id),
            owner => owner.Kind == PartyKind.Server || faction is { RemovalPending: false } && faction.Id == owner.Id, authorizeManual);
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, id => id == faction?.Id ? faction : null,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false), billing: billing);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        return host;
    }

    private static CurrencyProgress Money(TransactionSummary bill) => bill.Currencies["coins"];

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FrozenCreditorHoldsOneDebitAndReloadDeliversOnce()
    {
        var member = await World.JoinPlayer("BillingMember");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Billing faction", LeaderUid = member.Player.PlayerUID };
        var payer = new Party(PartyKind.Player, member.Player.PlayerUID);
        string bill = RuntimeFixture.Id(), attempt = RuntimeFixture.Id(), delivery = RuntimeFixture.Id();
        var terms = new RecurringChargeTerms("membership", 30, "player", payer.Id, faction.Id, "coins", 7);
        var bills = new Dictionary<string, JournalRecurringBill> { [bill] = new(terms, terms, "") };
        string debtor, creditor;
        using (var host = Host(bills, faction))
        {
            debtor = RuntimeFixture.Register(host, payer);
            creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
            RuntimeFixture.Issue(host, debtor, "2", 2);
            host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "freeze", ContractFixture.Now);
            var payments = host.Billing!;
            Assert.Equal(7, Money(payments.Collect(bill, attempt, ContractFixture.Now)).AvailableHeld);
            Assert.Equal(9, host.Read().Balance(debtor, "coins"));
            Assert.Equal(7, Money(payments.Deliver(bill, delivery, ContractFixture.Now)).AvailableHeld);
            Assert.Equal(RequestOutcome.Rejected, host.Read().Request(delivery)!.Outcome);
            Assert.Equal(0, host.Read().Balance(creditor, "coins"));
            await World.SaveNow();
        }
        using var reopened = Host(bills, faction, fresh: false);
        var resumed = reopened.Billing!;
        bills.Clear(); // A funded bill's stored terms are sufficient for recovery.
        Assert.Equal(7, Money(resumed.Collect(bill, attempt, ContractFixture.Now)).AvailableHeld);
        reopened.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, false, "unfreeze", ContractFixture.Now);
        Assert.Equal(7, Money(resumed.Deliver(bill, delivery, ContractFixture.Now)).AvailableHeld);
        var delivered = resumed.Deliver(bill, RuntimeFixture.Id(), ContractFixture.Now);
        Assert.Equal(7, Money(delivered).Delivered);
        Assert.Equal(0, Money(delivered).AvailableHeld);
        Assert.Equal(9, reopened.Read().Balance(debtor, "coins"));
        Assert.Equal(7, reopened.Read().Balance(creditor, "coins"));
        long sequence = reopened.Read().Sequence;
        Assert.Equal(delivered, resumed.Deliver(bill, RuntimeFixture.Id(), ContractFixture.Now));
        Assert.Equal(sequence, reopened.Read().Sequence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ReducedTransferredParcelBillUsesNewPayerAndCanReachTreasury()
    {
        var original = await World.JoinPlayer("ParcelOriginal");
        var buyer = await World.JoinPlayer("ParcelBuyer");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Former creditor" };
        string bill = RuntimeFixture.Id();
        var terms = new RecurringChargeTerms("parcel", 30, "player", original.Player.PlayerUID, faction.Id, "coins", 9);
        var bills = new Dictionary<string, JournalRecurringBill> { [bill] = new(terms, terms, "") };
        using var host = Host(bills, faction);
        string source = RuntimeFixture.Register(host, new(PartyKind.Player, buyer.Player.PlayerUID));
        RuntimeFixture.Issue(host, source, "2", 1);
        var billing = host.Billing!;
        billing.Synchronize(bill, ContractFixture.Now);
        var revised = terms with { PayerId = buyer.Player.PlayerUID, CreditorId = "server", Amount = 3 };
        bills[bill] = new(terms, revised, "released area, new owner and treasury resolution");
        var reassessed = billing.Synchronize(bill, ContractFixture.Now);
        Assert.Equal(9, reassessed.OriginalTerms.Amounts["coins"]);
        Assert.Equal(original.Player.PlayerUID, reassessed.OriginalTerms.Payer.Id);
        Assert.Equal(faction.Id, reassessed.OriginalTerms.Payee.Id);
        Assert.Equal(3, Money(reassessed).Assessed);
        Assert.Equal(buyer.Player.PlayerUID, reassessed.Terms.Payer.Id);
        Assert.Equal(3, Money(billing.Collect(bill, RuntimeFixture.Id(), ContractFixture.Now)).AvailableHeld);
        Assert.Equal(3, Money(billing.Deliver(bill, RuntimeFixture.Id(), ContractFixture.Now)).Delivered);
        Assert.Equal(5, host.Read().Balance(source, "coins"));
        var treasury = host.Read().Ledger(new Party(PartyKind.Server, "server"))!;
        Assert.Equal(3, host.Read().Balance(treasury.Id, "coins"));
        bills[bill] = new(terms, revised with { Amount = 0 }, "late amendment");
        Assert.False(billing.Synchronize(bill, ContractFixture.Now).Cancelled);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExplicitPaymentChecksBillAuthorityAndPreservesTheChosenFundingLedger()
    {
        var owner = await World.JoinPlayer("ManualPayer");
        var unrelated = await World.JoinPlayer("BillStranger");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Manual payer faction", LeaderUid = owner.Player.PlayerUID };
        string bill = RuntimeFixture.Id();
        var terms = new RecurringChargeTerms("maintenance", 30, "faction", faction.Id, "server", "coins", 8);
        var revised = terms with { Amount = 7 };
        var bills = new Dictionary<string, JournalRecurringBill> { [bill] = new(terms, terms, "") };
        void AuthorizeBill(Caller caller, string _, RecurringChargeTerms current, LedgerDefinition sourceLedger)
        {
            Assert.Equal(revised, current);
            if (caller.Player?.PlayerUID != owner.Player.PlayerUID) throw new UnauthorizedAccessException("This parcel is managed by someone else.");
        }
        using var host = Host(bills, faction, authorizeManual: AuthorizeBill);
        string source = RuntimeFixture.Register(host, new(PartyKind.Player, owner.Player.PlayerUID));
        string unrelatedLedger = RuntimeFixture.Register(host, new(PartyKind.Player, unrelated.Player.PlayerUID));
        RuntimeFixture.Issue(host, source, "2", 1);
        RuntimeFixture.Issue(host, unrelatedLedger, "2", 1);
        var billing = host.Billing!;
        billing.Synchronize(bill, ContractFixture.Now);
        string oldQuote = billing.QuoteBasis(bill);
        bills[bill] = new(terms, revised, "released land");
        var caller = RuntimeFixture.As(owner);
        Assert.ThrowsAny<Exception>(() => billing.CollectFromLedger(caller, bill, RuntimeFixture.Id(), source, oldQuote, ContractFixture.Now));
        billing.Synchronize(bill, ContractFixture.Now);
        string quote = billing.QuoteBasis(bill);
        Assert.Throws<UnauthorizedAccessException>(() => billing.CollectFromLedger(RuntimeFixture.As(unrelated), bill, RuntimeFixture.Id(), unrelatedLedger, quote, ContractFixture.Now));
        Assert.Equal(8, host.Read().Balance(unrelatedLedger, "coins"));
        Assert.Equal(8, host.Read().Balance(source, "coins"));
        string attempt = RuntimeFixture.Id();
        var funded = billing.CollectFromLedger(caller, bill, attempt, source, quote, ContractFixture.Now);
        Assert.Equal(new Party(PartyKind.Faction, faction.Id), funded.Terms.Payer);
        Assert.Equal(new Endpoint(EndpointKind.Ledger, source), funded.FundingSource);
        Assert.Equal(7, Money(funded).AvailableHeld);
        Assert.Equal(1, host.Read().Balance(source, "coins"));
        Assert.Equal(funded, billing.CollectFromLedger(caller, bill, attempt, source, quote, ContractFixture.Now));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UnfundedChargeCanRetryAndOnlyUncollectedUpkeepCanBeWaived()
    {
        var player = await World.JoinPlayer("BillingLeader");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Upkeep faction", LeaderUid = player.Player.PlayerUID };
        string bill = RuntimeFixture.Id(), attempt = RuntimeFixture.Id(), waived = RuntimeFixture.Id();
        var terms = new RecurringChargeTerms("upkeep", 30, "faction", faction.Id, "server", "coins", 9);
        var bills = new Dictionary<string, JournalRecurringBill>
        {
            [bill] = new(terms, terms, ""),
            [waived] = new(terms, terms with { Amount = 0 }, "influence deleted")
        };
        using var host = Host(bills, faction);
        string source = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        RuntimeFixture.Issue(host, source, "2", 1);
        var billing = host.Billing!;
        Assert.Equal(0, Money(billing.Collect(bill, attempt, ContractFixture.Now)).Collected);
        Assert.Equal(RequestOutcome.Rejected, host.Read().Request(attempt)!.Outcome);
        Assert.Equal(8, host.Read().Balance(source, "coins"));
        Assert.True(billing.Collect(waived, RuntimeFixture.Id(), ContractFixture.Now).Cancelled);
        Assert.Equal("influence deleted", billing.Read(waived)!.CancellationReason);
        RuntimeFixture.Issue(host, source, "1", 1);
        Assert.Equal(0, Money(billing.Collect(bill, attempt, ContractFixture.Now)).Collected);
        Assert.Equal(9, Money(billing.Collect(bill, RuntimeFixture.Id(), ContractFixture.Now)).AvailableHeld);
        Assert.Equal(0, host.Read().Balance(source, "coins"));
        Assert.Equal(9, Money(billing.Deliver(bill, RuntimeFixture.Id(), ContractFixture.Now)).Delivered);
    }
}
