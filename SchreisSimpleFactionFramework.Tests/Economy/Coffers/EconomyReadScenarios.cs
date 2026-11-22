using System.Reflection;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ScopedReadsDoNotCreateLedgersAndReloadInvalidatesSameRevisionContexts()
    {
        Coins(); var p = await Ordinary("ScopedReads");
        var initial = Eco.Read();
        Assert.Null(initial.LedgerId("player", p.Player.PlayerUID));
        long revision = Data.Revision;
        Assert.Null(initial.Currency("missing", "coins"));
        Assert.Equal(revision, Data.Revision);
        Hold(p, "game:gear-rusty", 6); Good(Eco.Deposit(As(p), "me", "coins"));
        var read = Eco.Read(); var id = read.LedgerId("player", p.Player.PlayerUID)!;
        Assert.Equal(6, read.Currency(id, "coins")!.Value);
        var detached = Eco.InspectLedger(As(p), "me"); detached.Currencies.Clear();
        Assert.Equal(6, Value(p));
        revision = Data.Revision;
        Mod.Factions!.Load();
        var reloaded = Eco.Read();
        Assert.Equal(revision, Data.Revision);
        Assert.NotSame(read, reloaded);
        Assert.False(Mod.Factions.IsCurrentEconomyRead(read));
        Assert.Equal(6, reloaded.Currency(id, "coins")!.Value);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CofferRefreshUsesLiveFactionPermissionsAndRetainsUnchangedViewRevision()
    {
        Coins(); var owner = await Ordinary("ReadOwner"); var officer = await Ordinary("ReadOfficer");
        await Found(owner, "town", "Read Town"); await Join(owner, officer, "Read Town");
        await owner.Say("/faction setrank \"Read Town\" ReadOfficer officer");
        await owner.Say("/faction rank \"Read Town\" permission officer LedgerView true");
        Hold(owner, "game:gear-rusty", 8); Good(Eco.Deposit(As(owner), "faction:Read Town", "coins"));
        var block = Place(owner); Good(Eco.BindCoffer(As(owner), "faction:Read Town", "coins", block.Pos));
        officer.Player.Entity.Pos.X = owner.Player.Entity.Pos.X;
        officer.Player.Entity.Pos.Y = owner.Player.Entity.Pos.Y;
        officer.Player.Entity.Pos.Z = owner.Player.Entity.Pos.Z;
        using var capture = new ViewCapture(this);
        Packet(block, officer, new() { Action = "open" });
        var first = capture.Get(officer); Assert.False(first.Close);
        Action refresh = typeof(EconomyService).GetMethod("RefreshCoffers", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action>(Eco);
        refresh(); Assert.Equal(first.Revision, capture.Get(officer).Revision);
        await owner.Say("/faction rank \"Read Town\" permission officer LedgerView false");
        Assert.True(capture.Get(officer).Close);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CofferRejectsAnOldHoldingsClickEvenWhenRefreshNotificationWasMissed()
    {
        Coins(); var owner = await Ordinary("StaleReadOwner");
        Hold(owner, "game:gear-rusty", 8); Good(Eco.Deposit(As(owner), "me", "coins"));
        var block = Place(owner); Good(Eco.BindCoffer(As(owner), "me", "coins", block.Pos));
        using var capture = new ViewCapture(this);
        Packet(block, owner, new() { Action = "open" }); var displayed = capture.Get(owner);
        var next = Data; next.Ledgers.Single(l => l.OwnerId == owner.Player.PlayerUID).Currencies[0].Coins[0].Quantity = 3;
        var notifications = typeof(EconomyService).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var handlers = notifications.GetValue(Eco);
        try
        {
            // Fault injection: publish current holdings without the usual view-change notification.
            notifications.SetValue(Eco, null);
            Good(Eco.Commit(next, "administrator-adjustment", "server", next.Ledgers.Select(l => l.Id), "stale display regression"));
        }
        finally { notifications.SetValue(Eco, handlers); }
        long revision = Data.Revision;
        Packet(block, owner, Click(displayed));
        Assert.Equal(3, Value(owner)); Assert.True(owner.Player.InventoryManager.MouseItemSlot.Empty);
        Assert.Equal(revision, Data.Revision);
        Assert.NotEqual(displayed.Revision, capture.Get(owner).Revision);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PublishedCurrencyCatalogueCannotBeChangedThroughAnOldEditDraft()
    {
        Coins(); CurrencyCatalogue? draft = null;
        Good(Currency.Edit(c => { draft = c; c.Currencies["coins"].DisplayName = "Published"; }));
        string fingerprint = Currency.Fingerprint;
        draft!.Currencies.Clear();
        Assert.Equal(fingerprint, Currency.Fingerprint);
        Assert.Equal("Published", Currency.Resolve("coins").DisplayName);
        Assert.Single(Currency.Snapshot().Currencies, p => p.Key == "coins");
        NoEngineErrors(); await Task.CompletedTask;
    }
}
