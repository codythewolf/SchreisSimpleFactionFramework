using System.Collections.Generic;

namespace FactionFramework
{
    public class FactionConfig
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always), System.Text.Json.Serialization.JsonRequired]
        public string Format { get; init; } = ReleaseDataFormat.Identifier;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always), System.Text.Json.Serialization.JsonRequired]
        public int SchemaVersion { get; set; } = ReleaseDataFormat.InitialSchemaVersion;

        public Dictionary<string, FactionTypeDefinition> Types { get; set; }
            = new Dictionary<string, FactionTypeDefinition>();

        public Dictionary<string, CharterTagDefinition> CharterTags { get; set; }
            = new Dictionary<string, CharterTagDefinition>
            {
                ["factionName"] = new CharterTagDefinition
                {
                    Source = "faction.name"
                },
                ["founderName"] = new CharterTagDefinition
                {
                    Source = "founder.name"
                },
                ["factionType"] = new CharterTagDefinition
                {
                    Source = "type.displayName"
                },
                ["factionId"] = new CharterTagDefinition
                {
                    Source = "faction.id"
                }
            };

        public FactionConfig Copy()
        {
            var copy = new FactionConfig { Format = Format, SchemaVersion = SchemaVersion };

            copy.Types.Clear();
            copy.CharterTags.Clear();

            foreach (var entry in Types)
            {
                copy.Types.Add(
                    entry.Key,
                    entry.Value.Copy());
            }

            foreach (var entry in CharterTags)
            {
                copy.CharterTags.Add(
                    entry.Key,
                    entry.Value.Copy());
            }

            return copy;
        }
    }

    public class FactionTypeDefinition
    {
        public InfluenceSettings? Influence { get; set; }
        public FactionCategory Category { get; set; } = FactionCategory.Residence;

        // Direct type edges; eligible ancestors are resolved transitively.
        public List<string> AllowedParentTypeIds { get; set; } = new();
        public int ChildFoundingApprovalLifetimeMinutes { get; set; } = 60;
        public int ParentAdmissionApprovalLifetimeMinutes { get; set; } = 60;
        public int AffiliationApprovalLifetimeMinutes { get; set; } = 60;
        public int LeadershipNominationLifetimeMinutes { get; set; } = 60;

        public string DisplayName { get; set; } = "";

        public bool Enabled { get; set; } = true;

        public int MaxMembers { get; set; } = 20;

        public int InvitationLifetimeMinutes { get; set; } = 60;
        public FactionAdmissionPolicy AdmissionDefaults { get; set; } = new();

        public string CharterTitle { get; set; }
            = "Charter of {factionName}";

        public string CharterText { get; set; }
            = "{founderName} hereby establishes {factionName}.";

        public List<FactionItemRequirement> Requirements { get; set; }
            = new List<FactionItemRequirement>();

        public FactionTypeDefinition Copy()
        {
            var copy = new FactionTypeDefinition
            {
                DisplayName = DisplayName,
                Category = Category,
                Influence = Influence?.Copy(),
                AllowedParentTypeIds = new List<string>(AllowedParentTypeIds),
                ChildFoundingApprovalLifetimeMinutes = ChildFoundingApprovalLifetimeMinutes,
                ParentAdmissionApprovalLifetimeMinutes = ParentAdmissionApprovalLifetimeMinutes,
                AffiliationApprovalLifetimeMinutes = AffiliationApprovalLifetimeMinutes,
                LeadershipNominationLifetimeMinutes = LeadershipNominationLifetimeMinutes,
                Enabled = Enabled,
                MaxMembers = MaxMembers,
                CharterTitle = CharterTitle,
                CharterText = CharterText,
                InvitationLifetimeMinutes = InvitationLifetimeMinutes,
                AdmissionDefaults = AdmissionDefaults.Copy(),
            };

            foreach (var requirement in Requirements)
            {
                copy.Requirements.Add(new FactionItemRequirement
                {
                    ItemCode = requirement.ItemCode,
                    Quantity = requirement.Quantity,
                    Consume = requirement.Consume
                });
            }

            return copy;
        }
    }
    public class FactionItemRequirement
    {
        public string ItemCode { get; set; } = "";

        public int Quantity { get; set; } = 1;

        public bool Consume { get; set; } = true;
    }
    public class CharterTagDefinition
    {
        public string? Text { get; set; }

        public string? Source { get; set; }

        public CharterTagDefinition Copy()
        {
            return new CharterTagDefinition
            {
                Text = Text,
                Source = Source
            };
        }
    }


}
