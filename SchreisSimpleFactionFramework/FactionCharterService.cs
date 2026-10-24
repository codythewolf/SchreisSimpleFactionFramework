using System.Collections.Generic;
using System.Security;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionCharterService
    {
        private readonly ICoreServerAPI api;
        private readonly FactionTypeService types;

        public FactionCharterService(
            ICoreServerAPI api,
            FactionTypeService types)
        {
            this.api = api;
            this.types = types;
        }

        /* METHODS */

        //Passes factiontag string vars to charter creation service as strings to be added.
        private static bool RenderTags(
            string template,
            Dictionary<string, string> values,
            out string rendered,
            out string error)
        {
            string? unknownTag = null;

            rendered = Regex.Replace(
                template,
                @"\{([^{}]*)\}",
                match =>
                {
                    string name = match.Groups[1].Value;

                    if (!values.TryGetValue(name, out string? value))
                    {
                        if (unknownTag == null)
                        {
                            unknownTag = name;
                        }

                        return match.Value;
                    }

                    return SecurityElement.Escape(value) ?? "";
                });

            if (unknownTag != null)
            {
                error = $"Unknown charter tag '{{{unknownTag}}}'.";
                return false;
            }

            error = "";
            return true;
        }

        //Attempts to create a faction record from Template and command args
        public bool TryBuild(
            FactionRecord faction,
            FactionTypeDefinition type,
            IPlayer founder,
            out ItemStack charter,
            out string error)
        {
            charter = null!;
            error = "";
            //if config isn't loaded, will return error.
            if (!types.IsLoaded)
            {
                error = "Faction configuration is unavailable.";
                return false;
            }

            var parchment = api.World.GetItem(
                new AssetLocation("game:paper-parchment")
            );

            if (parchment == null)
            {
                error = "The parchment item is unavailable. "
                    + "No faction was created.";

                return false;
            }

            //loops through found CharterTags and converts them to the their related String value.
            var values = new Dictionary<string, string>(
                System.StringComparer.Ordinal);

            foreach (var entry in types.GetCharterTags())
            {
                string name = entry.Key;
                CharterTagDefinition definition = entry.Value;

                if (definition.Text != null)
                {
                    values.Add(name, definition.Text);
                    continue;
                }

                if (definition.Source == null
                    || !CharterTagSources.TryResolve(
                        definition.Source,
                        faction,
                        type,
                        founder,
                        out string value))
                {
                    error = $"Could not resolve source for charter tag '{name}'.";
                    return false;
                }

                values.Add(name, value);
            }

            if (!RenderTags(
                type.CharterTitle,
                values,
                out string title,
                out string titleError))
            {
                error = "Charter title: " + titleError;
                return false;
            }

            if (!RenderTags(
                type.CharterText,
                values,
                out string text,
                out string textError))
            {
                error = "Charter text: " + textError;
                return false;
            }

            if (title.Length > 80 || text.Length > 80000)
            {
                error = "The generated charter exceeds the writing system's limit: "
                    + "80 title characters or 80,000 text characters. "
                    + "Shorten the template.";

                return false;
            }

            charter = new ItemStack(parchment, 1);

            charter.Attributes.SetString("title", title);
            charter.Attributes.SetString("text", text);

            charter.Attributes.SetString(
                "signedby",
                founder.PlayerName
            );

            charter.Attributes.SetString(
                "signedbyuid",
                founder.PlayerUID
            );

            charter.Attributes.SetString(
                "schreissimplefactions:factionid",
                faction.Id
            );

            charter.Attributes.SetString(
                "schreissimplefactions:typeid",
                faction.TypeId
            );

            return true;
        }

        /* END METHODS */
    }
}