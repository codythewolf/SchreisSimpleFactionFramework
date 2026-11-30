using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CofferRemainsReadableAndAcceptsDepositsButCannotSpendAnAffectedCurrencyDuringBilling()
    {
        Coins(); var player = await Ordinary("BillingCoffer");
        Hold(player, "game:gear-rusty", 5); Good(Eco.Deposit(As(player), "me", "coins"));
        var block = Place(player); Good(Eco.BindCoffer(As(player), "me", "coins", block.Pos));
        using var capture = new ViewCapture(this);
        Packet(block, player, new() { Action = "open" });
        var register = Data; long day = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        register.Billing = new() { Day = day, EffectiveDay = day, Paused = true, Phase = BillingPhase.FinancialState,
            Scopes = [new("player", player.Player.PlayerUID, "coins")] };
        Good(Eco.Commit(register, "billing-test-fixture", "server", [], "Paused cutoff awaiting financial effects."));
        Assert.Equal(5, capture.Get(player).Slots[0].Quantity);
        Packet(block, player, Click(capture.Get(player)));
        Assert.True(player.Player.InventoryManager.MouseItemSlot.Empty);
        Assert.Equal(5, Value(player));
        player.Player.InventoryManager.MouseItemSlot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 1);
        player.Player.InventoryManager.MouseItemSlot.MarkDirty();
        Packet(block, player, Click(capture.Get(player)));
        Assert.True(player.Player.InventoryManager.MouseItemSlot.Empty);
        Assert.Equal(6, Value(player)); Assert.Equal(6, capture.Get(player).Slots[0].Quantity);
        Assert.True(Eco.PendingBilling!.Paused);
        Good(Eco.BillingControl(Admin, "resume"));
        Assert.True(Eco.ProcessTaxCollections(Mod.Parcels!, day));
        Assert.Null(Eco.PendingBilling);
        Packet(block, player, Click(capture.Get(player)));
        Assert.False(player.Player.InventoryManager.MouseItemSlot.Empty);
        Assert.Equal(0, Value(player)); NoEngineErrors();
    }
}