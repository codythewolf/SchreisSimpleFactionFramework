using System;
using System.Linq;
using Vintagestory.API.Server;

namespace FactionFramework;

internal static class WalletConfirmation
{
    internal static string Resolve<T>(ICoreServerAPI api, PreviewStore<T> previews, string[] args, string payer,
        DateTimeOffset now, Func<T, string> payerId, Func<T, string> recipientId) where T : class
    {
        if (args is [var token]) return token;
        if (args is not [var recipient, var code])
            throw new InvalidOperationException("Use /currency confirm <recipient> <quoteCode> or <fullToken>.");
        string? uid = api.World.AllOnlinePlayers
            .SingleOrDefault(p => p.PlayerName.Equals(recipient, StringComparison.OrdinalIgnoreCase))?.PlayerUID;
        return previews.ResolveCode(code, now, quote => payerId(quote) == payer && recipientId(quote) == uid)
            ?? throw new InvalidOperationException("Confirmation must match the recipient and current payment quote.");
    }
}
