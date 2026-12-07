using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace FactionFramework;

[ProtoContract]
internal sealed class TerritoryMapQuery
{
    [ProtoMember(1)] public TerritoryMapKind Kind { get; set; }
    [ProtoMember(2)] public int Dimension { get; set; }
    [ProtoMember(3)] public int Sequence { get; set; }
    [ProtoMember(4)] public TerritoryMapRectangle View { get; set; }
    [ProtoMember(5)] public string? KnownHash { get; set; }
}

[ProtoContract]
internal sealed class TerritoryMapSnapshot
{
    [ProtoMember(1)] public List<TerritoryMapArea> Areas { get; set; } = [];
    [ProtoMember(2)] public bool Limited { get; set; }
}

[ProtoContract]
internal sealed class TerritoryMapUpdate
{
    [ProtoMember(1)] public TerritoryMapKind Kind { get; set; }
    [ProtoMember(2)] public int Dimension { get; set; }
    [ProtoMember(3)] public int Sequence { get; set; }
    [ProtoMember(4)] public byte[] Payload { get; set; } = [];
    [ProtoMember(5)] public string Hash { get; set; } = "";
}

internal sealed class TerritoryMapService : IDisposable
{
    internal const string ChannelName = "ssff-territory-map";
    private const int GeometryLimit = 8192;
    private readonly ICoreServerAPI api;
    private readonly FactionFrameworkModSystem mod;
    private readonly IServerNetworkChannel channel;
    private readonly Dictionary<(string Player, TerritoryMapKind Kind), long> lastRequest = [];

    internal TerritoryMapService(ICoreServerAPI api, FactionFrameworkModSystem mod)
    {
        this.api = api;
        this.mod = mod;
        channel = api.Network.RegisterChannel(ChannelName).RegisterMessageType<TerritoryMapQuery>()
            .RegisterMessageType<TerritoryMapUpdate>().SetMessageHandler<TerritoryMapQuery>(OnQuery);
        api.Event.PlayerDisconnect += OnDisconnect;
    }

    private void OnQuery(IServerPlayer player, TerritoryMapQuery query)
    {
        if (player.ConnectionState != EnumClientState.Playing || !Enum.IsDefined(query.Kind)) return;
        var key = (player.PlayerUID, query.Kind);
        long now = Environment.TickCount64;
        if (lastRequest.TryGetValue(key, out long last) && now - last < 200) return;
        lastRequest[key] = now;
        try
        {
            if (GetUpdate(player, query) is { } update) channel.SendPacket(update, player);
        }
        catch (InvalidOperationException error)
        {
            api.Logger.Warning("[FactionFramework] Territory map view unavailable: {0}", error.Message);
        }
    }

    internal TerritoryMapUpdate? GetUpdate(IServerPlayer player, TerritoryMapQuery query)
    {
        var view = query.View.Clip(new(0, 0, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ));
        var snapshot = player.HasPrivilege(Privilege.chat) && api.World.Config.GetBool("allowMap", true)
            && query.Dimension == player.Entity.Pos.Dimension && view.HasArea && Enum.IsDefined(query.Kind)
            ? Build(query.Kind, query.Dimension, view, mod.Parcels, mod.Factions) : new TerritoryMapSnapshot();
        byte[] payload = SerializerUtil.Serialize(snapshot);
        string hash = Convert.ToHexString(SHA256.HashData(payload));
        return hash == query.KnownHash ? null : new()
        {
            Kind = query.Kind, Dimension = query.Dimension, Sequence = query.Sequence, Payload = payload, Hash = hash
        };
    }

    private static TerritoryMapSnapshot Build(TerritoryMapKind kind, int dimension, TerritoryMapRectangle view,
        ParcelService? parcels, FactionService? factions)
    {
        var result = new TerritoryMapSnapshot();
        int elements = 0;
        if (kind == TerritoryMapKind.Parcels && parcels?.MapParcels is { } records)
        {
            foreach (var parcel in records)
            {
                if (parcel.DimensionId != dimension || !parcel.Subplots.Any(s => Visible(TerritoryRectangle.From(s)))) continue;
                if (!Add(parcel.Id, parcel.Name, parcel.Subplots.Select(TerritoryRectangle.From))) break;
            }
        }
        else if (kind == TerritoryMapKind.Influence && factions?.MapInfluence is { } zones)
        {
            var groups = zones.Where(s => s.Active && s.Dimension == dimension).GroupBy(s => s.FactionId, StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (!group.Any(s => Visible(TerritoryRectangle.From(s)))) continue;
                string name = factions.ParcelOwnerRecord(group.Key)?.Name ?? group.Key;
                if (!Add(group.Key, name, TerritoryGeometry.Union(group.Select(TerritoryRectangle.From)))) break;
            }
        }
        return result;

        bool Visible(TerritoryRectangle r) => TerritoryMapRectangle.From(r).Clip(view).HasArea;

        bool Add(string id, string name, IEnumerable<TerritoryRectangle> bounds)
        {
            var area = TerritoryMapGeometry.Clip(id, name, bounds.Select(TerritoryMapRectangle.From).ToArray(), view);
            if (area == null) return true;
            elements += 1 + area.Parts.Count + area.Edges.Count;
            if (elements > GeometryLimit) { result.Limited = true; return false; }
            result.Areas.Add(area);
            return true;
        }
    }

    private void OnDisconnect(IServerPlayer player)
    {
        lastRequest.Remove((player.PlayerUID, TerritoryMapKind.Parcels));
        lastRequest.Remove((player.PlayerUID, TerritoryMapKind.Influence));
    }

    public void Dispose()
    {
        api.Event.PlayerDisconnect -= OnDisconnect;
        lastRequest.Clear();
    }
}
