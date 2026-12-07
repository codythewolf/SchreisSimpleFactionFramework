using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class FactionService
{
    private FactionOperationResult CheckAdmissionChanges(FactionWorldData candidate, IReadOnlySet<string>? mutinyAdmissions)
    {
        long now = FactionAdmissions.Now;
        foreach (var next in candidate.Factions)
        {
            var before = factionData.Factions.FirstOrDefault(f => f.Id == next.Id);
            if (before == null) continue;
            foreach (string uid in next.MemberUids.Except(before.MemberUids))
                if ((FactionAdmissions.Blocked(before, uid, now) || FactionAdmissions.Blocked(next, uid, now))
                    && mutinyAdmissions?.Contains(next.Id + ":" + uid) != true)
                    return FactionOperationResult.Error($"Admission to '{next.Name}' is blocked. Clear the restriction before granting new direct membership.");
        }
        return FactionOperationResult.Success("Admission restrictions validated.");
    }

    private static void RecordMutinyAdmission(FactionRecord faction, string uid, string separatingFactionId, long now,
        List<string> notes, HashSet<string> compelledAdmissions)
    {
        compelledAdmissions.Add(faction.Id + ":" + uid);
        if (!FactionAdmissions.Blocked(faction, uid, now)) return;
        const string reason = "Compulsory Mutiny ownership or required parent membership overrides admission restrictions";
        faction.MutinyAdmissions.RemoveAll(g => g.PlayerUid == uid);
        faction.MutinyAdmissions.Add(new(uid, separatingFactionId, now, reason));
        notes.Add($"Mutiny admission exception in '{faction.Name}' for {uid}. Existing admission restrictions remain recorded.");
    }

    internal static FactionAdmissionMode ParseAdmissionMode(string value) => value.ToLowerInvariant() switch
    {
        "invite" or "invitation" or "invitationonly" => FactionAdmissionMode.InvitationOnly,
        "open" => FactionAdmissionMode.Open,
        "application" or "applications" => FactionAdmissionMode.Application,
        _ => throw new InvalidOperationException("Use invite, open or application.")
    };

    internal FactionOperationResult AdmissionCommand(IPlayer actor, string reference, string[] p)
    {
        try
        {
            var target = AdmissionTarget(reference);
            if (p.Length == 0 || p is ["info"])
                return FactionOperationResult.Success($"Admission policy of '{target.Name}'\nMode: {target.Admission.Mode}"
                    + $" | Application lifetime: {target.Admission.ApplicationLifetimeMinutes} real minutes"
                    + $" | Kick restriction: {target.Admission.KickBlockMinutes} real minutes (0 disables). Invitations work in every mode.");
            RequireAdmissionLeader(actor, target);
            var candidate = factionData.Copy(); var changed = candidate.Factions.Single(f => f.Id == target.Id);
            switch (p)
            {
                case ["mode", var mode]:
                    changed.Admission.Mode = ParseAdmissionMode(mode);
                    if (changed.Admission.Mode != FactionAdmissionMode.Application)
                        foreach (var request in changed.Applications.Where(a => a.Pending(FactionAdmissions.Now)))
                            request.Resolve("cancelled", actor.PlayerUID, "Admission mode changed", FactionAdmissions.Now);
                    break;
                case ["applicationlifetime", var minutes]:
                    changed.Admission.ApplicationLifetimeMinutes = AdmissionMinutes(minutes); break;
                case ["kickblock", var minutes]:
                    changed.Admission.KickBlockMinutes = AdmissionMinutes(minutes); break;
                default: throw new InvalidOperationException("Use admission <faction> info, mode invite|open|application, applicationlifetime <minutes>, or kickblock <minutes>.");
            }
            changed.Admission.Validate();
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success("Admission policy saved. Existing restriction and application expiry times are unchanged.") : saved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        { return FactionOperationResult.Error(ex.Message); }
    }

    internal FactionOperationResult ApplyForMembership(IPlayer player, string reference)
    {
        try
        {
            var faction = AdmissionTarget(reference); FactionAuthorization.RequireAvailable(faction);
            if (faction.Admission.Mode != FactionAdmissionMode.Application) throw new InvalidOperationException("This faction is not accepting membership applications.");
            var eligible = CheckJoin(player.PlayerUID, faction.Id); if (!eligible.Succeeded) return eligible;
            long now = FactionAdmissions.Now;
            if (faction.Applications.Any(a => a.PlayerUid == player.PlayerUID && a.Pending(now)))
                throw new InvalidOperationException("You already have a pending application for this faction.");
            var candidate = factionData.Copy(); var changed = candidate.Factions.Single(f => f.Id == faction.Id);
            // Keep the latest outcome per applicant. Earlier requests remain in the faction audit history.
            changed.Applications.RemoveAll(a => a.PlayerUid == player.PlayerUID);
            var request = new FactionApplication { PlayerUid = player.PlayerUID, SubmittedAtUnixSeconds = now,
                ExpiresAtUnixSeconds = checked(now + faction.Admission.ApplicationLifetimeMinutes * 60L) };
            changed.Applications.Add(request);
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success($"Application submitted to '{faction.Name}' (ID={request.Id}). Alias: {RecordAlias.Format(RecordAlias.Application, request.Id)}. Expires {DateTimeOffset.FromUnixTimeSeconds(request.ExpiresAtUnixSeconds):u}. Membership begins only after approval.") : saved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        { return FactionOperationResult.Error(ex.Message); }
    }

    internal FactionOperationResult ApplicationCommand(IPlayer actor, string reference, string[] p)
    {
        try
        {
            var faction = AdmissionTarget(reference); long now = FactionAdmissions.Now;
            if (p.Length == 0 || p is ["status"])
            {
                var own = faction.Applications.SingleOrDefault(a => a.PlayerUid == actor.PlayerUID);
                return FactionOperationResult.Success(own == null ? "No application recorded for you in this faction." : DescribeApplication(own, now));
            }
            if (p.Length is 1 or 2 && p[0] == "list")
            {
                int page = AdmissionPageNumber(p);
                RequireAdmissionPermission(actor, faction, FactionPermission.ViewApplications, changing: false);
                var requests = faction.Applications.Where(a => a.Pending(now)).OrderBy(a => a.SubmittedAtUnixSeconds).ThenBy(a => a.Id).ToArray();
                return AdmissionPage("Pending applications", requests.Select(a => DescribeApplication(a, now)), page, "/faction application " + FactionCommandArguments.Quote(faction.Name) + " list");
            }
            FactionAuthorization.RequireAvailable(faction);
            if (p is ["withdraw"])
            {
                var own = faction.Applications.SingleOrDefault(a => a.PlayerUid == actor.PlayerUID && a.Pending(now));
                if (own == null) throw new InvalidOperationException("No pending application to withdraw.");
                return ResolveApplication(faction.Id, own.Id, "withdrawn", actor.PlayerUID, "Withdrawn by applicant", now);
            }
            if (p.Length is < 2 or > 3 || p[0] is not ("approve" or "reject"))
                throw new InvalidOperationException("Use application <faction> status|withdraw|list, approve <playerOrApplicationId>, or reject <playerOrApplicationId> [reason].");
            bool approve = p[0] == "approve";
            if (approve && p.Length != 2) throw new InvalidOperationException("Use approve <playerOrApplicationId>.");
            RequireAdmissionPermission(actor, faction, approve ? FactionPermission.ApproveApplications : FactionPermission.RejectApplications);
            string applicationId = RecordAlias.Resolve(RecordAlias.Application, p[1], faction.Applications.Select(a => a.Id));
            var request = faction.Applications.SingleOrDefault(a => a.Id == applicationId);
            if (request == null && !RecordAlias.IsAlias(RecordAlias.Application, p[1]))
            {
                string uid = AdmissionPlayer(p[1]);
                request = faction.Applications.SingleOrDefault(a => a.PlayerUid == uid);
            }
            if (request == null || !request.Pending(now)) throw new InvalidOperationException("No current, unexpired application matches that reference.");
            if (approve) return CommitAdmission(request.PlayerUid, faction.Id, "application", request.Id, actor);
            string reason = AdmissionReason(p.Length == 3 ? p[2] : "Rejected by faction");
            return ResolveApplication(faction.Id, request.Id, "rejected", actor.PlayerUID, reason, now);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        { return FactionOperationResult.Error(ex.Message); }
    }

    internal FactionOperationResult BlockAdmissionCommand(IPlayer actor, string reference, string[] p)
    {
        try
        {
            var faction = AdmissionTarget(reference); long now = FactionAdmissions.Now;
            if (p.Length is 1 or 2 && p[0] == "list")
            {
                int page = AdmissionPageNumber(p);
                if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), faction)
                    && !FactionRanks.Has(faction, actor.PlayerUID, FactionPermission.BlockAdmissions)
                    && !FactionRanks.Has(faction, actor.PlayerUID, FactionPermission.UnblockAdmissions))
                    throw new InvalidOperationException("Direct admission-block management permission is required.");
                var rows = faction.AdmissionBlocks.Where(b => b.Active(now)).OrderBy(b => b.PlayerUid).ThenBy(b => b.Kind)
                    .Select(b => $"{InspectionPlayerName(b.PlayerUid)} | {b.Kind} | Expires: {(b.ExpiresAtUnixSeconds is long expiry ? DateTimeOffset.FromUnixTimeSeconds(expiry).ToString("u") : "until cleared")} | {b.Reason}");
                return AdmissionPage("Active admission restrictions", rows, page, "/faction blocks " + FactionCommandArguments.Quote(faction.Name));
            }
            if (p.Length is < 2 or > 3 || p[0] is not ("block" or "unblock"))
                throw new InvalidOperationException("Use block <faction> <player> [reason], unblock <faction> <player> [all|manual|kick], or blocks <faction>.");
            bool blocking = p[0] == "block";
            RequireAdmissionPermission(actor, faction, blocking ? FactionPermission.BlockAdmissions : FactionPermission.UnblockAdmissions);
            string uid = AdmissionPlayer(p[1]);
            if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), faction)
                && (uid == actor.PlayerUID || faction.MemberUids.Contains(uid)
                    && FactionRanks.Rank(faction, uid).Precedence >= FactionRanks.Rank(faction, actor.PlayerUID).Precedence))
                throw new InvalidOperationException("Delegated block management requires a different player and, for direct members, a strictly lower rank.");
            var candidate = factionData.Copy(); var changed = candidate.Factions.Single(f => f.Id == faction.Id);
            if (blocking)
            {
                string reason = AdmissionReason(p.Length == 3 ? p[2] : "Blocked by faction");
                changed.AdmissionBlocks.RemoveAll(b => b.PlayerUid == uid && b.Kind == "manual");
                changed.AdmissionBlocks.Add(new() { PlayerUid = uid, ActorUid = actor.PlayerUID, CreatedAtUnixSeconds = now, Reason = reason });
                foreach (var request in changed.Applications.Where(a => a.PlayerUid == uid && a.Pending(now)))
                    request.Resolve("cancelled", actor.PlayerUID, "Admission blocked: " + reason, now);
            }
            else
            {
                string kind = p.Length == 3 ? p[2].ToLowerInvariant() : "all";
                if (kind is not ("all" or "manual" or "kick")) throw new InvalidOperationException("Choose all, manual or kick.");
                changed.AdmissionBlocks.RemoveAll(b => b.PlayerUid == uid && (kind == "all" || b.Kind == kind));
            }
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success(blocking ? "Admission blocked. Existing membership and inherited access are unchanged." : "Selected admission restrictions cleared. Membership is unchanged.") : saved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        { return FactionOperationResult.Error(ex.Message); }
    }

    internal FactionOperationResult JoinOpenFaction(IPlayer player, string reference)
    {
        try { var faction = AdmissionTarget(reference); return CommitAdmission(player.PlayerUID, faction.Id, "open", null, player); }
        catch (InvalidOperationException ex) { return FactionOperationResult.Error(ex.Message); }
    }

    private FactionOperationResult CommitAdmission(string uid, string factionId, string route, string? proofId, IPlayer? actor = null)
    {
        if (!IsLoaded || !types.IsLoaded) return FactionOperationResult.Error("Faction configuration or world data is unavailable.");
        var target = factionData.Factions.SingleOrDefault(f => f.Id == factionId);
        if (target == null) return FactionOperationResult.Error("The faction no longer exists.");
        var eligible = CheckJoin(uid, factionId); if (!eligible.Succeeded) return eligible;
        long now = FactionAdmissions.Now;
        if (route == "invitation")
        {
            var invitation = target.Invitations.SingleOrDefault(i => i.Id == proofId && i.TargetPlayerUid == uid);
            if (invitation == null) return FactionOperationResult.Error("The invitation no longer exists or has been replaced.");
            if (invitation.ExpiresAtUnixSeconds <= now) return FactionOperationResult.Error("The invitation expired before joining could complete.");
            if (!InvitationAuthority(target, invitation.InviterPlayerUid)) return FactionOperationResult.Error("The invitation issuer no longer has authority.");
        }
        else if (route == "open")
        {
            if (actor?.PlayerUID != uid || target.Admission.Mode != FactionAdmissionMode.Open)
                return FactionOperationResult.Error("This faction is not open to direct joining.");
        }
        else if (route == "application")
        {
            if (actor == null || !FactionAuthorization.Has(target, actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), FactionPermission.ApproveApplications))
                return FactionOperationResult.Error("Application approval permission is required.");
            if (target.Admission.Mode != FactionAdmissionMode.Application || !target.Applications.Any(a => a.Id == proofId && a.PlayerUid == uid && a.Pending(now)))
                return FactionOperationResult.Error("The application is expired, resolved, or no longer accepted by this policy.");
        }
        else return FactionOperationResult.Error("Unknown admission route.");
        if (!types.TryGetType(target.TypeId, out var type) || target.MemberUids.Count >= type.MaxMembers)
            return FactionOperationResult.Error("The faction has reached its member limit or its type is unavailable.");
        var candidate = factionData.Copy(); var changed = candidate.Factions.Single(f => f.Id == factionId);
        changed.MemberUids.Add(uid); AssignEntryRank(candidate, changed, uid);
        changed.Invitations.RemoveAll(i => i.TargetPlayerUid == uid);
        FactionAdmissions.CompleteApplication(changed, uid, actor?.PlayerUID ?? uid, now);
        var saved = SaveAndActivate(candidate); if (!saved.Succeeded) return saved;
        CheckAutomaticPromotions(uid);
        return WithSynchronization($"{InspectionPlayerName(uid)} joined '{target.Name}' as a direct member.");
    }

    private FactionOperationResult ResolveApplication(string factionId, string requestId, string state, string actor, string reason, long now)
    {
        var candidate = factionData.Copy();
        candidate.Factions.Single(f => f.Id == factionId).Applications.Single(a => a.Id == requestId).Resolve(state, actor, reason, now);
        var saved = SaveAndActivate(candidate);
        return saved.Succeeded ? FactionOperationResult.Success("Application " + state + ".") : saved;
    }
    private FactionRecord AdmissionTarget(string reference)
    {
        if (!IsLoaded || !types.IsLoaded) throw new InvalidOperationException("Faction data is unavailable.");
        return factionData.Factions.SingleOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Unknown faction.");
    }
    private string AdmissionPlayer(string reference)
        => (api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference))?.PlayerUID
            ?? throw new InvalidOperationException("Unknown player. They must have joined this server before.");
    private static void RequireAdmissionLeader(IPlayer actor, FactionRecord faction)
    {
        FactionAuthorization.RequireAvailable(faction);
        if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), faction))
            throw new InvalidOperationException("Only the faction Leader or a server administrator may configure admission policies.");
    }
    private static void RequireAdmissionPermission(IPlayer actor, FactionRecord faction, FactionPermission permission, bool changing = true)
        => FactionAuthorization.RequirePermission(faction, new Caller { Player = actor, Type = EnumCallerType.Player }, permission, changing);
    private static int AdmissionMinutes(string value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ? minutes : throw new InvalidOperationException("Use whole real-time minutes.");
    private static string AdmissionReason(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1000 || value.Any(char.IsControl) || value.IndexOfAny(['<', '>']) >= 0)
            throw new InvalidOperationException("Use a plain-text reason of 1–1000 characters.");
        return value;
    }
    private static int AdmissionPageNumber(string[] p)
        => p.Length == 1 ? 1 : int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page > 0
            ? page : throw new InvalidOperationException("Use a positive page number.");
    private static FactionOperationResult AdmissionPage(string title, IEnumerable<string> rows, int page, string command)
    {
        var list = rows.ToList(); int pages = Math.Max(1, (list.Count + 9) / 10);
        if (page > pages) throw new InvalidOperationException("Page is out of range.");
        return FactionOperationResult.Success($"{title} | Page {page}/{pages}\n"
            + (list.Count == 0 ? "None." : string.Join("\n", list.Skip((page - 1) * 10).Take(10)))
            + (page < pages ? $"\nNext: {command} {page + 1}" : ""));
    }
    private string DescribeApplication(FactionApplication a, long now)
        => $"{InspectionPlayerName(a.PlayerUid)} | {RecordAlias.Format(RecordAlias.Application, a.Id)} (ID={a.Id}) | {a.Status(now)} | Expires: {DateTimeOffset.FromUnixTimeSeconds(a.ExpiresAtUnixSeconds):u}"
            + (a.Reason == null ? "" : " | " + a.Reason);
}
