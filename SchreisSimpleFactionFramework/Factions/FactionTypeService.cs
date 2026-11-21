using System;
using System.Linq;
using System.Collections.Generic;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionTypeService
    {
        public event Action? Changed;
        private const string ConfigFileName = "factionframework.json";
        private readonly ICoreServerAPI api;
        private readonly FactionRequirementService requirements;
        private FactionConfig config = new FactionConfig();
        private bool configLoaded;

        public bool IsLoaded => configLoaded;
        internal object CurrentConfiguration => config;
        internal bool HasInfluenceUpkeep => configLoaded && config.Types.Values.Any(t => t.Influence?.Upkeep != null);
        internal Dictionary<string, InfluenceUpkeepPolicy> InfluenceUpkeepPolicies()
            => config.Types.Where(p => p.Value.Influence?.Upkeep != null).ToDictionary(p => p.Key, p => p.Value.Influence!.Upkeep!);
        internal Action<FactionConfig>? ValidateWorldConfiguration { get; set; }

        public FactionTypeService(ICoreServerAPI api, FactionRequirementService requirements)
        {
            this.api = api;
            this.requirements = requirements;
        }

        public Dictionary<string, CharterTagDefinition> GetCharterTags()
        {
            var copies = new Dictionary<string, CharterTagDefinition>(
                StringComparer.Ordinal);

            foreach (var entry in config.CharterTags)
            {
                copies.Add(entry.Key, entry.Value.Copy());
            }

            return copies;
        }

        private FactionOperationResult SaveCharterTagEdit(
            string name,
            CharterTagDefinition? definition)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction configuration is unavailable.");
            }

            if (string.IsNullOrWhiteSpace(name)
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    name,
                    @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z"))
            {
                return FactionOperationResult.Error(
                    "Use a tag name of 1–64 characters, starting with "
                    + "a letter and containing only letters, numbers, "
                    + "or underscores. Do not include braces.");
            }

            var candidate = config.Copy();

            if (definition == null)
            {
                if (!candidate.CharterTags.Remove(name))
                {
                    return FactionOperationResult.Error(
                        $"Charter tag '{name}' does not exist.");
                }
            }
            else
            {
                candidate.CharterTags[name] = definition.Copy();
            }

            return SaveAndActivateConfiguration(
                candidate,
                definition == null
                    ? $"Removed charter tag '{name}'."
                    : $"Saved charter tag '{name}'.");

        }

        public FactionOperationResult SetCharterTagText(
            string name,
            string text)
        {
            if (text == null)
            {
                return FactionOperationResult.Error(
                    "A literal tag value must not be null.");
            }

            return SaveCharterTagEdit(
                name,
                new CharterTagDefinition
                {
                    Text = text
                });
        }

        public FactionOperationResult BindCharterTagSource(
            string name,
            string source)
        {
            if (string.IsNullOrWhiteSpace(source)
                || !CharterTagSources.IsKnownSource(source))
            {
                return FactionOperationResult.Error(
                    $"Unknown charter tag source '{source}'.");
            }

            return SaveCharterTagEdit(
                name,
                new CharterTagDefinition
                {
                    Source = source
                });
        }

        public FactionOperationResult RemoveCharterTag(string name)
        {
            return SaveCharterTagEdit(name, null);
        }

        // Return copies so callers cannot mutate live configuration accidentally.
        public Dictionary<string, FactionTypeDefinition> GetTypes()
        {
            var copies = new Dictionary<string, FactionTypeDefinition>();
            foreach (var entry in config.Types)
            {
                copies.Add(entry.Key, entry.Value.Copy());
            }
            return copies;
        }

        public bool TryGetType(string id, out FactionTypeDefinition type)
        {
            if (configLoaded && config.Types.TryGetValue(id, out var found))
            {
                type = found.Copy();
                return true;
            }
            type = null!;
            return false;
        }

        public bool Load()
        {
            try
            {
                FactionConfig loaded =
                    api.LoadModConfig<FactionConfig>(ConfigFileName);

                if (loaded == null)
                {
                    if (System.IO.File.Exists(System.IO.Path.Combine(Vintagestory.API.Config.GamePaths.ModConfig, ConfigFileName)))
                        throw new Exception("Existing faction configuration did not contain an object. It was preserved.");
                    // During a reload, a missing file probably means it was
                    // moved or renamed. Keep the current settings in memory.
                    if (configLoaded)
                    {
                        throw new Exception(
                            $"Could not find {ConfigFileName}."
                        );
                    }

                    // First run: create an example configuration.
                    loaded = new FactionConfig { SchemaVersion = 2 };

                    loaded.Types.Add("town", new FactionTypeDefinition
                    {
                        DisplayName = "Town",
                        Enabled = true,
                        MaxMembers = 20
                    });

                    ValidateConfiguration(loaded);
                    api.StoreModConfig(loaded, ConfigFileName);
                }
                else
                {
                    ValidateConfiguration(loaded);
                }

                ValidateWorldConfiguration?.Invoke(loaded);

                // Replace the active settings only when everything succeeded.
                config = loaded;
                configLoaded = true;

                api.Logger.Notification(
                    "[FactionFramework] Loaded "
                    + config.Types.Count
                    + " faction type(s)."
                );

                if (Changed != null)
                    foreach (Action listener in Changed.GetInvocationList())
                        try { listener(); } catch (Exception ex) { api.Logger.Warning("[FactionFramework] Configuration projection update pending: " + ex.Message); }

                return true;
            }
            catch (Exception exception)
            {
                // Do not clear config or configLoaded here:
                // an unsuccessful reload must preserve the working settings.
                api.Logger.Error(
                    "[FactionFramework] Could not load configuration: "
                    + exception.Message
                );

                return false;
            }
        }

        private static void ValidateCharterTags(
            Dictionary<string, CharterTagDefinition> tags)
        {
            if (tags == null)
            {
                throw new Exception(
                    "The CharterTags collection cannot be null.");
            }

            foreach (var entry in tags)
            {
                string name = entry.Key;
                CharterTagDefinition definition = entry.Value;

                if (!System.Text.RegularExpressions.Regex.IsMatch(
                    name,
                    @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z"))
                {
                    throw new Exception(
                        $"Invalid charter tag name '{name}'. "
                        + "Use 1–64 characters, starting with a letter, "
                        + "and containing only letters, numbers, or underscores.");
                }

                if (definition == null)
                {
                    throw new Exception(
                        $"Charter tag '{name}' has no definition.");
                }

                bool hasText = definition.Text != null;
                bool hasSource = definition.Source != null;

                if (hasText == hasSource)
                {
                    throw new Exception(
                        $"Charter tag '{name}' must define exactly one "
                        + "of Text or Source.");
                }

                if (hasSource)
                {
                    string source = definition.Source!;

                    if (string.IsNullOrWhiteSpace(source)
                        || !CharterTagSources.IsKnownSource(source))
                    {
                        throw new Exception(
                            $"Charter tag '{name}' uses an unknown source "
                            + $"'{source}'.");
                    }
                }
            }
        }

        private static void ValidateConfiguration(FactionConfig candidate)
        {
            if (candidate.SchemaVersion != 2)
                throw new Exception("Unsupported faction configuration version. Migration is not supported; the file was preserved. Create a new version-2 configuration for a new world.");
            FactionHierarchyRules.ValidateTypes(candidate.Types);
            ValidateCharterTags(candidate.CharterTags);

            if (candidate.Types == null)
            {
                throw new Exception("The Types collection cannot be null.");
            }

            foreach (var entry in candidate.Types)
            {
                if (string.IsNullOrWhiteSpace(entry.Key)
                    || !System.Text.RegularExpressions.Regex.IsMatch(
                        entry.Key,
                        @"\A[a-z][a-z0-9_-]{0,31}\z"))
                {
                    throw new Exception(
                        $"Invalid faction type ID '{entry.Key}'. "
                        + "Use 1–32 characters, starting with a lowercase letter "
                        + "and containing only lowercase letters, numbers, "
                        + "underscores, or hyphens.");
                }

                FactionTypeDefinition type = entry.Value;

                if (type == null)
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' has no definition."
                    );
                }

                (type.Influence ?? InfluenceSettings.Defaults(entry.Key)).Validate();
                if (!Enum.IsDefined(typeof(FactionCategory), type.Category))
                    throw new Exception("Unknown faction category.");

                if (string.IsNullOrWhiteSpace(type.DisplayName))
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs a DisplayName."
                    );
                }

                if (type.AdmissionDefaults == null) throw new InvalidOperationException("Faction type admission defaults are missing.");
                type.AdmissionDefaults.Validate();
                if (type.MaxMembers < 1)
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs MaxMembers >= 1."
                    );
                }

                if (type.InvitationLifetimeMinutes < 1 || type.InvitationLifetimeMinutes > 10080)
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs "
                        + "InvitationLifetimeMinutes between 1 and 10080.");
                }

                if (string.IsNullOrWhiteSpace(type.CharterTitle))
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs a CharterTitle."
                    );
                }

                if (string.IsNullOrWhiteSpace(type.CharterText))
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs CharterText."
                    );
                }

                //Validates charter tags in CharterTitle before set completion
                ValidateTemplateReferences(
                    type.CharterTitle,
                    candidate.CharterTags,
                    $"Faction type '{entry.Key}' charter title");

                //Validates charter tags in CharterText before set completion
                ValidateTemplateReferences(
                    type.CharterText,
                    candidate.CharterTags,
                    $"Faction type '{entry.Key}' charter text");

                if (type.Requirements == null)
                {
                    throw new Exception(
                        $"Faction type '{entry.Key}' needs a Requirements list. "
                        + "Use [] if there are no requirements."
                    );
                }

                var usedItemCodes = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase
                );

                foreach (var requirement in type.Requirements)
                {
                    if (requirement == null)
                    {
                        throw new Exception(
                            $"Faction type '{entry.Key}' contains a null requirement."
                        );
                    }

                    // Require an explicit domain and item path, such as:
                    // factions:blankcharter
                    if (string.IsNullOrWhiteSpace(requirement.ItemCode)
                        || !System.Text.RegularExpressions.Regex.IsMatch(
                            requirement.ItemCode,
                            @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z"))
                    {
                        throw new Exception(
                            $"Faction type '{entry.Key}' has an invalid ItemCode. "
                            + "Use a lowercase domain:code value."
                        );
                    }

                    if (requirement.Quantity < 1)
                    {
                        throw new Exception(
                            $"Requirement '{requirement.ItemCode}' in "
                            + $"faction type '{entry.Key}' needs Quantity >= 1."
                        );
                    }

                    if (!usedItemCodes.Add(requirement.ItemCode))
                    {
                        throw new Exception(
                            $"Faction type '{entry.Key}' lists "
                            + $"'{requirement.ItemCode}' more than once. "
                            + "Combine it into one requirement."
                        );
                    }
                }
            }
        }

        private static void ValidateTemplateReferences(
            string template,
            Dictionary<string, CharterTagDefinition> tags,
            string description)
        {
            foreach (System.Text.RegularExpressions.Match match in
                System.Text.RegularExpressions.Regex.Matches(
                    template,
                    @"\{([^{}]*)\}"))
            {
                string tagName = match.Groups[1].Value;

                if (!tags.ContainsKey(tagName))
                {
                    throw new Exception(
                        $"{description} references unknown charter tag "
                        + $"'{{{tagName}}}'. "
                        + "Define the tag first or change the template.");
                }
            }
        }

        public FactionOperationResult Reload()
        {
            if (Load())
            {
                return FactionOperationResult.Success(
                    $"Reloaded {config.Types.Count} faction type(s)."
                );
            }

            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "Reload failed. No valid configuration is loaded, "
                    + "so the file could not be restored. "
                    + "Check the server log for details."
                );
            }

            try
            {
                // Load preserves the active configuration
                // when the replacement file fails validation.
                api.StoreModConfig(config, ConfigFileName);

                return FactionOperationResult.Error(
                    "Reload failed. The previous configuration is still active "
                    + "and has been written back to the config file. "
                    + "Check the server log for the original error."
                );
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] Could not restore the config file: "
                    + exception.Message
                );

                return FactionOperationResult.Error(
                    "Reload failed. The previous configuration is still active, "
                    + "but the config file could not be restored. "
                    + "Check the server log for details."
                );
            }
        }

        public FactionOperationResult CreateType(string id)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            // IDs are permanent identifiers, separate from display names.
            if (!System.Text.RegularExpressions.Regex.IsMatch(
                id, @"\A[a-z][a-z0-9_-]{0,31}\z"))
            {
                return FactionOperationResult.Error(
                    "Use an ID of 1–32 characters, starting with a lowercase "
                    + "letter and containing only lowercase letters, "
                    + "numbers, underscores, or hyphens."
                );
            }

            // Check case-insensitively in case the file contains uppercase IDs.
            foreach (string existingId in config.Types.Keys)
            {
                if (string.Equals(
                    existingId, id, StringComparison.OrdinalIgnoreCase))
                {
                    return FactionOperationResult.Error(
                        $"A faction type with ID '{id}' already exists."
                    );
                }
            }

            // Copy the collection so the active configuration is unchanged
            // until the new configuration has been saved successfully.
            return SaveTypeEdit(
                id,
                new FactionTypeDefinition
                {
                    DisplayName = id
                },
                $"Created faction type '{id}' and saved the configuration.");
        }

        public FactionOperationResult SetProperty(string id, string property, string value)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            property = property.ToLowerInvariant();
            value = value.Trim();

            // Reject an unknown faction type.
            if (!config.Types.TryGetValue(id, out var original))
            {
                return FactionOperationResult.Error(
                    $"Faction type '{id}' does not exist. "
                    + "Use /factiontype list to see available IDs."
                );
            }

            // Edit a copy; only publish it after saving succeeds.
            var edited = original.Copy();

            switch (property)
            {
                case "category":
                    if (!Enum.TryParse<FactionCategory>(value, true, out var category) || !Enum.IsDefined(typeof(FactionCategory), category))
                        return FactionOperationResult.Error("Category must be Residence or Association.");
                    edited.Category = category;
                    break;

                case "allowedparenttypeids":
                    edited.AllowedParentTypeIds = value.Equals("none", StringComparison.OrdinalIgnoreCase)
                        ? new List<string>()
                        : new List<string>(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    break;

                case "childfoundingapprovallifetimeminutes":
                    if (!int.TryParse(value, out int lifetime) || lifetime < 1 || lifetime > 10080)
                        return FactionOperationResult.Error("ChildFoundingApprovalLifetimeMinutes must be between 1 and 10080.");
                    edited.ChildFoundingApprovalLifetimeMinutes = lifetime;
                    break;

                case "affiliationapprovallifetimeminutes":
                    if (!int.TryParse(value, out int affiliationMinutes) || affiliationMinutes < 1 || affiliationMinutes > 10080)
                        return FactionOperationResult.Error("AffiliationApprovalLifetimeMinutes must be between 1 and 10080.");
                    edited.AffiliationApprovalLifetimeMinutes = affiliationMinutes;
                    break;

                case "parentadmissionapprovallifetimeminutes":
                case "leadershipnominationlifetimeminutes":
                    if (!int.TryParse(value, out int lifecycleMinutes) || lifecycleMinutes < 1 || lifecycleMinutes > 10080)
                        return FactionOperationResult.Error("Lifetime must be between 1 and 10080 minutes.");
                    if (property == "parentadmissionapprovallifetimeminutes") edited.ParentAdmissionApprovalLifetimeMinutes = lifecycleMinutes;
                    else edited.LeadershipNominationLifetimeMinutes = lifecycleMinutes;
                    break;

                case "displayname":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return FactionOperationResult.Error(
                            "DisplayName cannot be blank."
                        );
                    }

                    edited.DisplayName = value;
                    break;

                case "enabled":
                    if (!bool.TryParse(value, out bool enabled))
                    {
                        return FactionOperationResult.Error(
                            "Enabled must be true or false."
                        );
                    }

                    edited.Enabled = enabled;
                    break;

                case "maxmembers":
                    if (!int.TryParse(value, out int maxMembers)
                        || maxMembers < 1)
                    {
                        return FactionOperationResult.Error(
                            "MaxMembers must be a whole number of at least 1."
                        );
                    }

                    edited.MaxMembers = maxMembers;
                    break;

                case "chartertitle":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return FactionOperationResult.Error(
                            "CharterTitle cannot be blank."
                        );
                    }

                    edited.CharterTitle = value;
                    break;

                case "chartertext":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return FactionOperationResult.Error(
                            "CharterText cannot be blank."
                        );
                    }

                    edited.CharterText = value;
                    break;

                case "admissionmode":
                    try { edited.AdmissionDefaults.Mode = FactionService.ParseAdmissionMode(value); }
                    catch (InvalidOperationException ex) { return FactionOperationResult.Error(ex.Message); }
                    break;
                case "applicationlifetimeminutes":
                case "kickblockminutes":
                    if (!int.TryParse(value, out int admissionMinutes)) return FactionOperationResult.Error("Use whole minutes.");
                    if (property.Equals("applicationlifetimeminutes", StringComparison.OrdinalIgnoreCase)) edited.AdmissionDefaults.ApplicationLifetimeMinutes = admissionMinutes;
                    else edited.AdmissionDefaults.KickBlockMinutes = admissionMinutes;
                    break;
                case "invitationlifetimeminutes":
                    if (!int.TryParse(value, out int invitationMinutes)
                        || invitationMinutes < 1
                        || invitationMinutes > 10080)
                    {
                        return FactionOperationResult.Error(
                            "InvitationLifetimeMinutes must be "
                            + "a whole number between 1 and 10080.");
                    }

                    edited.InvitationLifetimeMinutes = invitationMinutes;
                    break;

                default:
                    return FactionOperationResult.Error(
                        "Unknown property. Choose: displayName, enabled, "
                        + "category, maxMembers, admissionMode, applicationLifetimeMinutes, kickBlockMinutes, invitationlifetimeminutes, allowedParentTypeIds, childFoundingApprovalLifetimeMinutes, parentAdmissionApprovalLifetimeMinutes, affiliationApprovalLifetimeMinutes, leadershipNominationLifetimeMinutes, charterTitle, or charterText."
                    );
            }

            var candidate = config.Copy();

            return SaveTypeEdit(
                id,
                edited,
                $"Updated '{id}': {property} = {value}");
        }

        private FactionOperationResult SaveTypeEdit(
            string id,
            FactionTypeDefinition edited,
            string successMessage)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first.");
            }

            var candidate = config.Copy();

            candidate.Types[id] = edited.Copy();

            return SaveAndActivateConfiguration(
                candidate,
                successMessage);
        }

        private FactionOperationResult SaveAndActivateConfiguration(
            FactionConfig candidate,
            string successMessage)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first.");
            }

            try
            {
                ValidateConfiguration(candidate);
                ValidateWorldConfiguration?.Invoke(candidate);
            }
            catch (Exception exception)
            {
                return FactionOperationResult.Error(
                    "Change rejected: " + exception.Message);
            }

            try
            {
                api.StoreModConfig(candidate, ConfigFileName);
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] Could not save configuration: "
                    + exception);

                return FactionOperationResult.Error(
                    "Could not save the configuration change. "
                    + "The active configuration has not changed. "
                    + "Check the server log for details.");
            }

            config = candidate;

            return FactionOperationResult.Success(successMessage);
        }

        public FactionOperationResult SetRequirement(
            string id, string itemCode, int quantity, bool consume)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            // Reject ordinary input errors without throwing an exception.
            if (quantity < 1)
            {
                return FactionOperationResult.Error(
                    "Quantity must be at least 1. "
                    + "To remove a requirement, use "
                    + "/factiontype requirement remove [type] [itemcode]."
                );
            }

            if (!config.Types.TryGetValue(id, out var original))
            {
                return FactionOperationResult.Error(
                    $"Faction type '{id}' does not exist."
                );
            }

            // Reject unknown items before editing the active definition.
            if (!requirements.TryValidateItem(itemCode, out string itemError))
            {
                return FactionOperationResult.Error(itemError);
            }
            var edited = original.Copy();

            var requirement = edited.Requirements.Find(
                entry => string.Equals(
                    entry.ItemCode,
                    itemCode,
                    StringComparison.OrdinalIgnoreCase
                )
            );

            bool isNew = requirement == null;

            if (requirement == null)
            {
                edited.Requirements.Add(new FactionItemRequirement
                {
                    ItemCode = itemCode,
                    Quantity = quantity,
                    Consume = consume
                });
            }
            else
            {
                requirement.Quantity = quantity;
                requirement.Consume = consume;
            }

            string action = isNew ? "Added" : "Updated";
            string mode = consume ? "consumed" : "required but kept";

            return SaveTypeEdit(
                id,
                edited,
                $"{action} requirement for '{id}': "
                + $"{quantity} x {itemCode} ({mode})."
            );
        }

        public FactionOperationResult RemoveRequirement(string id, string itemCode)
        {
            if (!configLoaded)
            {
                return FactionOperationResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            if (!config.Types.TryGetValue(id, out var original))
            {
                return FactionOperationResult.Error(
                    $"Faction type '{id}' does not exist."
                );
            }

            var edited = original.Copy();

            int removed = edited.Requirements.RemoveAll(
                entry => string.Equals(
                    entry.ItemCode,
                    itemCode,
                    StringComparison.OrdinalIgnoreCase
                )
            );

            if (removed == 0)
            {
                return FactionOperationResult.Error(
                    $"Faction type '{id}' has no requirement for '{itemCode}'."
                );
            }

            return SaveTypeEdit(
                id,
                edited,
                $"Removed requirement '{itemCode}' from '{id}'."
            );
        }

        //END METHODS
    }
}


