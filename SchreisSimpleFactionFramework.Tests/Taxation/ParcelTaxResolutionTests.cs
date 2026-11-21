using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxHeldResolutionAuditsTreasuryAndRefundsWithoutDuplicateDelivery()
    {
        var governor = await Ordinary("ResolveTaxGov");
        var payer = await Ordinary("ResolveTaxPayer");
        var outsider = await Ordinary("ResolveTaxOther");
        await Found(governor, "town", "Resolution Town");
        LandFees();
        Currencies();
        string id = ClaimSelection(payer, "Resolution Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        string creditor = Find("Resolution Town")!.Id;
        Good(economy.Freeze(Admin, "faction:" + creditor, true, "Ledger unavailable"));
        var world = parcels.Snapshot();
        var parcel = world.Parcels.Single(p => p.Id == id);
        long day = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var bills = Enumerable.Range(4, 4).Select(offset =>
        {
            var cycle = world.Taxes.StartCycle(parcel, creditor, new("coins", 3, 0), day - offset, day - offset + 1);
            return world.Taxes.Issue(cycle.Id, day)!;
        }).ToArray();
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();

        var manual = new ParcelTaxPaymentCommands(World.Api, parcels, Mod.Factions!, economy, Mod.Currencies!);
        Hold(payer, "game:gear-rusty", 9);
        Good(economy.Deposit(As(payer), "me", "coins"));
        foreach (var bill in bills.Take(3))
        {
            string token = Confirmation(manual.Pay(As(payer), [id, bill.CycleId, "ledger", "me"]), "/parcel taxpay confirm ");
            Good(manual.Pay(As(payer), ["confirm", token]));
        }
        Hold(payer, "game:gear-rusty", 3);
        string carried = Confirmation(manual.Pay(As(payer), [id, bills[3].CycleId]), "/parcel taxpay confirm ");
        Good(manual.Pay(As(payer), ["confirm", carried]));
        Assert.All(economy.Data().TaxPayments, p => Assert.True(p.Held));

        string PreviewResolution(int index, string method) => Confirmation(
            economy.ResolveHeldTax(Admin, [bills[index].CycleId, method, "Creditor ledger cannot receive funds"]), "/ledger taxresolve confirm ");
        Assert.False(economy.ResolveHeldTax(As(payer), ["list"]).Succeeded);
        Assert.Contains(bills[0].CycleId, economy.ResolveHeldTax(Admin, ["info", bills[0].CycleId]).Message);
        string treasury = PreviewResolution(0, "treasury");
        Good(economy.ResolveHeldTax(Admin, ["confirm", treasury]));
        Assert.False(economy.ResolveHeldTax(Admin, ["confirm", treasury]).Succeeded);
        Assert.Equal(3, TaxTestBalance("server", "server", "coins"));

        Good(economy.ResolveHeldTax(Admin, ["confirm", PreviewResolution(1, "refund")]));
        string payerId = payer.Player.PlayerUID;
        Assert.Equal(3, TaxTestBalance("player", payerId, "coins"));

        await Disconnect(payer);
        Good(economy.ResolveHeldTax(Admin, ["confirm", PreviewResolution(3, "refund")]));
        Mod.Factions!.Load();
        parcels.Load();
        Assert.True(economy.Data().TaxPayments.Single(p => p.CycleId == bills[3].CycleId).RefundPending);
        Assert.False(economy.CollectTaxRefund(As(outsider), [bills[3].CycleId]).Succeeded);
        payer = await Ordinary("ResolveTaxPayer");
        int prior = payer.Client.ChatLines().Count();
        await payer.Say($"/ledger taxrefund {bills[3].CycleId}");
        Assert.Contains(payer.Client.ChatLines().Skip(prior), line => line.Contains("Tax refund added"));
        Assert.False(economy.CollectTaxRefund(As(payer), [bills[3].CycleId]).Succeeded);

        string stale = PreviewResolution(2, "treasury");
        Good(economy.Freeze(Admin, "faction:" + creditor, false, "Restore creditor ledger"));
        Assert.False(economy.ResolveHeldTax(Admin, ["confirm", stale]).Succeeded);
        Assert.Equal(3, TaxTestBalance("faction", creditor, "coins"));
        Assert.Equal(3, TaxTestBalance("server", "server", "coins"));
        Assert.Empty(parcels.PreviewTaxTransfer(id, "player", payerId).Bills);
        var final = economy.Data();
        Assert.All(final.TaxPayments, p => Assert.False(p.HasUndisbursedFunds));
        Assert.Equal(3, final.Transactions.Count(t => t.Operation == "tax-hold-resolved"));
        var refund = Assert.Single(final.Transactions, t => t.Operation == "tax-inventory-refunded");
        var original = Assert.Single(final.Transactions, t => t.Id == refund.Tax!.FundingId);
        Assert.Equal(TransactionState.Posted, original.State);
        Assert.Equal(original.Tax!.BillId, refund.Tax!.BillId);
        Assert.Contains(refund.Legs, leg => leg.Endpoint == "escrow:" + original.Id && leg.Delta < 0);
        Assert.Contains(refund.Legs, leg => leg.Endpoint == "inventory:" + payer.Player.PlayerUID && leg.Delta > 0);
        var log = new ParcelTaxCreditorLog(World.Api, parcels, Mod.Factions, Mod.Currencies!);
        string incoming = log.Handle(As(governor), creditor, ["incoming"]).Message;
        Assert.Single(incoming.Split('\n'), line => line.Contains("Payment received"));
        NoEngineErrors();
    }
}
