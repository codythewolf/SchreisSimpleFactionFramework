using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchiveKeepsHeldTaxLiveAndPreservesPaidBillProofAndCreditorLog()
    {
        using var selection=new SelectedMarker();
        var governor=await Ordinary("ArchiveTaxGov");var payer=await Ordinary("ArchiveTaxPayer");
        await Found(governor,"town","Archive Tax Town");Configure(new(){Reach=16,Founding=[]});Place(governor);
        Commit(governor,"Archive Tax Town",Preview(governor,"Archive Tax Town","found"));LandFees();Currencies();
        string parcel=ClaimSelection(payer,"Archive Tax Field",null);
        Good(Mod.Wilderness!.Claim(As(payer),["confirm",ClaimPreview(payer)]));
        var eco=Mod.Economy!;var parcels=Mod.Parcels!;string creditor=Find("Archive Tax Town")!.Id;
        Hold(payer,"game:gear-rusty",10);Good(eco.Deposit(As(payer),"me","coins"));
        Good(eco.Freeze(Admin,"faction:"+creditor,true,"archive held tax fixture"));
        await governor.Say("/faction tax \"Archive Tax Town\" draft coins 3 0");
        await governor.Say("/faction tax \"Archive Tax Town\" enable");
        var cal=Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening=parcels.Snapshot().Taxes.ActivePolicies[creditor].NextCutoff;
        ApproachTaxBoundary(cal,opening);TickPastTaxBoundary(cal,opening);
        long due=Assert.Single(parcels.Snapshot().Taxes.Cycles).DueDay;
        ApproachTaxBoundary(cal,due);TickPastTaxBoundary(cal,due);
        var held=Assert.Single(eco.InspectRegister(Admin).TaxPayments);Assert.True(held.Held);
        Good(eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(eco.InspectRegister(Admin).Transactions,t=>t.Id==held.FundingId);
        Good(eco.Freeze(Admin,"faction:"+creditor,false,"archive delivery fixture"));
        Assert.False(Assert.Single(eco.InspectRegister(Admin).TaxPayments).Held);
        Good(eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        var archived=eco.InspectRegister(Admin);
        Assert.Contains(archived.ArchivedTransactions,r=>r.Summary.Id==held.FundingId);
        using (new EconomyScenarios.ChargeReadProbe())
        {
            eco.SynchronizeTaxCharges(parcels, (long)Math.Floor(cal.TotalDays));
            Assert.Equal(0, EconomyScenarios.ChargeReadProbe.Snapshots);
            Assert.Equal(0, EconomyScenarios.ChargeReadProbe.WorldReads);
        }
        archived.Validate();Assert.Equal(7,TaxTestBalance("player",payer.Player.PlayerUID,"coins"));
        Assert.Equal(3,TaxTestBalance("faction",creditor,"coins"));
        Mod.Factions!.Load();CurrencyJournalReload();eco.Initialize();
        Assert.True(parcels.TaxScheduler!.Synchronize());
        Assert.Equal(7,TaxTestBalance("player",payer.Player.PlayerUID,"coins"));
        Assert.Equal(3,TaxTestBalance("faction",creditor,"coins"));
        var log=new ParcelTaxCreditorLog(World.Api,parcels,Mod.Factions,Mod.Currencies!);
        var incoming=log.Handle(As(governor),creditor,["incoming"]);Good(incoming);
        Assert.Contains("Payment received",incoming.Message);Assert.Contains(parcel,incoming.Message);
        NoEngineErrors();
        void CurrencyJournalReload()=>Mod.Currencies!.Journal.Load();
    }
}
