using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class PackagedParcelBoundaryPreviewScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DraftDiscardAndProtectionRepairAcceptOnlyTheQuotedParcel()
    {
        var admin = await World.JoinPlayer("NamedParcelAdmin");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        string north = CreateConfirmationParcel(admin, out var parcels, "Missing North");
        string south = CreateConfirmationParcel(admin, out _, "Missing South", x: 110);
        foreach (string id in new[] { north, south })
            Assert.True(World.Api.World.Claims.Remove(Assert.Single(World.Api.World.Claims.All,
                claim => claim.Description == ParcelNativeProtection.Marker(id))));

        const string repair = "/parcel repair confirm \"Missing North\"";
        await Say(admin, $"/parcel repair {north}", repair);
        await Say(admin, "/parcel repair confirm \"Missing South\"", "must match the parcel");
        Assert.Empty(World.Api.World.Claims.All);
        await Say(admin, repair, "Restored");
        Assert.Single(World.Api.World.Claims.All);

        Good(parcels.Create("Unused Field", 0, admin.Player.PlayerUID, out var draft));
        Good(parcels.Create("Other Draft", 0, admin.Player.PlayerUID, out var other));
        const string discard = "/parcel discard confirm \"Unused Field\"";
        await Say(admin, $"/parcel discard {draft!.Id}", discard);
        await Say(admin, "/parcel discard confirm \"Other Draft\"", "must match the draft");
        Assert.NotNull(parcels.ReadParcel(draft.Id));
        await Say(admin, discard, "Discarded");
        Assert.Null(parcels.ReadParcel(draft.Id));
        Assert.NotNull(parcels.ReadParcel(other!.Id));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SubplotReleaseMatchesTheNamedParcelAndExactSubplot()
    {
        var owner = await World.JoinPlayer("NamedSubplot");
        var other = await World.JoinPlayer("OtherSubplot");
        const string name = "North Field";
        string parcel = CreateConfirmationParcel(owner, out var parcels, name);
        string second = CreateConfirmationParcel(owner, out _, "South Field", x: 110);
        const string confirm = "/parcel release confirm \"North Field\" s2";
        string preview = await Say(owner, $"/parcel release {parcel} s2", confirm);
        Assert.Contains("Remaining subplots: 1", preview);
        await Say(other, confirm, "preview missing or expired");
        await Say(owner, "/parcel release confirm \"South Field\" s2", "must match the parcel and subplot");
        await Say(owner, "/parcel release confirm \"North Field\" s1", "must match the parcel and subplot");
        Assert.Equal(2, parcels.Find(parcel).Subplots.Count);
        await Say(owner, confirm, "released one subplot");
        await Say(owner, confirm, "preview missing or expired");
        Assert.Single(parcels.Find(parcel).Subplots);

        string secondPreview = await Say(owner, $"/parcel release {second} s2", "Full-token confirmation");
        await Say(owner, $"/parcel release confirm {ConfirmationToken(secondPreview, "release")}", "released one subplot");
        Assert.Single(parcels.Find(second).Subplots);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WholeReleaseConfirmsTheNamedParcelFromTheCallersCurrentPreview()
    {
        var owner = await World.JoinPlayer("ReleaseByName");
        var other = await World.JoinPlayer("ReleaseOther");
        const string north = "North \"Field\"", south = "South Field";
        string first = CreateConfirmationParcel(owner, out var parcels, north);
        string second = CreateConfirmationParcel(owner, out _, south, x: 110);
        const string northConfirmation = "/parcel releaseall confirm \"North \\\"Field\\\"\"";
        const string southConfirmation = "/parcel releaseall confirm \"South Field\"";

        string preview = await Say(owner, $"/parcel releaseall {first}", northConfirmation);
        Assert.Contains("8 square blocks, will return to wilderness.", preview);
        await Say(other, northConfirmation, "Request a whole-parcel release preview");
        await owner.Say("/parcel releaseall confirm");
        Assert.Equal(2, parcels.Snapshot().Parcels.Count);

        await Say(owner, $"/parcel releaseall {second}", southConfirmation);
        await Say(owner, northConfirmation, "shown in a fresh /parcel releaseall preview");
        await Say(owner, southConfirmation, "Request a whole-parcel release preview");
        Assert.Equal(2, parcels.Snapshot().Parcels.Count);
        Assert.Equal(2, World.Api.World.Claims.All.Count);

        await Say(owner, $"/parcel releaseall {first}", northConfirmation);
        await Say(owner, "/parcel releaseall confirm \"north \\\"field\\\"\"", "returned to wilderness");
        Assert.Null(parcels.ReadParcel(north));
        Assert.Equal(second, Assert.Single(parcels.Snapshot().Parcels).Id);
        Assert.Single(World.Api.World.Claims.All);

        preview = await Say(owner, $"/parcel releaseall {second}", southConfirmation);
        await Say(owner, $"/parcel releaseall confirm {ConfirmationToken(preview, "releaseall")}", "returned to wilderness");
        Assert.Empty(parcels.Snapshot().Parcels);
        Assert.Empty(World.Api.World.Claims.All);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WholeReleaseRejectsExpiredPreviewsAndDoesNotTreatAStaleTokenAsAName()
    {
        var owner = await World.JoinPlayer("ReleaseDeadline");
        const string name = "Expiring Field";
        string source = CreateConfirmationParcel(owner, out var parcels, name);
        var api = World.Api;
        var mod = api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var currency = mod.Currencies!;
        var purchases = new ParcelPurchaseService(api, parcels, mod.Factions!, currency);
        var clock = DateTimeOffset.UtcNow;
        using var service = new ParcelBoundaryService(api, parcels, currency, purchases, () => clock);
        var caller = RuntimeFixture.As(owner);
        string Preview(string parcel)
        {
            var result = service.ReleaseAll(caller, [parcel]);
            Good(result);
            return result.Message;
        }

        string expiredToken = ConfirmationToken(Preview(source), "releaseall");
        clock = clock.AddSeconds(60);
        var expiredName = service.ReleaseAll(caller, ["confirm", name]);
        Assert.False(expiredName.Succeeded);
        Assert.Contains("expired", expiredName.Message);

        string token = ConfirmationToken(Preview(source), "releaseall");
        clock = clock.AddSeconds(60);
        var expired = service.ReleaseAll(caller, ["confirm", token]);
        Assert.False(expired.Succeeded);
        Assert.Contains("expired", expired.Message);
        Assert.Single(parcels.Snapshot().Parcels);
        Assert.Single(api.World.Claims.All);

        Preview(source);
        Good(parcels.RenameParcel(caller, source, "Renamed Field"));
        Assert.False(service.ReleaseAll(caller, ["confirm", name]).Succeeded);
        Assert.Equal(source, parcels.Find("Renamed Field").Id);

        string second = CreateConfirmationParcel(owner, out _, expiredToken, x: 110);
        Assert.Contains($"/parcel releaseall confirm name \"{expiredToken}\"", Preview(second));
        Assert.False(service.ReleaseAll(caller, ["confirm", expiredToken]).Succeeded);
        Assert.Equal(2, api.World.Claims.All.Count);
        Preview(second);
        Good(service.ReleaseAll(caller, ["confirm", "name", expiredToken]));
        Assert.Equal(source, Assert.Single(parcels.Snapshot().Parcels).Id);
        Assert.Single(api.World.Claims.All);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SubdivisionAndAssemblyCommandsAcceptBareConfirmationAndFullTokens()
    {
        var surveyor = await World.JoinPlayer("ParcelConfirm");
        var bystander = await World.JoinPlayer("ConfirmOther");
        World.Api.Permissions.SetRole(surveyor.Player, "admin");
        string source = CreateConfirmationParcel(surveyor, out var parcels);
        const string subdivide = "/parcel subdivide confirm", assemble = "/parcel assemble confirm";

        await Say(surveyor, $"/parcel subdivide {source} Replaced s2", "Subdivision preview");
        string preview = await Say(surveyor, $"/parcel subdivide {source} Offcut s2", "Subdivision preview");
        Assert.Contains(subdivide, preview.Split('\n'));
        await Say(bystander, subdivide, "Request a subdivision preview");
        await Say(surveyor, assemble, "Request an assembly preview");
        Assert.Equal(2, parcels.Find(source).Subplots.Count);
        await Say(surveyor, subdivide, "Parcel subdivided");
        await Say(surveyor, subdivide, "Request a subdivision preview");
        Assert.Null(parcels.ReadParcel("Replaced"));
        Assert.Single(parcels.Find(source).Subplots);
        Assert.Single(parcels.Find("Offcut").Subplots);

        preview = await Say(surveyor, $"/parcel assemble {source} Offcut", "Assembly preview");
        Assert.Contains(assemble, preview.Split('\n'));
        await Say(bystander, assemble, "Request an assembly preview");
        await Say(surveyor, assemble, "Assembled 2 parcels");
        await Say(surveyor, assemble, "Request an assembly preview");
        Assert.Null(parcels.ReadParcel("Offcut"));
        Assert.Equal(2, parcels.Find(source).Subplots.Count);

        var moved = parcels.Find(source).Subplots[1].Id;
        preview = await Say(surveyor, $"/parcel subdivide {source} Offcut {moved}", "Subdivision preview");
        await Say(surveyor, $"{subdivide} {ConfirmationToken(preview, "subdivide")}", "Parcel subdivided");
        preview = await Say(surveyor, $"/parcel assemble {source} Offcut", "Assembly preview");
        await Say(surveyor, $"{assemble} {ConfirmationToken(preview, "assemble")}", "Assembled 2 parcels");
        Assert.Null(parcels.ReadParcel("Offcut"));
        Assert.Equal(2, parcels.Find(source).Subplots.Count);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SubdivisionAndAssemblyConfirmationsRejectExpiredAndChangedPreviews()
    {
        var surveyor = await World.JoinPlayer("ParcelExpiry");
        World.Api.Permissions.SetRole(surveyor.Player, "admin");
        string source = CreateConfirmationParcel(surveyor, out var parcels);
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var currency = mod.Currencies!;
        var purchases = new ParcelPurchaseService(World.Api, parcels, mod.Factions!, currency);
        var clock = DateTimeOffset.UtcNow;
        using var service = new ParcelBoundaryService(World.Api, parcels, currency, purchases, () => clock);
        var caller = RuntimeFixture.As(surveyor);

        void RejectExpired(System.Func<Caller, string[], FactionOperationResult> run, string[] selection, string operation)
        {
            foreach (bool explicitToken in new[] { false, true })
            {
                var preview = run(caller, selection);
                Good(preview);
                clock = clock.AddSeconds(60);
                var result = run(caller, explicitToken ? ["confirm", ConfirmationToken(preview.Message, operation)] : ["confirm"]);
                Assert.False(result.Succeeded);
                Assert.Contains("expired", result.Message);
                Assert.False(run(caller, ["confirm"]).Succeeded);
            }
        }

        string[] split = [source, "Offcut", "s2"];
        RejectExpired(service.Subdivide, split, "subdivide");
        Assert.Null(parcels.ReadParcel("Offcut"));
        Assert.Equal(2, parcels.Find(source).Subplots.Count);
        Good(service.Subdivide(caller, split));
        Good(parcels.RenameParcel(caller, source, "Renamed Field"));
        Assert.False(service.Subdivide(caller, ["confirm"]).Succeeded);
        Assert.Null(parcels.ReadParcel("Offcut"));
        Good(service.Subdivide(caller, split));
        Good(service.Subdivide(caller, ["confirm"]));

        string donor = parcels.Find("Offcut").Id;
        string[] merge = [source, donor];
        RejectExpired(service.Assemble, merge, "assemble");
        Assert.Single(parcels.Find(donor).Subplots);
        Good(service.Assemble(caller, merge));
        Good(parcels.RenameParcel(caller, donor, "Renamed Offcut"));
        Assert.False(service.Assemble(caller, ["confirm"]).Succeeded);
        Assert.Single(parcels.Find(donor).Subplots);
        Assert.Single(parcels.Find(source).Subplots);
    }

    private string CreateConfirmationParcel(ITestPlayer player, out ParcelService parcels, string name = "Confirmation Field", int x = 100)
    {
        parcels = Assert.IsType<ParcelService>(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels);
        string id = RuntimeFixture.Id();
        string uid = player.Player.PlayerUID;
        Good(parcels.RegisterWilderness(id, name, 0,
            [ParcelSubplot.Between(x, 100, x + 1, 101), ParcelSubplot.Between(x + 2, 100, x + 3, 101)],
            "player", uid, uid, "server", RuntimeFixture.Id()));
        return id;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EndSendsOnlyTheSurveyorAValidatedBoxAndClearsItWhenSelectionChanges()
    {
        var surveyor = await World.JoinPlayer("ParcelSurveyor");
        await World.JoinPlayer("ParcelObserver");
        World.Api.Permissions.SetRole(surveyor.Player, "admin");
        var provider = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var parcels = Assert.IsType<ParcelService>(provider.Parcels);
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var hotbar = surveyor.Player.InventoryManager.ActiveHotbarSlot;
        hotbar.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 2);
        hotbar.MarkDirty();

        int x = World.Api.WorldManager.MapSizeX / 2 + 50;
        int z = World.Api.WorldManager.MapSizeZ / 2 + 50;
        using var capture = new HighlightPackets();

        await Say(surveyor, "/parcel claim new \"Survey Field\"", "Temporary parcel");
        Move(surveyor, x + 2, 120, z);
        await Say(surveyor, "/parcel claim start", "Temporary subplot");
        Assert.Empty(capture.Sent);
        Move(surveyor, x, 122, z);
        await Say(surveyor, "/parcel claim end", "Valid temporary boundary");
        AssertBox(Assert.Single(capture.Sent), x, 120, z, x + 3, 124, z + 1);
        Assert.Null(parcels.ReadParcel("Survey Field"));
        await Say(surveyor, "/parcel claim add", "Added");
        Assert.Empty(capture.Sent.Last().Blocks);
        await Say(surveyor, "/parcel claim preview", "/parcel claim confirm");
        await surveyor.Say("/parcel claim confirm");
        var acquired = parcels.Find("Survey Field");
        Assert.Equal(3, acquired.Area);
        Assert.Equal(Assert.Single(acquired.Subplots).Id, acquired.ResolveSubplot("s1").Id);

        await Say(surveyor, "/parcel expand select \"Survey Field\"", "Selected");
        Move(surveyor, x + 3, 120, z);
        await Say(surveyor, "/parcel expand start", "Temporary subplot");
        await Say(surveyor, "/parcel expand end", "Valid expansion rectangle");
        AssertBox(capture.Sent.Last(), x + 3, 120, z, x + 4, 122, z + 1);
        int beforeRejectedEnd = capture.Sent.Count;
        Move(surveyor, x + 1, 120, z);
        await Say(surveyor, "/parcel expand end", "Expansion rejected");
        Assert.Empty(Assert.Single(capture.Sent.Skip(beforeRejectedEnd)).Blocks);
        Move(surveyor, x + 3, 120, z);
        await Say(surveyor, "/parcel expand end", "Valid expansion rectangle");
        AssertBox(capture.Sent.Last(), x + 3, 120, z, x + 4, 122, z + 1);
        await Say(surveyor, "/parcel expand discard", "discarded");
        Assert.Empty(capture.Sent.Last().Blocks);

        await Say(surveyor, "/parcel expand start", "Temporary subplot");
        await Say(surveyor, "/parcel expand end", "Valid expansion rectangle");
        await Say(surveyor, "/parcel claim new \"Another Survey\"", "Temporary parcel");
        Assert.Empty(capture.Sent.Last().Blocks);
        Move(surveyor, x + 12, 120, z);
        await Say(surveyor, "/parcel claim start", "Temporary subplot");
        await Say(surveyor, "/parcel claim end", "Valid temporary boundary");
        AssertBox(capture.Sent.Last(), x + 12, 120, z, x + 13, 122, z + 1);
        await Say(surveyor, "/parcel claim cancel", "cancelled");
        Assert.Empty(capture.Sent.Last().Blocks);
        Assert.Equal(3, parcels.Find("Survey Field").Area);
        Assert.Null(parcels.ReadParcel("Another Survey"));
        Assert.All(capture.Sent, packet => Assert.Equal(surveyor.Player.PlayerUID, packet.PlayerUid));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelMarkerRelocationFollowsCurrentOwnershipAndInvalidatesOldItems()
    {
        var owner = await World.JoinPlayer("MarkerOwner");
        var successor = await World.JoinPlayer("MarkerSuccessor");
        foreach (var player in new[] { owner, successor })
        {
            World.Api.Permissions.SetRole(player.Player, "suplayer");
            World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false);
            World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
            Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        }
        var parcels = Assert.IsType<ParcelService>(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels);
        var world = World.Api.World;
        var blocks = world.BlockAccessor;
        var marker = world.GetBlock(new AssetLocation("schreissimplefactionframework:parcelmarker-ew-free"));
        var rock = world.GetBlock(new AssetLocation("game:rock-granite"));
        Assert.NotNull(marker);
        Assert.NotNull(rock);
        var spawn = owner.Position;
        int x = spawn.X + 6, y = spawn.Y + 4, z = spawn.Z + 6;
        var original = new BlockPos(x, y, z, 0);
        var wrongCorner = new BlockPos(x + 1, y, z, 0);
        var relocated = new BlockPos(x, y + 2, z, 0);
        Move(owner, x - 1, y, z - 2);
        Move(successor, x - 2, y, z - 2);
        await World.Until(() => blocks.GetChunkAtBlockPos(relocated) != null, timeoutTicks: 600);
        string id = Guid.NewGuid().ToString("N");
        var subplot = ParcelSubplot.Between(x, z, x + 2, z + 1);
        var adjacent = ParcelSubplot.Between(x + 3, z, x + 3, z + 1);
        Good(parcels.Register(id, "Old Survey", 0, [subplot, adjacent], owner.Player.PlayerUID));
        TransferTo(owner);

        Assert.StartsWith("parcelmarker-", Place(owner, original, marker, rock).Code.Path);
        Assert.StartsWith("parcelmarker-", Place(owner, wrongCorner, marker, rock).Code.Path);
        using var selection = new MarkerAim();
        MarkerAim.Position = wrongCorner;
        await Say(owner, "/parcel marker link \"Old Survey\" 1 start", "selected subplot corner's X/Z");
        MarkerAim.Position = original;
        await Say(successor, "/parcel marker link \"Old Survey\" 1 start", "ManageParcelMarkers");
        await Say(owner, "/parcel marker link \"Old Survey\" s1 start", "linked and locked");
        Assert.Contains("Locked\nParcel: Old Survey\nSubplot s1", blocks.GetBlock(original).GetPlacedBlockInfo(world, original, owner.Player));
        Assert.Equal(ParcelMarkerStatus.Unlinked, parcels.InspectMarker(wrongCorner).Status);
        Assert.Equal(ParcelMarkerStatus.Locked, ParcelMarkerInspectionServer.Resolve(parcels, world, successor.Player,
            new() { X = x, Y = y, Z = z }).Status);
        Assert.Equal(ParcelMarkerStatus.Unavailable, ParcelMarkerInspectionServer.Resolve(parcels, world, successor.Player,
            new() { X = x + 30, Y = y, Z = z }).Status);
        await Say(successor, "/parcel marker lift", "ManageParcelMarkers");
        await Say(owner, "/parcel marker lift", "Parcel Marker lifted");
        Assert.Equal(0, blocks.GetBlock(original).Id);
        var first = TakeRelocationItem(owner);
        var firstRef = Assert.IsType<ParcelMarkerItem>(ParcelMarkerItem.Read(first));
        Assert.Contains("Awaiting replacement", Tooltip(owner, first));

        await Say(owner, "/parcel marker replace \"Old Survey\" S1 start", "Replacement Parcel Marker issued");
        var replacement = TakeRelocationItem(owner);
        var replacementRef = Assert.IsType<ParcelMarkerItem>(ParcelMarkerItem.Read(replacement));
        Assert.NotEqual(firstRef.Token, replacementRef.Token);
        Assert.Contains("Unlinked", Tooltip(owner, first));
        Assert.Equal(ParcelMarkerStatus.AwaitingReplacement, parcels.InspectMarker(replacementRef).Status);

        string subdivision = await Say(owner, "/parcel subdivide \"Old Survey\" \"New Survey\" s1", "/parcel subdivide confirm");
        await owner.Say($"/parcel subdivide confirm {ConfirmationToken(subdivision, "subdivide")}");
        Assert.Equal("New Survey", parcels.InspectMarker(replacementRef).Name);
        Assert.Equal(subplot.Id, parcels.Find("New Survey").ResolveSubplot("s1").Id);
        Assert.Equal(adjacent.Id, parcels.Find(id).ResolveSubplot("s2").Id);
        await Say(owner, "/parcel marker replace \"Old Survey\" 1 start", "Unknown subplot alias or ID");
        string assembly = await Say(owner, "/parcel assemble \"Old Survey\" \"New Survey\"", "/parcel assemble confirm");
        await owner.Say($"/parcel assemble confirm {ConfirmationToken(assembly, "assemble")}");
        Assert.Equal("Old Survey", parcels.InspectMarker(replacementRef).Name);
        Assert.Equal(3, parcels.InspectMarker(replacementRef).Subplot);
        Assert.Equal(adjacent.Id, parcels.Find(id).ResolveSubplot("s2").Id);
        Assert.Equal(subplot.Id, parcels.Find(id).ResolveSubplot("s3").Id);
        TransferTo(successor);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var denied = Assert.Throws<InvalidOperationException>(() => parcels.PrepareMarkerPlacement(
            new Caller { Player = owner.Player, Type = EnumCallerType.Player }, replacementRef, relocated));
        Assert.Contains("ManageParcelMarkers", denied.Message);
        var otherX = new BlockPos(x + 2, y + 2, z, 0);
        Assert.Equal(0, Place(successor, otherX, replacement.Clone(), rock).Id);
        Assert.StartsWith("parcelmarker-", Place(successor, relocated, replacement.Clone(), rock).Code.Path);
        var linked = parcels.Find(id).Subplots.Single(plot => plot.Id == subplot.Id).StartMarker;
        Assert.Equal(new ParcelMarkerCorner(x, y + 2, z), linked);
        Assert.Equal(ParcelMarkerStatus.Unlinked, parcels.InspectMarker(replacementRef).Status);
        Assert.Equal(8, parcels.Find(id).Area);
        Assert.Contains("Subplot s3", blocks.GetBlock(relocated).GetPlacedBlockInfo(world, relocated, successor.Player));
        Assert.StartsWith("parcelmarker-", Break(successor, relocated).Code.Path);
        var duplicate = new BlockPos(x + 1, y + 2, z, 0);
        Assert.StartsWith("parcelmarker-", Place(successor, duplicate, replacement.Clone(), rock).Code.Path);
        Assert.Equal(0, Break(successor, duplicate).Id);

        blocks.SetBlock(0, relocated);
        await Say(successor, $"/parcel marker replace \"Old Survey\" {subplot.Id} start", "Replacement Parcel Marker issued");
        var recovered = TakeRelocationItem(successor);
        Assert.Contains("Awaiting replacement", Tooltip(successor, recovered));
        string release = await Say(successor, "/parcel releaseall \"Old Survey\"", "/parcel releaseall confirm");
        await Say(successor, $"/parcel releaseall confirm {ConfirmationToken(release, "releaseall")}", "returned to wilderness");
        Assert.Contains("Unlinked", Tooltip(successor, recovered));

        void TransferTo(ITestPlayer recipient)
        {
            string uid = recipient.Player.PlayerUID;
            var transfer = parcels.PreviewTaxTransfer(id, "player", uid);
            Good(parcels.TransferOwnership(id, ParcelService.Fingerprint(parcels.Find(id)), "player", uid, uid,
                owner.Player.PlayerUID, transfer.Stamp));
        }

        string Tooltip(ITestPlayer player, ItemStack stack)
        {
            var slot = player.Player.InventoryManager.ActiveHotbarSlot;
            slot.Itemstack = stack;
            var text = new System.Text.StringBuilder();
            marker.GetHeldItemInfo(slot, text, world, false);
            slot.Itemstack = null;
            return text.ToString();
        }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LegacySubplotAliasesSaveAndRetiredNumbersNeverPointToOtherLand()
    {
        var owner = await World.JoinPlayer("AliasOwner");
        World.Api.Permissions.SetRole(owner.Player, "suplayer");
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var parcels = Assert.IsType<ParcelService>(mod.Parcels);
        string id = Guid.NewGuid().ToString("N");
        string uid = owner.Player.PlayerUID;
        int x = World.Api.WorldManager.MapSizeX / 2 + 70;
        int z = World.Api.WorldManager.MapSizeZ / 2 + 73;
        var first = ParcelSubplot.Between(x, z, x, z);
        var second = ParcelSubplot.Between(x + 1, z, x + 1, z);
        var third = ParcelSubplot.Between(x + 2, z, x + 2, z);
        Good(parcels.Register(id, "Alias Field", 0, [first, second, third], uid));
        var transfer = parcels.PreviewTaxTransfer(id, "player", uid);
        Good(parcels.TransferOwnership(id, ParcelService.Fingerprint(parcels.Find(id)), "player", uid, uid, uid, transfer.Stamp));
        var fingerprint = ParcelService.Fingerprint(parcels.Find(id));

        var save = World.Api.WorldManager.SaveGame;
        var legacy = JsonNode.Parse(save.GetData(ParcelService.DataKey))!;
        var legacyParcel = Assert.IsType<JsonObject>(Assert.Single(legacy["Parcels"]!.AsArray()));
        Assert.True(legacyParcel.Remove("SubplotAliases"));
        save.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(legacy));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        Assert.Equal(fingerprint, ParcelService.Fingerprint(parcels.Find(id)));
        var backfilled = JsonSerializer.Deserialize<ParcelWorldData>(save.GetData(ParcelService.DataKey))!;
        Assert.Equal(second.Id, Assert.Single(backfilled.Parcels).ResolveSubplot("s2").Id);
        await Say(owner, "/parcel info \"Alias Field\"", $"s3 (ID={third.Id})");

        await Say(owner, $"/parcel subdivide \"Alias Field\" \"Rejected Split\" s2,{second.Id}", "Select unique whole subplots");
        string release = await Say(owner, "/parcel release \"Alias Field\" s3", $"Whole subplot: s3 (ID={third.Id})");
        await Say(owner, $"/parcel release confirm {ConfirmationToken(release, "release")}", "released one subplot");
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        await Say(owner, "/parcel release \"Alias Field\" s3", "Unknown subplot alias or ID");
        var newPlot = ParcelSubplot.Between(x + 2, z, x + 2, z);
        Good(parcels.AddSubplot(id, newPlot, uid));
        await Say(owner, "/parcel info \"Alias Field\"", $"s4 (ID={newPlot.Id})");
        parcels.Save();
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var after = parcels.Find(id);
        Assert.Equal(first.Id, after.ResolveSubplot("s1").Id);
        Assert.Equal(second.Id, after.ResolveSubplot("s2").Id);
        Assert.Equal(newPlot.Id, after.ResolveSubplot("S4").Id);
        Assert.Throws<InvalidOperationException>(() => after.ResolveSubplot("s3"));
        Assert.Throws<InvalidOperationException>(() => after.ResolveSubplot("3", allowBareNumber: true));
        Assert.Equal(second.Id, after.ResolveSubplot("2", allowBareNumber: true).Id);
        Assert.Equal(second.Id, after.ResolveSubplot(second.Id).Id);
        await Say(owner, $"/parcel release \"Alias Field\" {newPlot.Id}", $"Whole subplot: s4 (ID={newPlot.Id})");
    }

    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    private static ItemStack TakeRelocationItem(ITestPlayer player)
    {
        var hotbar = player.Player.InventoryManager.GetHotbarInventory();
        var slot = Assert.Single(hotbar, slot => ParcelMarkerItem.Read(slot.Itemstack) != null);
        var stack = Assert.IsType<ItemStack>(slot.Itemstack);
        slot.Itemstack = null;
        slot.MarkDirty();
        return stack;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RegisteredBoundariesToggleForTheViewerAndFollowCurrentGeometry()
    {
        var viewer = await World.JoinPlayer("BoundaryViewer");
        var other = await World.JoinPlayer("OtherSurveyor");
        var provider = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var parcels = Assert.IsType<ParcelService>(provider.Parcels);
        int x = World.Api.WorldManager.MapSizeX / 2 + 50;
        int z = World.Api.WorldManager.MapSizeZ / 2 + 50;
        string north = Guid.NewGuid().ToString("N");
        string south = Guid.NewGuid().ToString("N");
        string actor = other.Player.PlayerUID;
        var first = ParcelSubplot.Between(x, z, x + 1, z);
        var second = ParcelSubplot.Between(x + 1, z + 1, x + 1, z + 2);
        Assert.True(parcels.Register(north, "North Field", 0, [first, second], actor).Succeeded);
        Assert.True(parcels.Register(south, "South Field", 0, [ParcelSubplot.Between(x, z + 10, x, z + 10)], actor).Succeeded);
        Assert.True(parcels.Create("Empty Draft", 0, actor, out _).Succeeded);
        using var capture = new HighlightPackets();
        Move(viewer, x - 1, 120, z);
        await Say(viewer, "/parcel bounds", "No registered parcel at this location");
        await Say(viewer, "/parcel bounds \"Empty Draft\"", "has no registered boundaries");
        Assert.Empty(capture.Sent);

        await Say(viewer, "/parcel bounds \"North Field\"", "Showing boundaries for");
        var packet = Assert.Single(capture.Sent);
        Assert.Equal(ParcelBoundaryHighlight.RegisteredSlot, packet.Slot);
        Assert.Equal(EnumHighlightShape.Cubes, packet.Shape);
        Assert.Equal(EnumHighlightBlocksMode.Absolute, packet.Mode);
        Assert.Collection(packet.Blocks,
            pos => AssertPosition(pos, x, 120, z), pos => AssertPosition(pos, x + 2, 122, z + 1),
            pos => AssertPosition(pos, x + 1, 120, z + 1), pos => AssertPosition(pos, x + 2, 122, z + 3));

        Assert.True(parcels.AddSubplot(north, ParcelSubplot.Between(x + 2, z + 1, x + 2, z + 1), actor).Succeeded);
        Move(viewer, x, 124, z);
        parcels.RefreshBoundaryHighlights();
        packet = capture.Sent.Last();
        Assert.Equal(6, packet.Blocks.Length);
        AssertPosition(packet.Blocks[4], x + 2, 124, z + 1);
        AssertPosition(packet.Blocks[5], x + 3, 126, z + 2);

        await Say(viewer, "/parcel claim new \"Another Parcel\"", "Temporary parcel");
        Move(viewer, x + 8, 124, z);
        await Say(viewer, "/parcel claim start", "Temporary subplot");
        await Say(viewer, "/parcel claim end", "Valid temporary boundary");
        Assert.Equal(ParcelBoundaryHighlight.Slot, capture.Sent.Last().Slot);
        await Say(viewer, "/parcel claim cancel", "cancelled");
        Assert.Equal(ParcelBoundaryHighlight.Slot, capture.Sent.Last().Slot);
        Assert.Empty(capture.Sent.Last().Blocks);
        Assert.DoesNotContain(capture.Sent, sent => sent.Slot == ParcelBoundaryHighlight.RegisteredSlot && sent.Blocks.Length == 0);

        await Say(viewer, $"/parcel bounds {south}", "Showing boundaries for");
        packet = capture.Sent.Last();
        Assert.Equal(ParcelBoundaryHighlight.RegisteredSlot, packet.Slot);
        Assert.Collection(packet.Blocks,
            pos => AssertPosition(pos, x, 124, z + 10), pos => AssertPosition(pos, x + 1, 126, z + 11));
        await Say(viewer, "/parcel bounds \"South Field\"", "Parcel boundaries hidden");
        Assert.Empty(capture.Sent.Last().Blocks);
        Move(viewer, x, 124, z);
        await Say(viewer, "/parcel bounds", "Showing boundaries for");
        Assert.Equal(6, capture.Sent.Last().Blocks.Length);
        Move(viewer, x - 1, 124, z);
        await Say(viewer, "/parcel bounds", "Parcel boundaries hidden");
        Assert.Empty(capture.Sent.Last().Blocks);
        Assert.All(capture.Sent, sent => Assert.Equal(viewer.Player.PlayerUID, sent.PlayerUid));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelMarkersAndNativeFencesSurveyThroughNormalPlacement()
    {
        var surveyor = await World.JoinPlayer("FenceSurveyor");
        World.Api.Permissions.SetRole(surveyor.Player, "admin");
        var provider = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var parcels = Assert.IsType<ParcelService>(provider.Parcels);
        var blocks = World.Api.World.BlockAccessor;
        var fence = World.Api.World.GetBlock(new AssetLocation("game:woodenfence-oak-ew-free"));
        var marker = World.Api.World.GetBlock(new AssetLocation("schreissimplefactionframework:parcelmarker-ew-free"));
        var rock = World.Api.World.GetBlock(new AssetLocation("game:rock-granite"));
        Assert.NotNull(fence);
        Assert.NotNull(marker);
        Assert.NotNull(rock);
        foreach (string type in new[] { "empty", "n", "e", "s", "w", "ne", "ns", "nw", "es", "ew", "sw", "nes", "new", "nsw", "esw", "nesw" })
        {
            var variant = World.Api.World.GetBlock(new AssetLocation($"schreissimplefactionframework:parcelmarker-{type}-free"));
            var native = World.Api.World.GetBlock(new AssetLocation($"game:woodenfence-oak-{type}-free"));
            Assert.NotNull(variant);
            Assert.NotNull(native);
            Assert.Equal(native.Shape.Base, variant.Shape.Base);
            Assert.Equal(native.Shape.rotateY, variant.Shape.rotateY);
            Assert.Equal(native.CollisionBoxes.Select(Box), variant.CollisionBoxes.Select(Box));
            Assert.Equal(native.SelectionBoxes.Select(Box), variant.SelectionBoxes.Select(Box));
        }
        var spawn = surveyor.Position;
        int x = spawn.X + 6, y = spawn.Y + 4, z = spawn.Z + 6;
        var first = new BlockPos(x, y, z, 0);
        var end = new BlockPos(x + 2, y, z, 0);
        Move(surveyor, x - 1, y, z - 2);
        await World.Until(() => blocks.GetChunkAtBlockPos(end) != null, timeoutTicks: 600);
        using var capture = new HighlightPackets();

        await Say(surveyor, "/parcel claim new \"Fence Field\"", "Temporary parcel");
        var nativeNeighbour = new BlockPos(x - 1, y, z, 0);
        Assert.StartsWith("woodenfence-", Place(surveyor, nativeNeighbour, fence, rock).Code.Path);
        await Say(surveyor, "/parcel claim mark", "Fence surveying armed");
        var occupied = new BlockPos(x, y, z - 1, 0);
        Assert.Equal(rock.Id, Place(surveyor, occupied, rock, rock).Id);
        Assert.Equal(rock.Id, Place(surveyor, occupied, fence, rock).Id);
        var connectedMarker = Place(surveyor, first, marker, rock);
        Assert.StartsWith("parcelmarker-", connectedMarker.Code.Path);
        Assert.Contains('w', connectedMarker.Variant["type"]);
        Assert.Contains('e', blocks.GetBlock(nativeNeighbour).Variant["type"]);
        Assert.Equal(marker.Code, Assert.Single(connectedMarker.GetDrops(World.Api.World, first, surveyor.Player)).Block.Code);
        Assert.Equal(marker.Code, connectedMarker.OnPickBlock(World.Api.World, first).Block.Code);
        Assert.Empty(capture.Sent);
        Assert.StartsWith("woodenfence-", Place(surveyor, end, fence, rock).Code.Path);
        AssertBox(Assert.Single(capture.Sent), x, y, z, x + 3, y + 2, z + 1);
        Assert.StartsWith("woodenfence-", Place(surveyor, new(x + 2, y, z + 1, 0), fence, rock).Code.Path);
        Assert.Single(capture.Sent);
        Assert.Null(parcels.ReadParcel("Fence Field"));

        Assert.Equal(0, Break(surveyor, first).Id);
        await Say(surveyor, "/parcel claim add", "surveyed Parcel Marker is missing");
        Assert.StartsWith("parcelmarker-", Place(surveyor, first, marker, rock).Code.Path);
        await Say(surveyor, "/parcel claim add", "total 3 square blocks");
        GiveGears(surveyor);
        await Say(surveyor, "/parcel claim preview", "/parcel claim confirm");
        await surveyor.Say("/parcel claim confirm");
        var claimed = parcels.Find("Fence Field");
        Assert.Equal(3, claimed.Area);
        var original = Assert.Single(claimed.Subplots);
        Assert.Equal(new ParcelMarkerCorner(x, y, z), original.StartMarker);
        Assert.Null(original.EndMarker);
        Assert.True(parcels.IsSurveyMarkerLocked(first));
        Assert.False(parcels.IsSurveyMarkerLocked(new(x, y + 1, z, 0)));
        await Say(surveyor, "/parcel info \"Fence Field\"", "Start marker:");
        Assert.StartsWith("parcelmarker-", Break(surveyor, first).Code.Path);
        blocks.GetBlock(first).OnBlockExploded(World.Api.World, first, first, default, surveyor.Player.PlayerUID);
        Assert.StartsWith("parcelmarker-", blocks.GetBlock(first).Code.Path);
        Assert.StartsWith("woodenfence-", blocks.GetBlock(end).Code.Path);

        await Say(surveyor, "/parcel expand select \"Fence Field\"", "Selected");
        await Say(surveyor, "/parcel expand mark", "Fence surveying armed");
        var expansionStart = new BlockPos(x + 3, y, z, 0);
        var expansionEnd = new BlockPos(x + 4, y, z, 0);
        Assert.StartsWith("parcelmarker-", Place(surveyor, expansionStart, marker, rock).Code.Path);
        int beforeInvalid = capture.Sent.Count;
        Assert.StartsWith("woodenfence-", Place(surveyor, new(x + 1, y, z, 0), fence, rock).Code.Path);
        Assert.Equal(beforeInvalid, capture.Sent.Count);
        Assert.StartsWith("parcelmarker-", Place(surveyor, expansionEnd, marker, rock).Code.Path);
        AssertBox(Assert.Single(capture.Sent.Skip(beforeInvalid)), x + 3, y, z, x + 5, y + 2, z + 1);
        Assert.Equal(3, parcels.Find("Fence Field").Area);
        await Say(surveyor, "/parcel expand add", "2 new square blocks");
        GiveGears(surveyor);
        await Say(surveyor, "/parcel expand preview", "/parcel expand confirm");
        await surveyor.Say("/parcel expand confirm");
        parcels.Load();
        var expanded = parcels.Find("Fence Field");
        Assert.Equal(5, expanded.Area);
        var added = expanded.Subplots.Single(plot => plot.Id != original.Id);
        Assert.Equal(original.Id, expanded.ResolveSubplot("s1").Id);
        Assert.Equal(added.Id, expanded.ResolveSubplot("s2").Id);
        Assert.Equal(new ParcelMarkerCorner(x + 3, y, z), added.StartMarker);
        Assert.Equal(new ParcelMarkerCorner(x + 4, y, z), added.EndMarker);
        Assert.StartsWith("parcelmarker-", Break(surveyor, first).Code.Path);
        Assert.StartsWith("parcelmarker-", Break(surveyor, expansionStart).Code.Path);
        Assert.StartsWith("parcelmarker-", Break(surveyor, expansionEnd).Code.Path);

        string release = await Say(surveyor, $"/parcel release \"Fence Field\" {added.Id}", "/parcel release confirm");
        Assert.StartsWith("parcelmarker-", Break(surveyor, expansionEnd).Code.Path);
        await Say(surveyor, $"/parcel release confirm {ConfirmationToken(release, "release")}", "released one subplot");
        Assert.StartsWith("parcelmarker-", Break(surveyor, first).Code.Path);
        Assert.Equal(0, Break(surveyor, expansionStart).Id);
        Assert.Equal(0, Break(surveyor, expansionEnd).Id);

        string releaseAll = await Say(surveyor, "/parcel releaseall \"Fence Field\"", "/parcel releaseall confirm");
        await Say(surveyor, $"/parcel releaseall confirm {ConfirmationToken(releaseAll, "releaseall")}", "returned to wilderness");
        Assert.Equal(0, Break(surveyor, first).Id);

        await Say(surveyor, "/parcel claim new \"Unused Survey\"", "Temporary parcel");
        await Say(surveyor, "/parcel claim mark", "Fence surveying armed");
        await Say(surveyor, "/parcel claim mark", "Fence surveying turned off");
        Assert.StartsWith("woodenfence-", Place(surveyor, new(x + 4, y, z - 2, 0), fence, rock).Code.Path);
        await Say(surveyor, "/parcel claim end", "Use /parcel claim start first");
    }

    private static string ConfirmationToken(string reply, string action)
    {
        var match = System.Text.RegularExpressions.Regex.Match(reply, $@"/parcel {action} confirm ([a-z0-9]+)");
        Assert.True(match.Success, reply);
        return match.Groups[1].Value;
    }

    private static (float, float, float, float, float, float) Box(Cuboidf box)
        => (box.X1, box.Y1, box.Z1, box.X2, box.Y2, box.Z2);

    private void GiveGears(ITestPlayer player)
    {
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 2);
        slot.MarkDirty();
    }

    private Block Place(ITestPlayer player, BlockPos position, Block block, Block support)
        => Place(player, position, new ItemStack(block, 2), support);

    private Block Place(ITestPlayer player, BlockPos position, ItemStack stack, Block support)
    {
        World.Api.World.BlockAccessor.SetBlock(support.Id, position.DownCopy());
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = stack;
        slot.MarkDirty();
        return ModifyBlock(player, position, stack.Block.Id, mode: 1);
    }

    private Block Break(ITestPlayer player, BlockPos position)
    {
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = null;
        slot.MarkDirty();
        return ModifyBlock(player, position, World.Api.World.BlockAccessor.GetBlock(position).Id, mode: 0);
    }

    private Block ModifyBlock(ITestPlayer player, BlockPos position, int blockId, int mode)
    {
        var server = (ServerMain)World.Api.World;
        var systems = (ServerSystem[])AccessTools.Field(typeof(ServerMain), "Systems").GetValue(server)!;
        var handler = AccessTools.Method(typeof(ServerSystemBlockSimulation), "HandleBlockPlaceOrBreak");
        handler.Invoke(systems.OfType<ServerSystemBlockSimulation>().Single(), [new Packet_Client
        {
            BlockPlaceOrBreak = new() { X = position.X, Y = position.InternalY, Z = position.Z,
                BlockType = blockId, Mode = mode, OnBlockFace = BlockFacing.UP.Index, DidOffset = mode }
        }, server.GetClientByUID(player.Player.PlayerUID)]);
        return server.BlockAccessor.GetBlock(position);
    }

    private static void Move(ITestPlayer player, int x, int y, int z)
    {
        var pos = player.Player.Entity.Pos;
        pos.X = x + .5;
        pos.Y = y + .5;
        pos.Z = z + .5;
    }

    private static void AssertBox(Highlight packet, int x1, int y1, int z1, int x2, int y2, int z2)
    {
        Assert.Equal(EnumHighlightBlocksMode.Absolute, packet.Mode);
        Assert.Equal(EnumHighlightShape.Cube, packet.Shape);
        Assert.Collection(packet.Blocks,
            pos => AssertPosition(pos, x1, y1, z1), pos => AssertPosition(pos, x2, y2, z2));
    }

    private static void AssertPosition(BlockPos pos, int x, int y, int z)
        => Assert.Equal((x, y, z, 0), (pos.X, pos.Y, pos.Z, pos.dimension));

    private sealed record Highlight(string PlayerUid, int Slot, EnumHighlightBlocksMode Mode, EnumHighlightShape Shape, BlockPos[] Blocks);

    private sealed class MarkerAim : IDisposable
    {
        internal static BlockPos? Position;
        private readonly Harmony harmony = new("ssff.tests.parcel-marker-aim");
        internal MarkerAim() => harmony.Patch(AccessTools.PropertyGetter(typeof(ServerPlayer), "CurrentBlockSelection"),
            postfix: new HarmonyMethod(typeof(MarkerAim), nameof(Read)));
        public static void Read(ref BlockSelection __result)
        {
            if (Position != null) __result = new() { Position = Position };
        }
        public void Dispose()
        {
            Position = null;
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private sealed class HighlightPackets : IDisposable
    {
        private static HighlightPackets? active;
        private readonly Harmony harmony = new("ssff.tests.parcel-boundary-highlight");
        internal readonly List<Highlight> Sent = [];

        internal HighlightPackets()
        {
            var send = AccessTools.Method(typeof(ServerMain), nameof(ServerMain.SendPacket), [typeof(IServerPlayer), typeof(Packet_Server)]);
            harmony.Patch(send, postfix: new HarmonyMethod(typeof(HighlightPackets), nameof(Capture)));
            active = this;
        }

        public static void Capture(IServerPlayer __0, Packet_Server __1)
        {
            if (__1.HighlightBlocks is { Slotid: ParcelBoundaryHighlight.Slot or ParcelBoundaryHighlight.RegisteredSlot } packet)
                active?.Sent.Add(new(__0.PlayerUID, packet.Slotid, (EnumHighlightBlocksMode)packet.Mode, (EnumHighlightShape)packet.Shape,
                    BlockTypeNet.UnpackBlockPositions(packet.Blocks)));
        }

        public void Dispose()
        {
            active = null;
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
