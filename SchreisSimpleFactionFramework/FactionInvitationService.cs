using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Config;


namespace FactionFramework
{
    public sealed class FactionInvitationService
    {
        private readonly ICoreServerAPI api;
        private readonly FactionTypeService types;
        private readonly FactionService factions;
        public FactionInvitationService(
            ICoreServerAPI api,
            FactionTypeService types,
            FactionService factions)
        {
            this.api = api;
            this.types = types;
            this.factions = factions;
        }

        // METHODS

        public FactionOperationResult Invite(
            IPlayer inviter,
            string requestedPlayerName, string? requestedFactionName = null)
        {
            if (!types.IsLoaded || !factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction configuration or world data is unavailable.");
            }

            var selection = factions.SelectPermissionFaction(inviter, requestedFactionName, FactionPermission.Invite, out var faction);
            if (!selection.Succeeded || faction == null) return selection;

            if (!factions.InvitationAuthority(faction, inviter.PlayerUID))
            {
                return FactionOperationResult.Error(
                    "Your rank cannot issue invitations.");
            }

            if (faction.RemovalPending
                || faction.MembershipRecovery != null)
            {
                return FactionOperationResult.Error(
                    "Invitations are unavailable while "
                    + "faction removal or recovery is pending.");
            }

            if (!types.TryGetType(faction.TypeId, out var type))
            {
                return FactionOperationResult.Error(
                    "This faction's type definition is unavailable.");
            }

            if (faction.MemberUids.Count >= type.MaxMembers)
            {
                return FactionOperationResult.Error(
                    "Your faction has reached its member limit.");
            }

            string playerName = (requestedPlayerName ?? "").Trim();

            if (playerName.Length == 0)
            {
                return FactionOperationResult.Error(
                    "Enter the player name to invite.");
            }

            var target =
                api.PlayerData.GetPlayerDataByLastKnownName(playerName);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    $"Player '{playerName}' is not known to this server. "
                    + "Use their last recorded player name.");
            }

            if (target.PlayerUID == inviter.PlayerUID)
            {
                return FactionOperationResult.Error(
                    "You cannot invite yourself.");
            }

            var eligible = factions.CheckJoin(target.PlayerUID, faction.Id);
            if (!eligible.Succeeded) return eligible;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset expires =
                now.AddMinutes(faction.InvitationLifetimeMinutes ?? type.InvitationLifetimeMinutes);

            var invitation = new FactionInvitationRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                TargetPlayerUid = target.PlayerUID,
                InviterPlayerUid = inviter.PlayerUID,
                CreatedAtUnixSeconds = now.ToUnixTimeSeconds(),
                ExpiresAtUnixSeconds = expires.ToUnixTimeSeconds()
            };

            FactionOperationResult stored =
                factions.StoreInvitation(faction.Id, invitation);

            if (!stored.Succeeded)
            {
                return stored;
            }

            NotifyInvitationRecipient(invitation.TargetPlayerUid, faction.Name);

            return FactionOperationResult.Success(
                $"Invitation saved for '{target.LastKnownPlayername}' "
                + $"to join '{faction.Name}'. "
                + $"It expires in {faction.InvitationLifetimeMinutes ?? type.InvitationLifetimeMinutes} minutes. "
                + "No membership has been changed.");
        }

        public FactionOperationResult Accept(IServerPlayer player, string requestedFactionName)
        {
            var check = PrepareAcceptance(player, requestedFactionName, out var faction, out var invitation);
            if (!check.Succeeded) return check;
            return factions.CommitInvitationAcceptance(player.PlayerUID, faction!.Id, invitation!.Id);
        }

        public FactionOperationResult CheckAcceptance(IServerPlayer player, string requestedFactionName)
            => PrepareAcceptance(player, requestedFactionName, out _, out _);

        internal FactionOperationResult PrepareAcceptance(
            IPlayer player,
            string requestedFactionName,
            out FactionRecord? preparedFaction,
            out FactionInvitationRecord? preparedInvitation)
        {
            preparedFaction = null;
            preparedInvitation = null;

            //Checks if FactionTypes and Factions are  loaded
            if (!types.IsLoaded || !factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction configuration or world data is unavailable.");
            }

            string name = Regex.Replace(
                (requestedFactionName ?? "").Trim(),
                @" +",
                " ");

            //Checks if faction name has been specified.
            if (name.Length == 0)
            {
                return FactionOperationResult.Error(
                    "Enter the name of the inviting faction.");
            }

            FactionRecord? faction = factions.GetFactions().Find(
                entry => string.Equals(
                    entry.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase));

            if (faction == null)
            {
                return FactionOperationResult.Error(
                    $"Faction '{name}' does not exist.");
            }

            if (faction.RemovalPending
                || faction.MembershipRecovery != null)
            {
                return FactionOperationResult.Error(
                    "This faction cannot accept members "
                    + "while removal or recovery is pending.");
            }

            FactionInvitationRecord? invitation =
                faction.Invitations.Find(
                    entry => entry.TargetPlayerUid == player.PlayerUID);

            if (invitation == null)
            {
                return FactionOperationResult.Error(
                    $"You do not have an invitation from '{faction.Name}'.");
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (invitation.ExpiresAtUnixSeconds <= now)
            {
                return FactionOperationResult.Error(
                    "This invitation has expired. "
                    + "Ask the faction leader for another invitation.");
            }

            if (!factions.InvitationAuthority(faction, invitation.InviterPlayerUid))
            {
                return FactionOperationResult.Error(
                    "The invitation issuer no longer has invitation authority. "
                    + "Ask the current leader for another invitation.");
            }

            if (!types.TryGetType(faction.TypeId, out var type))
            {
                return FactionOperationResult.Error(
                    "The faction's type definition is unavailable.");
            }

            if (faction.MemberUids.Count >= type.MaxMembers)
            {
                return FactionOperationResult.Error(
                    "The faction has reached its member limit. "
                    + "Your invitation does not reserve a member slot.");
            }

            var eligibility = factions.CheckJoin(player.PlayerUID, faction.Id);
            if (!eligibility.Succeeded) return eligibility;

            preparedFaction = faction;
            preparedInvitation = invitation.Copy();

            return FactionOperationResult.Success(
                $"Your invitation to '{faction.Name}' passes "
                + "the current eligibility checks.");
        }

        public FactionOperationResult RecoverAcceptance(IServerPlayer player) => factions.Reconcile();

        internal FactionOperationResult TestAcceptanceRecovery(IServerPlayer player)
            => FactionOperationResult.Error("Rollback diagnostics retired: use reconciliation tests and /factionsync.");

        public FactionOperationResult Decline(
            IPlayer player,
            string requestedFactionName)
        {
            if (!factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            string factionName = Regex.Replace(
                requestedFactionName.Trim(),
                @" +",
                " ");

            if (string.IsNullOrWhiteSpace(factionName))
            {
                return FactionOperationResult.Error(
                    "Specify the faction whose invitation "
                    + "you want to decline.");
            }

            FactionRecord? faction = factions.GetFactions().Find(
                candidate => string.Equals(
                    candidate.Name,
                    factionName,
                    StringComparison.OrdinalIgnoreCase));

            if (faction == null)
            {
                return FactionOperationResult.Error(
                    $"Faction '{factionName}' was not found.");
            }

            return factions.RemovePlayerInvitation(
                faction.Id,
                player.PlayerUID);
        }

        public FactionOperationResult Revoke(
            IPlayer player,
            string requestedPlayerName, string? requestedFactionName = null)
        {
            if (!factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var selection = factions.SelectPermissionFaction(player, requestedFactionName, FactionPermission.RevokeInvitations, out var faction);
            if (!selection.Succeeded || faction == null) return selection;

            if (!player.HasPrivilege(Privilege.controlserver) && !FactionRanks.Has(faction, player.PlayerUID, FactionPermission.RevokeInvitations))
            {
                return FactionOperationResult.Error(
                    "Your rank cannot revoke invitations.");
            }

            string playerName = requestedPlayerName.Trim();

            if (string.IsNullOrWhiteSpace(playerName))
            {
                return FactionOperationResult.Error(
                    "Specify the player whose invitation "
                    + "you want to revoke.");
            }

            var targetPlayer =
                api.PlayerData.GetPlayerDataByLastKnownName(playerName);

            if (targetPlayer == null)
            {
                return FactionOperationResult.Error(
                    $"No known player named '{playerName}' was found.");
            }

            FactionOperationResult result = factions.RevokeInvitation(
                faction.Id,
                player.PlayerUID,
                targetPlayer.PlayerUID);

            if (!result.Succeeded)
            {
                return result;
            }

            return FactionOperationResult.Success(
                $"You revoked the invitation for "
                + $"'{targetPlayer.LastKnownPlayername}' "
                + $"to join '{faction.Name}'.");
        }

        public FactionOperationResult ListInvitations(IPlayer player)
        {
            if (!factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var records = factions.GetFactions();

            records.Sort((left, right) =>
                string.Compare(
                    left.Name,
                    right.Name,
                    StringComparison.OrdinalIgnoreCase));

            var lines = new System.Collections.Generic.List<string>();

            foreach (var faction in records)
            {
                if (faction.RemovalPending
                    || faction.MembershipRecovery != null)
                {
                    continue;
                }

                foreach (var invitation in faction.Invitations)
                {
                    if (invitation.TargetPlayerUid != player.PlayerUID
                        || invitation.ExpiresAtUnixSeconds <= now
                        || !factions.InvitationAuthority(faction, invitation.InviterPlayerUid))
                    {
                        continue;
                    }

                    DateTimeOffset expires =
                        DateTimeOffset.FromUnixTimeSeconds(
                            invitation.ExpiresAtUnixSeconds);

                    lines.Add(
                        $"{faction.Name} | Expires: "
                        + expires.ToString(
                            "yyyy-MM-dd HH:mm:ss 'UTC'",
                            System.Globalization.CultureInfo.InvariantCulture));
                }
            }

            if (lines.Count == 0)
            {
                return FactionOperationResult.Success(
                    "You have no unexpired invitations from current faction "
                    + "leaders whose factions are not pending removal or recovery.");
            }

            lines.Insert(0, "Your unexpired faction invitations:");

            lines.Add(
                "Invitations do not reserve member slots. "
                + "Joining requirements will be checked again on acceptance.");

            return FactionOperationResult.Success(
                string.Join("\n", lines));
        }

        public FactionOperationResult ListOutgoingInvitations(
            IPlayer player, string? requestedFactionName = null)
        {
            if (!factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var selection = factions.SelectPermissionFaction(player, requestedFactionName, FactionPermission.Invite, out var faction);
            if (!selection.Succeeded || faction == null) return selection;

            if (!player.HasPrivilege(Privilege.controlserver) && !FactionRanks.Has(faction, player.PlayerUID, FactionPermission.Invite))
            {
                return FactionOperationResult.Error(
                    "Your rank cannot view outgoing invitations.");
            }

            if (faction.Invitations.Count == 0)
            {
                return FactionOperationResult.Success(
                    $"'{faction.Name}' has no stored invitations.");
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var lines = new List<string>
    {
        $"Stored invitations from '{faction.Name}':"
    };

            foreach (var invitation in faction.Invitations)
            {
                var recipient = api.PlayerData.GetPlayerDataByUid(
                    invitation.TargetPlayerUid);

                string recipientName =
                    recipient?.LastKnownPlayername ?? "";

                if (string.IsNullOrWhiteSpace(recipientName))
                {
                    recipientName = $"UID: {invitation.TargetPlayerUid}";
                }

                string status;

                if (invitation.ExpiresAtUnixSeconds <= now)
                {
                    status = "Expired";
                }
                else if (!factions.InvitationAuthority(faction, invitation.InviterPlayerUid))
                {
                    status = "Previous leader — must be reissued";
                }
                else
                {
                    status = "Unexpired";
                }

                string expires = DateTimeOffset
                    .FromUnixTimeSeconds(invitation.ExpiresAtUnixSeconds)
                    .ToString(
                        "yyyy-MM-dd HH:mm:ss 'UTC'",
                        CultureInfo.InvariantCulture);

                lines.Add(
                    $"{recipientName} | {status} | Expires: {expires}");
            }

            lines.Add(
                "Use /faction revoke [playername] to withdraw an invitation. "
                + "Unexpired invitations do not reserve membership slots.");

            return FactionOperationResult.Success(
                string.Join("\n", lines));
        }

        private void NotifyInvitationRecipient(
            string targetPlayerUid,
            string factionName)
        {
            try
            {
                foreach (IServerPlayer onlinePlayer in api.Server.Players)
                {
                    if (onlinePlayer.PlayerUID != targetPlayerUid
                        || onlinePlayer.ConnectionState
                            != EnumClientState.Playing)
                    {
                        continue;
                    }

                    onlinePlayer.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        $"You have been invited to join '{factionName}'. "
                        + "Use /faction invitations to view your invitations. "
                        + $"To join, use /faction accept {FactionCommandArguments.Quote(factionName)}. "
                        + $"To decline, use /faction decline {FactionCommandArguments.Quote(factionName)}.",
                        EnumChatType.Notification);

                    return;
                }
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] An invitation was saved, "
                    + "but its recipient notification failed for "
                    + $"{targetPlayerUid}: {exception}");
            }
        }

        internal void OnPlayerNowPlaying(IServerPlayer player)
        {
            try
            {
                /*TEMP DEBUG EVENT; REMOVE AFTER TEST
                    api.Logger.Notification(
                        "[FactionFramework] Invitation login check reached for "
                        + player.PlayerUID);
                */

                if (!factions.IsLoaded)
                {
                    return;
                }

                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                int invitationCount = 0;

                foreach (var faction in factions.GetFactions())
                {
                    if (faction.RemovalPending
                        || faction.MembershipRecovery != null)
                    {
                        continue;
                    }

                    foreach (var invitation in faction.Invitations)
                    {
                        if (invitation.TargetPlayerUid != player.PlayerUID
                            || invitation.ExpiresAtUnixSeconds <= now
                            || !factions.InvitationAuthority(faction, invitation.InviterPlayerUid))
                        {
                            continue;
                        }

                        invitationCount++;
                    }
                }

                if (invitationCount == 0)
                {
                    return;
                }

                string invitationLabel = invitationCount == 1
                    ? "invitation"
                    : "invitations";

                player.SendMessage(
                    GlobalConstants.GeneralChatGroup,
                    $"You have {invitationCount} unexpired faction "
                    + $"{invitationLabel}. "
                    + "Use /faction invitations to view them.",
                    EnumChatType.Notification);
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] Could not check invitation "
                    + $"reminders for {player.PlayerUID}: {exception}");
            }
        }

        // END METHODS
    }
}
