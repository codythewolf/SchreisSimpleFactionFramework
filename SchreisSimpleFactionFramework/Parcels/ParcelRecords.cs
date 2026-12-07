using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed class ParcelSubplot
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public int MinX { get; set; }
    [JsonRequired] public int MinZ { get; set; }
    [JsonRequired] public int MaxX { get; set; }
    [JsonRequired] public int MaxZ { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal ParcelMarkerCorner? StartMarker { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal ParcelMarkerCorner? EndMarker { get; set; }
    [JsonIgnore] public long Area => checked(((long)MaxX - MinX + 1) * ((long)MaxZ - MinZ + 1));
    public static ParcelSubplot Between(int x1, int z1, int x2, int z2) => new()
    {
        Id = Guid.NewGuid().ToString("N"), MinX = Math.Min(x1, x2), MinZ = Math.Min(z1, z2),
        MaxX = Math.Max(x1, x2), MaxZ = Math.Max(z1, z2)
    };
    public bool Contains(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
    internal ParcelSubplot CopySelection() => (ParcelSubplot)MemberwiseClone();
    internal bool IsCorner(int x, int z) => (x == MinX || x == MaxX) && (z == MinZ || z == MaxZ);
    public bool Overlaps(ParcelSubplot other) => MinX <= other.MaxX && MaxX >= other.MinX
        && MinZ <= other.MaxZ && MaxZ >= other.MinZ;
    public bool SharesEdge(ParcelSubplot other) =>
        (((long)MaxX + 1 == other.MinX || (long)other.MaxX + 1 == MinX) && MinZ <= other.MaxZ && MaxZ >= other.MinZ)
        || (((long)MaxZ + 1 == other.MinZ || (long)other.MaxZ + 1 == MinZ) && MinX <= other.MaxX && MaxX >= other.MinX);
}

public sealed class ParcelOwnershipEvent
{
    [JsonRequired] public string ActorUid { get; set; } = "";
    [JsonRequired] public double GameTotalDays { get; set; }
    [JsonRequired] public string OwnerKind { get; set; } = "unowned";
    public string? OwnerId { get; set; }
    public string? TransactionId { get; set; }
    public ParcelGiftEvidence? Gift { get; set; }
}

public sealed class ParcelRecord
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public int DimensionId { get; set; }
    [JsonRequired] public double CreatedGameTotalDays { get; set; }
    [JsonRequired] public string OwnerKind { get; set; } = "unowned";
    public string? OwnerId { get; set; }
    // Last successfully projected owner access; faction leadership can change independently.
    public string? NativeOwnerAccessUid { get; set; }
    public ParcelPurchaseOffer? PurchaseOffer { get; set; }
    public ParcelSaleOffer? SaleOffer { get; set; }
    public List<ParcelPrivilegeRule> PrivilegeRules { get; set; } = new();
    public string? LastAppliedPolicyId { get; set; }
    public Dictionary<string, ParcelInteractionScope> NativeInteractionAccess { get; set; } = new();
    public bool NativeProtectionLinked { get; set; }
    [JsonRequired] public List<ParcelSubplot> Subplots { get; set; } = new();
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ParcelSubplotAliases? SubplotAliases { get; set; }
    public List<ParcelBoundaryEvent> BoundaryHistory { get; set; } = new();
    public List<ParcelSubdivisionEvent> SubdivisionHistory { get; set; } = new();
    public List<ParcelAssemblyEvent> AssemblyHistory { get; set; } = new();
    [JsonRequired] public List<ParcelOwnershipEvent> OwnershipHistory { get; set; } = new();
    [JsonIgnore] public bool IsDraft => Subplots.Count == 0;
    [JsonIgnore] public long Area => Subplots.Aggregate(0L, (sum, subplot) => checked(sum + subplot.Area));

    internal bool InitializeSubplotAliases()
    {
        if (SubplotAliases != null) return false;
        var aliases = new ParcelSubplotAliases();
        foreach (var plot in Subplots) aliases.Assign(plot.Id);
        SubplotAliases = aliases;
        return true;
    }

    internal void AddSubplot(ParcelSubplot plot)
    {
        InitializeSubplotAliases();
        SubplotAliases!.Assign(plot.Id);
        Subplots.Add(plot);
    }

    internal void RemoveSubplot(ParcelSubplot plot)
    {
        SubplotAliases!.Retire(plot.Id);
        Subplots.Remove(plot);
    }

    internal int SubplotNumber(string id) => SubplotAliases?.Active.GetValueOrDefault(id) ?? 0;

    internal string SubplotLabel(ParcelSubplot plot)
    {
        int number = SubplotNumber(plot.Id);
        return number > 0 ? $"{ParcelSubplotAliases.Format(number)} (ID={plot.Id})" : plot.Id;
    }

    internal ParcelSubplot ResolveSubplot(string reference, bool allowBareNumber = false)
    {
        var exact = Subplots.Find(plot => plot.Id == reference);
        if (exact != null) return exact;

        if (Guid.TryParseExact(reference, "N", out _))
        {
            var matches = Subplots.Where(plot => plot.Id.Equals(reference, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (matches.Count == 1) return matches[0];
        }
        else
        {
            var numberText = reference.Length > 1 && reference[0] is 's' or 'S' ? reference.AsSpan(1)
                : allowBareNumber ? reference.AsSpan() : ReadOnlySpan<char>.Empty;
            if (int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
                && Subplots.Find(plot => SubplotNumber(plot.Id) == number) is { } match) return match;
        }
        throw new InvalidOperationException("Unknown subplot alias or ID for this parcel. Use /parcel info.");
    }
}

public sealed class ParcelWorldData
{
    [JsonRequired] public string Format { get; init; } = ReleaseDataFormat.Identifier;
    [JsonRequired] public int SchemaVersion { get; set; } = ReleaseDataFormat.InitialSchemaVersion;
    [JsonRequired] public ParcelAuthorityWorldData Authority { get; set; } = new();
    [JsonRequired] public ParcelTaxData Taxes { get; set; } = new();
    [JsonRequired] public List<ParcelRecord> Parcels { get; set; } = new();
    public List<string> CompletedPurchaseTransactionIds { get; set; } = new();
    public List<CurrencyCredit> CurrencyCredits { get; set; } = new();
    public List<ParcelProtectionRepairEvent> ProtectionRepairs { get; set; } = new();
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal List<ParcelJournalReceipt>? JournalTransfers { get; set; }
    public const int MaxSubplots = 256;
    public static string ValidateName(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
            throw new InvalidOperationException("Use a parcel name of 1-80 characters without control characters.");
        return name;
    }
    public static void ValidateGeometry(IReadOnlyList<ParcelSubplot> subplots, int mapSizeX, int mapSizeZ)
    {
        if (subplots == null || subplots.Count is < 1 or > MaxSubplots)
            throw new InvalidOperationException($"A parcel needs 1-{MaxSubplots} subplots.");
        var ids = new HashSet<string>();
        long area = 0;
        foreach (var s in subplots)
        {
            if (s == null || !Guid.TryParseExact(s.Id, "N", out _) || !ids.Add(s.Id)
                || s.MinX < 0 || s.MinZ < 0 || s.MaxX < s.MinX || s.MaxZ < s.MinZ || s.MaxX >= mapSizeX || s.MaxZ >= mapSizeZ)
                throw new InvalidOperationException("Invalid subplot ID or bounds; corners must be inside the world.");
            if ((s.StartMarker is { } first && (first.Y < 0 || !s.IsCorner(first.X, first.Z)))
                || (s.EndMarker is { } last && (last.Y < 0 || !s.IsCorner(last.X, last.Z)))
                || (s.StartMarker is { } start && s.EndMarker is { } end &&
                    (start.X + (long)end.X != s.MinX + (long)s.MaxX || start.Z + (long)end.Z != s.MinZ + (long)s.MaxZ)))
                throw new InvalidOperationException("Parcel markers must match the selected subplot corners.");
            if ((s.StartMarker?.RelocationId is { } startMove && !Guid.TryParseExact(startMove, "N", out _))
                || (s.EndMarker?.RelocationId is { } endMove && !Guid.TryParseExact(endMove, "N", out _))
                || (s.StartMarker is { } a && s.EndMarker is { } b && (a.X, a.Y, a.Z) == (b.X, b.Y, b.Z)))
                throw new InvalidOperationException("Invalid or overlapping Parcel Marker links.");
            area = checked(area + s.Area);
        }
        for (int i = 0; i < subplots.Count; i++)
        for (int j = i + 1; j < subplots.Count; j++)
            if (subplots[i].Overlaps(subplots[j])) throw new InvalidOperationException("Subplots cannot overlap or repeat blocks.");
        var visited = new HashSet<int> { 0 };
        var pending = new Queue<int>(); pending.Enqueue(0);
        while (pending.Count > 0)
        {
            int i = pending.Dequeue();
            for (int j = 0; j < subplots.Count; j++)
                if (!visited.Contains(j) && subplots[i].SharesEdge(subplots[j])) { visited.Add(j); pending.Enqueue(j); }
        }
        if (visited.Count != subplots.Count) throw new InvalidOperationException("All subplots must connect by an edge; corner contact alone does not connect land.");
    }
    public static void ValidateOwner(string kind, string? id)
    {
        if (kind is not ("unowned" or "player" or "faction")
            || (kind == "unowned" ? id != null : string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl))
            || (kind == "faction" && !Guid.TryParseExact(id, "N", out _)))
            throw new InvalidOperationException("Invalid parcel owner kind or identity.");
    }
    public void Validate(int mapSizeX, int mapSizeZ, bool validateAuthority = true)
    {
        if (Format != ReleaseDataFormat.Identifier || SchemaVersion != ReleaseDataFormat.InitialSchemaVersion || Parcels == null || Authority == null || Taxes == null)
            throw new InvalidOperationException("Unsupported or invalid parcel register schema.");
        Taxes.Validate();
        if (CompletedPurchaseTransactionIds == null || CompletedPurchaseTransactionIds.Any(id => !Guid.TryParseExact(id, "N", out _))
            || CompletedPurchaseTransactionIds.Distinct().Count() != CompletedPurchaseTransactionIds.Count)
            throw new InvalidOperationException("Invalid parcel purchase completion records.");
        CurrencyCredit.ValidateAll(CurrencyCredits, CompletedPurchaseTransactionIds);
        ParcelService.ValidateJournalTransfers(this);
        ParcelProtectionRepairEvent.ValidateHistory(ProtectionRepairs);
        if (validateAuthority)
        {
            Authority.Validate(Parcels, CompletedPurchaseTransactionIds);
            Taxes.ValidateCarryAudit(Authority);
        }
        var ids = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var earlier = new List<ParcelRecord>(); var gifts = new HashSet<string>();
        foreach (var parcel in Parcels)
        {
            if (parcel == null || !Guid.TryParseExact(parcel.Id, "N", out _) || !ids.Add(parcel.Id)
                || parcel.Name == null || ValidateName(parcel.Name) != parcel.Name || !names.Add(parcel.Name)
                || parcel.DimensionId != 0 || !double.IsFinite(parcel.CreatedGameTotalDays) || parcel.CreatedGameTotalDays < 0)
                throw new InvalidOperationException("Invalid parcel ID, name, creation date or dimension. This stage supports the main world only.");
            ValidateOwner(parcel.OwnerKind, parcel.OwnerId);
            if (parcel.PurchaseOffer != null)
            {
                if (parcel.OwnerKind != "unowned" || parcel.IsDraft) throw new InvalidOperationException("Offers require registered unowned parcels.");
                parcel.PurchaseOffer.Validate();
            }
            if (parcel.SaleOffer != null)
            {
                parcel.SaleOffer.Validate();
                if (parcel.IsDraft || parcel.OwnerKind != parcel.SaleOffer.SellerKind || parcel.OwnerId != parcel.SaleOffer.SellerUid) throw new InvalidOperationException("Invalid sale seller or parcel state.");
            }
            ParcelPolicies.ValidateRules(parcel.PrivilegeRules);
            ParcelBoundaryEvent.ValidateHistory(parcel.BoundaryHistory, CompletedPurchaseTransactionIds);
            ParcelSubdivisionEvent.ValidateHistory(parcel.Id, parcel.SubdivisionHistory);
            ParcelAssemblyEvent.ValidateHistory(parcel.Id, parcel.AssemblyHistory);
            if (parcel.NativeInteractionAccess == null || parcel.NativeInteractionAccess.Any(p => string.IsNullOrWhiteSpace(p.Key) || !Enum.IsDefined(p.Value) || p.Value == ParcelInteractionScope.None)
                || (parcel.OwnerKind == "unowned" && (parcel.PrivilegeRules.Count != 0 || parcel.NativeInteractionAccess.Count != 0))
                || (parcel.OwnerKind != "faction" && parcel.LastAppliedPolicyId != null)
                || (parcel.LastAppliedPolicyId != null && !Guid.TryParseExact(parcel.LastAppliedPolicyId, "N", out _)))
                throw new InvalidOperationException("Invalid parcel policy or effective access projection.");
            if (parcel.OwnershipHistory == null || parcel.OwnershipHistory.Count == 0)
                throw new InvalidOperationException("Missing parcel ownership history.");
            foreach (var entry in parcel.OwnershipHistory)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.ActorUid)
                    || !double.IsFinite(entry.GameTotalDays) || entry.GameTotalDays < 0)
                    throw new InvalidOperationException("Invalid parcel ownership history.");
                ValidateOwner(entry.OwnerKind, entry.OwnerId);
                if (entry.TransactionId != null && !CompletedPurchaseTransactionIds.Contains(entry.TransactionId))
                    throw new InvalidOperationException("Parcel history lacks its purchase completion marker.");
                if (entry.Gift != null)
                {
                    entry.Gift.Validate();
                    if (entry.OwnerKind == "unowned" || entry.TransactionId != null || !gifts.Add(entry.Gift.OfferId))
                        throw new InvalidOperationException("Invalid or duplicate parcel gift history.");
                }
            }
            var registration = parcel.OwnershipHistory[0];
            var latest = parcel.OwnershipHistory[^1];
            if (registration.OwnerKind != "unowned" || registration.GameTotalDays != parcel.CreatedGameTotalDays
                || latest.OwnerKind != parcel.OwnerKind || latest.OwnerId != parcel.OwnerId)
                throw new InvalidOperationException("Ownership history does not match registration or current ownership.");
            if (parcel.OwnerKind == "unowned" ? parcel.NativeOwnerAccessUid != null
                : string.IsNullOrWhiteSpace(parcel.NativeOwnerAccessUid)
                  || (parcel.OwnerKind == "player" && parcel.NativeOwnerAccessUid != parcel.OwnerId))
                throw new InvalidOperationException("Invalid native owner access projection.");
            if (parcel.Subplots == null) throw new InvalidOperationException("Missing parcel subplot list.");
            if (parcel.Subplots.Count == 0 && (parcel.NativeProtectionLinked || parcel.OwnerKind != "unowned")) throw new InvalidOperationException("A draft parcel cannot have native protection.");
            if (parcel.Subplots.Count > 0) ValidateGeometry(parcel.Subplots, mapSizeX, mapSizeZ);
            parcel.SubplotAliases?.Validate(parcel.Subplots);
            foreach (var other in earlier)
                if (other.DimensionId == parcel.DimensionId && parcel.Subplots.Any(s => other.Subplots.Any(s.Overlaps)))
                    throw new InvalidOperationException($"Parcel overlaps registered parcel '{other.Name}' ({other.Id}).");
            earlier.Add(parcel);
        }
        if (Parcels.Any(p => names.Contains(p.Id) && !p.Name.Equals(p.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A parcel name cannot match another parcel's stable ID.");
    }
}
