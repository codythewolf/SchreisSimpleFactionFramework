using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace FactionFramework.Api;

internal sealed class FactionFrameworkServerApi(FactionFrameworkModSystem mod) : IFactionFrameworkServerApi
{
    private int worldThread;

    internal void Open() => Volatile.Write(ref worldThread, Environment.CurrentManagedThreadId);
    internal void Close() => Volatile.Write(ref worldThread, 0);

    public int ApiVersion => 1;
    public bool IsReady => Volatile.Read(ref worldThread) == Environment.CurrentManagedThreadId
        && mod.Factions?.IsLoaded == true && mod.FactionTypes?.IsLoaded == true && mod.Parcels?.IsApiReadable == true
        && (mod.StartupJournal?.IsReady == true || mod.Economy?.IsInitialized == true && mod.Currencies?.IsLoaded == true);

    public FactionInfo? FindFaction(string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        RequireReady();
        var faction = mod.Factions!.ReadEconomy().FactionSnapshot(reference.Trim());
        if (faction == null) return null;
        if (!mod.FactionTypes!.TryGetType(faction.TypeId, out var type))
            throw new InvalidOperationException($"Faction type '{faction.TypeId}' is unavailable.");
        return new(faction.Id, faction.Name, faction.TypeId, type.Category, faction.LeaderUid, faction.ParentResidenceId,
            faction.AffiliatedResidenceIds.ToImmutableArray(), faction.NativeGroupId, faction.RemovalPending);
    }

    public FactionMembershipInfo? FindMembership(string factionReference, string playerUid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(factionReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerUid);
        RequireReady();
        var faction = mod.Factions!.ReadEconomy().FactionSnapshot(factionReference.Trim());
        if (faction == null) return null;
        bool direct = faction.MemberUids.Contains(playerUid);
        var rank = direct ? FactionRanks.Rank(faction, playerUid) : null;
        var (effective, benefits) = mod.Factions.ReadMemberStanding(faction.Id, playerUid);
        return new(faction.Id, playerUid, direct, effective, benefits,
            rank == null ? null : new FactionRankInfo(rank.Id, rank.Name, rank.Kind, rank.Precedence));
    }

    public ParcelInfo? FindParcel(string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        RequireReady();
        return ProjectParcel(mod.Parcels!.ReadParcel(reference.Trim()));
    }

    public ParcelInfo? FindParcelAt(int dimensionId, int x, int z)
    {
        RequireReady();
        return ProjectParcel(mod.Parcels!.ReadParcelAt(dimensionId, x, z));
    }

    public CurrencyInfo? FindCurrency(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        RequireReady();
        var currency = mod.StartupJournal is { } journal
            ? journal.Ledgers.ReadCurrencyDefinition(tag)
            : mod.Currencies!.ReadCurrencyDefinition(tag);
        return currency == null ? null : new(tag, currency.DisplayName, currency.Enabled, currency.BaseUnitName, currency.BaseUnitPluralName);
    }

    private void RequireReady()
    {
        if (!IsReady)
            throw new InvalidOperationException("The Faction Framework API requires a ready world and a call on the server thread.");
    }

    private static ParcelInfo? ProjectParcel(ParcelRecord? parcel)
    {
        if (parcel == null) return null;
        var ownerKind = parcel.OwnerKind switch
        {
            "unowned" => ParcelOwnerKind.Unowned,
            "player" => ParcelOwnerKind.Player,
            "faction" => ParcelOwnerKind.Faction,
            _ => throw new InvalidOperationException($"Unknown parcel owner kind '{parcel.OwnerKind}'.")
        };
        return new(parcel.Id, parcel.Name, parcel.DimensionId, ownerKind, parcel.OwnerId, parcel.IsDraft, parcel.Area,
            parcel.Subplots.Select(plot => new ParcelSubplotInfo(plot.Id, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ)).ToImmutableArray());
    }
}
