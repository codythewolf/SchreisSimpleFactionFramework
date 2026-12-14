using System;
using Vintagestory.API.Server;

namespace FactionFramework;

internal static class PlayerDisplayName
{
    // Only for commands that accept both forms. Stable IDs take priority over names.
    internal static IServerPlayerData? Find(ICoreServerAPI api, string reference)
        => api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference);

    internal static string RequireUid(ICoreServerAPI api, string reference,
        string message = "Unknown player. They must have joined this server before.")
        => Find(api, reference)?.PlayerUID ?? throw new InvalidOperationException(message);

    internal static string ParcelPolicyUid(ICoreServerAPI api, string reference)
        => RequireUid(api, reference, "Unknown player name or UID. The player must have joined this server before.");

    internal static string Resolve(ICoreServerAPI api, string? uid)
    {
        if (string.IsNullOrWhiteSpace(uid)) return "Unknown player";
        if (api.World.PlayerByUid(uid) is IServerPlayer { ConnectionState: EnumClientState.Playing } player
            && !string.IsNullOrWhiteSpace(player.PlayerName))
            return player.PlayerName;

        string? name = api.PlayerData.GetPlayerDataByUid(uid)?.LastKnownPlayername;
        return string.IsNullOrWhiteSpace(name) ? "Unknown player" : name;
    }

    internal static string Actor(ICoreServerAPI api, string? actor)
        => actor switch
        {
            "server" => "Server",
            "system" => "System",
            _ => Resolve(api, actor)
        };

    internal static string OwnerLabel(ICoreServerAPI api, string kind, string id)
        => $"{kind}:{(kind == "player" ? Resolve(api, id) : id)}";
}
