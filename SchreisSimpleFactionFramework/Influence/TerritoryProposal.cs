using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class TerritoryChoice
{
    public string? GovernorId { get; set; }
    public List<string> Candidates { get; set; } = new();
}
public sealed class TerritoryLandSelection
{
    public string Id { get; set; } = "";
    public int Dimension { get; set; }
    public string OwnerKind { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public string? ParcelId { get; set; }
    public List<ParcelSubplot> Plots { get; set; } = new();
    public TerritoryChoice Choice { get; set; } = new();
}
public sealed class TerritoryAdmission
{
    public ParcelEstablishmentAuthorization Scope { get; set; } = new();
    public ParcelAuthorityResolution Resolution { get; set; } = new("ungoverned", null, new(), new());
    public string? AuthorizationId { get; set; }
    public long SourceSequence { get; set; }
    public string Eligibility { get; set; } = "";
    public string Actor { get; set; } = "";
    public string? BaseAuthority { get; set; }
    public string Stamp() => JsonSerializer.Serialize(new { Scope = Scope.Scope(), Resolution.Status, Resolution.Candidates, AuthorizationId, SourceSequence, Eligibility, BaseAuthority });
}

public sealed partial class ParcelAuthorityService
{
    internal System.Func<Caller, string, TerritoryLandSelection?>? AcquisitionSelection { get; set; }
    internal System.Func<Caller, string, TerritoryLandSelection?>? ExpansionSelection { get; set; }
    private readonly Dictionary<string, (TerritoryAdmission Ticket, Caller Caller)> admissions = new(StringComparer.Ordinal);
    private static string Actor(Caller c) => c.Player?.PlayerUID ?? (c.HasPrivilege(Privilege.controlserver) ? "server" : throw new InvalidOperationException("An identified actor is required."));
    private FactionRecord Faction(string reference) => factions.InfluenceSnapshot().Factions.FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Unknown faction.");
    private static void Available(FactionRecord f)
        => FactionAuthorization.RequireAvailable(f);
    private static void Management(Caller caller, FactionRecord faction, FactionPermission right)
    {
        FactionAuthorization.RequirePermission(faction, caller, right);
    }
    private string? RequireGrantAuthority(Caller caller, FactionRecord governor, string kind, string owner)
    {
        if (kind != "faction" || factions.DiplomacyBetween(owner, governor.Id) != DiplomaticStatus.Hostile)
        { Management(caller, governor, FactionPermission.IssueEstablishmentAuthorization); return null; }
        Available(governor); var root = factions.DiplomaticRoot(governor.Id); Available(root);
        if (!FactionAuthorization.CanLead(root, caller.Player?.PlayerUID ?? "", caller.HasPrivilege(Privilege.controlserver)))
            throw new InvalidOperationException("Hostile establishment exceptions require the governing hierarchy's topmost Leader or a server administrator.");
        return root.Id;
    }
    private void RequireRevokeGrantAuthority(Caller caller, FactionRecord governor, ParcelEstablishmentAuthorization grant)
    {
        var root = factions.DiplomaticRoot(governor.Id);
        if (grant.EnemyAuthorityRootId == root.Id && FactionAuthorization.CanLead(root, caller.Player?.PlayerUID ?? "", caller.HasPrivilege(Privilege.controlserver)))
        { Available(governor); Available(root); return; }
        Management(caller, governor, FactionPermission.RevokeEstablishmentAuthorization);
    }
    private ParcelTerritorialState Projection(TerritoryLandSelection selection, ParcelAuthorityWorldData data, out List<TerritoryRectangle> shape, out string? baseGeometry)
    {
        if (selection.Dimension != 0 || selection.Plots.Count == 0) throw new InvalidOperationException("Complete a main-world land selection first.");
        ParcelRecord? parcel = selection.ParcelId == null ? null : parcels.Find(selection.ParcelId);
        if (parcel != null && (parcel.OwnerKind != selection.OwnerKind || parcel.OwnerId != selection.OwnerId)) throw new InvalidOperationException("Parcel owner changed; prepare a new selection.");
        baseGeometry = parcel == null ? null : TerritoryGeometry.Fingerprint(parcel.Subplots.Select(TerritoryRectangle.From));
        var all = parcel == null ? selection.Plots.ToList() : parcel.Subplots.Concat(selection.Plots).ToList();
        parcels.ValidateSelection(selection.Dimension, all, selection.ParcelId);
        shape = TerritoryGeometry.Union(all.Select(TerritoryRectangle.From));
        var origins = parcel == null ? Array.Empty<ParcelTerritorialState>() : new[] { data.Parcels.GetValueOrDefault(parcel.Id) ?? throw new RecoveryRequiredException("Parcel authority unavailable.") };
        var projected = ParcelInfluenceHistory.Update(selection.Id, shape, data.Source, origins, checked(data.Clock + 1), api.World.Calendar.TotalDays);
        // A temporary expansion has its own reference; preserve the parcel's existing valid choice explicitly.
        if (parcel != null) { projected.ChosenFactionId = origins[0].ChosenFactionId; projected.ChosenTie = new(origins[0].ChosenTie); }
        if (selection.Choice.GovernorId != null) { projected.ChosenFactionId = selection.Choice.GovernorId; projected.ChosenTie = new(selection.Choice.Candidates); }
        ParcelAuthorityResolver.Resolve(projected, data.Source);
        return projected;
    }
    public TerritoryAdmission Prepare(Caller caller, TerritoryLandSelection selection, string? expectedAuthorization = null, bool lockAuthorization = false, bool requireEligibility = true)
    {
        EnsureReady(); var data = parcels.AuthoritySnapshot().Authority;
        var projected = Projection(selection, data, out var shape, out var baseGeometry);
        var resolution = ParcelAuthorityResolver.Resolve(projected, data.Source);
        var scope = new ParcelEstablishmentAuthorization { OwnerKind = selection.OwnerKind, OwnerId = selection.OwnerId, GovernorId = resolution.GovernorId ?? "",
            Operation = selection.ParcelId == null ? "acquire" : "expand", ParcelId = selection.ParcelId, BaseGeometry = baseGeometry, Geometry = shape };
        var ticket = new TerritoryAdmission { Scope = scope, Resolution = resolution, SourceSequence = data.SourceSequence, Actor = Actor(caller),
            BaseAuthority = selection.ParcelId == null ? null : JsonSerializer.Serialize(data.Parcels[selection.ParcelId]) };
        if (resolution.Status == "awaiting-choice")
        { ticket.Eligibility = "Choose a governing faction from the final tied candidates first."; if (requireEligibility) throw new InvalidOperationException(ticket.Eligibility); return ticket; }
        if (resolution.GovernorId == null) { ticket.Eligibility = "Ungoverned land: ordinary server requirements apply."; return ticket; }
        var governor = Faction(resolution.GovernorId); Available(governor);
        var eligibility = Eligibility(selection.OwnerKind, selection.OwnerId, governor, data.Source);
        bool eligible = eligibility.Allowed; ticket.Eligibility = eligibility.Reason;
        if (!eligible)
        {
            bool hostile = selection.OwnerKind == "faction" && factions.DiplomacyBetween(selection.OwnerId, governor.Id) == DiplomaticStatus.Hostile;
            string? enemyAuthority = hostile ? factions.DiplomaticRoot(governor.Id).Id : null;
            var valid = data.Authorizations.Where(g => g.State == "unused" && g.Scope() == scope.Scope() && (g.ExpiresUtc == null || g.ExpiresUtc > now())
                && (!hostile || g.EnemyAuthorityRootId == enemyAuthority));
            var grant = lockAuthorization ? valid.SingleOrDefault(g => g.Id == expectedAuthorization)
                : valid.OrderBy(g => g.ExpiresUtc ?? DateTimeOffset.MaxValue).ThenBy(g => g.IssuedUtc).ThenBy(g => g.Id, StringComparer.Ordinal).FirstOrDefault();
            if (grant == null) { if (requireEligibility) throw new InvalidOperationException(ticket.Eligibility); return ticket; }
            ticket.AuthorizationId = grant.Id; ticket.Eligibility = "Scoped authorization: " + grant.Id;
        }
        return ticket;
    }
    private (bool Allowed, string Reason) Eligibility(string ownerKind, string ownerId, FactionRecord governor, TerritorySourceState source)
    {
        Available(governor);
        if (ownerKind == "faction")
        {
            var owner = Faction(ownerId); Available(owner);
            bool related = owner.Id == governor.Id || ParcelAuthorityResolver.Ancestors(source, owner.Id).Contains(governor.Id) || ParcelAuthorityResolver.Ancestors(source, governor.Id).Contains(owner.Id);
            bool affiliation = source.Factions[owner.Id].Category == FactionCategory.Association && owner.AffiliatedResidenceIds.Contains(governor.Id);
            var diplomacy = factions.DiplomacyBetween(owner.Id, governor.Id);
            if (diplomacy == DiplomaticStatus.Hostile) return (false, "Hostile faction requires an explicit authorization from the governing hierarchy's topmost Leader or a server administrator.");
            bool allied = diplomacy == DiplomaticStatus.Allied;
            bool eligible = related || affiliation || allied || governor.EstablishmentPolicy.AllowForeignNeutralFactions;
            return (eligible, related ? "Self/ancestor/descendant eligibility." : affiliation ? "Direct association affiliation eligibility." : allied ? "Alliance eligibility." : eligible ? "Foreign-neutral policy eligibility." : "Foreign faction requires explicit establishment authorization.");
        }
        if (ownerKind == "player")
        {
            bool eligible = governor.EstablishmentPolicy.PlayerEligibility == EstablishmentPlayerEligibility.Unrestricted || factions.MembershipModel().Beneficiaries(governor.Id).ContainsKey(ownerId);
            return (eligible, eligible ? "Player establishment policy satisfied." : "Player requires full effective membership or scoped authorization.");
        }
        throw new InvalidOperationException("Establishment requires a player or faction owner.");
    }
    public string Describe(TerritoryAdmission ticket)
    {
        string Name(string id) => factions.GetFactions().FirstOrDefault(f => f.Id == id)?.Name ?? id;
        return "Authority: " + ticket.Resolution.Status + (ticket.Resolution.GovernorId == null ? "" : " | Governor: " + Name(ticket.Resolution.GovernorId))
            + "\nFinal candidates: " + (ticket.Resolution.Candidates.Count == 0 ? "none" : string.Join(", ", ticket.Resolution.Candidates.Select(Name))) + "\n" + ticket.Eligibility;
    }
    public TerritoryChoice ChooseSelection(Caller caller, TerritoryLandSelection selection, string reference)
    {
        EnsureReady(); RequireChoice(caller, selection);
        var data = parcels.AuthoritySnapshot().Authority;
        var projected = Projection(selection, data, out _, out _); var resolution = ParcelAuthorityResolver.Resolve(projected, data.Source);
        string id = Faction(reference).Id;
        if (resolution.Candidates.Count < 2 || !resolution.Candidates.Contains(id)) throw new InvalidOperationException("Choose only among the final tied candidates; automatic precedence cannot be overridden.");
        return new() { GovernorId = id, Candidates = resolution.Candidates };
    }
    private void RequireChoice(Caller caller, TerritoryLandSelection selection)
    {
        if (selection.ParcelId != null) { parcels.RequireAuthorityChoice(caller, parcels.Find(selection.ParcelId)); return; }
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        if (selection.OwnerKind == "player" ? selection.OwnerId != Actor(caller) : Faction(selection.OwnerId).LeaderUid != Actor(caller))
            throw new InvalidOperationException("Only the prospective owner/Leader or administrator can choose authority for this acquisition.");
    }
    public IDisposable BeginAdmission(Caller caller, string transactionId, TerritoryAdmission ticket)
    {
        if (ticket.Actor != Actor(caller) || !Guid.TryParseExact(transactionId, "N", out _) || admissions.ContainsKey(transactionId)) throw new InvalidOperationException("Invalid establishment admission context.");
        admissions.Add(transactionId, (ticket, caller)); return new AdmissionLease(admissions, transactionId);
    }
    private sealed class AdmissionLease : IDisposable
    {
        private readonly Dictionary<string, (TerritoryAdmission Ticket, Caller Caller)> dictionary; private readonly string id;
        public AdmissionLease(Dictionary<string, (TerritoryAdmission Ticket, Caller Caller)> dictionary, string id) { this.dictionary = dictionary; this.id = id; }
        public void Dispose() => dictionary.Remove(id);
    }
    private void ValidateAdmissions(ParcelWorldData previous, ParcelWorldData candidate)
    {
        foreach (var parcel in candidate.Parcels.Where(p => !p.IsDraft))
        {
            var old = previous.Parcels.SingleOrDefault(p => p.Id == parcel.Id);
            string? tx = old == null ? parcel.OwnershipHistory.LastOrDefault()?.TransactionId
                : parcel.BoundaryHistory.LastOrDefault(e => e.Operation == "expansion" && !old.BoundaryHistory.Any(o => o.Id == e.Id))?.TransactionId;
            if (tx == null) continue; // Existing-parcel transfers and administrator registration are separate operations.
            var state = candidate.Authority.Parcels[parcel.Id];
            if (!admissions.TryGetValue(tx, out var context))
            {
                if (ParcelAuthorityResolver.Resolve(state, candidate.Authority.Source).Status != "ungoverned") throw new InvalidOperationException("Establishment requires a current authority preview.");
                continue;
            }
            var ticket = context.Ticket;
            if (old == null && !context.Caller.HasPrivilege(Privilege.controlserver)
                && (parcel.OwnerKind == "player" ? parcel.OwnerId != Actor(context.Caller) : Faction(parcel.OwnerId!).LeaderUid != Actor(context.Caller)))
                throw new InvalidOperationException("Your current permissions no longer authorize this acquisition.");
            if (ticket.SourceSequence != candidate.Authority.SourceSequence || ticket.Scope.OwnerKind != parcel.OwnerKind || ticket.Scope.OwnerId != parcel.OwnerId
                || ticket.BaseAuthority != (old == null ? null : JsonSerializer.Serialize(previous.Authority.Parcels[old.Id]))
                || JsonSerializer.Serialize(ticket.Scope.Geometry) != JsonSerializer.Serialize(state.Shape)
                || ticket.Scope.Operation != (old == null ? "acquire" : "expand") || ticket.Scope.ParcelId != old?.Id
                || ticket.Scope.BaseGeometry != (old == null ? null : TerritoryGeometry.Fingerprint(old.Subplots.Select(TerritoryRectangle.From))))
                throw new InvalidOperationException("Authority, owner or approved geometry changed; request a new payment preview.");
            if (ticket.Resolution.Candidates.Count > 1)
            { state.ChosenFactionId = ticket.Resolution.GovernorId; state.ChosenTie = new(ticket.Resolution.Candidates); }
            var actual = ParcelAuthorityResolver.Resolve(state, candidate.Authority.Source);
            if (actual.GovernorId != ticket.Resolution.GovernorId || actual.Status != ticket.Resolution.Status || !actual.Candidates.SequenceEqual(ticket.Resolution.Candidates)) throw new InvalidOperationException("Governing authority changed during establishment.");
            if (actual.GovernorId != null)
            {
                var eligibility = Eligibility(parcel.OwnerKind, parcel.OwnerId!, Faction(actual.GovernorId), candidate.Authority.Source);
                if (!eligibility.Allowed && ticket.AuthorizationId == null || eligibility.Allowed && ticket.AuthorizationId != null)
                    throw new InvalidOperationException("Establishment eligibility changed during payment; request a fresh preview.");
            }
            if (ticket.AuthorizationId != null)
            {
                var grant = candidate.Authority.Authorizations.SingleOrDefault(g => g.Id == ticket.AuthorizationId && g.State == "unused" && g.Scope() == ticket.Scope.Scope()
                    && (g.ExpiresUtc == null || g.ExpiresUtc > now())) ?? throw new InvalidOperationException("Selected authorization expired, was revoked or no longer matches.");
                grant.State = "consumed"; grant.OutcomeId = tx;
                ParcelAuthorityEngine.Audit(candidate.Authority, "authorization-consumed", Actor(context.Caller), grant.Id, api.World.Calendar.TotalDays, new { ParcelId = parcel.Id, Scope = grant.Scope() }, tx);
            }
        }
    }
}

public sealed partial class ParcelService
{
    internal void RequireAuthorityChoice(Caller caller, ParcelRecord parcel) => RequireManagement(caller, parcel, ParcelManagementPermission.ChooseAuthority);
}
