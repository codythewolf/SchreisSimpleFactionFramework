using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

// Native claims are projections. The parcel record remains the ownership/geometry authority.
public sealed class ParcelNativeProtection
{
    public const string MarkerPrefix = "FactionFramework.Parcel/";
    private readonly ICoreServerAPI api;
    private readonly ILandClaimAPI claims;
    internal System.Func<IDisposable>? MutationScope { get; set; }
    public ParcelNativeProtection(ICoreServerAPI api, ILandClaimAPI claims) { this.api = api; this.claims = claims; }
    public static bool IsManaged(LandClaim claim) => claim.Description?.StartsWith(MarkerPrefix, StringComparison.Ordinal) == true;
    public static string Marker(string id) => MarkerPrefix + id;
    public List<LandClaim> Linked(string id) => claims.All.Where(c => c.Description == Marker(id)).ToList();
    public LandClaim Project(ParcelRecord parcel)
    {
        if (parcel.IsDraft) throw new InvalidOperationException("Draft parcels have no native claim.");
        if (checked(parcel.Area * api.WorldManager.MapSizeY) > int.MaxValue)
            throw new InvalidOperationException("Parcel volume exceeds the native claim integer size limit. Use smaller parcels.");
        var claim = LandClaim.CreateClaim((parcel.OwnerKind == "unowned" ? "Unowned" : parcel.OwnerKind) + " parcel: " + parcel.Name, 1);
        claim.Description = Marker(parcel.Id);
        claim.AllowTraverseEveryone = parcel.OwnerKind == "unowned";
        if (parcel.OwnerKind != "unowned")
        {
            if (string.IsNullOrWhiteSpace(parcel.NativeOwnerAccessUid)) throw new InvalidOperationException("Missing owner access identity.");
            claim.PermittedPlayerUids[parcel.NativeOwnerAccessUid] = EnumBlockAccessFlags.BuildOrBreak | EnumBlockAccessFlags.Use | EnumBlockAccessFlags.Traverse;
        }
        foreach (var entry in parcel.NativeInteractionAccess)
            if (entry.Key != parcel.NativeOwnerAccessUid) claim.PermittedPlayerUids[entry.Key] = ParcelPolicies.Flags(entry.Value);
        claim.AllowUseEveryone = false;
        claim.Areas = parcel.Subplots.Select(s => new Cuboidi(s.MinX, 0, s.MinZ,
            checked(s.MaxX + 1), api.WorldManager.MapSizeY, checked(s.MaxZ + 1))).ToList();
        return claim;
    }
    private static string Box(Cuboidi area) => $"{area.MinX},{area.MinY},{area.MinZ},{area.MaxX},{area.MaxY},{area.MaxZ}";
    public bool Matches(LandClaim actual, LandClaim expected) => actual.Description == expected.Description
        && actual.LastKnownOwnerName == expected.LastKnownOwnerName && actual.ProtectionLevel == expected.ProtectionLevel
        && string.IsNullOrEmpty(actual.OwnedByPlayerUid) && actual.OwnedByPlayerGroupUid == 0 && actual.OwnedByEntityId == 0
        && actual.AllowTraverseEveryone == expected.AllowTraverseEveryone && !actual.AllowUseEveryone
        && actual.PermittedPlayerUids != null && actual.PermittedPlayerUids.Count == expected.PermittedPlayerUids.Count
        && expected.PermittedPlayerUids.All(p => actual.PermittedPlayerUids.TryGetValue(p.Key, out var access) && access == p.Value) && actual.PermittedPlayerGroupIds?.Count == 0
        && actual.PermittedPlayerLastKnownPlayerName?.Count == 0 && actual.Areas != null
        && actual.Areas.Select(Box).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(expected.Areas.Select(Box).OrderBy(s => s, StringComparer.Ordinal));
    public void CheckFree(LandClaim expected, LandClaim? exclude = null)
    {
        foreach (var other in claims.All)
            if (!ReferenceEquals(other, exclude) && expected.Areas.Any(a => other.Areas.Any(a.Intersects)))
                throw new InvalidOperationException($"Boundary overlaps native claim '{other.LastKnownOwnerName}' ({other.Description ?? "no description"}).");
    }
    public LandClaim? CheckCurrent(ParcelRecord parcel)
    {
        var linked = Linked(parcel.Id);
        if (parcel.IsDraft)
        {
            if (linked.Count != 0) throw new InvalidOperationException("Draft parcel unexpectedly has native protection. Administrator review required.");
            return null;
        }
        if (linked.Count == 0) throw new InvalidOperationException("Native protection is missing. Administrator review required.");
        if (linked.Count > 1) throw new InvalidOperationException("Multiple native claims have this parcel marker. Administrator review required.");
        var expected = Project(parcel);
        if (!Matches(linked[0], expected)) throw new InvalidOperationException("Native geometry, ownership or access settings differ from the parcel record. Administrator review required.");
        CheckFree(expected, linked[0]);
        return linked[0];
    }
    // Store the parcel only after native protection succeeds. Any native or storage failure restores the old projection.
    public void Apply(ParcelRecord? previous, ParcelRecord candidate, Action persist)
    {
        using var territoryScope = MutationScope?.Invoke();
        LandClaim? old = previous == null ? null : CheckCurrent(previous);
        var replacement = Project(candidate);
        if (previous == null && Linked(candidate.Id).Count != 0) throw new InvalidOperationException("Native parcel marker already exists.");
        CheckFree(replacement, old);
        try
        {
            if (old != null && !claims.Remove(old)) throw new InvalidOperationException("Native claim could not be removed for replacement.");
            claims.Add(replacement);
            if (!claims.All.Contains(replacement) || !Matches(replacement, Project(candidate)))
                throw new InvalidOperationException("Native claim registration did not produce the expected protection.");
            candidate.NativeProtectionLinked = true;
            persist();
        }
        catch (Exception ex)
        {
            try
            {
                // Remove also clears partial spatial-index entries when Add threw before reaching the All list.
                claims.Remove(replacement);
                if (old != null && !claims.All.Contains(old)) claims.Add(old);
                if (previous != null) CheckCurrent(previous);
                else if (Linked(candidate.Id).Count != 0) throw new InvalidOperationException("Partial native protection remains after restoration.");
            }
            catch (Exception restore)
            { throw new OperationRollbackException("Native update and rollback failed; parcel edits require administrator review.", ex, restore); }
            throw;
        }
    }
    public void Remove(ParcelRecord parcel, Action persist)
    {
        using var territoryScope = MutationScope?.Invoke();
        var old = CheckCurrent(parcel) ?? throw new InvalidOperationException("A registered parcel is required.");
        try
        {
            if (!claims.Remove(old) || Linked(parcel.Id).Count != 0)
                throw new InvalidOperationException("Native parcel protection could not be removed.");
            persist();
        }
        catch (Exception ex)
        {
            try
            {
                // Clear partial spatial-index changes even if Remove threw after changing the All list.
                claims.Remove(old);
                if (claims.All.Contains(old)) throw new InvalidOperationException("Cannot reset native protection for rollback.");
                claims.Add(old);
                CheckCurrent(parcel);
            }
            catch (Exception restore)
            { throw new OperationRollbackException("Native removal and rollback failed; parcel edits require administrator review.", ex, restore); }
            throw;
        }
    }
    public void InstallInitial(ParcelRecord parcel, Action persist)
    {
        using var territoryScope = MutationScope?.Invoke();
        var expected = Project(parcel);
        var linked = Linked(parcel.Id);
        if (linked.Count != 0)
        {
            CheckCurrent(parcel); // Recover a completed, exact native write whose parcel-link flag was not saved.
            parcel.NativeProtectionLinked = true; persist(); return;
        }
        Apply(null, parcel, persist);
    }
    // Explicit administrator recovery only. Existing or ambiguous native claims are never replaced.
    public void RestoreMissing(ParcelRecord parcel, Action persist)
    {
        using var territoryScope = MutationScope?.Invoke();
        if (Linked(parcel.Id).Count != 0) throw new InvalidOperationException("Native protection already exists; missing-claim repair cannot replace it.");
        var expected = Project(parcel);
        CheckFree(expected);
        try
        {
            claims.Add(expected);
            if (!claims.All.Contains(expected)) throw new InvalidOperationException("Native claim registration did not retain the repaired claim.");
            CheckCurrent(parcel);
            persist();
        }
        catch (Exception error)
        {
            // An uncertain register write may have saved the repair audit. Retain native evidence for review.
            if (RecoveryRequiredException.Contains(error)) throw;
            try
            {
                claims.Remove(expected); // Also clears a partially inserted spatial index.
                if (Linked(parcel.Id).Count != 0 || parcel.Subplots.Any(s => claims.Get(new BlockPos(s.MinX, 0, s.MinZ, parcel.DimensionId))
                    .Any(c => c.Description == Marker(parcel.Id))))
                    throw new InvalidOperationException("Repaired native protection could not be removed after rejection.");
            }
            catch (Exception rollback)
            { throw new OperationRollbackException("Protection repair and native restoration require administrator review.", error, rollback); }
            throw;
        }
    }
    public IEnumerable<string> Orphans(IEnumerable<ParcelRecord> parcels)
    {
        var ids = new HashSet<string>(parcels.Select(p => Marker(p.Id)));
        return claims.All.Where(c => IsManaged(c) && !ids.Contains(c.Description)).Select(c =>
            $"Orphan managed native claim: {c.Description} ({c.LastKnownOwnerName}).");
    }
}
