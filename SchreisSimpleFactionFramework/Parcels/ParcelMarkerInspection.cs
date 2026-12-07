using System;
using System.Collections.Generic;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

internal enum ParcelMarkerStatus { Unlinked, Locked, AwaitingReplacement, Unavailable }

[ProtoContract]
internal sealed class ParcelMarkerQuery
{
    [ProtoMember(1)] public int Request { get; set; }
    [ProtoMember(2)] public int X { get; set; }
    [ProtoMember(3)] public int Y { get; set; }
    [ProtoMember(4)] public int Z { get; set; }
    [ProtoMember(5)] public int Dimension { get; set; }
    [ProtoMember(6)] public string? Token { get; set; }
    [ProtoMember(7)] public string? SubplotId { get; set; }
    [ProtoMember(8)] public ParcelMarkerEnd End { get; set; }
}

[ProtoContract]
internal sealed class ParcelMarkerView
{
    [ProtoMember(1)] public int Request { get; set; }
    [ProtoMember(2)] public ParcelMarkerStatus Status { get; set; }
    [ProtoMember(3)] public string Name { get; set; } = "";
    [ProtoMember(4)] public int Subplot { get; set; }
    [ProtoMember(5)] public ParcelMarkerEnd End { get; set; }

    internal string Tooltip() => Status switch
    {
        ParcelMarkerStatus.Unlinked => "Unlinked",
        ParcelMarkerStatus.Unavailable => "Marker link unavailable",
        _ => $"{(Status == ParcelMarkerStatus.Locked ? "Locked" : "Awaiting replacement")}\n{Details(Name, Subplot, End)}"
    };

    internal static string Details(string name, int subplot, ParcelMarkerEnd end)
        => $"Parcel: {NativeChatText.Escape(name)}\nSubplot {ParcelSubplotAliases.Format(subplot)} · {end.ToString().ToLowerInvariant()} corner";
}

internal sealed class ParcelMarkerInspectionServer : IDisposable
{
    internal const string Channel = "ssff-parcelmarker";
    private readonly ICoreServerAPI api;
    private readonly System.Func<ParcelService?> parcels;
    private readonly IServerNetworkChannel channel;
    private readonly Dictionary<string, long> last = new(StringComparer.Ordinal);

    internal ParcelMarkerInspectionServer(ICoreServerAPI api, System.Func<ParcelService?> parcels)
    {
        this.api = api;
        this.parcels = parcels;
        channel = api.Network.RegisterChannel(Channel).RegisterMessageType<ParcelMarkerQuery>().RegisterMessageType<ParcelMarkerView>();
        channel.SetMessageHandler<ParcelMarkerQuery>(Handle);
        api.Event.PlayerDisconnect += Forget;
    }

    private void Handle(IServerPlayer player, ParcelMarkerQuery query)
    {
        long now = Environment.TickCount64;
        if (player.ConnectionState != EnumClientState.Playing
            || (last.TryGetValue(player.PlayerUID, out long asked) && now - asked < 125)) return;
        last[player.PlayerUID] = now;
        var view = Resolve(parcels(), api.World, player, query);
        view.Request = query.Request;
        channel.SendPacket(view, player);
    }

    internal static ParcelMarkerView Resolve(ParcelService? parcels, IWorldAccessor world, IServerPlayer player, ParcelMarkerQuery query)
    {
        if (parcels == null) return new() { Status = ParcelMarkerStatus.Unavailable };
        if (query.Token != null) return parcels.InspectMarker(new ParcelMarkerItem(query.SubplotId ?? "", query.End, query.Token));
        if (query.Dimension != player.Entity.Pos.Dimension || query.Y < 0 || query.Y >= world.BlockAccessor.MapSizeY)
            return new() { Status = ParcelMarkerStatus.Unavailable };
        var pos = new BlockPos(query.X, query.Y, query.Z, query.Dimension);
        return ParcelService.IsMarkerInReach(player, pos) && world.BlockAccessor.GetBlock(pos) is BlockParcelMarker
            ? parcels.InspectMarker(pos) : new() { Status = ParcelMarkerStatus.Unavailable };
    }

    private void Forget(IServerPlayer player) => last.Remove(player.PlayerUID);
    public void Dispose() { api.Event.PlayerDisconnect -= Forget; last.Clear(); }
}

internal sealed class ParcelMarkerInspectionClient : IDisposable
{
    internal sealed class Reading
    {
        internal string Key { get; private set; } = "";
        internal long Asked;
        internal int Request;
        internal ParcelMarkerView? View { get; private set; }

        internal void Select(string key)
        {
            if (Key == key) return;
            Key = key;
            Asked = 0;
            Request = 0;
            View = null;
        }

        internal bool TryApply(ParcelMarkerView view)
        {
            if (Request == 0 || view.Request != Request) return false;
            View = view;
            return true;
        }
    }

    private readonly ICoreClientAPI api;
    private readonly IClientNetworkChannel channel;
    private readonly Reading placed = new(), held = new();
    private readonly object gate = new();
    private readonly long hoverListener;
    private int sequence;
    private long nextSend;
    private bool disposed;

    internal ParcelMarkerInspectionClient(ICoreClientAPI api)
    {
        this.api = api;
        channel = api.Network.RegisterChannel(ParcelMarkerInspectionServer.Channel)
            .RegisterMessageType<ParcelMarkerQuery>().RegisterMessageType<ParcelMarkerView>();
        channel.SetMessageHandler<ParcelMarkerView>(Receive);
        hoverListener = api.Event.RegisterGameTickListener(_ =>
        {
            if (ParcelMarkerItem.Read(api.World.Player?.InventoryManager.CurrentHoveredSlot?.Itemstack) is { Valid: true } item)
                Read(item);
        }, 500);
    }

    internal ParcelMarkerView? Read(BlockPos pos) => Read(placed, $"{pos.dimension}/{pos.X}/{pos.Y}/{pos.Z}",
        new() { X = pos.X, Y = pos.Y, Z = pos.Z, Dimension = pos.dimension });

    internal ParcelMarkerView? Read(ParcelMarkerItem item) => Read(held, item.Token,
        new() { Token = item.Token, SubplotId = item.SubplotId, End = item.End });

    private ParcelMarkerView? Read(Reading entry, string key, ParcelMarkerQuery query)
    {
        lock (gate)
        {
            if (disposed) return null;
            long now = Environment.TickCount64;
            entry.Select(key);
            if (now >= nextSend && (entry.Asked == 0 || now - entry.Asked >= (entry.View == null ? 500 : 1500)))
            {
                nextSend = now + 150;
                entry.Asked = now;
                entry.Request = query.Request = ++sequence;
                api.Event.EnqueueMainThreadTask(() =>
                {
                    if (!disposed && channel.Connected) channel.SendPacket(query);
                }, "ssff-parcelmarker-inspection");
            }
            return entry.View;
        }
    }

    private void Receive(ParcelMarkerView view)
    {
        string? refreshToken = null;
        lock (gate)
        {
            if (disposed) return;
            placed.TryApply(view);
            var previous = held.View;
            if (held.TryApply(view) && (previous == null || (view.Status, view.Name, view.Subplot, view.End) !=
                    (previous.Status, previous.Name, previous.Subplot, previous.End)))
                refreshToken = held.Key;
        }
        if (refreshToken == null) return;
        api.Event.EnqueueMainThreadTask(() =>
        {
            var slot = api.World.Player?.InventoryManager.CurrentHoveredSlot;
            if (disposed || slot == null || ParcelMarkerItem.Read(slot.Itemstack)?.Token != refreshToken || api.Input.InWorldMouseButton.Right) return;
            api.Input.TriggerOnMouseLeaveSlot(slot);
            api.Input.TriggerOnMouseEnterSlot(slot);
        }, "ssff-parcelmarker-tooltip");
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        api.Event.UnregisterGameTickListener(hoverListener);
    }
}
