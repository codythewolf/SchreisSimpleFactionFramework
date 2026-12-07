using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class PackagedBlankCharterScenarios : AtlasScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private int requestId;

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OnlyAdministratorsIssueTypedChartersAndCraftingKeepsTheOriginal()
    {
        var admin = await World.JoinPlayer("CharterIssuer");
        var member = await World.JoinPlayer("CharterCopier");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        World.Api.Permissions.SetRole(member.Player, "suplayer");
        World.Api.Permissions.DenyPrivilege(member.Player.PlayerUID, Privilege.controlserver);
        Assert.False(member.Player.HasPrivilege(Privilege.controlserver));
        await member.Say("/faction charter issue settlement");
        Assert.Empty(Charters(member.Player));
        await admin.Say("/faction charter issue nonexistent");
        Assert.Empty(Charters(admin.Player));
        await Say(admin, "/faction charter issue settlement", "Issued a Blank Charter");
        var original = Assert.Single(Charters(admin.Player));
        Assert.Equal("settlement", ItemBlankFactionCharter.ReadType(original));

        var item = Assert.IsType<ItemBlankFactionCharter>(original.Item);
        var tooltip = new StringBuilder();
        item.GetHeldItemInfo(new DummySlot(original), tooltip, World.Api.World, false);
        Assert.Contains("settlement", tooltip.ToString());
        var world = World.Api.World;
        var recipe = Assert.Single(Assert.IsAssignableFrom<IEnumerable<GridRecipe>>(world.GridRecipes),
            candidate => candidate.Output?.Code?.Equals(item.Code) == true);
        ItemSlot[] grid = Enumerable.Range(0, 9).Select(_ => (ItemSlot)new DummySlot()).ToArray();
        grid[8].Itemstack = Stack("game:paper-parchment", 2);
        Assert.False(recipe.Matches(member.Player, world, grid, 3));
        grid[0].Itemstack = new ItemStack(item, 1);
        Assert.False(recipe.Matches(member.Player, world, grid, 3));
        grid[0].Itemstack = original;
        Assert.True(recipe.Matches(member.Player, world, grid, 3));
        var output = new DummySlot();
        recipe.GenerateOutputStack(grid, output);
        Assert.NotSame(original, output.Itemstack);
        Assert.Equal("settlement", ItemBlankFactionCharter.ReadType(output.Itemstack));
        Assert.Equal(1, output.StackSize);
        Assert.True(recipe.ConsumeInput(member.Player, grid, 3));
        Assert.Same(original, grid[0].Itemstack);
        Assert.Equal("settlement", ItemBlankFactionCharter.ReadType(grid[0].Itemstack));
        Assert.Equal(1, grid[0].StackSize);
        Assert.Equal(1, grid[8].StackSize);

        (grid[8].Itemstack, grid[0].Itemstack) = (grid[0].Itemstack, grid[8].Itemstack);
        Assert.True(recipe.Matches(member.Player, world, grid, 3));
        Assert.True(recipe.ConsumeInput(member.Player, grid, 3));
        Assert.True(grid[0].Empty);
        Assert.Same(original, grid[8].Itemstack);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OptionalCharterReplacesTheHeldBlankAndChargesFoundingExactlyOnce()
    {
        var founder = await World.JoinPlayer("CharterFounder");
        var commandFounder = await World.JoinPlayer("CommandFounder");
        foreach (var player in new[] { founder, commandFounder })
            World.Api.Permissions.SetRole(player.Player, "suplayer");
        var blank = Assert.IsType<ItemBlankFactionCharter>(World.Api.World.GetItem(new AssetLocation(ItemBlankFactionCharter.ItemCode)));
        Assert.Equal(1, blank.MaxStackSize);
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<GridRecipe>>(World.Api.World.GridRecipes),
            recipe => recipe.Output?.Code?.Equals(blank.Code) == true);

        var held = founder.Player.InventoryManager.ActiveHotbarSlot;
        Assert.False((await Request(founder.Player, BlankCharterAction.Open)).Succeeded);
        Prepare(founder.Player, gears: 4);
        var opened = await Request(founder.Player, BlankCharterAction.Open);
        Assert.True(opened.Succeeded, opened.Message);
        var type = Assert.IsType<BlankCharterType>(opened.Type);
        Assert.Equal("settlement", type.Id);
        Assert.Equal("Example Settlement", type.Name);
        Assert.False((await Request(founder.Player, BlankCharterAction.Review, type: "association")).Succeeded);
        var review = await Request(founder.Player, BlankCharterAction.Review, name: "Founder's Reach");
        Assert.True(review.Succeeded, review.Message);
        Assert.Contains("Founder's Reach", review.Message);
        Assert.Contains("(consumed)", review.Message);
        Assert.Equal(4, GearSlot(founder.Player).StackSize);
        Assert.IsType<ItemBlankFactionCharter>(Assert.IsType<ItemStack>(held.Itemstack).Item);
        Assert.Empty(Mod.Factions!.GetFactions());

        var confirmed = await Request(founder.Player, BlankCharterAction.Found, name: "Injected Name",
            type: "association", token: review.Token);
        Assert.True(confirmed.Succeeded, confirmed.Message);
        var founded = Assert.Single(Mod.Factions.GetFactions());
        Assert.Equal("Founder's Reach", founded.Name);
        Assert.Equal("settlement", founded.TypeId);
        Assert.Null(founded.ParentResidenceId);
        Assert.Equal(founder.Player.PlayerUID, founded.LeaderUid);
        Assert.Equal(founder.Player.PlayerUID, World.Api.Groups.PlayerGroupsById[founded.NativeGroupId!.Value].OwnerUID);
        Assert.Equal(3, GearSlot(founder.Player).StackSize);
        var signed = held.Itemstack;
        Assert.Equal("game:paper-parchment", signed.Collectible.Code.ToString());
        Assert.Equal(founded.Id, signed.Attributes.GetString("schreissimplefactions:factionid"));
        Assert.Equal(founder.Player.PlayerUID, signed.Attributes.GetString("signedbyuid"));
        Assert.Equal("Charter of Founder's Reach", signed.Attributes.GetString("title"));

        Assert.False((await Request(founder.Player, BlankCharterAction.Found, token: review.Token)).Succeeded);
        Assert.Equal(3, GearSlot(founder.Player).StackSize);
        Assert.Same(signed, held.Itemstack);

        GearSlot(commandFounder.Player).Itemstack = Stack("game:gear-rusty", 1);
        GearSlot(commandFounder.Player).MarkDirty();
        await Say(commandFounder, "/faction create association \"Command Guild\"", "You founded");
        Assert.Equal(2, Mod.Factions.GetFactions().Count);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvalidCancelledOrStaleReviewsPreserveTheBlankAndInventory()
    {
        var founder = await World.JoinPlayer("ReviewFounder");
        var other = await World.JoinPlayer("ReviewOther");
        World.Api.Permissions.SetRole(founder.Player, "admin");
        World.Api.Permissions.SetRole(other.Player, "suplayer");
        Prepare(founder.Player, gears: 0);
        Prepare(other.Player, gears: 2);

        Assert.False((await Request(founder.Player, BlankCharterAction.Review, name: "x")).Succeeded);
        var missing = await Request(founder.Player, BlankCharterAction.Review);
        Assert.False(missing.Succeeded);
        Assert.Equal("", missing.Token);
        Assert.Empty(Mod.Factions!.GetFactions());

        Prepare(founder.Player, gears: 4);
        var review = await Request(founder.Player, BlankCharterAction.Review);
        Assert.True(review.Succeeded, review.Message);
        Assert.False((await Request(other.Player, BlankCharterAction.Found, token: review.Token)).Succeeded);
        World.Api.Permissions.DenyPrivilege(other.Player.PlayerUID, Privilege.chat);
        Assert.Contains("permission", (await Request(other.Player, BlankCharterAction.Open)).Message);
        Cancel(founder.Player, review.Id);
        Assert.False((await Request(founder.Player, BlankCharterAction.Found, token: review.Token)).Succeeded);

        review = await Request(founder.Player, BlankCharterAction.Review);
        Assert.True(review.Succeeded, review.Message);
        var held = founder.Player.InventoryManager.ActiveHotbarSlot;
        var blank = Assert.IsType<ItemStack>(held.Itemstack);
        held.Itemstack = null;
        Assert.Contains("Blank Charter", (await Request(founder.Player, BlankCharterAction.Found, token: review.Token)).Message);
        held.Itemstack = blank;
        Assert.False((await Request(founder.Player, BlankCharterAction.Found, token: review.Token)).Succeeded);

        review = await Request(founder.Player, BlankCharterAction.Review);
        Assert.True(review.Succeeded, review.Message);
        blank.Attributes.SetString(ItemBlankFactionCharter.TypeAttribute, "association");
        Assert.Contains("type changed", (await Request(founder.Player, BlankCharterAction.Found, token: review.Token)).Message);
        blank.Attributes.SetString(ItemBlankFactionCharter.TypeAttribute, "settlement");

        review = await Request(founder.Player, BlankCharterAction.Review);
        Assert.True(review.Succeeded, review.Message);
        await founder.Say("/currency cost settlement gears 2");
        var stale = await Request(founder.Player, BlankCharterAction.Found, token: review.Token);
        Assert.False(stale.Succeeded, stale.Message);
        Assert.Contains("changed", stale.Message);
        Assert.Empty(Mod.Factions.GetFactions());
        Assert.Equal(4, GearSlot(founder.Player).StackSize);
        Assert.Same(blank, held.Itemstack);
        Assert.Equal(2, GearSlot(other.Player).StackSize);

        var fresh = await Request(founder.Player, BlankCharterAction.Review);
        Assert.True(fresh.Succeeded, fresh.Message);
        Assert.Contains("Fee:", fresh.Message);
        Cancel(founder.Player, review.Id);
        var confirmed = await Request(founder.Player, BlankCharterAction.Found, token: fresh.Token);
        Assert.True(confirmed.Succeeded, confirmed.Message);
        Assert.Equal(1, GearSlot(founder.Player).StackSize);
    }

    private ItemStack Stack(string code, int count) => new(World.Api.World.GetItem(new AssetLocation(code)), count);

    private static IEnumerable<ItemStack> Charters(IServerPlayer player)
        => new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
            .SelectMany(name => player.InventoryManager.GetOwnInventory(name))
            .Select(slot => slot.Itemstack).OfType<ItemStack>().Where(stack => stack.Item is ItemBlankFactionCharter);

    private static ItemSlot GearSlot(IServerPlayer player)
    {
        var hotbar = player.InventoryManager.GetOwnInventory(GlobalConstants.hotBarInvClassName);
        return hotbar[(player.InventoryManager.ActiveHotbarSlotNumber + 1) % hotbar.Count]!;
    }

    private void Prepare(IServerPlayer player, int gears)
    {
        var held = player.InventoryManager.ActiveHotbarSlot;
        var charter = Stack(ItemBlankFactionCharter.ItemCode, 1);
        charter.Attributes.SetString(ItemBlankFactionCharter.TypeAttribute, "settlement");
        held.Itemstack = charter;
        held.MarkDirty();
        var fee = GearSlot(player);
        fee.Itemstack = gears == 0 ? null : Stack("game:gear-rusty", gears);
        fee.MarkDirty();
    }

    private Task<BlankCharterReply> Request(IServerPlayer player, BlankCharterAction action,
        string name = "Charter Town", string type = "settlement", string token = "")
    {
        var result = new TaskCompletionSource<BlankCharterReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var packet = new BlankCharterRequest { Id = ++requestId, Action = action, ExpectedTypeId = type, Name = name, Token = token };
        Assert.IsType<BlankCharterServer>(Mod.BlankCharterServer).Process(player,
            SerializerUtil.Deserialize<BlankCharterRequest>(SerializerUtil.Serialize(packet)),
            reply => result.SetResult(SerializerUtil.Deserialize<BlankCharterReply>(SerializerUtil.Serialize(reply))));
        return result.Task;
    }

    private void Cancel(IServerPlayer player, int reviewId)
        => Assert.IsType<BlankCharterServer>(Mod.BlankCharterServer).Process(player,
            new() { Action = BlankCharterAction.CancelReview, ReviewId = reviewId },
            _ => throw new InvalidOperationException("Cancelling a review does not send a reply."));
}
