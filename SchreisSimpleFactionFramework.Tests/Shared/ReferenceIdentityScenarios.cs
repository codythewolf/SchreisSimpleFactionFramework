using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ReferenceIdentityScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FactionCreationAndRenameCannotShadowAnotherFactionsStableId()
    {
        var first = await Ordinary("ReferenceFirst");
        var second = await Ordinary("ReferenceSecond");
        var founder = await Ordinary("ReferenceFounder");
        await Found(first, "town", "First Identity");
        await Found(second, "town", "Second Identity");
        string id = Find("First Identity")!.Id;
        var rejected = Mod.Factions!.ConfigureFaction(second.Player, "Second Identity", "name", id.ToUpperInvariant());
        Assert.False(rejected.Succeeded, rejected.Message);
        Assert.Equal("Second Identity", Find("Second Identity")!.Name);
        await founder.GiveItem("game:gear-rusty", 1);
        int groups = World.Api.Groups.PlayerGroupsById.Count;
        int chatStart = founder.Client.ChatLines().Count();
        await founder.Say($"/faction create town {id}");
        Assert.Contains(founder.Client.ChatLines().Skip(chatStart), line => line.Contains("stable ID"));
        Assert.Equal(1, founder.Player.InventoryManager.GetOwnInventory("hotbar").Concat(founder.Player.InventoryManager.GetOwnInventory("backpack"))
            .Where(slot => slot.Itemstack?.Item?.Code.ToString() == "game:gear-rusty").Sum(slot => slot.StackSize));
        Assert.Equal(2, Mod.Factions.GetFactions().Count);
        Assert.Equal(groups, World.Api.Groups.PlayerGroupsById.Count);
        Assert.True(Mod.Factions.AdmissionCommand(first.Player, id, ["info"]).Succeeded);
        Assert.True(Mod.Factions.ConfigureFaction(first.Player, "First Identity", "name", id).Succeeded);
        Assert.True(Mod.Factions.AdmissionCommand(first.Player, id, ["info"]).Succeeded);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelCreationAndRenameCannotShadowAnotherParcelsStableId()
    {
        var admin = await World.JoinPlayer("ReferenceAdmin");
        var parcels = Mod.Parcels!;
        Assert.True(parcels.Create("First Parcel", 0, admin.Player.PlayerUID, out var first).Succeeded);
        Assert.True(parcels.Create("Second Parcel", 0, admin.Player.PlayerUID, out var second).Succeeded);
        byte[] before = World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var rejected = parcels.Create(first!.Id.ToUpperInvariant(), 0, admin.Player.PlayerUID, out var invalid);
        Assert.False(rejected.Succeeded, rejected.Message);
        Assert.Contains("stable ID", rejected.Message);
        Assert.Null(invalid);
        Assert.Equal(before, World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));
        var caller = new Caller { Player = admin.Player, Type = EnumCallerType.Player };
        rejected = parcels.RenameParcel(caller, second!.Id, first.Id);
        Assert.False(rejected.Succeeded, rejected.Message);
        Assert.Equal(before, World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));
        Assert.Contains("stable ID", rejected.Message);
        Assert.Equal("First Parcel", parcels.Find(first.Id).Name);
        Assert.Equal("Second Parcel", parcels.Find(second.Id).Name);
        NoEngineErrors();
    }
}