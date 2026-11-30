using System.Text.Json;
using Atlas.Api;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

// The same layout seeds, ownership distribution and denominations as StressProfilingScenarios.
internal sealed class EconomyBenchmarkFixture(ICoreServerAPI api, IReadOnlyList<string> playerIds, int layout, int profile)
{
    internal static DateTimeOffset HistoryUtc { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    internal const long QuantityPerCoin = 100_000;
    private readonly Random random = new(220711 + layout);
    private int id;
    internal string NextId() => (++id).ToString("x32");

    internal static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
    internal static (string Kind, string Id) Owner(Party party) =>
        (party.Kind.ToString().ToLowerInvariant(), party.Id);
    internal static Party Player(ITestPlayer player) => new(PartyKind.Player, player.Player.PlayerUID);
    internal static void Ordinary(ITestPlayer player, ICoreServerAPI api)
    {
        api.Permissions.SetRole(player.Player, "suplayer");
        api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false);
        api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
    }

    internal FactionConfig Types()
    {
        var config = new FactionConfig { SchemaVersion = 2 };
        foreach (string type in new[] { "root", "middle", "leaf", "independent", "association" })
        {
            config.Types[type] = new()
            {
                DisplayName = type, MaxMembers = 128, Category = type == "association" ? FactionCategory.Association : FactionCategory.Residence,
                AllowedParentTypeIds = type == "middle" ? ["root"] : type == "leaf" ? ["middle"] : [],
                Influence = new() { Reach = 192, MaximumOwned = 6, Founding = [], Relocation = [], Upkeep = new(PrimaryTag, 5, new(1, 1)) }
            };
        }
        return config;
    }

    internal string PrimaryTag => profile == 2 ? "coins" : "single";
    internal CurrencyCatalogue Catalogue()
    {
        string[] codes = ["gear-rusty", "gear-temporal", "ingot-copper", "ingot-tin", "ingot-iron", "ingot-gold",
            "ingot-silver", "ingot-lead", "ingot-zinc", "ingot-bismuth"];
        int code = 0;
        var catalogue = new CurrencyCatalogue { SchemaVersion = 2 };
        void Add(string tag, long[] values, string[] names)
        {
            var definition = new CurrencyDefinition { DisplayName = tag, BaseUnitName = "unit", BaseUnitPluralName = "units",
                Enabled = true, NextItemIndex = values.Length + 1 };
            for (int i = 0; i < values.Length; i++)
                definition.Items.Add(new() { Id = (i + 1).ToString(), DisplayName = names[i], PluralDisplayName = names[i] + "s",
                    ItemCode = "game:" + codes[code++], BaseUnits = values[i] });
            catalogue.Currencies.Add(tag, definition);
        }
        if (profile is 1 or 3) Add("single", [1], ["Gear"]);
        if (profile is 2 or 3) Add("coins", [1, 8, 32], ["Copper", "Silver", "Gold"]);
        if (profile == 3) Add("dollars", [1, 5, 10, 25, 100, 200], ["Penny", "Nickel", "Dime", "Quarter", "Loonie", "Toonie"]);
        return catalogue;
    }

    internal FactionWorldData Factions(FactionTypeService types, double day)
    {
        var world = new FactionWorldData { SchemaVersion = 9 };
        FactionRecord Add(string type, FactionRecord? parent = null)
        {
            int index = world.Factions.Count;
            string uid = playerIds[index];
            var faction = new FactionRecord { Id = NextId(), Name = $"Profile Faction {index:00}", TypeId = type, LeaderUid = uid,
                ParentResidenceId = parent?.Id, MemberUids = [uid], Age = new() { SinceGameDays = 0, Source = "founded" } };
            world.Factions.Add(faction);
            return faction;
        }
        if (layout == 2)
        {
            for (int i = 0; i < 8; i++) Add("independent");
            for (int i = 0; i < 16; i++) Add("association");
        }
        else
        {
            int roots = layout == 1 ? 3 : 1, children = layout == 1 ? 3 : 4;
            for (int i = 0; i < roots; i++)
            {
                var root = Add("root");
                for (int j = 0; j < children; j++)
                {
                    var middle = Add("middle", root);
                    for (int k = 0; k < children; k++) Add("leaf", middle);
                }
            }
            if (layout == 1)
                for (int i = 0; i < 4; i++) Add("association");
        }

        var residences = world.Factions.Where(f => f.TypeId != "association").ToArray();
        var leaves = residences.Where(f => !residences.Any(child => child.ParentResidenceId == f.Id)).ToArray();
        var byId = world.Factions.ToDictionary(f => f.Id);
        void Join(FactionRecord faction, string uid)
        {
            if (!faction.MemberUids.Contains(uid)) faction.MemberUids.Add(uid);
        }
        for (int i = 0; i < playerIds.Count; i++)
        {
            string uid = playerIds[i];
            Join(residences.FirstOrDefault(f => f.LeaderUid == uid) ?? leaves[i % leaves.Length], uid);
        }
        foreach (var faction in residences.Where(f => f.ParentResidenceId != null))
            Join(byId[faction.ParentResidenceId!], faction.LeaderUid);
        foreach (var faction in world.Factions.Where(f => f.TypeId == "association"))
        {
            faction.AffiliatedResidenceIds = residences.OrderBy(_ => random.Next())
                .Take(random.Next(1, Math.Min(5, residences.Length) + 1)).Select(f => f.Id).ToList();
            foreach (string uid in playerIds.Where(_ => random.NextDouble() < 0.24)) Join(faction, uid);
        }

        int originX = api.WorldManager.MapSizeX / 2, originZ = api.WorldManager.MapSizeZ / 2;
        for (int n = 0; n < world.Factions.Count; n++)
        {
            var faction = world.Factions[n];
            faction.RankData = FactionRankData.Create(faction, true);
            faction.RankData.EntryRankId = "member";
            foreach (string uid in faction.MemberUids) faction.MemberSinceUnixSeconds[uid] = HistoryUtc.ToUnixTimeSeconds();
            int count = faction.TypeId switch { "root" or "independent" => random.Next(5, 7), "middle" => random.Next(3, 5),
                "association" => random.Next(1, 7), _ => random.Next(1, 3) };
            for (int i = 0; i < count; i++)
            {
                var marker = new InfluenceRecord { Id = NextId(), FactionId = faction.Id, Name = $"Influence {i}",
                    X = originX + 32 * (n % 6) + i * 8, Y = 100, Z = originZ + 32 * (n / 6), Reach = 192,
                    FoundedGameDays = day, FoundedSequence = ++world.Influence.Sequence, Active = true, StateReason = "founded" };
                world.Influence.Records.Add(marker);
                world.Influence.Operations.Add(new() { Id = NextId(), Kind = "found", FactionId = faction.Id, InfluenceId = marker.Id,
                    Actor = faction.LeaderUid, Utc = HistoryUtc, GameDays = day,
                    Details = JsonSerializer.Serialize(new { Payment = JsonSerializer.Serialize(new InfluencePaymentEvidence()) }) });
            }
        }
        world.Influence.Revision = 1;
        world.Territory.Capture(new(), TerritorySourceState.Capture(world, types), day, "server", "profiling fixture");
        return world;
    }

    internal ParcelWorldData Parcels(FactionWorldData factions, double day)
    {
        var data = new ParcelWorldData();
        int originX = api.WorldManager.MapSizeX / 2, originZ = api.WorldManager.MapSizeZ / 2;
        void Add(string kind, string owner, string access, int subplots)
        {
            int index = data.Parcels.Count;
            int x = originX - 240 + index % 32 * 18, z = originZ - 240 + index / 32 * 18;
            var parcel = new ParcelRecord { Id = NextId(), Name = $"Profile Parcel {index:000}", OwnerKind = kind, OwnerId = owner,
                CreatedGameTotalDays = day, NativeOwnerAccessUid = access, NativeProtectionLinked = true };
            for (int s = 0; s < subplots; s++)
            {
                var subplot = ParcelSubplot.Between(x + s * 2, z, x + s * 2 + 1, z + 7);
                subplot.Id = NextId();
                parcel.Subplots.Add(subplot);
            }
            parcel.OwnershipHistory.Add(new() { ActorUid = "server", GameTotalDays = day });
            parcel.OwnershipHistory.Add(new() { ActorUid = "server", GameTotalDays = day, OwnerKind = kind, OwnerId = owner });
            data.Parcels.Add(parcel);
        }
        for (int i = 0; i < playerIds.Count; i++)
            for (int j = 0; j < i % 5; j++)
                Add("player", playerIds[i], playerIds[i], random.Next(1, 5));
        foreach (var faction in factions.Factions)
        {
            int count = faction.TypeId switch { "root" or "independent" => random.Next(12, 17), "middle" => random.Next(6, 11),
                "association" => random.Next(1, 9), _ => random.Next(1, 5) };
            for (int i = 0; i < count; i++) Add("faction", faction.Id, faction.LeaderUid, random.Next(1, 5));
        }
        ParcelAuthorityEngine.Reconcile(data.Authority, data.Parcels, factions.Territory, day, data.Taxes);
        data.Authority.Seal(day);
        data.Validate(api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ);
        return data;
    }
}
