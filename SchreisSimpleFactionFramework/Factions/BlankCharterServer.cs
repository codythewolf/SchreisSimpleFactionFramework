using System;
using System.Collections.Generic;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

internal enum BlankCharterAction { Open, Review, Found, CancelReview }

[ProtoContract]
internal sealed class BlankCharterRequest
{
    [ProtoMember(1)] public int Id { get; set; }
    [ProtoMember(2)] public BlankCharterAction Action { get; set; }
    [ProtoMember(3)] public string ExpectedTypeId { get; set; } = "";
    [ProtoMember(4)] public string Name { get; set; } = "";
    [ProtoMember(5)] public string Token { get; set; } = "";
    [ProtoMember(6)] public int ReviewId { get; set; }
}

[ProtoContract]
internal sealed class BlankCharterType
{
    [ProtoMember(1)] public string Id { get; set; } = "";
    [ProtoMember(2)] public string Name { get; set; } = "";
}

[ProtoContract]
internal sealed class BlankCharterReply
{
    [ProtoMember(1)] public int Id { get; set; }
    [ProtoMember(2)] public BlankCharterAction Action { get; set; }
    [ProtoMember(3)] public bool Succeeded { get; set; }
    [ProtoMember(4)] public string Message { get; set; } = "";
    [ProtoMember(5)] public BlankCharterType? Type { get; set; }
    [ProtoMember(6)] public string Token { get; set; } = "";
}

internal sealed class BlankCharterServer : IDisposable
{
    internal const string ChannelName = "ssff-blank-charter";
    private sealed record Preview(int RequestId, string Token, string TypeId, string Name, CharterFoundingConfirmation Confirmation);

    private readonly ICoreServerAPI api;
    private readonly Func<FactionCreationService?> creation;
    private readonly Dictionary<string, Preview> previews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> lastRequest = new(StringComparer.Ordinal);
    private bool disposed;

    internal BlankCharterServer(ICoreServerAPI api, Func<FactionCreationService?> creation)
    {
        this.api = api;
        this.creation = creation;
        var channel = api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<BlankCharterRequest>().RegisterMessageType<BlankCharterReply>();
        channel.SetMessageHandler<BlankCharterRequest>((player, request) =>
        {
            long now = Environment.TickCount64;
            if (disposed || !Enum.IsDefined(request.Action)) return;
            if (request.Action is BlankCharterAction.Open or BlankCharterAction.Review)
            {
                if (lastRequest.TryGetValue(player.PlayerUID, out long previous) && now - previous < 200)
                {
                    channel.SendPacket(new BlankCharterReply
                    {
                        Id = request.Id, Action = request.Action, Message = "Wait a moment and try again."
                    }, player);
                    return;
                }
                lastRequest[player.PlayerUID] = now;
            }
            Process(player, request, reply =>
            {
                if (disposed || player.ConnectionState != EnumClientState.Playing) return;
                if (reply is { Action: BlankCharterAction.Found, Succeeded: true })
                    player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(reply.Message), EnumChatType.Notification);
                channel.SendPacket(reply, player);
            });
        });
        api.Event.PlayerDisconnect += Forget;
    }

    internal void Process(IServerPlayer player, BlankCharterRequest request, Action<BlankCharterReply> send)
    {
        void Reply(FactionOperationResult result, BlankCharterType? type = null, string token = "")
            => send(new() { Id = request.Id, Action = request.Action, Succeeded = result.Succeeded,
                Message = result.Message, Type = type, Token = token });

        void Reject(string message) => Reply(FactionOperationResult.Error(message));

        string uid = player.PlayerUID;
        if (request.Action == BlankCharterAction.CancelReview)
        {
            if (previews.TryGetValue(uid, out var preview) && preview.RequestId == request.ReviewId)
                previews.Remove(uid);
            return;
        }
        if (disposed || player.ConnectionState != EnumClientState.Playing || !player.HasPrivilege(Privilege.chat))
        {
            Reject("You need permission to use faction founding.");
            return;
        }
        var service = creation();
        if (service == null)
        {
            Reject("Faction founding is unavailable.");
            return;
        }

        if (request.Action == BlankCharterAction.Found)
        {
            if (!previews.TryGetValue(uid, out var approved) || approved.Token != request.Token)
            {
                Reject("This review is no longer available. Review the charter again.");
                return;
            }
            previews.Remove(uid);
            service.CreateFromCharter(player, approved.TypeId, approved.Name, approved.Confirmation, result => Reply(result));
            return;
        }

        previews.Remove(uid);
        if (ItemBlankFactionCharter.HeldSlot(player) is not { } slot)
        {
            Reject("Select a Blank Charter in your hotbar.");
            return;
        }
        if (ItemBlankFactionCharter.ReadType(slot.Itemstack) is not { } typeId)
        {
            Reject("This Blank Charter has no faction type. Ask a server administrator to issue a typed charter.");
            return;
        }
        if (service.CharterType(typeId) is not { } type)
        {
            Reject("The faction type on this Blank Charter is unavailable or disabled.");
            return;
        }
        if (request.Action == BlankCharterAction.Open)
        {
            Reply(FactionOperationResult.Success(""), type);
            return;
        }
        if (request.Action != BlankCharterAction.Review || request.Name is not { Length: <= 256 })
        {
            Reject("Enter a faction name.");
            return;
        }
        if (request.ExpectedTypeId != typeId)
        {
            Reject("The Blank Charter's faction type changed. Reopen it and review again.");
            return;
        }

        try
        {
            var review = service.ReviewCharter(player, typeId, request.Name, slot, out var quote);
            if (!review.Succeeded || quote == null) { Reply(review); return; }
            string token = PreviewConfirmation.NewToken();
            previews[uid] = new(request.Id, token, typeId, request.Name, new(slot, quote));
            Reply(review, token: token);
        }
        catch (Exception error)
        {
            api.Logger.Warning("[FactionFramework] Blank Charter review failed: " + error.Message);
            Reject("The charter could not be reviewed. Check the server log or try again.");
        }
    }

    private void Forget(IServerPlayer player)
    {
        previews.Remove(player.PlayerUID);
        lastRequest.Remove(player.PlayerUID);
    }

    public void Dispose()
    {
        disposed = true;
        api.Event.PlayerDisconnect -= Forget;
        previews.Clear();
        lastRequest.Clear();
    }
}
