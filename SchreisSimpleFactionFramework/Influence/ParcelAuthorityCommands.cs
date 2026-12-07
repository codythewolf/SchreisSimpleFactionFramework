using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelAuthorityService
{
    private sealed record CommandQuote(string Id, string Actor, string Kind, string Reference, string Basis, long SourceSequence, DateTimeOffset Expires,
        string? FactionId = null, ParcelEstablishmentAuthorization? Authorization = null, FactionEstablishmentPolicy? Policy = null, string? Governor = null, TerritoryLandSelection? Selection = null);
    private readonly PreviewStore<CommandQuote> commandQuotes = new(q => q.Expires, q => q.Id, q => q.Actor);
    private static FactionOperationResult Failure(Exception e) => RecoveryRequiredException.Contains(e) ? FactionOperationResult.RecoveryRequired(e.Message) : FactionOperationResult.Error(e.Message);
    private string Owner(string kind, string reference)
    {
        if (kind == "faction") return Faction(reference).Id;
        if (kind != "player") throw new InvalidOperationException("Owner kind must be player or faction.");
        return (api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference))?.PlayerUID ?? throw new InvalidOperationException("Unknown player name or UID.");
    }
    private ParcelAuthorityWorldData Data() { EnsureReady(); return parcels.AuthoritySnapshot().Authority; }
    private static string ChoiceBasis(ParcelRecord parcel, ParcelTerritorialState state)
        => ParcelService.Fingerprint(parcel) + JsonSerializer.Serialize(state);
    private string ChoicePreview(Caller caller, ParcelRecord parcel, string reference)
    {
        parcels.RequireAuthorityChoice(caller, parcel); var data = Data(); var state = data.Parcels[parcel.Id];
        var result = ParcelAuthorityResolver.Resolve(state, data.Source); string id = Faction(reference).Id;
        if (result.Candidates.Count < 2 || !result.Candidates.Contains(id)) throw new InvalidOperationException("Selection must name a final tied candidate; automatic precedence cannot be overridden.");
        string token = PreviewConfirmation.NewToken(); commandQuotes[Actor(caller)] = new(token, Actor(caller), "choice", parcel.Id, ChoiceBasis(parcel, state), data.SourceSequence, now().AddSeconds(60), Governor: id);
        return "Choose governing faction: " + Faction(id).Name + " | Parcel: " + parcel.Name
            + $"\nConfirm within 60 seconds by typing: /parcel authority confirm {FactionCommandArguments.Quote(parcel.Name)} {FactionCommandArguments.Quote(Faction(id).Name)}"
            + "\nFull-token confirmation:\n/parcel authority confirm " + token;
    }
    public FactionOperationResult HandleAuthority(Caller caller, string[] args)
    {
        try
        {
            if (args is ["confirm", var token]) return ConfirmCommand(caller, token, null);
            if (args is ["confirm", var parcelName, var governorName])
            {
                if (!commandQuotes.TryGetValue(Actor(caller), out var quote) || quote.Kind != "choice"
                    || quote.Reference != parcels.Find(caller, parcelName).Id || quote.Governor != Faction(governorName).Id)
                    throw new InvalidOperationException("Confirmation must match the parcel and governing faction in your preview.");
                return ConfirmCommand(caller, quote.Id, null);
            }
            if (args.Length == 1 && args[0] == "sync")
            {
                if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Server administrator privilege required.");
                return Reconcile();
            }
            if (args.Length is not (1 or 2 or 3) || args.Length == 2 && args[1] != "history" || args.Length == 3 && args[1] != "choose") throw new InvalidOperationException("Use /parcel authority <parcel> [choose <faction> | history], or confirm <parcel> <governor> or <token>. Administrators may use sync.");
            var parcel = parcels.Find(caller, args[0]);
            if (parcel.IsDraft) throw new InvalidOperationException("Add parcel boundaries before inspecting authority.");
            if (args.Length == 3) return FactionOperationResult.Success(ChoicePreview(caller, parcel, args[2]));
            var data = Data(); var state = data.Parcels[parcel.Id]; var result = ParcelAuthorityResolver.Resolve(state, data.Source);
            if (args.Length == 2)
            {
                parcels.RequireAuthorityChoice(caller, parcel);
                return FactionOperationResult.Success("Recent parcel authority events:\n" + string.Join("\n", data.Events.Where(e => e.ReferenceId == parcel.Id).TakeLast(20).Select(e => $"{e.Id} | {e.Action} | Actor: {PlayerDisplayName.Actor(api, e.Actor)} | Game day: {e.GameDays:0.###}\n{e.Details}")));
            }
            string Name(string id) => factions.GetFactions().FirstOrDefault(f => f.Id == id)?.Name ?? id;
            return FactionOperationResult.Success($"Parcel authority: {parcel.Name} (ID={parcel.Id})\nStatus: {result.Status} | Governor: {(result.GovernorId == null ? "none" : Name(result.GovernorId))}\n"
                + string.Join("\n", state.Continuity.Select(c => $"{Name(c.FactionId)}: continuous since game day {c.GameDays:0.###}; {c.Provenance}; unique coverage {state.Pieces.Where(p => p.FactionId == c.FactionId).Sum(p => p.Bounds.Area)} blocks"))
                + "\n" + string.Join("\n", result.Explanation) + "\nThe governing faction's policies determine establishment eligibility and whether parcel tax applies.");
        }
        catch (Exception ex) { return Failure(ex); }
    }
    private TerritoryLandSelection GrantSelection(Caller caller, string operation, string? parcel, string reference)
    {
        TerritoryLandSelection? selection = operation == "expand" ? ExpansionSelection?.Invoke(caller, reference) : null;
        selection ??= AcquisitionSelection?.Invoke(caller, reference);
        if (selection == null) throw new InvalidOperationException("Unknown or expired land selection. Prepare land with the claim or expansion tools.");
        if (operation == "expand")
        {
            var target = parcels.Find(caller, parcel!);
            if (target.IsDraft || target.OwnerKind == "unowned") throw new InvalidOperationException("Expansion authorization requires a registered owned parcel.");
            if (selection.ParcelId != null && selection.ParcelId != target.Id) throw new InvalidOperationException("Expansion selection belongs to another parcel.");
            selection.ParcelId = target.Id; selection.Dimension = target.DimensionId;
        }
        else if (selection.ParcelId != null) throw new InvalidOperationException("Use an acquisition selection for acquisition approval.");
        return selection;
    }
    public FactionOperationResult HandleEstablishment(Caller caller, string factionReference, string[] args)
    {
        try
        {
            var governor = Faction(factionReference); var data = Data(); string actor = Actor(caller);
            if (args.Length == 2 && args[0] == "confirm") return ConfirmCommand(caller, args[1], governor.Id);
            if (args.Length == 1 && args[0] == "info")
                return FactionOperationResult.Success($"Establishment policy: {governor.Name}\nForeign neutral factions allowed: {governor.EstablishmentPolicy.AllowForeignNeutralFactions}\nPlayer eligibility: {governor.EstablishmentPolicy.PlayerEligibility}\nHierarchy, direct association, alliance or scoped authorization may qualify. Hostility requires a top-level establishment exception.");
            if (args.Length == 1 && args[0] == "grants")
            {
                var root = factions.DiplomaticRoot(governor.Id);
                bool local = caller.HasPrivilege(Privilege.controlserver) || new[] { FactionPermission.ConfigureEstablishmentPolicy, FactionPermission.IssueEstablishmentAuthorization, FactionPermission.RevokeEstablishmentAuthorization }.Any(p => FactionRanks.Has(governor, actor, p));
                if (!local && root.LeaderUid != actor)
                    throw new InvalidOperationException("Your direct faction rank cannot inspect establishment authorizations.");
                var utc = now();
                return FactionOperationResult.Success("Establishment authorizations:\n" + string.Join("\n",
                    data.Authorizations.Where(g => g.GovernorId == governor.Id && (local || g.EnemyAuthorityRootId == root.Id))
                        .Select(g => $"{g.Id}: {(g.State == "unused" && g.ExpiresUtc <= utc ? "expired" : g.State)} | Alias: {RecordAlias.Format(RecordAlias.EstablishmentGrant, g.Id)} | {PlayerDisplayName.OwnerLabel(api, g.OwnerKind, g.OwnerId)} | {g.Operation} | Expiry UTC: {g.ExpiresUtc?.ToString("O") ?? "none"} | Outcome: {g.OutcomeId ?? "none"}")));
            }
            string token = PreviewConfirmation.NewToken(); commandQuotes.Remove(actor); CommandQuote quote; string description;
            if (args.Length == 2 && args[0] is "neutral" or "player")
            {
                Management(caller, governor, FactionPermission.ConfigureEstablishmentPolicy); var policy = governor.EstablishmentPolicy.Copy();
                if (args[0] == "neutral") policy.AllowForeignNeutralFactions = bool.Parse(args[1]);
                else policy.PlayerEligibility = args[1] switch { "unrestricted" => EstablishmentPlayerEligibility.Unrestricted, "fullmember" => EstablishmentPlayerEligibility.FullMember, _ => throw new InvalidOperationException("Use player unrestricted|fullmember.") };
                quote = new(token, actor, "policy", governor.Id, JsonSerializer.Serialize(governor.EstablishmentPolicy), data.SourceSequence, now().AddSeconds(60), governor.Id, Policy: policy);
                description = "Establishment policy preview: " + JsonSerializer.Serialize(policy);
            }
            else if (args.Length == 2 && args[0] == "revoke")
            {
                string id = RecordAlias.Resolve(RecordAlias.EstablishmentGrant, args[1], data.Authorizations.Select(g => g.Id));
                var grant = RequireRevocableGrant(data, governor.Id, id);
                RequireRevokeGrantAuthority(caller, governor, grant);
                quote = new(token, actor, "revoke", grant.Id, JsonSerializer.Serialize(grant), data.SourceSequence, now().AddSeconds(60), governor.Id);
                description = "Revoke authorization: " + grant.Id;
            }
            else if (args.Length >= 5 && args[0] == "grant")
            {
                string kind = args[1], owner = Owner(kind, args[2]), operation = args[3]; bool expand = operation == "expand";
                string? enemyAuthority = RequireGrantAuthority(caller, governor, kind, owner);
                if (operation is not ("acquire" or "expand") || args.Length < (expand ? 6 : 5) || args.Length > (expand ? 7 : 6)) throw new InvalidOperationException("Use grant <player|faction> <owner> acquire <selection> [expiry], or expand <parcel> <selection> [expiry].");
                var selected = GrantSelection(caller, operation, expand ? args[4] : null, args[expand ? 5 : 4]);
                if (selected.OwnerKind != kind || selected.OwnerId != owner) selected.Choice = new(); // A governor cannot choose on another owner's behalf.
                selected.OwnerKind = kind; selected.OwnerId = owner;
                var projected = Projection(selected, data, out var shape, out var baseGeometry); var resolution = ParcelAuthorityResolver.Resolve(projected, data.Source);
                if (resolution.Status != "resolved" || resolution.GovernorId != governor.Id) throw new InvalidOperationException("The issuing faction must be the resolved governor of the proposed result. The rightful owner must resolve a genuine tie first.");
                var grant = new ParcelEstablishmentAuthorization { Id = PreviewConfirmation.NewToken(), OwnerKind = kind, OwnerId = owner, GovernorId = governor.Id, Operation = operation, ParcelId = selected.ParcelId,
                    BaseGeometry = baseGeometry, Geometry = shape, Issuer = actor, IssuedUtc = now(), EnemyAuthorityRootId = enemyAuthority,
                    ExpiresUtc = args.Length == (expand ? 7 : 6) ? now().Add(InfluenceService.ParseDuration(args[^1])) : null };
                quote = new(token, actor, "grant", grant.Id, grant.Scope(), data.SourceSequence, now().AddSeconds(60), governor.Id, grant, Selection: JsonSerializer.Deserialize<TerritoryLandSelection>(JsonSerializer.Serialize(selected)));
                var spawn = api.World.DefaultSpawnPosition;
                description = $"Issue establishment authorization: {grant.Id}\nAlias: {RecordAlias.Format(RecordAlias.EstablishmentGrant, grant.Id)}\nOwner: {kind}:{owner} | Operation: {operation} | Governor: {governor.Name}\nBoundaries (relative to world spawn): "
                    + string.Join("; ", shape.Select(r => $"Start: [X: {r.MinX - (int)spawn.X}, Z: {r.MinZ - (int)spawn.Z}] End: [X: {r.MaxX - (int)spawn.X}, Z: {r.MaxZ - (int)spawn.Z}]"))
                    + "\nExpiry UTC: " + (grant.ExpiresUtc?.ToString("O") ?? "none")
                    + (enemyAuthority == null ? "" : "\nExplicit enemy establishment exception authorized by governing root: " + Faction(enemyAuthority).Name)
                    + "\nNo payment is taken. Only successful matching establishment consumes this authorization.";
            }
            else throw new InvalidOperationException("Use info; neutral true|false; player unrestricted|fullmember; grant; grants; revoke <aliasOrId>; confirm <quoteCodeOrToken>. Authorizations are issued directly; no request command exists.");
            commandQuotes[actor] = quote;
            return FactionOperationResult.Success(description
                + PreviewConfirmation.Prompt($"/faction establishment {FactionCommandArguments.Quote(governor.Name)} confirm ", token));
        }
        catch (Exception ex) { return Failure(ex); }
    }

    private ParcelEstablishmentAuthorization RequireRevocableGrant(ParcelAuthorityWorldData data, string governorId, string id)
    {
        var utc = now();
        return data.Authorizations.SingleOrDefault(g => g.Id == id && g.GovernorId == governorId
            && g.State == "unused" && (g.ExpiresUtc == null || g.ExpiresUtc > utc))
            ?? throw new InvalidOperationException("Choose an unused, unexpired authorization issued by this governor.");
    }

    private FactionOperationResult ConfirmCommand(Caller caller, string token, string? factionId)
    {
        string actor = Actor(caller);
        var utc = now();
        if (factionId == null && RecordAlias.IsAlias(RecordAlias.Confirmation, token)
            || !commandQuotes.TryMatchShort(actor, token, actor, utc, out var quote) || quote.FactionId != factionId)
            throw new InvalidOperationException("Preview missing, expired or belongs to another caller/faction.");
        token = quote.Id;
        commandQuotes.Remove(actor); var data = Data();
        if (data.SourceSequence != quote.SourceSequence) throw new InvalidOperationException("Territorial state/policy changed; request a fresh preview.");
        if (quote.Kind == "choice")
        {
            var parcel = parcels.Find(quote.Reference); parcels.RequireAuthorityChoice(caller, parcel);
            if (ChoiceBasis(parcel, data.Parcels[parcel.Id]) != quote.Basis) throw new InvalidOperationException("Parcel or authority choice changed after preview.");
            var state = data.Parcels[parcel.Id]; var resolution = ParcelAuthorityResolver.Resolve(state, data.Source);
            if (resolution.Candidates.Count < 2 || !resolution.Candidates.Contains(quote.Governor!)) throw new InvalidOperationException("Final tied candidates changed.");
            state.ChosenFactionId = quote.Governor; state.ChosenTie = resolution.Candidates;
            ParcelAuthorityEngine.Audit(data, "authority-selected", actor, parcel.Id, api.World.Calendar.TotalDays, new { Governor = quote.Governor, Candidates = resolution.Candidates }, token);
        }
        else
        {
            var governor = Faction(quote.FactionId!);
            if (quote.Kind == "policy")
            {
                Management(caller, governor, FactionPermission.ConfigureEstablishmentPolicy);
                if (JsonSerializer.Serialize(governor.EstablishmentPolicy) != quote.Basis) throw new InvalidOperationException("Establishment policy changed.");
                return factions.SetEstablishmentPolicy(caller, governor.Id, quote.Policy!, governor.EstablishmentPolicy.ChangeSequence);
            }
            if (quote.Kind == "grant")
            {
                var grant = quote.Authorization!;
                if (RequireGrantAuthority(caller, governor, grant.OwnerKind, grant.OwnerId) != grant.EnemyAuthorityRootId)
                    throw new InvalidOperationException("Diplomatic authority changed; request a fresh establishment preview.");
                // Validate exact geometry again independently of the vanished/live selector reference.
                if (grant.OwnerKind == "faction") Available(Faction(grant.OwnerId));
                if (grant.ExpiresUtc <= now()) throw new InvalidOperationException("Authorization expiry passed before issuance.");
                var selected = quote.Selection ?? throw new InvalidOperationException("Missing approved proposal snapshot.");
                if (grant.ParcelId != null && TerritoryGeometry.Fingerprint(parcels.Find(grant.ParcelId).Subplots.Select(TerritoryRectangle.From)) != grant.BaseGeometry) throw new InvalidOperationException("Expansion base boundaries changed.");
                var projected = Projection(selected, data, out var geometry, out _); var result = ParcelAuthorityResolver.Resolve(projected, data.Source);
                // A previously owner-selected genuine tie remains conditional on the same final candidates containing this governor.
                if (!result.Candidates.Contains(grant.GovernorId) || result.Status == "resolved" && result.GovernorId != grant.GovernorId || JsonSerializer.Serialize(geometry) != JsonSerializer.Serialize(grant.Geometry)) throw new InvalidOperationException("Approved jurisdiction/geometry changed.");
                data.Authorizations.Add(grant); ParcelAuthorityEngine.Audit(data, "authorization-issued", actor, grant.Id, api.World.Calendar.TotalDays, new { Scope = grant.Scope(), grant.ExpiresUtc, grant.EnemyAuthorityRootId }, token);
            }
            else
            {
                var grant = RequireRevocableGrant(data, governor.Id, quote.Reference);
                RequireRevokeGrantAuthority(caller, governor, grant);
                if (JsonSerializer.Serialize(grant) != quote.Basis) throw new InvalidOperationException("Authorization changed.");
                grant.State = "revoked"; grant.OutcomeId = token; ParcelAuthorityEngine.Audit(data, "authorization-revoked", actor, grant.Id, api.World.Calendar.TotalDays, new { Reason = "explicit-revocation" }, token);
            }
        }
        parcels.CommitAuthority(data.Revision, data);
        string alias = quote.Kind == "grant" ? "\nAlias: " + RecordAlias.Format(RecordAlias.EstablishmentGrant, quote.Reference) : "";
        return FactionOperationResult.Success("Territorial " + quote.Kind + " committed. Reference: " + quote.Reference + alias);
    }

    private void ClearQuotes(IServerPlayer player) => commandQuotes.Remove(player.PlayerUID);
}
