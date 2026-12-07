using Vintagestory.API.Server;

namespace FactionFramework;

internal static class PlayerDisplayName
{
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
