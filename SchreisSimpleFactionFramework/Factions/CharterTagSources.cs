using System;
using System.Collections.Generic;
using Vintagestory.API.Common;

namespace FactionFramework
{
    public static class CharterTagSources
    {
        private static readonly Dictionary<
            string,
            System.Func<FactionRecord, FactionTypeDefinition, IPlayer, string>>
            sources = new(StringComparer.Ordinal)
            {
                ["faction.name"] =
                    (faction, type, founder) => faction.Name,

                ["founder.name"] =
                    (faction, type, founder) => founder.PlayerName,

                ["type.displayName"] =
                    (faction, type, founder) => type.DisplayName,

                ["faction.id"] =
                    (faction, type, founder) => faction.Id
            };

        public static bool IsKnownSource(string source)
        {
            return sources.ContainsKey(source);
        }

        public static bool TryResolve(
            string source,
            FactionRecord faction,
            FactionTypeDefinition type,
            IPlayer founder,
            out string value)
        {
            value = "";

            if (!sources.TryGetValue(source, out var resolver))
            {
                return false;
            }

            value = resolver(faction, type, founder);
            return true;
        }
    }
}