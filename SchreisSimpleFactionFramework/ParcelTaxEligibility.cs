using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed record ParcelTaxOpeningEvidence(
    [property: JsonRequired] long SourceSequence,
    [property: JsonRequired] string SourceHash,
    [property: JsonRequired] long AuthorityClock,
    [property: JsonRequired] ParcelTerritorialState Territory,
    [property: JsonRequired] int AuthorityEventCount,
    [property: JsonRequired] string AuthorityEventHash,
    [property: JsonRequired] int OwnershipEventCount,
    [property: JsonRequired] string OwnershipEventHash)
{
    [JsonRequired] public string Checksum { get; init; } = "";

    internal string ComputeChecksum() => ParcelTaxEligibilityReader.Hash(new
    {
        SourceSequence, SourceHash, AuthorityClock, Territory, AuthorityEventCount,
        AuthorityEventHash, OwnershipEventCount, OwnershipEventHash
    });

    internal void Validate(ParcelTaxCycle cycle)
    {
        if (SourceSequence < 0 || AuthorityClock < 0 || Territory == null || Territory.ParcelId != cycle.ParcelId
            || Territory.Shape == null || (cycle.Carry == null ? !Territory.Shape.SequenceEqual(cycle.Footprint)
                : TerritoryGeometry.Subtract(cycle.Footprint, Territory.Shape).Count != 0)
            || AuthorityEventCount < 1 || OwnershipEventCount < 1
            || !IsHash(SourceHash) || !IsHash(AuthorityEventHash) || !IsHash(OwnershipEventHash)
            || Checksum != ComputeChecksum())
            throw new InvalidOperationException("Invalid tax cycle opening evidence.");
    }

    private static bool IsHash(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

internal sealed class ParcelTaxEligibilityReader
{
    internal const string PolicyEvent = "territorial-tax-policy-toggled";
    private readonly ParcelWorldData world;
    private readonly TerritoryOutboxData source;
    private readonly Dictionary<string, TerritorySourceEvent> sourceEvents;
    private readonly double observedThrough;

    // The scheduler must supply a cutoff through which calendar progression is known.
    // A current clock reading alone does not establish that evidence.
    public ParcelTaxEligibilityReader(ParcelWorldData world, TerritoryOutboxData source, double observedThrough)
    {
        if (!double.IsFinite(observedThrough) || observedThrough < 0)
            throw new InvalidOperationException("Invalid tax observation cutoff.");
        if (!world.Authority.Initialized || world.Authority.SourceSequence != source.Sequence
            || world.Authority.SourceHash != SourceHashAt(source, source.Sequence)
            || world.Authority.Source.Fingerprint() != source.Replay().Fingerprint())
            throw new RecoveryRequiredException("Tax eligibility requires a synchronized authority history.");
        this.world = world;
        this.source = source;
        this.observedThrough = observedThrough;
        sourceEvents = source.Events.ToDictionary(e => e.Id, StringComparer.Ordinal);
    }

    internal static ParcelTaxOpeningEvidence CaptureOpening(ParcelWorldData world, ParcelRecord parcel, string governor, long cutoff)
    {
        var authority = world.Authority;
        if (!authority.Initialized || authority.Events.Count == 0 || parcel.OwnershipHistory.Count == 0
            || !authority.Parcels.TryGetValue(parcel.Id, out var territory)
            || !world.Taxes.MatchesBillingPolicy(governor, ParcelAuthorityResolver.Resolve(territory, authority.Source, updateChoice: false).GovernorId))
            throw new InvalidOperationException("A tax cycle requires a resolved opening authority and ownership history.");
        if (!HasOpeningHistory(world, parcel, cutoff))
            throw new InvalidOperationException("The saved parcel state includes changes at or after the opening cutoff.");

        return CaptureCheckpoint(world, parcel);
    }

    internal static bool HasOpeningHistory(ParcelWorldData world, ParcelRecord parcel, long cutoff)
        => !parcel.OwnershipHistory.Any(e => e.GameTotalDays >= cutoff)
            && !world.Authority.Events.Any(e => e.GameDays >= cutoff && (e.Action is "source-reconciled" or "tracking-started"
                || e.ReferenceId == parcel.Id && e.Action is "authority-selected" or "parcel-footprint" or "parcel-retired"));

    internal static ParcelTaxOpeningEvidence CaptureCheckpoint(ParcelWorldData world, ParcelRecord parcel)
    {
        var authority = world.Authority;
        var evidence = new ParcelTaxOpeningEvidence(authority.SourceSequence, authority.SourceHash, authority.Clock,
            CopyTerritory(authority.Parcels[parcel.Id]), authority.Events.Count, Hash(authority.Events),
            parcel.OwnershipHistory.Count, Hash(parcel.OwnershipHistory));
        return evidence with { Checksum = evidence.ComputeChecksum() };
    }

    public ParcelTaxEligibilityEvidence Verify(ParcelTaxCycle cycle) => VerifyThrough(cycle, cycle.DueDay, false);

    internal ParcelTaxEligibilityEvidence VerifyBeforeRestructuring(ParcelTaxCycle cycle, double day)
        => VerifyThrough(cycle, day, true);

    private ParcelTaxEligibilityEvidence VerifyThrough(ParcelTaxCycle cycle, double cutoff, bool includeCutoff)
    {
        var opening = cycle.OpeningEvidence;
        var parcel = world.Parcels.SingleOrDefault(p => p.Id == cycle.ParcelId);
        double start = cycle.Carry?.GameDay ?? cycle.OpenedDay;
        bool BeyondCutoff(double day) => includeCutoff ? day > cutoff : day >= cutoff;
        if (opening == null || parcel == null || observedThrough < cutoff || cutoff < start
            || opening.SourceSequence > source.Sequence
            || opening.SourceHash != SourceHashAt(source, opening.SourceSequence)
            || opening.AuthorityEventCount > world.Authority.Events.Count
            || opening.OwnershipEventCount > parcel.OwnershipHistory.Count
            || opening.AuthorityEventHash != Hash(world.Authority.Events.Take(opening.AuthorityEventCount))
            || opening.OwnershipEventHash != Hash(parcel.OwnershipHistory.Take(opening.OwnershipEventCount)))
            return ParcelTaxEligibilityEvidence.Incomplete;

        var owner = parcel.OwnershipHistory[opening.OwnershipEventCount - 1];
        if ((cycle.Carry == null ? owner.GameTotalDays >= start : owner.GameTotalDays > start)
            || parcel.OwnershipHistory.Skip(opening.OwnershipEventCount).Any(e => e.GameTotalDays < start))
            return ParcelTaxEligibilityEvidence.Incomplete;
        if (!TaxableOwner(owner, cycle.CreditorId) || parcel.OwnershipHistory.Skip(opening.OwnershipEventCount)
            .Any(e => !BeyondCutoff(e.GameTotalDays) && !TaxableOwner(e, cycle.CreditorId)))
            return ParcelTaxEligibilityEvidence.Ineligible;

        var territory = CopyTerritory(opening.Territory);
        var timeline = new TerritorySourceState();
        foreach (var delta in source.Events.Take(checked((int)opening.SourceSequence))) delta.Apply(timeline);
        bool maintenance = cycle.CreditorId == ParcelTaxData.MaintenanceCreditor;
        var territorialPolicies = maintenance ? world.Taxes.ActivePolicies.Keys.ToHashSet() : null;
        var events = world.Authority.Events.Skip(opening.AuthorityEventCount);
        if (territorialPolicies != null)
            foreach (var toggle in events.Where(e => e.Action == PolicyEvent).Reverse())
                SetPolicy(territorialPolicies, toggle, reverse: true);
        bool Eligible()
        {
            string? governor = ParcelAuthorityResolver.Resolve(territory, timeline, updateChoice: false).GovernorId;
            return territorialPolicies == null ? governor == cycle.CreditorId : governor == null || !territorialPolicies.Contains(governor);
        }
        if (!Eligible())
            return ParcelTaxEligibilityEvidence.Incomplete;

        long sequence = opening.SourceSequence;
        long clock = opening.AuthorityClock;
        double lastChange = start;
        bool footprintChangedAfterCutoff = false;
        foreach (var entry in events)
        {
            bool sourceChange = entry.Action == "source-reconciled";
            bool policyChange = maintenance && entry.Action == PolicyEvent;
            bool parcelChange = entry.ReferenceId == cycle.ParcelId
                && entry.Action is "parcel-footprint" or "parcel-retired" or "authority-selected";
            if (!sourceChange && !parcelChange && !policyChange) continue;
            if (entry.GameDays < lastChange) return ParcelTaxEligibilityEvidence.Incomplete;
            lastChange = entry.GameDays;
            if (policyChange)
            {
                if (BeyondCutoff(entry.GameDays)) continue;
                SetPolicy(territorialPolicies!, entry, reverse: false);
            }
            else if (sourceChange)
            {
                if (entry.ReferenceId == null || !sourceEvents.TryGetValue(entry.ReferenceId, out var delta)
                    || delta.Sequence != sequence + 1 || delta.GameDays != entry.GameDays)
                    return ParcelTaxEligibilityEvidence.Incomplete;
                sequence = delta.Sequence;
                if (BeyondCutoff(entry.GameDays)) continue;
                delta.Apply(timeline);
                territory = ParcelInfluenceHistory.Update(cycle.ParcelId, territory.Shape, timeline, [territory], checked(++clock), entry.GameDays);
            }
            else if (entry.Action is "parcel-footprint" or "parcel-retired")
            {
                if (BeyondCutoff(entry.GameDays))
                {
                    footprintChangedAfterCutoff = true;
                    continue;
                }
                if (entry.Action != "parcel-footprint" || !TryReplayBoundary(parcel, entry, ref territory, ref clock))
                    return ParcelTaxEligibilityEvidence.Incomplete;
            }
            else
            {
                if (BeyondCutoff(entry.GameDays)) continue;
                using var details = JsonDocument.Parse(entry.Details);
                territory.ChosenFactionId = details.RootElement.GetProperty("Governor").GetString();
                territory.ChosenTie = details.RootElement.GetProperty("Candidates").Deserialize<List<string>>()!;
            }
            if (!Eligible())
                return ParcelTaxEligibilityEvidence.Ineligible;
        }

        if (sequence != source.Sequence || (!footprintChangedAfterCutoff
            && !TerritoryGeometry.Union(parcel.Subplots.Select(TerritoryRectangle.From)).SequenceEqual(territory.Shape)))
            return ParcelTaxEligibilityEvidence.Incomplete;
        return ParcelTaxEligibilityEvidence.Verified;
    }

    private static void SetPolicy(HashSet<string> active, ParcelAuthorityEvent entry, bool reverse)
    {
        using var details = JsonDocument.Parse(entry.Details);
        bool enabled = details.RootElement.GetProperty("Enabled").GetBoolean();
        if (enabled != reverse) active.Add(entry.ReferenceId!);
        else active.Remove(entry.ReferenceId!);
    }

    private bool TryReplayBoundary(ParcelRecord parcel, ParcelAuthorityEvent entry,
        ref ParcelTerritorialState territory, ref long clock)
    {
        using var document = JsonDocument.Parse(entry.Details);
        var proof = document.RootElement;
        bool expansion = proof.TryGetProperty("TaxExpansionOperationId", out var operationId);
        if (!expansion && !proof.TryGetProperty("TaxReleaseOperationId", out operationId)) return false;
        string? operation = operationId.GetString();
        var boundary = parcel.BoundaryHistory.SingleOrDefault(e => e.Id == operation && e.Operation == (expansion ? "expansion" : "release"));
        var origins = proof.GetProperty("Before").Deserialize<ParcelTerritorialState[]>();
        var before = origins is { Length: 1 } && origins[0]?.ParcelId == parcel.Id ? origins[0].Shape : null;
        var after = proof.GetProperty("After").Deserialize<ParcelTerritorialState>();
        long nextClock = proof.GetProperty("AuthorityClock").GetInt64();
        if (boundary == null || expansion && !world.CompletedPurchaseTransactionIds.Contains(boundary.Id)
            || boundary.GameTotalDays != entry.GameDays || before == null || !before.SequenceEqual(territory.Shape)
            || after == null || after.ParcelId != parcel.Id || after.Shape == null || nextClock <= clock
            || boundary.AreaBefore != TerritoryGeometry.Area(before) || boundary.AreaAfter != TerritoryGeometry.Area(after.Shape)
            || (expansion ? TerritoryGeometry.Subtract(before, after.Shape)
                : TerritoryGeometry.Subtract(after.Shape, before)).Count != 0)
            return false;
        territory = after;
        clock = nextClock;
        return true;
    }

    private static bool TaxableOwner(ParcelOwnershipEvent owner, string creditor)
        => owner.OwnerKind is "player" or "faction" && (owner.OwnerKind != "faction" || owner.OwnerId != creditor);

    private static string SourceHashAt(TerritoryOutboxData source, long sequence)
        => sequence == 0 ? new string('0', 64) : source.Events.ElementAtOrDefault(checked((int)(sequence - 1)))?.Hash ?? "";

    internal static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static ParcelTerritorialState CopyTerritory(ParcelTerritorialState state)
        => JsonSerializer.Deserialize<ParcelTerritorialState>(JsonSerializer.Serialize(state))!;
}

public sealed partial class ParcelService
{
    // Called with a verified observation horizon, not a wall-clock estimate.
    internal int ProcessVerifiedTaxCutoffs(double observedThrough)
    {
        EnsureProtection();
        if (observedThrough > api.World.Calendar.TotalDays)
            throw new InvalidOperationException("The tax observation cutoff is ahead of the game calendar.");
        var candidate = Copy(data);
        var source = factions?.InfluenceSnapshot().Territory
            ?? throw new RecoveryRequiredException("Tax billing requires the faction territory register.");
        var reader = new ParcelTaxEligibilityReader(candidate, source, observedThrough);
        int processed = candidate.Taxes.CloseDueCycles(observedThrough, reader.Verify);
        if (processed > 0)
        {
            Store(candidate, taxWrite: true);
            data = candidate;
        }
        return processed;
    }
}
