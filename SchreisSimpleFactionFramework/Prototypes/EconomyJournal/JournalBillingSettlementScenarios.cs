using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalBillingSettlementScenarios : AtlasScenarioBase
{
    private JournalRuntime Host(Dictionary<string, JournalRecurringBill> bills, FactionRecord creditor, string payer,
        bool fresh = true, IJournalInventoryFiles? files = null)
    {
        var billing = new JournalBillingEnvironment(id => bills.GetValueOrDefault(id), _ => true,
            InventoryCollection: (caller, _, _) =>
            {
                if (caller.Player?.PlayerUID != payer) throw new UnauthorizedAccessException("This bill has a different payer.");
            });
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, id => id == creditor.Id ? creditor : null,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true),
            inventoryFiles: files, billing: billing);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        return host;
    }

    private static (string Id, Dictionary<string, JournalRecurringBill> Terms) Bill(FactionRecord creditor, string payer)
    {
        string id = RuntimeFixture.Id();
        var original = new RecurringChargeTerms("membership", 1, "player", payer, creditor.Id, "coins", 13);
        return (id, new() { [id] = new(original, original, "") });
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdministratorCanDeliverHeldCarriedTaxWhileItsPayerIsOffline()
    {
        var payer = await World.JoinPlayer("OfflineTaxPayer");
        var admin = await World.JoinPlayer("TaxRecoveryAdmin");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        string payerUid = payer.Player.PlayerUID;
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Held creditor", LeaderUid = admin.Player.PlayerUID };
        var (bill, terms) = Bill(faction, payerUid);
        using var host = Host(terms, faction, payerUid);
        host.RegisterEconomyCommands(id => id == faction.Id ? faction : null);
        string creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold incoming payment", ContractFixture.Now);
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        var actor = RuntimeFixture.As(payer);
        var payment = host.BillingInventory!.Preview(actor, bill, ContractFixture.Now);
        Assert.Equal(13, host.BillingInventory.Confirm(actor, payment.Id, ContractFixture.Now).Currencies["coins"].AvailableHeld);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
        payer.Player.Disconnect();
        await World.Until(() => !payer.IsConnected);
        await JournalEconomyCommandScenarios.Say(admin, $"/ledger freeze {creditor} false \"Allow delivery\"", "unfrozen");
        await JournalEconomyCommandScenarios.Say(admin, $"/ledger recover {bill} \"Deliver the verified held tax\"", "Billing transaction is settled");
        Assert.Equal(13, host.Read().Balance(creditor, "coins"));
        Assert.Equal(13, host.Read().Transaction(bill)!.Currencies["coins"].Delivered);
        await JournalEconomyCommandScenarios.Say(admin, $"/ledger recover {bill} \"Verify completed tax\"", "Billing transaction is settled");
        Assert.Equal(13, host.Read().Balance(creditor, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CarriedBillChecksAuthorityAndCoinImageAndRetainsTheVerifiedDebitAcrossReload()
    {
        var payer = await World.JoinPlayer("BillCashOwner");
        var outsider = await World.JoinPlayer("BillCashOther");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Bill creditor", LeaderUid = payer.Player.PlayerUID };
        var (bill, terms) = Bill(faction, payer.Player.PlayerUID);
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        InventoryPaymentFixture.Hold(World.Api, outsider.Player, 1);
        var actor = RuntimeFixture.As(payer);
        string token;
        using (var host = Host(terms, faction, payer.Player.PlayerUID))
        {
            var inventory = host.BillingInventory!;
            Assert.Throws<UnauthorizedAccessException>(() => inventory.Preview(RuntimeFixture.As(outsider), bill, ContractFixture.Now));
            var oldQuote = inventory.Preview(actor, bill, ContractFixture.Now);
            InventoryPaymentFixture.Hold(World.Api, payer.Player, 2);
            Assert.Throws<InvalidDataException>(() => inventory.Confirm(actor, oldQuote.Id, ContractFixture.Now));
            Assert.Equal(64, InventoryPaymentFixture.Value(payer.Player));
            InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
            token = inventory.Preview(actor, bill, ContractFixture.Now).Id;
            var result = inventory.Confirm(actor, token, ContractFixture.Now);
            Assert.Equal(13, result.Currencies["coins"].Delivered);
            Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
            Assert.Equal(new Endpoint(EndpointKind.Inventory, payer.Player.PlayerUID), result.FundingSource);
            Assert.Equal(OperationOutcome.Completed, Assert.Single(result.Evidence).Outcome);
            Assert.Throws<InvalidDataException>(() => inventory.Confirm(RuntimeFixture.As(outsider), token, ContractFixture.Now));
            await World.SaveNow();
        }
        using var reopened = Host(terms, faction, payer.Player.PlayerUID, fresh: false);
        long position = reopened.Read().Sequence;
        Assert.Equal(13, reopened.BillingInventory!.Confirm(actor, token, ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Equal(position, reopened.Read().Sequence);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdministratorReservesCarriedRefundAndOnlyOriginalPayerCanClaimItOnce()
    {
        var payer = await World.JoinPlayer("TaxRefundOwner");
        var outsider = await World.JoinPlayer("TaxRefundOther");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Held creditor", LeaderUid = payer.Player.PlayerUID };
        var (bill, terms) = Bill(faction, payer.Player.PlayerUID);
        string refund;
        var actor = RuntimeFixture.As(payer);
        using (var host = Host(terms, faction, payer.Player.PlayerUID))
        {
            string creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
            host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold credits", ContractFixture.Now);
            InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
            var inventory = host.BillingInventory!;
            var payment = inventory.Preview(actor, bill, ContractFixture.Now);
            Assert.Equal(13, inventory.Confirm(actor, payment.Id, ContractFixture.Now).Currencies["coins"].AvailableHeld);

            var resolver = host.BillingResolution!;
            var admin = RuntimeFixture.Admin;
            var quote = resolver.Preview(admin, bill, TaxPaymentDisposition.Refund, "Creditor closed", ContractFixture.Now);
            refund = resolver.Confirm(admin, quote.Id, ContractFixture.Now).TransactionId;
            Assert.Equal(13, host.Billing!.Read(bill)!.Currencies["coins"].PendingHeldRefunds);
            Assert.Equal(0, host.Billing.Deliver(bill, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].Delivered);
            Assert.Throws<InvalidDataException>(() => inventory.ClaimRefund(RuntimeFixture.As(outsider), refund, ContractFixture.Now));
            Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
            await World.SaveNow();
        }
        using var reopened = Host(terms, faction, payer.Player.PlayerUID, fresh: false);
        Assert.Equal(13, reopened.BillingInventory!.ClaimRefund(actor, refund, ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player));
        long sequence = reopened.Read().Sequence;
        Assert.Equal(13, reopened.BillingInventory.ClaimRefund(actor, refund, ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Equal(sequence, reopened.Read().Sequence);
        var original = reopened.Billing!.Read(bill)!.Currencies["coins"];
        Assert.Equal(13, original.Collected);
        Assert.Equal(13, original.RefundedFromHeld);
        Assert.Equal(0, original.AvailableHeld);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AppliedCarriedDebitRecoversAfterReloadAndBlocksCompetingLedgerCollection()
    {
        var payer = await World.JoinPlayer("TaxDebitReplay");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Recovery creditor", LeaderUid = payer.Player.PlayerUID };
        var (bill, terms) = Bill(faction, payer.Player.PlayerUID);
        var actor = RuntimeFixture.As(payer);
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        var files = JournalInventoryFiles.ForWorld(World.Api);
        string token, funding;
        using (var host = Host(terms, faction, payer.Player.PlayerUID, files: new PaymentEvidenceFailure(files, EvidenceKind.InventoryFunding)))
        {
            funding = RuntimeFixture.Register(host, new(PartyKind.Player, payer.Player.PlayerUID));
            RuntimeFixture.Issue(host, funding, "3", 1);
            var inventory = host.BillingInventory!;
            token = inventory.Preview(actor, bill, ContractFixture.Now).Id;
            Assert.Throws<JournalRecoveryException>(() => inventory.Confirm(actor, token, ContractFixture.Now));
            Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
            Assert.True(host.Billing!.InventoryPending(bill));
            Assert.Throws<RecoveryRequiredException>(() => host.Billing.RequireForgivable(bill));
            Assert.Equal(0, host.Billing.Collect(bill, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].Collected);
            Assert.Equal(32, host.Read().Balance(funding, "coins"));
            await World.SaveNow();
        }
        using var reopened = Host(terms, faction, payer.Player.PlayerUID, fresh: false, files: files);
        Assert.Equal(13, reopened.BillingInventory!.Confirm(actor, token, ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player));
        Assert.Equal(32, reopened.Read().Balance(funding, "coins"));
        Assert.False(reopened.Billing!.InventoryPending(bill));
        Assert.Single(reopened.Billing.Read(bill)!.Evidence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LedgerRefundAndTreasuryRedirectUseOnlyTheOriginalHeldFunds()
    {
        var player = await World.JoinPlayer("TaxLedgerOwner");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Ledger creditor", LeaderUid = player.Player.PlayerUID };
        var (first, bills) = Bill(faction, player.Player.PlayerUID);
        string second = RuntimeFixture.Id(), stale = RuntimeFixture.Id();
        bills.Add(second, bills[first]); bills.Add(stale, bills[first]);
        using var host = Host(bills, faction, player.Player.PlayerUID);
        var admin = RuntimeFixture.Admin;
        string source = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID));
        string creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        RuntimeFixture.Issue(host, source, "3", 1);
        host.Ledgers.Freeze(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold", ContractFixture.Now);
        var billing = host.Billing!;
        var resolver = host.BillingResolution!;
        Assert.Equal(13, billing.Collect(first, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].AvailableHeld);
        var returnQuote = resolver.Preview(admin, first, TaxPaymentDisposition.Refund, "Return payment", ContractFixture.Now);
        var refund = resolver.Confirm(admin, returnQuote.Id, ContractFixture.Now);
        Assert.Equal(32, host.Read().Balance(source, "coins"));
        Assert.Equal(13, billing.Read(first)!.Currencies["coins"].RefundedFromHeld);
        Assert.Equal(refund, resolver.Confirm(admin, returnQuote.Id, ContractFixture.Now));

        Assert.Equal(13, billing.Collect(second, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].AvailableHeld);
        var treasuryQuote = resolver.Preview(admin, second, TaxPaymentDisposition.Treasury, "Retired creditor", ContractFixture.Now);
        var treasury = resolver.Confirm(admin, treasuryQuote.Id, ContractFixture.Now);
        Assert.Equal(treasury, resolver.Confirm(admin, treasuryQuote.Id, ContractFixture.Now));
        Assert.Equal("Retired creditor", billing.Read(second)!.TreasuryResolutionReason);
        string target = host.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id;
        Assert.Equal(13, host.Read().Balance(target, "coins"));
        Assert.Equal(0, host.Read().Balance(creditor, "coins"));

        billing.Collect(stale, RuntimeFixture.Id(), ContractFixture.Now);
        var staleQuote = resolver.Preview(admin, stale, TaxPaymentDisposition.Treasury, "Resolve hold", ContractFixture.Now);
        host.Ledgers.Freeze(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, false, "restored", ContractFixture.Now);
        Assert.Equal(13, billing.Deliver(stale, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Throws<InvalidDataException>(() => resolver.Confirm(admin, staleQuote.Id, ContractFixture.Now));
        Assert.Equal(13, host.Read().Balance(target, "coins"));
        Assert.Equal(13, host.Read().Balance(creditor, "coins"));
    }
}
