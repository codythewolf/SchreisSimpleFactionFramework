using System.Collections.Immutable;

namespace FactionFramework.Api;

/// <summary>Read-only integration with the active Faction Framework server world.</summary>
public interface IFactionFrameworkServerApi
{
    /// <summary>The major version of this integration contract.</summary>
    int ApiVersion { get; }

    /// <summary>True when queries can run on the calling server thread.</summary>
    bool IsReady { get; }

    /// <summary>Finds a faction by stable ID or case-insensitive name.</summary>
    FactionInfo? FindFaction(string reference);

    /// <summary>Looks up a player's standing in a faction. Returns null for an unknown faction.</summary>
    FactionMembershipInfo? FindMembership(string factionReference, string playerUid);

    /// <summary>Finds a parcel by stable ID or case-insensitive name.</summary>
    ParcelInfo? FindParcel(string reference);

    /// <summary>Finds the registered parcel containing an absolute world X/Z position in the given dimension.</summary>
    ParcelInfo? FindParcelAt(int dimensionId, int x, int z);

    /// <summary>Finds a configured currency by its exact catalogue tag, including disabled currencies.</summary>
    CurrencyInfo? FindCurrency(string tag);
}

public sealed record FactionInfo(string Id, string Name, string TypeId, FactionCategory Category,
    string LeaderUid, string? ParentResidenceId, ImmutableArray<string> AffiliatedResidenceIds, int? NativeGroupId, bool RemovalPending);

public sealed record FactionRankInfo(string Id, string Name, FactionRankKind Kind, int Precedence);

/// <summary>Recorded membership, eligibility for faction benefits, and the player's direct rank.</summary>
public sealed record FactionMembershipInfo(string FactionId, string PlayerUid, bool IsDirectMember,
    bool IsEffectiveMember, bool ReceivesFactionBenefits, FactionRankInfo? DirectRank);

public enum ParcelOwnerKind { Unowned, Player, Faction }

/// <summary>A rectangle in absolute block coordinates, including both endpoints.</summary>
public sealed record ParcelSubplotInfo(string Id, int MinX, int MinZ, int MaxX, int MaxZ);

public sealed record ParcelInfo(string Id, string Name, int DimensionId, ParcelOwnerKind OwnerKind, string? OwnerId,
    bool IsDraft, long Area, ImmutableArray<ParcelSubplotInfo> Subplots);

public sealed record CurrencyInfo(string Tag, string DisplayName, bool Enabled, string? BaseUnitName, string? BaseUnitPluralName);
