using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private static void ValidatePromotionState(FactionRecord faction)
        {
            var policy = faction.PromotionPolicy;
            if (policy == null || policy.MembershipMinutes < 0 || policy.MembershipMinutes > FactionPromotionRules.MaximumMinutes
                || policy.ServerMinutes < 0 || policy.ServerMinutes > FactionPromotionRules.MaximumMinutes
                || policy.Items == null || policy.Items.Count > 32)
                throw new InvalidOperationException("Invalid promotion policy (time: 0–5256000 minutes; at most 32 item requirements).");
            var codes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in policy.Items)
                if (item == null || !Regex.IsMatch(item.ItemCode, @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z")
                    || !codes.Add(item.ItemCode) || item.Quantity < 1 || item.Quantity > 1000000)
                    throw new InvalidOperationException("Promotion items must have unique item codes and quantities from 1 to 1000000.");
            if (faction.MemberSinceUnixSeconds == null || faction.MemberSinceUnixSeconds.Count != faction.MemberUids.Count
                || faction.MemberUids.Any(uid => !faction.MemberSinceUnixSeconds.TryGetValue(uid, out long since)
                    || since <= 0 || since > DateTimeOffset.MaxValue.ToUnixTimeSeconds()))
                throw new InvalidOperationException("Every direct member requires an uninterrupted-membership timestamp.");
        }

        internal FactionOperationResult ConfigurePromotion(IPlayer actor, string name, string[] options)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(name);
            if (target == null || !CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), target))
                return FactionOperationResult.Error("Only the faction Leader or a server administrator may configure automatic promotion.");
            if (Unavailable(target)) return FactionOperationResult.Error("Resolve faction removal or recovery first.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == target.Id);
            var policy = changed.PromotionPolicy;
            switch (options[0].ToLowerInvariant())
            {
                case "enabled" when options.Length == 2:
                    if (!bool.TryParse(options[1], out bool enabled)) return PromotionSyntax();
                    policy.Enabled = enabled; break;
                case "membershipminutes" when options.Length == 2:
                case "serverminutes" when options.Length == 2:
                    if (!int.TryParse(options[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
                        || minutes > FactionPromotionRules.MaximumMinutes) return PromotionSyntax();
                    if (options[0].Equals("membershipminutes", StringComparison.OrdinalIgnoreCase)) policy.MembershipMinutes = minutes;
                    else policy.ServerMinutes = minutes;
                    break;
                case "item" when options.Length == 4:
                    var validator = new FactionRequirementService(api);
                    if (!validator.TryValidateItem(options[1], out string error)) return FactionOperationResult.Error(error);
                    if (!int.TryParse(options[2], NumberStyles.None, CultureInfo.InvariantCulture, out int quantity)
                        || quantity < 1 || quantity > 1000000
                        || !(options[3].Equals("consume", StringComparison.OrdinalIgnoreCase) || options[3].Equals("keep", StringComparison.OrdinalIgnoreCase))) return PromotionSyntax();
                    policy.Items.RemoveAll(i => i.ItemCode == options[1]);
                    policy.Items.Add(new() { ItemCode = options[1], Quantity = quantity,
                        Consume = options[3].Equals("consume", StringComparison.OrdinalIgnoreCase) });
                    break;
                case "removeitem" when options.Length == 2:
                    if (policy.Items.RemoveAll(i => i.ItemCode == options[1]) == 0) return FactionOperationResult.Error("No such promotion requirement.");
                    break;
                case "clearitems" when options.Length == 1: policy.Items.Clear(); break;
                default: return PromotionSyntax();
            }
            try { ValidatePromotionState(changed); }
            catch (InvalidOperationException ex) { return FactionOperationResult.Error("Policy unchanged: " + ex.Message); }
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            CheckAutomaticPromotions();
            return FactionOperationResult.Success("Automatic-promotion policy saved. Current online Initiates have been checked against the new policy.");
        }

        private static FactionOperationResult PromotionSyntax() => FactionOperationResult.Error(
            "Use /faction promotion faction enabled true/false; membershipminutes/serverminutes 0–5256000; "
            + "item domain:code quantity consume/keep; removeitem domain:code; clearitems. Configure conditions before enabling.");

        private string? PromotionTimeFailure(FactionRecord faction, string uid, long now)
        {
            var policy = faction.PromotionPolicy;
            if (!FactionPromotionRules.HasElapsed(faction.MemberSinceUnixSeconds[uid], policy.MembershipMinutes, now))
                return "Faction membership duration requirement is not met.";
            if (policy.ServerMinutes > 0)
            {
                if (!FactionPromotionRules.TryFirstJoin(api.PlayerData.GetPlayerDataByUid(uid)?.FirstJoinDate, out long first))
                    return "First-server-join time is unavailable; ask a server administrator to inspect the player data.";
                if (!FactionPromotionRules.HasElapsed(first, policy.ServerMinutes, now)) return "Server tenure requirement is not met.";
            }
            return null;
        }

        internal void CheckAutomaticPromotions(string? onlyUid = null)
        {
            try { RunAutomaticPromotions(onlyUid); }
            catch (Exception ex) { api.Logger.Warning("[FactionFramework] Automatic promotion check will retry: " + ex.Message); }
        }

        private void RunAutomaticPromotions(string? onlyUid)
        {
            if (!IsLoaded) return;
            var online = api.Server.Players.Where(p => p.ConnectionState == EnumClientState.Playing
                && (onlyUid == null || p.PlayerUID == onlyUid)).Select(p => p.PlayerUID).ToHashSet(StringComparer.Ordinal);
            var candidate = factionData.Copy();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var promotions = new List<(string FactionId, string Uid)>();
            foreach (var faction in candidate.Factions.Where(f => f.PromotionPolicy.Enabled && f.PromotionPolicy.Items.Count == 0 && !Unavailable(f)))
            {
                if (!types.TryGetType(faction.TypeId, out var type) || !type.Enabled) continue;
                foreach (string uid in faction.MemberUids.Where(online.Contains))
                    if (FactionRanks.Rank(faction, uid).Kind == FactionRankKind.Initiate && PromotionTimeFailure(faction, uid, now) == null)
                    {
                        faction.RankData!.MemberRankIds[uid] = FactionRanks.Required(faction, FactionRankKind.Member).Id;
                        promotions.Add((faction.Id, uid));
                    }
            }
            if (promotions.Count == 0) return;
            var oldActor = auditActor;
            string oldAction = auditAction;
            FactionOperationResult saved;
            try { auditActor = null; auditAction = "automatic promotion"; saved = SaveAndActivate(candidate); }
            finally { auditActor = oldActor; auditAction = oldAction; }
            if (!saved.Succeeded) return;
            var result = Reconcile();
            foreach (var promotion in promotions)
            {
                var faction = factionData.Factions.Single(f => f.Id == promotion.FactionId);
                try { api.Server.Players.FirstOrDefault(p => p.PlayerUID == promotion.Uid)?.SendMessage(GlobalConstants.GeneralChatGroup,
                    $"You were promoted to {FactionRanks.Required(faction, FactionRankKind.Member).Name} in '{faction.Name}'."
                    + (result.Succeeded ? "" : " Chat synchronization is pending."), EnumChatType.Notification); }
                catch (Exception ex) { api.Logger.Warning("[FactionFramework] Promotion saved; notification failed: " + ex.Message); }
            }
        }

        internal FactionOperationResult SubmitPromotion(IServerPlayer player, string name)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            if (InventoryJournal == null) return FactionOperationResult.Error("Inventory recovery is unavailable.");
            try { InventoryJournal.EnsureReady(player); }
            catch (Exception ex) { return FactionOperationResult.Error("Promotion inventory is unavailable: " + ex.Message); }
            var target = FindFoundingParent(name);
            if (target == null || !target.MemberUids.Contains(player.PlayerUID)) return FactionOperationResult.Error("Choose a faction where you are a direct member.");
            if (Unavailable(target) || !types.TryGetType(target.TypeId, out var type) || !type.Enabled)
                return FactionOperationResult.Error("Promotion is unavailable while the faction/type is disabled, removing or recovering.");
            if (FactionRanks.Rank(target, player.PlayerUID).Kind != FactionRankKind.Initiate)
                return FactionOperationResult.Error("You are already above Initiate. No items were consumed.");
            if (!target.PromotionPolicy.Enabled) return FactionOperationResult.Error("Automatic promotion is disabled. Request manual promotion.");
            string? failure = PromotionTimeFailure(target, player.PlayerUID, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (failure != null) return FactionOperationResult.Error(failure + " No items were consumed.");
            var validator = new FactionRequirementService(api);
            foreach (var item in target.PromotionPolicy.Items)
                if (!validator.TryValidateItem(item.ItemCode, out string error)) return FactionOperationResult.Error(error);
            if (!FactionPromotionInventory.Prepare(player, target.PromotionPolicy.Items, out var plan, out string inventoryError))
                return FactionOperationResult.Error(inventoryError);
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == target.Id).RankData!.MemberRankIds[player.PlayerUID] = FactionRanks.Required(target, FactionRankKind.Member).Id;
            FactionOperationResult saved;
            try
            {
                plan.Apply();
                saved = SaveAndActivate(candidate);
            }
            catch (Exception ex)
            {
                try { plan.Restore(); plan.Notify(api); }
                catch (Exception rollback)
                {
                    plan.Notify(api);
                    return InventoryJournal.RecordInventoryReview(player, plan.Plan,
                        new OperationRollbackException("Promotion inventory restoration requires administrator review.", ex, rollback).ToString());
                }
                api.Logger.Warning("[FactionFramework] Promotion failed; inventory restored: " + ex.Message);
                return FactionOperationResult.Error("Promotion did not complete. Your items were restored.");
            }
            if (!saved.Succeeded)
            {
                if (saved.RequiresRecovery) { plan.Notify(api); return InventoryJournal.RecordInventoryReview(player, plan.Plan, saved.Message); }
                try { plan.Restore(); plan.Notify(api); return saved; }
                catch (Exception rollback)
                {
                    plan.Notify(api);
                    return InventoryJournal.RecordInventoryReview(player, plan.Plan, "Promotion inventory restoration requires review: " + rollback);
                }
            }
            plan.Notify(api);
            return WithSynchronization($"You were promoted to {FactionRanks.Required(target, FactionRankKind.Member).Name} in '{target.Name}'. Requirements fulfilled.");
        }

        private string DescribePromotionProgress(FactionRecord faction, string uid)
        {
            var policy = faction.PromotionPolicy;
            var lines = new List<string> { $"Automatic promotion: {(policy.Enabled ? "Enabled" : "Disabled")}; destination: {FactionRanks.Required(faction, FactionRankKind.Member).Name}" };
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (faction.MemberSinceUnixSeconds.TryGetValue(uid, out long since))
                lines.Add($"Uninterrupted faction membership: {DateTimeOffset.FromUnixTimeSeconds(since):yyyy-MM-dd HH:mm:ss} UTC; "
                    + $"required {policy.MembershipMinutes} minutes; remaining {Math.Max(0, policy.MembershipMinutes * 60L - (now - since))} seconds");
            if (policy.ServerMinutes > 0)
            {
                bool known = FactionPromotionRules.TryFirstJoin(api.PlayerData.GetPlayerDataByUid(uid)?.FirstJoinDate, out long first);
                lines.Add($"Server tenure: required {policy.ServerMinutes} minutes; " + (known
                    ? $"remaining {Math.Max(0, policy.ServerMinutes * 60L - (now - first))} seconds" : "first-join time unavailable"));
            }
            foreach (var item in policy.Items)
                lines.Add($"Required item: {item.Quantity} × {item.ItemCode} ({(item.Consume ? "consumed" : "kept")})");
            if (policy.Items.Count != 0) lines.Add($"Submit all requirements when ready: /faction submitpromotion {FactionCommandArguments.Quote(faction.Name)}");
            return string.Join("\n", lines);
        }

        internal FactionOperationResult InspectPromotion(IPlayer actor, string name)
        {
            var selected = SelectInspectionFaction(actor, name, out var faction);
            return !selected.Succeeded ? selected : FactionOperationResult.Success(DescribePromotionProgress(faction!, actor.PlayerUID));
        }
    }

    internal sealed class FactionPromotionListener : IDisposable
    {
        private readonly ICoreServerAPI api;
        private readonly FactionService factions;
        private readonly long listener;
        private bool disposed;
        internal FactionPromotionListener(ICoreServerAPI api, FactionService factions)
        {
            this.api = api; this.factions = factions;
            api.Event.PlayerNowPlaying += OnPlayer;
            listener = api.Event.RegisterGameTickListener(_ => Check(null), 30000);
        }
        private void OnPlayer(IServerPlayer player) => api.Event.EnqueueMainThreadTask(() =>
        {
            // PlayerNowPlaying fires before the engine finishes updating its
            // connection state. Evaluate after that transition, not mid-login.
            if (!disposed) Check(player.PlayerUID);
        }, "faction-promotion-login");
        private void Check(string? uid)
        {
            try { factions.CheckAutomaticPromotions(uid); }
            catch (Exception ex) { api.Logger.Warning("[FactionFramework] Automatic promotion check will retry: " + ex.Message); }
        }
        public void Dispose() { disposed = true; api.Event.PlayerNowPlaying -= OnPlayer; api.Event.UnregisterGameTickListener(listener); }
    }
}
