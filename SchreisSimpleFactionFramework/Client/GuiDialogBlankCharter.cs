using System;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace FactionFramework;

internal sealed class BlankCharterClient : IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly IClientNetworkChannel channel;
    private GuiDialogBlankCharter? dialog;
    private int sequence, openRequest;
    private bool disposed;

    internal BlankCharterClient(ICoreClientAPI api)
    {
        this.api = api;
        channel = api.Network.RegisterChannel(BlankCharterServer.ChannelName)
            .RegisterMessageType<BlankCharterRequest>().RegisterMessageType<BlankCharterReply>()
            .SetMessageHandler<BlankCharterReply>(reply => api.Event.EnqueueMainThreadTask(
                () => Receive(reply), BlankCharterServer.ChannelName));
    }

    internal void Open()
    {
        if (disposed || dialog?.IsOpened() == true) return;
        openRequest = Send(new() { Action = BlankCharterAction.Open });
        if (openRequest == 0) api.ShowChatMessage(GuiDialogBlankCharter.Text("unavailable"));
    }

    private int Send(BlankCharterRequest request)
    {
        if (!channel.Connected || disposed) return 0;
        request.Id = ++sequence;
        channel.SendPacket(request);
        return request.Id;
    }

    private void Receive(BlankCharterReply reply)
    {
        if (disposed) return;
        if (reply.Action != BlankCharterAction.Open)
        {
            if (dialog?.IsOpened() == true) dialog.Receive(reply);
            return;
        }
        if (reply.Id != openRequest || ItemBlankFactionCharter.HeldSlot(api.World.Player) == null) return;
        openRequest = 0;
        if (!reply.Succeeded)
        {
            api.ShowChatMessage(NativeChatText.Escape(reply.Message));
            return;
        }
        if (reply.Type is not { } type
            || type.Id != ItemBlankFactionCharter.ReadType(ItemBlankFactionCharter.HeldSlot(api.World.Player)?.Itemstack)) return;
        dialog?.Dispose();
        dialog = new(api, type, Send);
        dialog.TryOpen();
    }

    public void Dispose()
    {
        disposed = true;
        dialog?.TryClose();
        dialog?.Dispose();
        dialog = null;
    }
}

internal sealed class GuiDialogBlankCharter : GuiDialog
{
    private const int Padding = 20, Width = 420, Height = 277, ReviewTop = 122, ReviewHeight = 108;
    private readonly Func<BlankCharterRequest, int> send;
    private readonly string typeId;
    private string name = "", token = "";
    private int pending, reviewRequest;
    private bool founding;
    public override string? ToggleKeyCombinationCode => null;

    internal static string Text(string key) => Lang.Get("schreissimplefactionframework:blank-charter-" + key);

    internal GuiDialogBlankCharter(ICoreClientAPI api, BlankCharterType type, Func<BlankCharterRequest, int> send) : base(api)
    {
        this.send = send;
        typeId = type.Id;
        var titleHeight = GuiStyle.TitleBarHeight;
        var frame = ElementBounds.Fixed(0, 0, Width + 2 * Padding, titleHeight + Height + 2 * Padding)
            .WithAlignment(EnumDialogArea.CenterMiddle);
        var content = ElementBounds.Fixed(Padding, titleHeight + Padding, Width, Height);
        var messageBounds = ElementBounds.Fixed(0, ReviewTop, Width - 23, ReviewHeight);
        var clipBounds = messageBounds.ForkBoundingParent();
        SingleComposer = capi.Gui.CreateCompo(BlankCharterServer.ChannelName, frame)
            .AddShadedDialogBG(ElementBounds.Fill)
            .AddDialogTitleBar(Text("title"), () => TryClose(), bounds: ElementStdBounds.TitleBar())
            .BeginChildElements(content)
            .AddStaticText(Text("type"), CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, 0, Width, 22))
            .AddStaticText($"{type.Name} ({type.Id})", CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, 22, Width, 26))
            .AddStaticText(Text("name"), CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, 58, Width, 22))
            .AddTextInput(ElementBounds.Fixed(0, 80, Width, 26), value => { name = value; Changed(); },
                CairoFont.WhiteSmallText(), "name")
            .BeginClip(clipBounds)
            .AddRichtext(Text("initial"), CairoFont.WhiteSmallText(), messageBounds, "message")
            .EndClip()
            .AddVerticalScrollbar(Scroll, ElementBounds.Fixed(Width - 17, ReviewTop, 17, ReviewHeight), "scroll")
            .AddSmallButton(Text("review"), Review, ElementBounds.Fixed(0, 248, 115, 27))
            .AddSmallButton(Text("found"), Found, ElementBounds.Fixed(Width - 125, 248, 125, 27), key: "found")
            .EndChildElements().Compose();
        Show(Text("initial"));
    }

    internal void Receive(BlankCharterReply reply)
    {
        if (reply.Id != pending) return;
        pending = 0;
        founding = false;
        if (reply.Action == BlankCharterAction.Found && reply.Succeeded) { TryClose(); return; }
        token = reply.Succeeded ? reply.Token : "";
        if (token.Length == 0) reviewRequest = 0;
        Show(reply.Message);
    }

    private void Changed()
    {
        if (founding || SingleComposer == null || reviewRequest == 0) return;
        CancelReview();
        Show(Text("initial"));
    }

    private bool Review()
    {
        if (pending != 0) return false;
        CancelReview();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
        {
            Show(Text("enter-name"));
            return true;
        }
        reviewRequest = pending = send(new() { Action = BlankCharterAction.Review, ExpectedTypeId = typeId, Name = name });
        Show(Text(pending == 0 ? "unavailable" : "reviewing"));
        return true;
    }

    private bool Found()
    {
        if (pending != 0 || token.Length == 0) return false;
        pending = send(new() { Action = BlankCharterAction.Found, Token = token });
        token = "";
        founding = pending != 0;
        if (founding) reviewRequest = 0;
        Show(Text(founding ? "founding" : "unavailable"));
        return true;
    }

    public override void OnGuiClosed()
    {
        CancelReview();
        base.OnGuiClosed();
    }

    private void CancelReview()
    {
        if (reviewRequest != 0)
            send(new() { Action = BlankCharterAction.CancelReview, ReviewId = reviewRequest });
        token = "";
        reviewRequest = pending = 0;
    }

    private void Scroll(float offset)
    {
        var bounds = SingleComposer.GetRichtext("message").Bounds;
        bounds.fixedY = -offset;
        bounds.CalcWorldBounds();
    }

    private void Show(string message)
    {
        Scroll(0);
        var richtext = SingleComposer.GetRichtext("message");
        richtext.SetNewText(NativeChatText.Escape(message), CairoFont.WhiteSmallText());
        var scrollbar = SingleComposer.GetScrollbar("scroll");
        scrollbar.SetHeights(ReviewHeight, (float)(richtext.TotalHeight / RuntimeEnv.GUIScale));
        scrollbar.SetScrollbarPosition(0);
        SingleComposer.GetButton("found").Visible = token.Length > 0;
    }
}
