using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchivePreservesInfluenceFeeProofAndRepeatedConfirmation()
    {
        using var selection=new SelectedMarker();var leader=await Ordinary("ArchiveSoiLeader");
        await Found(leader,"town","Archive SoI Town");Currencies();
        Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.CurrencyCost,6,"coins")]});
        Deposit(leader,"Archive SoI Town","game:gear-rusty","coins",10);Place(leader);
        string token=Preview(leader,"Archive SoI Town","found","Home","ledger","faction:Archive SoI Town");
        Commit(leader,"Archive SoI Town",token);
        Good(Mod.Economy!.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Mod.Economy.InspectRegister(Admin).ArchivedTransactions,r=>r.Summary.Id==token);
        Assert.NotNull(Mod.Economy.Transaction(token)!.Fee);
        Mod.Factions!.Load();Mod.Currencies!.Journal.Load();Mod.Economy.Initialize();
        Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);
        Good(Soi.Handle(As(leader),"Archive SoI Town",["confirm",token]));
        Assert.Equal(4,Ledger("Archive SoI Town","coins"));Assert.Single(Data.Records);
        NoEngineErrors();
    }
}
