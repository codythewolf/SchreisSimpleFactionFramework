using System.Reflection;
using System.Text;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    private object? PublishedWorldSnapshot => typeof(FactionService).GetField("publishedWorld", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Mod.Factions);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CachedRestorationRetainsExactLoadedBytesAndOnlyPromotesSuccessfulWrites()
    {
        Coins(); var player = await Ordinary("SaveRestore");
        Hold(player, "game:gear-rusty", 5); Good(Eco.Deposit(As(player), "me", "coins"));
        var save = World.Api.WorldManager.SaveGame;
        var loaded = JsonSerializer.Deserialize<FactionWorldData>(save.GetData(FactionDataKey))!;
        byte[] formatted = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(loaded, new JsonSerializerOptions { WriteIndented = true }));
        save.StoreData(FactionDataKey, formatted);
        Mod.Factions!.Load(); Assert.True(Mod.Factions.IsLoaded, Mod.Factions.LoadError);
        Eco.Initialize(); Assert.Equal(formatted, save.GetData(FactionDataKey));
        RejectAndRestore(formatted); RejectAndRestore(formatted);
        Good(Eco.Commit(Data, "administrator-adjustment", "server", [], "successful next publication"));
        byte[] latest = save.GetData(FactionDataKey).ToArray(); Assert.NotEqual(formatted, latest);
        // Deliberately corrupt the native array outside the service. Its private rollback copy must remain intact.
        byte[] exposed = save.GetData(FactionDataKey); exposed[0] = (byte)'!';
        save.StoreData(FactionDataKey, exposed);
        RejectAndRestore(latest);
        Mod.Factions.Load(); Eco.Initialize(); Assert.True(Mod.Factions.IsLoaded); Assert.Equal(5, Value(player));

        void RejectAndRestore(byte[] expected)
        {
            int writes = 0; object? previous = PublishedWorldSnapshot; long revision = Data.Revision;
            using (var fault = new RegisterWriteFault((key, bytes) =>
            {
                if (key != FactionDataKey) return;
                writes++; if (writes == 2) Assert.Equal(expected, bytes);
            }, (key, _) => { if (key == FactionDataKey && writes == 1) throw new IOException("Injected accepted write failure."); }))
            {
                var result = Eco.Commit(Data, "administrator-adjustment", "server", [], "rejected cached publication");
                Assert.False(result.Succeeded); Assert.False(result.RequiresRecovery, result.Message);
            }
            Assert.Equal(2, writes); Assert.Equal(expected, save.GetData(FactionDataKey));
            Assert.Same(previous, PublishedWorldSnapshot); Assert.Equal(revision, Data.Revision);
        }
        // Expected injected storage diagnostics; the actual saved bytes and reload are asserted above.
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UncertainPublicationAndCorruptReloadDiscardTheRestorationSnapshot()
    {
        Coins(); var player = await Ordinary("SaveUncertain");
        Hold(player, "game:gear-rusty", 4); Good(Eco.Deposit(As(player), "me", "coins"));
        var save = World.Api.WorldManager.SaveGame; byte[] original = save.GetData(FactionDataKey).ToArray();
        Assert.NotNull(PublishedWorldSnapshot); int writes = 0;
        using (var fault = new RegisterWriteFault((key, _) => { if (key == FactionDataKey) writes++; },
            (key, _) => { if (key == FactionDataKey) throw new IOException("Injected uncertain restoration."); }))
        {
            var result = Eco.Commit(Data, "administrator-adjustment", "server", [], "uncertain publication");
            Assert.True(result.RequiresRecovery, result.Message);
        }
        Assert.Equal(2, writes); Assert.False(Mod.Factions!.IsLoaded); Assert.Null(PublishedWorldSnapshot);
        Assert.Equal(original, save.GetData(FactionDataKey));
        Mod.Factions.Load(); Eco.Initialize(); Assert.NotNull(PublishedWorldSnapshot); Assert.Equal(4, Value(player));
        byte[] corrupt = Encoding.UTF8.GetBytes("not a world register"); save.StoreData(FactionDataKey, corrupt);
        Mod.Factions.Load(); Assert.False(Mod.Factions.IsLoaded); Assert.Null(PublishedWorldSnapshot);
        Assert.Equal(corrupt, save.GetData(FactionDataKey));
        save.StoreData(FactionDataKey, original); Mod.Factions.Load(); Eco.Initialize();
        Assert.True(Mod.Factions.IsLoaded); Assert.NotNull(PublishedWorldSnapshot); Assert.Equal(4, Value(player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public Task StreamedSizeChecksRejectBothOversizedDraftsAndPostFinalizationGrowth()
    {
        const int limit = 64 * 1024 * 1024; Coins();
        var save = World.Api.WorldManager.SaveGame; byte[] original = save.GetData(FactionDataKey).ToArray();
        long revision = Data.Revision; object? snapshot = PublishedWorldSnapshot;
        int writes = 0;
        using (var capture = new RegisterWriteFault((key, _) => { if (key == FactionDataKey) writes++; }, (_, _) => { }))
        {
            var draft = Data; var transaction = new EconomyTransaction { Actor = "server", Operation = "size-test" };
            draft.Transactions.Add(transaction);
            transaction.Reason = new string('x', limit);
            var tooLarge = Mod.Factions!.CommitEconomy(draft);
            Assert.False(tooLarge.Succeeded); Assert.Contains("64 MiB", tooLarge.Message);
            transaction.Reason = "";
            transaction.Reason = new string('x', checked(limit - (int)JsonSize.Bytes(draft)));
            Assert.Equal(limit, JsonSize.Bytes(draft)); Assert.Null(transaction.FinalizedUtc);
            // Finalization adds a timestamp after the initial size check, so the final guard must reject it.
            var grows = Mod.Factions.CommitEconomy(draft);
            Assert.False(grows.Succeeded); Assert.False(grows.RequiresRecovery);
        }
        Assert.Equal(0, writes); Assert.Equal(original, save.GetData(FactionDataKey));
        Assert.Equal(revision, Data.Revision); Assert.Same(snapshot, PublishedWorldSnapshot);
        return Task.CompletedTask;
    }
}
