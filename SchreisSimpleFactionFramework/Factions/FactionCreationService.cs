using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    internal sealed record CharterFoundingQuote(string Configuration, long Paid, long Change);
    internal sealed record CharterFoundingConfirmation(ItemSlot Slot, CharterFoundingQuote Quote);

    public sealed class FactionCreationService
    {
        private readonly ICoreServerAPI api;

        private readonly FactionTypeService types;

        private readonly FactionService factions;

        private readonly FactionRequirementService requirements;

        private readonly FactionCharterService charters;

        private readonly FactionGroupService groups;

        private readonly CurrencyService currency;
        internal JournalGameplayFees? GameplayFees { get; set; }
        private CurrencyCost? FoundingCost(string typeId) => GameplayFees == null ? currency.FoundingCost(typeId) : GameplayFees.FoundingCost(typeId);

        private readonly HashSet<string> pendingPlayers =
            new HashSet<string>(StringComparer.Ordinal);

        public FactionCreationService(
            ICoreServerAPI api,
            FactionTypeService types,
            FactionService factions,
            FactionRequirementService requirements,
            FactionCharterService charters,
            FactionGroupService groups,
            CurrencyService currency)
        {
            this.api = api;
            this.types = types;
            this.factions = factions;
            this.requirements = requirements;
            this.charters = charters;
            this.groups = groups;
            this.currency = currency;
        }

        // METHODS


        public void Create(
            TextCommandCallingArgs request,
            string typeId,
            string requestedName,
            System.Action<FactionOperationResult> onComplete,
            string? requestedParentName = null)
            => Create(request, typeId, requestedName, onComplete, requestedParentName, null);

        internal void CreateFromCharter(IServerPlayer player, string typeId, string name,
            CharterFoundingConfirmation confirmation, Action<FactionOperationResult> onComplete)
            => Create(new TextCommandCallingArgs { Caller = new Caller { Type = EnumCallerType.Player, Player = player } },
                typeId, name, onComplete, null, confirmation);

        internal BlankCharterType? CharterType(string typeId)
            => types.IsLoaded && factions.IsLoaded && types.TryGetType(typeId, out var type) && type.Enabled
                ? new() { Id = typeId, Name = type.DisplayName }
                : null;

        internal FactionOperationResult ReviewCharter(IPlayer player, string typeId, string name,
            ItemSlot blankSlot, out CharterFoundingQuote? quote)
        {
            quote = null;
            var result = PrepareCreation(player, typeId, name, out var record, out var inventory, blankCharterSlot: blankSlot);
            if (!result.Succeeded) return result;
            if (!types.TryGetType(typeId, out var type)) return FactionOperationResult.Error("This faction type is unavailable.");

            quote = CaptureQuote(inventory);
            var lines = new List<string> { $"Found {record.Name} as an independent {type.DisplayName}.", "", "1 Blank Charter becomes a signed charter." };
            foreach (var requirement in type.Requirements)
            {
                var item = api.World.GetItem(new AssetLocation(requirement.ItemCode));
                string nameOfItem = item == null ? requirement.ItemCode : new ItemStack(item).GetName();
                lines.Add($"{requirement.Quantity} × {nameOfItem} ({(requirement.Consume ? "consumed" : "kept")})");
            }
            if (FoundingCost(typeId) is { } cost && inventory.Payment is { } payment)
            {
                string Format(long amount) => GameplayFees == null
                    ? currency.FormatAmount(cost.CurrencyId, amount) : GameplayFees.FormatAmount(cost.CurrencyId, amount);
                lines.Add($"Fee: {Format(cost.BaseUnits)}. Deduct: {Format(payment.Paid)}. Change: {Format(payment.Change)}.");
            }
            return FactionOperationResult.Success(string.Join("\n", lines));
        }

        private CharterFoundingQuote CaptureQuote(FactionCreationInventory inventory)
            => new(CaptureConfiguration(), inventory.Payment?.Paid ?? 0, inventory.Payment?.Change ?? 0);

        private void Create(TextCommandCallingArgs request, string typeId, string requestedName,
            Action<FactionOperationResult> onComplete, string? requestedParentName, CharterFoundingConfirmation? confirmation)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(FactionOperationResult.Error(
                    "Faction creation requires a server player."));
                return;
            }

            if (!pendingPlayers.Add(player.PlayerUID))
            {
                onComplete(FactionOperationResult.Error(
                    "Your previous faction creation request is still pending."));
                return;
            }

            bool finished = false;

            void Finish(FactionOperationResult result)
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                pendingPlayers.Remove(player.PlayerUID);
                onComplete(result);
            }

            void FailAndCleanUp(
                string message,
                int groupId,
                string groupName)
            {
                RollbackCreatedGroup(
                    request,
                    groupId,
                    groupName,
                    cleanupResult =>
                    {
                        if (cleanupResult.Succeeded)
                        {
                            Finish(FactionOperationResult.Error(
                                message + " The newly created group was removed."));
                            return;
                        }

                        api.Logger.Error(
                            "[FactionFramework] Founding cleanup failed. "
                            + $"Group: {groupName} | ID: {groupId} | "
                            + cleanupResult.Message);

                        Finish(FactionOperationResult.Error(
                            message
                            + " Native group cleanup also failed. "
                            + "An administrator must inspect the server log."));
                    });
            }

            try
            {
                FactionOperationResult preparation = PrepareCreation(
                    player,
                    typeId,
                    requestedName,
                    out FactionRecord initialRecord,
                    out var initialInventory, requestedParentName: requestedParentName, blankCharterSlot: confirmation?.Slot);

                if (!preparation.Succeeded)
                {
                    Finish(preparation);
                    return;
                }

                string configuration = CaptureConfiguration();
                if (!QuoteMatches(confirmation, initialInventory, configuration))
                {
                    Finish(FactionOperationResult.Error("Founding costs or payment changed. Review the charter again."));
                    return;
                }

                string groupName =
                    "FF_" + initialRecord.Id.Substring(0, 16);

                groups.CreateOwnedGroup(
                    request,
                    groupName,
                    (groupResult, groupId) =>
                    {
                        if (finished) return;
                        try
                        {
                            if (!groupResult.Succeeded)
                            {
                                // A failure may still leave a partially created group.
                                if (groupId.HasValue)
                                {
                                    FailAndCleanUp(
                                        groupResult.Message,
                                        groupId.Value,
                                        groupName);
                                }
                                else
                                {
                                    Finish(groupResult);
                                }

                                return;
                            }

                            if (!groupId.HasValue)
                            {
                                Finish(FactionOperationResult.Error(
                                    "Group creation returned no group ID. "
                                    + "Ask an administrator to inspect native groups."));
                                return;
                            }

                            if (player.ConnectionState != EnumClientState.Playing)
                            {
                                FailAndCleanUp(
                                    "Faction creation cancelled: player is no longer playing.",
                                    groupId.Value,
                                    groupName);
                                return;
                            }

                            if (configuration != CaptureConfiguration())
                            {
                                FailAndCleanUp(
                                    "Faction configuration changed. Please try again.",
                                    groupId.Value,
                                    groupName);
                                return;
                            }

                            FactionOperationResult refreshed = PrepareCreation(
                                player,
                                typeId,
                                requestedName,
                                out FactionRecord record,
                                out FactionCreationInventory inventory,
                                initialRecord.Id, requestedParentName, initialRecord.ParentResidenceId, confirmation?.Slot);

                            if (!refreshed.Succeeded)
                            {
                                FailAndCleanUp(
                                    refreshed.Message,
                                    groupId.Value,
                                    groupName);
                                return;
                            }

                            if (!QuoteMatches(confirmation, inventory, configuration))
                            {
                                FailAndCleanUp("Founding payment changed. Review the charter again.", groupId.Value, groupName);
                                return;
                            }

                            record.NativeGroupId = groupId.Value;
                            try
                            {
                                var nativeGroup = api.Groups.PlayerGroupsById[groupId.Value];
                                FactionNativeGroupNaming.Reconcile(api, record, nativeGroup);
                                groupName = nativeGroup.Name;
                            }
                            catch (Exception ex)
                            {
                                // Rename may already have changed the presentation name.
                                if (api.Groups.PlayerGroupsById.TryGetValue(groupId.Value, out var partial))
                                    groupName = partial.Name;
                                FailAndCleanUp("Could not name the native group: " + ex.Message,
                                    groupId.Value, groupName);
                                return;
                            }

                            FactionOperationResult committed =
                                CommitCreation(request.Caller, record, inventory, confirmation != null);

                            if (!committed.Succeeded)
                            {
                                if (committed.RequiresRecovery) { Finish(committed); return; }
                                FailAndCleanUp(
                                    committed.Message,
                                    groupId.Value,
                                    groupName);
                                return;
                            }

                            Finish(committed);
                        }
                        catch (Exception exception)
                        {
                            api.Logger.Error(
                                "[FactionFramework] Unexpected founding error. "
                                + $"Faction: {initialRecord.Id} | "
                                + $"Group: {groupName} | ID: {groupId} | "
                                + exception);

                            Finish(FactionOperationResult.Error(
                                "An unexpected founding error occurred. "
                                + "Check /faction info and ask an administrator "
                                + "to inspect the log before retrying."));
                        }
                    });
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] Could not run faction creation: "
                    + exception);

                Finish(FactionOperationResult.Error(
                    "Faction creation encountered an unexpected error. "
                    + "Check the server log before retrying."));
            }
        }

        private static bool QuoteMatches(CharterFoundingConfirmation? confirmation, FactionCreationInventory inventory,
            string configuration)
            => confirmation == null || confirmation.Quote == new CharterFoundingQuote(configuration,
                inventory.Payment?.Paid ?? 0, inventory.Payment?.Change ?? 0);

        private FactionOperationResult PrepareCreation(
            IPlayer player,
            string typeId,
            string requestedName,
            out FactionRecord record,
            out FactionCreationInventory inventory,
            string? factionId = null, string? requestedParentName = null,
            string? expectedParentId = null, ItemSlot? blankCharterSlot = null)
        {
            record = null!;
            inventory = null!;

            if (!types.IsLoaded || !factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction configuration or world data is unavailable.");
            }

            if (!types.TryGetType(typeId, out FactionTypeDefinition type))
            {
                return FactionOperationResult.Error(
                    $"Unknown faction type '{typeId}'.");
            }

            if (!type.Enabled)
            {
                return FactionOperationResult.Error(
                    $"Faction type '{typeId}' is disabled.");
            }

            if (blankCharterSlot != null && !ReferenceEquals(blankCharterSlot, ItemBlankFactionCharter.HeldSlot(player)))
                return FactionOperationResult.Error("Keep the Blank Charter in the selected hotbar slot and review it again.");

            if (blankCharterSlot != null && ItemBlankFactionCharter.ReadType(blankCharterSlot.Itemstack) != typeId)
                return FactionOperationResult.Error("The Blank Charter's faction type changed. Reopen it and review again.");

            string name = Regex.Replace(
                (requestedName ?? "").Trim(),
                @" +",
                " ");

            if (!Regex.IsMatch(
                name,
                @"\A[\p{L}\p{N}][\p{L}\p{N} '\-]{2,47}\z"))
            {
                return FactionOperationResult.Error(
                    "Faction names must contain 3–48 characters, start with " +
                    "a letter or number, and contain only letters, numbers, " +
                    "spaces, apostrophes, or hyphens.");
            }

            foreach (FactionRecord existing in factions.GetFactions())
            {
                if (string.Equals(existing.Id, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                    existing.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return FactionOperationResult.Error(
                        $"A faction name or stable ID '{name}' is already in use.");
                }


            }

            if (!type.Requirements.Exists(requirement => requirement.Consume) && FoundingCost(typeId) == null)
            {
                return FactionOperationResult.Error(
                    "This faction type must have at least one consumed " +
                    "item or currency requirement before it can be founded.");
            }

            FactionOperationResult requirementResult =
                requirements.CheckPlayerRequirements(player, typeId, type, GameplayFees);

            if (!requirementResult.Succeeded)
            {
                return requirementResult;
            }

            record = new FactionRecord
            {
                Id = factionId ?? Guid.NewGuid().ToString("N"),
                Name = name,
                TypeId = typeId,
                LeaderUid = player.PlayerUID,
                Admission = type.AdmissionDefaults.Copy(),
                MemberUids = new List<string>
        {
            player.PlayerUID
        }
            };

            if (requestedParentName != null)
            {
                var admission = factions.CheckChildFounding(player.PlayerUID,
                    player.HasPrivilege(Privilege.controlserver), typeId, requestedParentName,
                    expectedParentId, out var parent);
                if (!admission.Succeeded) return admission;
                record.ParentResidenceId = parent!.Id;
            }

            var membershipCheck = factions.CheckNewFaction(record);
            if (!membershipCheck.Succeeded) return membershipCheck;

            if (!charters.TryBuild(
                record,
                type,
                player,
                out ItemStack charter,
                out string charterError))
            {
                return FactionOperationResult.Error(charterError);
            }

            if (!FactionCreationInventory.TryPrepare(
                player,
                type,
                charter,
                currency, typeId, api.World,
                out inventory,
                out string inventoryError, GameplayFees, blankCharterSlot))
            {
                return FactionOperationResult.Error(inventoryError);
            }

            return FactionOperationResult.Success(
                "Faction creation prepared.");
        }

        private string CaptureConfiguration()
        {
            return JsonSerializer.Serialize(types.GetTypes())
                + "\n"
                + JsonSerializer.Serialize(types.GetCharterTags()) + "\n" + (GameplayFees?.CatalogueFingerprint ?? currency.Fingerprint);
        }

        private void RollbackCreatedGroup(
            TextCommandCallingArgs request,
            int groupId,
            string expectedName,
            System.Action<FactionOperationResult> onComplete)
        {
            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId,
                out var originalGroup)
                || originalGroup.Name != expectedName)
            {
                onComplete(FactionOperationResult.Error(
                    "The expected group could not be verified for cleanup."));
                return;
            }

            groups.DisbandOwnedGroup(
                request,
                groupId,
                false,
                requestResult =>
                {
                    if (!requestResult.Succeeded)
                    {
                        onComplete(requestResult);
                        return;
                    }

                    if (!api.Groups.PlayerGroupsById.TryGetValue(
                        groupId,
                        out var currentGroup)
                        || !ReferenceEquals(originalGroup, currentGroup)
                        || currentGroup.Name != expectedName)
                    {
                        onComplete(FactionOperationResult.Error(
                            "The group changed before cleanup could be confirmed."));
                        return;
                    }

                    groups.DisbandOwnedGroup(
                        request,
                        groupId,
                        true,
                        onComplete);
                });
        }

        private FactionOperationResult CommitCreation(
            Caller caller,
            FactionRecord record,
            FactionCreationInventory inventory, bool fromCharter)
        {
            var player = api.World.PlayerByUid(record.LeaderUid);
            if (player == null) return FactionOperationResult.Error("Founding player is unavailable.");
            var cost = FoundingCost(record.TypeId);
            FactionOperationResult Store() => fromCharter
                ? factions.WithAuditActor(player, "faction found with blank charter", () => factions.AddFaction(record))
                : factions.AddFaction(record);
            FactionOperationResult storageResult;
            if (GameplayFees is { } fees)
                storageResult = fees.Execute(caller, record.Id, GameplayFeeKind.FoundFaction, record.Id, null, null,
                    cost == null ? [] : [cost], inventory.Plan, Store, DateTimeOffset.UtcNow);
            else
            {
                var economy = currency.TransactionEconomy;
                if (economy == null) return FactionOperationResult.RecoveryRequired("Founding transaction service unavailable.");
                var fee = new ConditionalFee("founding", record.Id, cost == null ? [] : [cost], null);
                storageResult = economy.ExecuteFee(player, record.Id, fee, $"Found faction {record.Id} of type {record.TypeId}.",
                    inventory.Plan, Store);
            }
            if (!storageResult.Succeeded) return storageResult;

            return factions.WithSynchronization(
                $"You founded '{record.Name}'" + (record.ParentResidenceId == null ? "" :
                    $" beneath '{factions.GetFactions().Find(f => f.Id == record.ParentResidenceId)?.Name}'")
                + " and became its leader. " +
                "Your charter has been placed in your hotbar." +
                (storageResult.Message.StartsWith("Action completed.", StringComparison.Ordinal) ? " " + storageResult.Message : ""));
        }

        /* END METHODS */
    }
}
