using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class OfferAliasScenarios : AtlasScenarioBase
{
    private FactionService OpenFactions()
    {
        var api = World.Api;
        Good(ConfigurationInitialization.Initialize(api));
        var types = new FactionTypeService(api, new FactionRequirementService(api));
        Assert.True(types.Load());
        var factions = new FactionService(api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        return factions;
    }

    private static string Good(FactionOperationResult result)
    {
        Assert.True(result.Succeeded, result.Message);
        return result.Message;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task GiftAliasSupportsReviewAndActionsButRejectsRetiredOffers()
    {
        var api = World.Api;
        var factions = OpenFactions();
        var parcels = new ParcelService(api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var giver = RuntimeFixture.As(await World.JoinPlayer("GiftAliasGiver"));
        var recipient = RuntimeFixture.As(await World.JoinPlayer("GiftAliasTarget"));
        var outsider = RuntimeFixture.As(await World.JoinPlayer("GiftAliasOther"));
        string parcel = RuntimeFixture.Id();
        string owner = giver.Player!.PlayerUID;
        Good(parcels.RegisterWilderness(parcel, "Alias Grove", 0, [ParcelSubplot.Between(180, 180, 181, 181)],
            "player", owner, owner, "server", RuntimeFixture.Id()));

        var utc = DateTimeOffset.UtcNow;
        using var gifts = new ParcelGiftService(api, parcels, factions, () => utc);
        (string Id, string Alias) Create()
        {
            var lines = Good(gifts.Handle(giver, [parcel, "player", recipient.Player!.PlayerName])).Split('\n');
            const string idLabel = "Gift offer ID: ", aliasLabel = "Gift offer alias: ";
            string id = Assert.Single(lines, line => line.StartsWith(idLabel, StringComparison.Ordinal))[idLabel.Length..];
            string alias = Assert.Single(lines, line => line.StartsWith(aliasLabel, StringComparison.Ordinal))[aliasLabel.Length..];
            Assert.Equal(RecordAlias.Format(RecordAlias.Gift, id), alias);
            return (id, alias);
        }

        var expired = Create();
        string list = Good(gifts.Handle(recipient, ["list"]));
        Assert.Contains(expired.Id, list);
        Assert.Contains(expired.Alias, list);
        Assert.Contains(expired.Id, Good(gifts.Handle(recipient, ["info", expired.Alias.ToUpperInvariant()])));
        Assert.Contains(expired.Alias, Good(gifts.Handle(recipient, ["info", expired.Id])));
        Assert.False(gifts.Handle(outsider, ["accept", expired.Alias]).Succeeded);
        utc += ParcelGiftService.OfferLifetime;
        foreach (string action in new[] { "info", "accept", "decline", "cancel" })
            Assert.Contains("expired", gifts.Handle(action == "cancel" ? giver : recipient, [action, expired.Alias]).Message);
        Assert.False(gifts.Handle(recipient, ["accept", expired.Id]).Succeeded);

        var replaced = Create();
        var replacement = Create();
        Assert.False(gifts.Handle(recipient, ["accept", replaced.Alias]).Succeeded);
        Good(gifts.Handle(recipient, ["decline", replacement.Alias]));
        Assert.False(gifts.Handle(recipient, ["accept", replacement.Alias]).Succeeded);
        var cancelled = Create();
        Good(gifts.Handle(giver, ["cancel", cancelled.Alias]));
        Assert.False(gifts.Handle(recipient, ["accept", cancelled.Alias]).Succeeded);
        Assert.Equal(owner, parcels.Find(parcel).OwnerId);

        var accepted = Create();
        Good(gifts.Handle(recipient, ["accept", accepted.Alias]));
        var record = parcels.Find(parcel);
        Assert.Equal(recipient.Player!.PlayerUID, record.OwnerId);
        Assert.Equal(accepted.Id, record.OwnershipHistory.Last().Gift!.OfferId);
        Assert.False(gifts.Handle(recipient, ["accept", accepted.Alias]).Succeeded);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ProposalAliasUsesExactConsentAndCannotSelectAReplacementAfterExpiry()
    {
        var factions = OpenFactions();
        var sender = RuntimeFixture.As(await World.JoinPlayer("ProposalAlpha"));
        var recipient = RuntimeFixture.As(await World.JoinPlayer("ProposalBeta"));
        const string first = "Alias Harbor", second = "Alias Coast";
        string firstId = RuntimeFixture.Id(), secondId = RuntimeFixture.Id();
        Good(factions.AddFaction(new() { Id = firstId, Name = first, TypeId = "settlement", LeaderUid = sender.Player!.PlayerUID, MemberUids = [sender.Player.PlayerUID] }));
        Good(factions.AddFaction(new() { Id = secondId, Name = second, TypeId = "settlement", LeaderUid = recipient.Player!.PlayerUID, MemberUids = [recipient.Player.PlayerUID] }));

        (string Id, string Alias) Propose(string kind)
        {
            string reply = Good(factions.DiplomacyCommand(sender, first, [kind, "propose", second]));
            string id = factions.InfluenceSnapshot().Diplomacy.Proposals.Last().Id;
            string alias = RecordAlias.Format(RecordAlias.DiplomaticProposal, id);
            Assert.Contains(id, reply);
            Assert.Contains(alias, reply);
            return (id, alias);
        }

        void EditSavedProposal(Action<DiplomaticProposal> edit)
        {
            var world = factions.InfluenceSnapshot();
            edit(world.Diplomacy.Proposals.Last());
            World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey, JsonSerializer.SerializeToUtf8Bytes(world));
            factions.Load();
            Assert.True(factions.IsLoaded, factions.LoadError);
        }

        var expired = Propose("alliance");
        Assert.Contains(expired.Alias, Good(factions.DiplomacyCommand(recipient, second, ["proposals"])));
        EditSavedProposal(p => { p.CreatedUtc -= 604801; p.ExpiresUtc -= 604801; });
        Assert.DoesNotContain(expired.Alias, Good(factions.DiplomacyCommand(recipient, second, ["proposals"])));
        Assert.False(factions.DiplomacyCommand(recipient, second, ["alliance", "accept", expired.Alias]).Succeeded);
        Assert.False(factions.DiplomacyCommand(recipient, second, ["reject", expired.Alias]).Succeeded);
        Assert.False(factions.DiplomacyCommand(sender, first, ["withdraw", expired.Alias]).Succeeded);
        Assert.False(factions.DiplomacyCommand(recipient, second, ["alliance", "accept", expired.Id]).Succeeded);

        var withdrawn = Propose("alliance");
        Assert.False(factions.DiplomacyCommand(recipient, second, ["alliance", "accept", expired.Alias]).Succeeded);
        Good(factions.DiplomacyCommand(sender, first, ["withdraw", withdrawn.Alias]));
        var rejected = Propose("alliance");
        Good(factions.DiplomacyCommand(recipient, second, ["reject", rejected.Alias]));
        var alliance = Propose("alliance");
        Assert.False(factions.DiplomacyCommand(sender, first, ["alliance", "accept", alliance.Alias]).Succeeded);
        Assert.False(factions.DiplomacyCommand(recipient, second, ["peace", "accept", alliance.Alias]).Succeeded);
        Good(factions.DiplomacyCommand(recipient, second, ["alliance", "accept", alliance.Alias]));
        Assert.Equal(DiplomaticStatus.Allied, factions.DiplomacyBetween(firstId, secondId));

        Good(factions.DiplomacyCommand(sender, first, ["hostility", second]));
        var peace = Propose("peace");
        string collision = expired.Id[..12] + peace.Id[12..];
        EditSavedProposal(p => p.Id = collision);
        Assert.Contains("ambiguous", factions.DiplomacyCommand(recipient, second, ["peace", "accept", expired.Alias]).Message);
        Assert.Equal(DiplomaticStatus.Hostile, factions.DiplomacyBetween(firstId, secondId));
        Good(factions.DiplomacyCommand(recipient, second, ["peace", "accept", collision]));
        Assert.Equal(DiplomaticStatus.Neutral, factions.DiplomacyBetween(firstId, secondId));

        Good(factions.DiplomacyCommand(sender, first, ["hostility", second]));
        var newPeace = Propose("peace");
        Good(factions.DiplomacyCommand(recipient, second, ["peace", "accept", newPeace.Alias]));
        Assert.Equal(DiplomaticStatus.Neutral, factions.DiplomacyBetween(firstId, secondId));
    }
}
