using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;

namespace FactionFramework;

internal sealed class TerritoryMapClient : IDisposable
{
    private sealed class Reading
    {
        internal TerritoryMapRectangle View;
        internal int Dimension = -1;
        internal int Requested, Applied;
        internal long LastRequest;
        internal TerritoryMapSnapshot? Snapshot;
        internal string? Hash;
    }

    private readonly IClientNetworkChannel channel;
    private readonly TerritoryMapSettings settings;
    private readonly GuiDialogTerritoryMapSettings settingsDialog;
    private readonly Reading[] readings = [new(), new()];
    private bool disposed;

    internal TerritoryMapStyle Style(TerritoryMapKind kind) => settings.Current.For(kind);

    internal TerritoryMapClient(ICoreClientAPI api)
    {
        settings = new(api);
        settingsDialog = new(api, settings);
        api.Input.RegisterHotKey(GuiDialogTerritoryMapSettings.Hotkey, GuiDialogTerritoryMapSettings.Text("title"),
            GlKeys.B, HotkeyType.GUIOrOtherControls, ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler(GuiDialogTerritoryMapSettings.Hotkey, _ => ToggleSettings());
        api.ChatCommands.Create("territorymap").WithDescription(GuiDialogTerritoryMapSettings.Text("command"))
            .HandleWith(_ => ToggleSettings() ? TextCommandResult.Success() : TextCommandResult.Error(
                GuiDialogTerritoryMapSettings.Text("unavailable")));

        channel = api.Network.RegisterChannel(TerritoryMapService.ChannelName)
            .RegisterMessageType<TerritoryMapQuery>().RegisterMessageType<TerritoryMapUpdate>()
            .SetMessageHandler<TerritoryMapUpdate>(Receive);
    }

    private bool ToggleSettings() => !disposed && settingsDialog.ToggleMenu();

    internal TerritoryMapSnapshot? Read(TerritoryMapKind kind, int dimension, TerritoryMapRectangle view)
    {
        var current = readings[(int)kind];
        if (current.Dimension != dimension)
        {
            current.Dimension = dimension;
            current.Snapshot = null;
            current.Hash = null;
            current.LastRequest = 0;
            current.Applied = current.Requested;
        }
        long now = Environment.TickCount64;
        int interval = !current.View.Equals(view) || current.Snapshot == null ? 250 : 2000;
        if (channel.Connected && view.HasArea && (current.LastRequest == 0 || now - current.LastRequest >= interval))
        {
            current.View = view;
            current.LastRequest = now;
            channel.SendPacket(new TerritoryMapQuery
            {
                Kind = kind, Dimension = dimension, View = view, Sequence = ++current.Requested,
                KnownHash = current.Hash
            });
        }
        return current.Snapshot;
    }

    private void Receive(TerritoryMapUpdate update)
    {
        if (!Enum.IsDefined(update.Kind)) return;
        var current = readings[(int)update.Kind];
        if (update.Dimension != current.Dimension || update.Sequence <= current.Applied || update.Sequence > current.Requested) return;
        current.Snapshot = SerializerUtil.Deserialize<TerritoryMapSnapshot>(update.Payload);
        current.Applied = update.Sequence;
        current.Hash = update.Hash;
    }

    public void Dispose()
    {
        disposed = true;
        if (settingsDialog.IsOpened()) settingsDialog.TryClose();
        settingsDialog.Dispose();
    }
}
