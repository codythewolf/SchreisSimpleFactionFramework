using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    internal sealed class ChargeReadProbe : IDisposable
    {
        private readonly Harmony patch = new("ssff.charge-preparation-probe");
        internal static int Snapshots, WorldReads;
        internal ChargeReadProbe()
        {
            Snapshots = WorldReads = 0;
            patch.Patch(AccessTools.Method(typeof(FactionService), "EconomySnapshot"), prefix: new HarmonyMethod(typeof(ChargeReadProbe), nameof(Snapshot)));
            patch.Patch(AccessTools.Method(typeof(FactionService), "InfluenceSnapshot"), prefix: new HarmonyMethod(typeof(ChargeReadProbe), nameof(WorldRead)));
            patch.Patch(AccessTools.Method(typeof(TransactionArchiveStore), "Resolve"), prefix: new HarmonyMethod(typeof(ChargeReadProbe), nameof(ArchiveRead)));
        }
        public static void Snapshot() => Snapshots++;
        public static void WorldRead() => WorldReads++;
        public static void ArchiveRead() => throw new InvalidOperationException("Full archive detail must not be loaded to synchronize live charges.");
        public void Dispose() => patch.UnpatchAll(patch.Id);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChargePreparationAvoidsHistoryCopiesForUnchangedTermsAndPreservesRevisionsAndBalances()
    {
        Coins(); var payer = await Ordinary("ChargeRead");
        Hold(payer, "game:gear-rusty", 10); Good(Eco.Deposit(As(payer), "me", "coins"));
        var service = new TransactionService(World.Api, Mod.Factions!, Currency.Journal);
        string id = Guid.NewGuid().ToString("N");
        var terms = new RecurringChargeTerms("maintenance", 1, "player", payer.Player.PlayerUID, "server", "coins", 4);
        string balances = EconomyArchiveHash.Of(Data.Ledgers);
        long revision = Data.Revision;
        using (new ChargeReadProbe())
        {
            service.SynchronizeCharges([(id, terms, terms)]);
            Assert.Equal(1, ChargeReadProbe.Snapshots); Assert.Equal(0, ChargeReadProbe.WorldReads);
        }
        Assert.Equal(revision + 1, Data.Revision);
        byte[] original = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey);
        using (new ChargeReadProbe())
        {
            service.SynchronizeCharges([(id, terms, terms)]);
            service.SynchronizeCharges([]);
            Assert.Equal(0, ChargeReadProbe.Snapshots); Assert.Equal(0, ChargeReadProbe.WorldReads);
        }
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
        using (new ChargeReadProbe())
        {
            Assert.Throws<RecoveryRequiredException>(() => service.SynchronizeCharges([(id, terms with { Amount = 5 }, terms)]));
            Assert.Equal(0, ChargeReadProbe.Snapshots);
        }
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
        using (new ChargeReadProbe())
        {
            service.SynchronizeCharges([(id, terms, terms with { Amount = 3 }), (id, terms, terms with { Amount = 0 })]);
            Assert.Equal(1, ChargeReadProbe.Snapshots);
        }
        var charge = Data.Transactions.Single(t => t.Id == id);
        Assert.Equal(new long[] { 4, 3, 0 }, charge.ChargeHistory!.Select(t => t.Amount));
        Assert.Equal(TransactionState.Rejected, charge.State);
        Assert.Equal(balances, EconomyArchiveHash.Of(Data.Ledgers));
        Assert.Equal(revision + 2, Data.Revision); Data.Validate(); NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChargeAndCutoffMetadataRestoreNativeBytesWhenAcceptedWriteThrows()
    {
        Coins(); var payer = await Ordinary("ChargeRestore");
        Hold(payer, "game:gear-rusty", 5); Good(Eco.Deposit(As(payer), "me", "coins"));
        var service = new TransactionService(World.Api, Mod.Factions!, Currency.Journal);
        string id = Guid.NewGuid().ToString("N");
        var terms = new RecurringChargeTerms("maintenance", 1, "player", payer.Player.PlayerUID, "server", "coins", 4);
        foreach (bool marker in new[] { false, true })
        {
            byte[] before = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey);
            long revision = Data.Revision; bool injected = false;
            using (new RegisterWriteFault((_, _) => { }, (key, bytes) =>
            {
                if (injected || key != FactionService.FactionDataKey) return;
                var candidate = JsonSerializer.Deserialize<FactionWorldData>(bytes)!.Economy;
                if (marker ? candidate.TaxCutoff == null : candidate.Transactions.All(t => t.Id != id)) return;
                injected = true; throw new IOException("Injected accepted metadata write failure.");
            }))
            {
                Assert.Throws<InvalidOperationException>(() =>
                {
                    if (marker) service.SaveTaxCutoff(new(1, 1));
                    else service.SynchronizeCharges([(id, terms, terms)]);
                });
            }
            Assert.True(injected); Assert.Equal(revision, Data.Revision);
            Assert.Equal(before, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
            Assert.Equal(5, Value(payer)); Assert.Null(Data.TaxCutoff);
            Assert.DoesNotContain(Data.Transactions, t => t.Id == id);
        }
    }
}