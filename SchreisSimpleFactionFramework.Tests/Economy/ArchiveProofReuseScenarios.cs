using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ArchiveProofReuseRetainsTamperRejectionReloadAndExactlyOnceReplay()
    {
        Coins(); var payer = await Ordinary("ProofReuseA"); var payee = await Ordinary("ProofReuseB");
        Hold(payer, "game:gear-rusty", 10); Good(Eco.Deposit(As(payer), "me", "coins"));
        string id = Guid.NewGuid().ToString("N"), target = "player:" + payee.Player.PlayerName;
        Good(Eco.Pay(As(payer), "me", target, "coins", 3, id));
        Good(Eco.ArchiveHistory(Admin, at: DateTimeOffset.UtcNow.AddDays(31)));
        var data = Data; var receipt = data.ArchivedTransactions.Single(r => r.Summary.Id == id);
        Assert.NotNull(ArchiveProofReuseTests.Witness(receipt));
        var witness = ArchiveProofReuseTests.Witness(receipt); data.Validate();
        Assert.Same(witness, ArchiveProofReuseTests.Witness(receipt));
        byte[] native = World.Api.WorldManager.SaveGame.GetData(FactionDataKey); long revision = Data.Revision;
        receipt.Summary.Request = "tampered warm payload";
        Assert.Throws<InvalidOperationException>(() => Eco.Commit(data, "administrator-adjustment", "server", [], "must reject corrupt evidence"));
        Assert.Equal(native, World.Api.WorldManager.SaveGame.GetData(FactionDataKey)); Assert.Equal(revision, Data.Revision);
        var cold = JsonSerializer.Deserialize<FactionWorldData>(native)!;
        var coldReceipt = cold.Economy.ArchivedTransactions.Single(r => r.Summary.Id == id);
        Assert.Null(ArchiveProofReuseTests.Witness(coldReceipt)); coldReceipt.Summary.Actor = "tampered cold payload";
        byte[] corrupt = JsonSerializer.SerializeToUtf8Bytes(cold);
        try
        {
            World.Api.WorldManager.SaveGame.StoreData(FactionDataKey, corrupt); Mod.Factions!.Load();
            Assert.False(Mod.Factions.IsLoaded); Assert.Equal(corrupt, World.Api.WorldManager.SaveGame.GetData(FactionDataKey));
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(FactionDataKey, native); Mod.Factions!.Load(); Eco.Initialize(); }
        Assert.True(Mod.Factions.IsLoaded);
        Good(Eco.Pay(As(payer), "me", target, "coins", 3, id));
        Assert.Equal(revision, Data.Revision); Assert.Equal(7, Value(payer)); Assert.Equal(3, Value(payee));
        Assert.NotEmpty(Eco.Transaction(id)!.Changes); // Expected corrupt-load diagnostic above.
    }
}