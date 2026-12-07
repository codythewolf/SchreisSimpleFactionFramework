using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum JournalLandKind { Wilderness, Expansion }
internal sealed record JournalLandPlot(string Id, int MinX, int MinZ, int MaxX, int MaxZ,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ParcelMarkerCorner? StartMarker = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ParcelMarkerCorner? EndMarker = null)
{
    internal ParcelSubplot ToParcel() => new() { Id = Id, MinX = MinX, MinZ = MinZ, MaxX = MaxX, MaxZ = MaxZ, StartMarker = StartMarker, EndMarker = EndMarker };
}
internal sealed record JournalLandOrder(JournalLandKind Kind, string Selection, string Name, int Dimension,
    ImmutableArray<JournalLandPlot> Plots, string? GovernorChoice, ImmutableArray<string> Candidates,
    string Config, string? Jurisdiction, string? Authorization);

internal sealed partial class JournalParcelDomain
{
    private ParcelWildernessConfig LandPolicy(JournalLandKind kind)
    {
        Require(Enum.IsDefined(kind), "Unknown land acquisition operation.");
        var config = landPolicy?.Invoke(kind) ?? throw new InvalidOperationException("Land acquisition policy is unavailable.");
        config.Validate();
        Require(config.Enabled, "Land acquisition is disabled.");
        return config;
    }

    private static TerritoryLandSelection Selection(JournalParcelOrder order)
    {
        var land = order.Land!;
        return new()
        {
            Id = land.Selection, Dimension = land.Dimension, OwnerKind = Kind(order.Recipient), OwnerId = order.Recipient.Id,
            ParcelId = land.Kind == JournalLandKind.Expansion ? order.Parcel : null,
            Plots = land.Plots.Select(p => p.ToParcel()).ToList(),
            Choice = new() { GovernorId = land.GovernorChoice, Candidates = land.Candidates.ToList() }
        };
    }

    private (string Snapshot, string Name, string Access, string Policy) LandBasis(Caller caller, JournalParcelOrder order)
    {
        parcels.EnsurePurchaseReady();
        var land = order.Land!;
        Id(land.Selection);
        var selection = Selection(order);
        if (land.Kind == JournalLandKind.Expansion)
        {
            var parcel = parcels.ValidateExpansion(caller, order.Parcel, selection.Plots);
            Require(parcel.OwnerKind == Kind(order.Recipient) && parcel.OwnerId == order.Recipient.Id
                && parcel.DimensionId == land.Dimension, "Expansion owner or dimension changed.");
            return (ParcelService.Fingerprint(parcel), parcel.Name, "", "");
        }
        Require(land.Kind == JournalLandKind.Wilderness && order.Parcel == land.Selection, "Invalid wilderness selection.");
        Recipient(caller, order.Recipient, unowned: true);
        parcels.ValidateWildernessSelection(land.Dimension, selection.Plots);
        string name = parcels.WildernessName(land.Name);
        string kind = Kind(order.Recipient);
        return (JournalLedgerAdapter.Json(land.Plots), name, parcels.ResolveOwnerAccess(kind, order.Recipient.Id)!,
            parcels.DefaultPolicyFingerprint(kind, order.Recipient.Id));
    }

    internal JournalParcelOrder LandOffer(Caller caller, JournalLandKind kind, TerritoryLandSelection selection, string name,
        string? source, DateTimeOffset utc)
    {
        string id = kind == JournalLandKind.Wilderness ? selection.Id : selection.ParcelId ?? throw new InvalidOperationException("Expansion requires a parcel.");
        Require(selection.OwnerKind is "player" or "faction", "Invalid land owner.");
        var recipient = new Party(selection.OwnerKind == "player" ? PartyKind.Player : PartyKind.Faction, selection.OwnerId);
        var config = LandPolicy(kind);
        var land = new JournalLandOrder(kind, selection.Id, name, selection.Dimension,
            selection.Plots.Select(p => new JournalLandPlot(p.Id, p.MinX, p.MinZ, p.MaxX, p.MaxZ, p.StartMarker, p.EndMarker)).ToImmutableArray(),
            selection.Choice.GovernorId, selection.Choice.Candidates.ToImmutableArray(), JournalPersistence.Hash(config), null, null);
        var cost = config.Cost(selection.Plots.Sum(p => p.Area));
        var order = new JournalParcelOrder(caller.Player!.PlayerUID, id, id, "", recipient, "", "", JournalPersistence.Hash("land"),
            read().CatalogueHash, cost?.CurrencyId ?? "", cost?.BaseUnits ?? 0, source, new(PartyKind.System, "fee"), utc.AddSeconds(60))
        {
            Land = land,
            Requirements = config.Requirements.Select(r => new JournalItemRequirement(r.ItemCode, r.Quantity, r.Consume)).ToImmutableArray()
        };
        var basis = LandBasis(caller, order);
        var admission = parcels.Authority?.Prepare(caller, Selection(order));
        return order with
        {
            Snapshot = JournalPersistence.Hash(basis.Snapshot), Policy = JournalPersistence.Hash(basis.Policy), Access = basis.Access,
            Land = land with { Name = basis.Name, Jurisdiction = admission?.Stamp(), Authorization = admission?.AuthorizationId }
        };
    }

    private (string Snapshot, TerritoryAdmission? Admission) ValidateLand(Caller caller, JournalParcelOrder order)
    {
        var land = order.Land!;
        var config = LandPolicy(land.Kind);
        Require(order.Unowned && order.Parcel == order.Listing && order.Seller == new Party(PartyKind.System, "fee")
            && read().CatalogueHash == order.Catalogue && JournalPersistence.Hash(config) == land.Config,
            "Land acquisition terms or policy changed after preview.");
        var selection = Selection(order);
        var cost = config.Cost(selection.Plots.Sum(p => p.Area));
        Require((cost?.BaseUnits ?? 0) == order.Amount && (cost?.CurrencyId ?? "") == order.Currency
            && config.Requirements.Select(r => new JournalItemRequirement(r.ItemCode, r.Quantity, r.Consume)).SequenceEqual(order.Requirements!.Value),
            "Land acquisition requirements changed.");
        var basis = LandBasis(caller, order);
        Require(JournalPersistence.Hash(basis.Snapshot) == order.Snapshot && JournalPersistence.Hash(basis.Policy) == order.Policy
            && basis.Name == land.Name && basis.Access == order.Access, "Land selection or owner changed after preview.");
        var admission = parcels.Authority?.Prepare(caller, selection, land.Authorization, lockAuthorization: true);
        Require(admission?.Stamp() == land.Jurisdiction, "Land jurisdiction or establishment authorization changed.");
        return (basis.Snapshot, admission);
    }

    private FactionOperationResult CommitLand(Caller caller, string root, JournalParcelOrder order, ParcelJournalReceipt receipt)
    {
        var valid = ValidateLand(caller, order);
        var land = order.Land!;
        using var admission = valid.Admission == null ? null : parcels.Authority!.BeginAdmission(caller, root, valid.Admission);
        var plots = land.Plots.Select(p => p.ToParcel()).ToList();
        return land.Kind == JournalLandKind.Expansion
            ? parcels.CommitBoundaries(caller, order.Parcel, valid.Snapshot, plots, null, root, journalReceipt: receipt)
            : parcels.RegisterWilderness(order.Parcel, land.Name, land.Dimension, plots, Kind(order.Recipient),
                order.Recipient.Id, order.Access, order.Buyer, root, receipt);
    }
}
